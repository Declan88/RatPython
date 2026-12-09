using System.Numerics;
using Rat.Net;

namespace Rat.Framework;

/// <summary>
/// Online play (remote_player.py): whoever drives a character sends its state as it is (hull center, velocity,
/// facing, look pitch, height, ground/crouch/sprint) about 30 times a second, with jumps and footsteps as running
/// counters so a lost packet can't drop one. Everyone else draws it <see cref="InterpolationDelay"/> seconds in the
/// past, blended between the two moves around that moment (by arrival time, so no clock needs syncing), and plays
/// the jumps and footsteps it missed. A proxy doesn't simulate: it is where its driver says.
/// </summary>
public partial class CharacterMovementComponent : IReplicatedMovement
{
    /// <summary>How far behind the newest move a proxy is drawn: comfortably more than one move apart, so there are
    /// almost always two to blend between even with one lost.</summary>
    public const float InterpolationDelay = 0.1f;
    const int MaxSnapshots = 40;
    /// <summary>Silent this long: drawn standing still rather than frozen mid-stride.</summary>
    const float StaleSeconds = 1f;
    const int MaxFootstepsCaughtUp = 3;

    [Flags]
    enum NetFlags : byte { Grounded = 1, Crouched = 2, Sprinting = 4, Frozen = 8 }

    readonly record struct Snapshot(double Time, Vector3 Position, float Yaw, float Pitch);

    readonly List<Snapshot> _snapshots = new();
    byte _jumpCount, _stepCount;
    string _stepSurface = "";
    FootstepKind _stepKind;

    // the newest move received
    byte? _jumpsSeen, _stepsSeen;
    int _pendingJumps, _pendingSteps;
    Vector3 _netVelocity;
    float _netHeight = -1;
    NetFlags _netFlags = NetFlags.Grounded;
    double _lastMoveTime;

    /// <summary>Moved by another machine's moves: someone else's character, or (on the host) a client's own.</summary>
    public bool IsNetProxy => PawnOwner is { } p && !p.IsMovementAuthority;

    void InitNet()
    {
        Jumped += _ => _jumpCount++;
        Footstep += (_, surface, kind) =>
        {
            _stepCount++;
            _stepSurface = surface ?? "";
            _stepKind = kind;
        };
    }

    bool IReplicatedMovement.SendsMovement => PawnOwner is { } p && p.NetMode != NetMode.Standalone && p.IsMovementAuthority;

    void IReplicatedMovement.WriteMove(NetWriter w)
    {
        var pawn = PawnOwner;
        w.WriteVector3(UpdatedComponent?.WorldLocation ?? _position);
        w.WriteVector3(Velocity);
        w.WriteFloat(Rotator.FromQuaternion(pawn.ActorRotation).Yaw);
        w.WriteFloat(pawn.ControlRotation.Pitch);
        w.WriteFloat(_currentHeight);
        var flags = (_grounded ? NetFlags.Grounded : 0) | (_crouched ? NetFlags.Crouched : 0) | (WantsToSprint ? NetFlags.Sprinting : 0)
            | (Frozen ? NetFlags.Frozen : 0);
        w.WriteByte((byte)flags);
        w.WriteByte(_jumpCount);
        w.WriteByte(_stepCount);
        w.WriteString(_stepSurface);
        w.WriteByte((byte)_stepKind);
    }

    void IReplicatedMovement.ReadMove(NetReader r, double time)
    {
        var position = r.ReadVector3();
        var velocity = r.ReadVector3();
        float yaw = r.ReadFloat(), pitch = r.ReadFloat(), height = r.ReadFloat();
        var flags = (NetFlags)r.ReadByte();
        byte jumps = r.ReadByte(), steps = r.ReadByte();
        string surface = r.ReadString();
        var kind = (FootstepKind)r.ReadByte();
        if (!float.IsFinite(position.X + position.Y + position.Z + yaw + pitch + height)) return;

        _snapshots.Add(new Snapshot(time, position, yaw, pitch));
        if (_snapshots.Count > MaxSnapshots) _snapshots.RemoveRange(0, _snapshots.Count - MaxSnapshots);
        _lastMoveTime = time;
        _netVelocity = velocity;
        _netHeight = height;
        _netFlags = flags;
        // Counters: any increase is that many events (a byte, so it wraps; going back means an old packet).
        if (_jumpsSeen is { } j && (byte)(jumps - j) is var dj and > 0 and < 128) _pendingJumps += dj;
        if (_stepsSeen is { } s && (byte)(steps - s) is var ds and > 0 and < 128)
        {
            _pendingSteps = Math.Min(_pendingSteps + ds, MaxFootstepsCaughtUp);
            _stepSurface = surface.Length > 0 ? surface : null;
            _stepKind = kind;
        }
        _jumpsSeen = jumps;
        _stepsSeen = steps;
    }

    /// <summary>A proxy's frame: placed where its driver was <see cref="InterpolationDelay"/> ago, facing and
    /// looking the same way, with the state its animation reads.</summary>
    void TickNetProxy()
    {
        var pawn = PawnOwner;
        if (_snapshots.Count == 0 || pawn?.World is not { } world) return;
        double now = world.RealTimeSeconds;
        var (position, yaw, pitch) = Sample(now - InterpolationDelay);
        _position = _prevPosition = _smoothed = position;
        WriteLocation(position);
        pawn.ActorRotation = new Rotator(0, yaw, 0).ToQuaternion();
        pawn.RemoteViewPitch = pitch;
        // A client's player on the host: its controller looks where the client looks (aim checks use it).
        if (pawn.Controller is { } controller and not PlayerController { IsLocalController: true })
            controller.ControlRotation = new Rotator(pitch, yaw, 0);

        bool stale = now - _lastMoveTime > StaleSeconds;
        Velocity = stale ? Vector3.Zero : _netVelocity;
        _grounded = (_netFlags & NetFlags.Grounded) != 0;
        _crouched = (_netFlags & NetFlags.Crouched) != 0;
        WantsToSprint = (_netFlags & NetFlags.Sprinting) != 0;
        if (_netHeight > 0) _currentHeight = _netHeight;
        _crouchAmount = _crouched ? 1f : 0f;

        if (_pendingJumps > 0)
        {
            _pendingJumps = 0;
            RaiseJumped();
        }
        for (; _pendingSteps > 0; _pendingSteps--) RaiseFootstep(_stepSurface, _stepKind);
    }

    /// <summary>The position and facing at <paramref name="time"/>: blended between the two moves around it
    /// (yaw the short way round), else the nearest end.</summary>
    (Vector3 Position, float Yaw, float Pitch) Sample(double time)
    {
        var first = _snapshots[0];
        if (time <= first.Time) return (first.Position, first.Yaw, first.Pitch);
        for (int i = 0; i < _snapshots.Count - 1; i++)
        {
            var a = _snapshots[i];
            var b = _snapshots[i + 1];
            if (time > b.Time) continue;
            float f = (float)((time - a.Time) / Math.Max(b.Time - a.Time, 1e-6));
            float dyaw = ((b.Yaw - a.Yaw + 180f) % 360f + 360f) % 360f - 180f;
            return (Vector3.Lerp(a.Position, b.Position, f), a.Yaw + dyaw * f, a.Pitch + (b.Pitch - a.Pitch) * f);
        }
        var last = _snapshots[^1];
        return (last.Position, last.Yaw, last.Pitch);
    }
}

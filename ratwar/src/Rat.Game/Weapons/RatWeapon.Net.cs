using System.Numerics;
using Rat.Framework;
using Rat.Net;

namespace Rat.Game;

/// <summary>
/// Online play (the Python game's shot messages). Whoever holds the weapon fires it on their own machine and sees the
/// result at once: tracers, impacts, and hitmarkers and damage numbers predicted from their own traces. A client then
/// sends the shot to the host as a claim (where it started, where each pellet ended, whom it struck); the host checks
/// it against its own world, applies the damage, and passes the shot on so everyone else sees and hears it. Reloads
/// are passed on the same way. Weapons are spawned by the host and replicated to everyone.
/// </summary>
public partial class RatWeapon
{
    /// <summary>A claimed shot may start this far from where the host has the shooter's eyes (the host draws a
    /// client's rat a little in the past).</summary>
    const float ClaimOriginTolerance = 3f;
    /// <summary>A claimed victim must be this close to where the host has it.</summary>
    const float ClaimVictimTolerance = 2.5f;
    const float ClaimRangeSlack = 0.5f;
    const int MaxClaimPellets = 64;

    double _lastClaim = double.NegativeInfinity;

    /// <summary>Fired by this machine: our own weapon, or (on the host) one nobody remote holds, like a bot's.</summary>
    public bool IsFiredHere => OwnerCharacter is not { } owner || owner.IsMovementAuthority;

    /// <summary>Damage to <paramref name="victim"/>: applied (authority), or on a client the hit it will
    /// probably be, for hitmarkers and damage numbers until the host's answer comes back as health.</summary>
    float Deal(Actor victim, float amount, in DamageEvent e, Controller instigator, bool apply)
    {
        if (apply) return GameplayStatics.ApplyDamage(victim, amount, e, instigator, this);
        return victim is RatCharacter { IsDead: false } rat ? MathF.Min(amount, rat.Health) : 0f;
    }

    void SendShot(Shot shot)
    {
        if (NetMode == NetMode.Standalone) return;
        if (HasAuthority) MulticastShotRpc.Call(this, new NetShot(shot));
        else ServerFireRpc.Call(this, new NetShot(shot));
    }

    void SendReload()
    {
        if (NetMode == NetMode.Standalone) return;
        if (HasAuthority) MulticastReloadRpc.Call(this);
        else ServerReloadRpc.Call(this);
    }

    static readonly Rpc<RatWeapon, NetShot> ServerFireRpc = new(nameof(ServerFireRpc), RpcKind.Server, (w, s) => w.ServerFire(s));

    /// <summary>Everyone but the shooter (who saw it already) and the host (which made it).</summary>
    static readonly Rpc<RatWeapon, NetShot> MulticastShotRpc = new(nameof(MulticastShotRpc), RpcKind.Multicast, (w, s) =>
    {
        if (!w.HasAuthority && !w.IsFiredHere && s.ToShot(w) is { } shot) w.PlayRemoteShot(shot);
    }) { SkipOwner = true };

    static readonly Rpc<RatWeapon> ServerReloadRpc = new(nameof(ServerReloadRpc), RpcKind.Server, w => MulticastReloadRpc.Call(w));

    static readonly Rpc<RatWeapon> MulticastReloadRpc = new(nameof(MulticastReloadRpc), RpcKind.Multicast, w =>
    {
        if (!w.IsFiredHere) w.PlayRemoteReload();
    }) { SkipOwner = true };

    /// <summary>
    /// The host checks a client's shot before it counts: the weapon is the one out and the fire rate allows it, the
    /// shot starts near the shooter's eyes, each pellet stays in range and doesn't go through a wall, and each victim
    /// is a living rat near where it struck. Pellets that fail lose their hit; damage comes from the host's own data.
    /// </summary>
    void ServerFire(in NetShot claim)
    {
        var owner = OwnerCharacter;
        if (owner == null || owner.IsDead || owner.Weapon != this || IsFiredHere) return;
        var mode = ModeFor(claim.Alt);
        if (Now - _lastClaim < mode.FireInterval * 0.5) return;
        if (claim.ToShot(this) is not { } shot) return;
        owner.GetActorEyesViewPoint(out var eye, out _);
        if (Vector3.Distance(shot.Origin, eye) > ClaimOriginTolerance) return;
        _lastClaim = Now;

        var physics = PhysicsScene.Of(World);
        foreach (var p in shot.Pellets)
        {
            float length = Vector3.Distance(shot.Origin, p.End);
            bool valid = length <= p.Projectile.MaxRange + ClaimRangeSlack
                && (length < 0.1f || physics == null
                    || !physics.LineTrace(shot.Origin, p.End - p.Direction * 0.05f, out _, CollisionChannels.WorldStatic));
            if (!valid)
            {
                p.HasHit = false;
                p.Victim = null;
                p.Headshot = false;
            }
            else if (p.Victim != null && !(p.Victim is RatCharacter { IsDead: false } rat && rat != owner
                && Vector3.Distance(rat.ActorLocation, p.End) <= ClaimVictimTolerance))
            {
                p.Victim = null;
                p.Headshot = false;
            }
            p.Damage = p.Projectile.Damage / Math.Max(1, p.Projectile.Pellets) * (p.Headshot ? p.Projectile.HeadshotMultiplier : 1f);
        }

        PlayRemoteShot(shot);
        ApplyHits(shot, ShotEvents.Of(World), apply: true);
        MulticastShotRpc.Call(this, new NetShot(shot));
    }

    /// <summary>Someone else's shot: their gun's animation and the shot's effects (from this gun's muzzle as drawn
    /// here). Their ammo isn't tracked: their machine reloads and says so.</summary>
    void PlayRemoteShot(Shot shot)
    {
        _lastFire = Now;
        ShotState = HasClip(shot.Mode.Animation) ? shot.Mode.Animation : "shoot";
        _shotEndsAt = Now + ClipTime(ShotState);
        StartAction(ShotState);
        _rackPending = HasClip("rack");
        ShotEvents.Of(World)?.RaiseShot(shot);
    }

    void PlayRemoteReload()
    {
        _reloadQueued = _rackPending = false;
        _rackEndsAt = 0;
        IsReloading = true;
        _reloadEndsAt = Now + ClipTime("reload");
        StartAction("reload");
        ShotEvents.Of(World)?.RaiseReload(this);
    }

    /// <summary>A shot as it travels: the mode, the eye and aim, and for each pellet which projectile of the mode it
    /// was, where it ended, and what it hit (the surface for the impact, the victim and headshot).</summary>
    struct NetShot : INetSerializable
    {
        [Flags]
        enum PelletFlags : byte { Hit = 1, Headshot = 2 }

        public bool Alt;
        Vector3 _origin, _aim;
        (byte Projectile, Vector3 End, PelletFlags Flags, Vector3 Normal, string Surface, Actor Victim)[] _pellets;

        public NetShot(Shot shot)
        {
            Alt = shot.Alt;
            _origin = shot.Origin;
            _aim = shot.Aim;
            _pellets = new (byte, Vector3, PelletFlags, Vector3, string, Actor)[Math.Min(shot.Pellets.Count, MaxClaimPellets)];
            for (int i = 0; i < _pellets.Length; i++)
            {
                var p = shot.Pellets[i];
                var flags = (p.HasHit ? PelletFlags.Hit : 0) | (p.Headshot ? PelletFlags.Headshot : 0);
                _pellets[i] = ((byte)Math.Max(0, shot.Mode.Projectiles.IndexOf(p.Projectile)), p.End, flags, p.Hit.Normal, p.Hit.PhysicalMaterial, p.Victim);
            }
        }

        /// <summary>The shot for <paramref name="weapon"/>, or null if it doesn't make sense (not finite, no
        /// pellets). Damage is each pellet's share of its projectile's.</summary>
        public readonly Shot ToShot(RatWeapon weapon)
        {
            if (!Finite(_origin) || !Finite(_aim) || _aim.LengthSquared() < 1e-6f || _pellets is not { Length: > 0 }) return null;
            var mode = weapon.ModeFor(Alt);
            var aim = Vector3.Normalize(_aim);
            var shot = new Shot { Weapon = weapon, Mode = mode, Alt = Alt && weapon.AltFire != null, Origin = _origin, Aim = aim, Muzzle = weapon.MuzzleLocation(_origin, aim) };
            foreach (var (index, end, flags, normal, surface, victim) in _pellets)
            {
                if (index >= mode.Projectiles.Count || !Finite(end)) continue;
                var projectile = mode.Projectiles[index];
                var offset = end - _origin;
                float length = offset.Length();
                bool hit = (flags & PelletFlags.Hit) != 0, headshot = (flags & PelletFlags.Headshot) != 0 && victim != null;
                shot.Pellets.Add(new ShotPellet
                {
                    Projectile = projectile,
                    Direction = length > 1e-4f ? offset / length : aim,
                    End = end,
                    HasHit = hit,
                    Hit = new PhysicsHit
                    {
                        Position = end, Distance = length,
                        Normal = Finite(normal) && normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : -aim,
                        PhysicalMaterial = string.IsNullOrEmpty(surface) ? null : surface,
                    },
                    Victim = hit ? victim : null,
                    Headshot = hit && headshot,
                    Damage = projectile.Damage / Math.Max(1, projectile.Pellets) * (headshot ? projectile.HeadshotMultiplier : 1f),
                });
            }
            return shot.Pellets.Count > 0 ? shot : null;
        }

        static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        public readonly void NetWrite(NetWriter w)
        {
            w.WriteBool(Alt);
            w.WriteVector3(_origin);
            w.WriteVector3(_aim);
            w.WriteVarUInt((ulong)(_pellets?.Length ?? 0));
            foreach (var (index, end, flags, normal, surface, victim) in _pellets ?? [])
            {
                w.WriteByte(index);
                w.WriteVector3(end);
                w.WriteByte((byte)flags);
                if ((flags & PelletFlags.Hit) == 0) continue;
                w.WriteVector3(normal);
                w.WriteString(surface);
                w.WriteActor(victim);
            }
        }

        public void NetRead(NetReader r)
        {
            Alt = r.ReadBool();
            _origin = r.ReadVector3();
            _aim = r.ReadVector3();
            int count = r.ReadCount();
            if (count > MaxClaimPellets) throw new NetFormatException("too many pellets");
            _pellets = new (byte, Vector3, PelletFlags, Vector3, string, Actor)[count];
            for (int i = 0; i < count; i++)
            {
                byte index = r.ReadByte();
                var end = r.ReadVector3();
                var flags = (PelletFlags)r.ReadByte();
                Vector3 normal = default;
                string surface = null;
                Actor victim = null;
                if ((flags & PelletFlags.Hit) != 0)
                {
                    normal = r.ReadVector3();
                    surface = r.ReadString();
                    victim = r.ReadActor();
                }
                _pellets[i] = (index, end, flags, normal, surface, victim);
            }
        }
    }
}

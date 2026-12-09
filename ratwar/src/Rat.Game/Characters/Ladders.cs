using System.Numerics;
using System.Text.RegularExpressions;
using Rat.Assets;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// A climbable volume, after Source's func_ladder (ladders.py): an invisible oriented box that, while a character
/// touches it moving into it, takes over their movement (see <see cref="RatCharacterMovement"/>). Not a collider.
/// The climbable face is the box's thinner horizontal axis, from either side. Maps author them as "ladder*" nodes.
/// </summary>
[RatClass(Placeable = true, Category = "Volumes")]
public partial class LadderVolume : Actor
{
    public BoxComponent Box { get; }

    // Cached in world space when play begins.
    internal Vector3 Center, HalfExtents, FaceAxis;
    internal Vector3 AxisX, AxisY, AxisZ;
    internal float FaceHalf, Top, Bottom;

    public LadderVolume()
    {
        Box = CreateDefaultSubobject<BoxComponent>("Box");
        Box.CollisionProfile = "NoCollision";
        Box.Mobility = Mobility.Static;
    }

    public override void BeginPlay()
    {
        base.BeginPlay();
        UpdateShape();
        World.GetSubsystem<LadderSubsystem>()?.Ladders.Add(this);
    }

    public override void EndPlay(EndPlayReason reason)
    {
        World?.GetSubsystem<LadderSubsystem>()?.Ladders.Remove(this);
        base.EndPlay(reason);
    }

    public void UpdateShape()
    {
        var t = Box.ComponentTransform;
        Center = t.Location;
        HalfExtents = Vector3.Abs(Box.BoxExtent * t.Scale);
        AxisX = Vector3.Transform(Vector3.UnitX, t.Rotation);
        AxisY = Vector3.Transform(Vector3.UnitY, t.Rotation);
        AxisZ = Vector3.Transform(Vector3.UnitZ, t.Rotation);
        var flatX = new Vector3(AxisX.X, 0, AxisX.Z);
        var flatZ = new Vector3(AxisZ.X, 0, AxisZ.Z);
        var face = HalfExtents.X <= HalfExtents.Z ? flatX : flatZ;
        FaceAxis = face.LengthSquared() > 1e-12f ? Vector3.Normalize(face) : Vector3.UnitZ;
        FaceHalf = MathF.Min(HalfExtents.X, HalfExtents.Z);
        float reachY = MathF.Abs(AxisX.Y) * HalfExtents.X + MathF.Abs(AxisY.Y) * HalfExtents.Y + MathF.Abs(AxisZ.Y) * HalfExtents.Z;
        Top = Center.Y + reachY;
        Bottom = Center.Y - reachY;
    }

    /// <summary>Whether a world-axis-aligned hull (center, half width, half height) touches the volume (separating
    /// axes of the volume; a hair generous near rotated corners, the safe direction).</summary>
    public bool Overlaps(Vector3 position, float halfXZ, float halfY)
    {
        var offset = position - Center;
        return Within(offset, AxisX, HalfExtents.X, halfXZ, halfY)
            && Within(offset, AxisY, HalfExtents.Y, halfXZ, halfY)
            && Within(offset, AxisZ, HalfExtents.Z, halfXZ, halfY);
    }

    static bool Within(Vector3 offset, Vector3 axis, float half, float halfXZ, float halfY)
    {
        float reach = halfXZ * (MathF.Abs(axis.X) + MathF.Abs(axis.Z)) + halfY * MathF.Abs(axis.Y);
        return MathF.Abs(Vector3.Dot(offset, axis)) <= half + reach;
    }

    /// <summary>Horizontal unit vector from the ladder out toward <paramref name="position"/> (the side being climbed).</summary>
    public Vector3 Facing(Vector3 position) => Vector3.Dot(position - Center, FaceAxis) < 0 ? -FaceAxis : FaceAxis;

    /// <summary>"ladder", "ladder.001", "ladder_roof"... nodes of an imported map (not drawn, not solid).</summary>
    internal static readonly ImportedMarkerRule MarkerRule = new(new Regex(@"^ladder(?:[._\-].*)?$", RegexOptions.IgnoreCase), FromMarker);

    static Actor FromMarker(ImportedSceneActor scene, NodeMarker node, Match _)
    {
        Matrix4x4.Decompose(node.World, out var scale, out var rotation, out var position);
        var half = Vector3.Abs(scale);
        var center = position;
        if (node.LocalMeshBounds is { IsValid: true } b)
        {
            center = Vector3.Transform(b.Center, node.World);
            half *= (b.Max - b.Min) * 0.5f;
        }
        var ladder = scene.SpawnGenerated<LadderVolume>(new Transform(center, rotation), "Ladder");
        if (ladder != null)
        {
            ladder.Box.BoxExtent = half;
            if (ladder.HasBegunPlay) ladder.UpdateShape();
        }
        return null;   // SpawnGenerated already tracks it
    }

    /// <summary>The climbing volume of a ladder built with the engine's ladder tool.</summary>
    internal static void ForLadderActor(Rat.Building.LadderActor owner, Transform transform, Vector3 half)
    {
        var ladder = owner.SpawnHelper<LadderVolume>(transform, "Ladder");
        if (ladder == null) return;
        ladder.Box.BoxExtent = half;
        if (ladder.HasBegunPlay) ladder.UpdateShape();
    }
}

/// <summary>The world's ladder volumes, for character movement to test against.</summary>
public partial class LadderSubsystem : WorldSubsystem
{
    public readonly List<LadderVolume> Ladders = new();
}

/// <summary>
/// RatWar's character movement: the engine's Source-style movement plus Source's ladder mode (CGameMovement's
/// LadderMove with func_ladder volumes): moving into a ladder grabs it; then there is no gravity and the keys move
/// you along it (toward climbs, away descends, strafe slides sideways, nothing hangs) at Source's climb speed. Jump
/// leaps off backwards, reaching the bottom steps off, climbing past the top hops over the lip.
/// </summary>
public partial class RatCharacterMovement : CharacterMovementComponent
{
    // Source's numbers (gamemovement.cpp), in meters.
    const float ClimbSpeed = 200f * 0.0254f;
    const float JumpOffSpeed = 270f * 0.0254f;
    const float LadderStepInterval = 0.35f;
    const float GrabDot = 0.5f;
    const float TopDismountReach = 0.3f, TopHopForward = 2f, TopHopUp = 3f;
    const float RegrabCooldown = 0.35f;
    const float StandoffSpeed = 2f;

    LadderVolume _ladder;
    Vector3 _ladderNormal = Vector3.UnitZ;
    float _cooldown;

    public bool IsOnLadder => _ladder != null;
    public override bool IsSupported => IsGrounded || IsOnLadder;
    protected override bool IsClimbing => IsOnLadder;

    void LeaveLadder(float cooldown = 0)
    {
        _ladder = null;
        _cooldown = MathF.Max(_cooldown, cooldown);
    }

    protected override void OnTeleported()
    {
        LeaveLadder();
        _cooldown = 0;
    }

    protected override void OnLaunched()
    {
        if (IsOnLadder) LeaveLadder(RegrabCooldown);
    }

    protected override bool UpdateCustomMovement(float dt)
    {
        _cooldown = MathF.Max(0, _cooldown - dt);
        var ladders = World?.GetSubsystem<LadderSubsystem>()?.Ladders;
        if (_ladder == null && (ladders == null || ladders.Count == 0 || _cooldown > 0)) return false;

        var position = Position;
        float halfY = CurrentHeight * 0.5f, radius = HullRadius;
        var (wish, _) = Wish();

        if (_ladder == null)
        {
            if (wish == Vector3.Zero) return false;
            foreach (var ladder in ladders)
            {
                if (!ladder.Overlaps(position, radius, halfY)) continue;
                var normal = ladder.Facing(position);
                float toward = Vector3.Dot(wish, -normal);
                // At the top there's nothing above to climb, so walking at it doesn't grab it; moving away grabs only
                // in the air (stepping or falling off an edge onto a ladder to climb down).
                bool nearTop = position.Y - halfY >= ladder.Top - TopDismountReach - 0.1f;
                bool grabUp = toward > GrabDot && !nearTop;
                bool grabDown = toward < -GrabDot && !IsGrounded;
                if (!grabUp && !grabDown) continue;
                _ladder = ladder;
                _ladderNormal = normal;
                SetGrounded(false);
                Jumping = false;
                Velocity = Vector3.Zero;
                break;
            }
            if (_ladder == null) return false;
        }

        var l = _ladder;
        var n = _ladderNormal;
        if (!l.Overlaps(position, radius, halfY))
        {
            LeaveLadder();   // slid off the side or fell below it
            return false;
        }
        float into = Vector3.Dot(wish, -n);
        var along = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n));
        float side = Math.Clamp(Vector3.Dot(wish, along), -1f, 1f);
        float climb = into > 0.3f ? 1f : into < -0.3f ? -1f : 0f;

        if (WantsToJump)
        {
            // Leap off, away from the ladder (Source: plane normal * 270).
            Velocity = n * JumpOffSpeed;
            Jumping = true;
            RaiseJumped();
            LeaveLadder(RegrabCooldown);
            return true;
        }

        float feet = position.Y - halfY;
        if (climb > 0 && feet >= l.Top - TopDismountReach)
        {
            // Over the top: hop onto whatever is up there.
            Velocity = -n * TopHopForward + new Vector3(0, TopHopUp, 0);
            Jumping = true;
            LeaveLadder(RegrabCooldown);
            return true;
        }
        if (IsGrounded)
        {
            if (climb <= 0)
            {
                LeaveLadder();   // reached the floor: step off
                return false;
            }
            SetGrounded(false);
        }

        float speed = ClimbSpeed * (IsCrouched ? 0.5f : 1f);
        Velocity = new Vector3(0, climb * speed, 0) + along * (side * speed);
        // Ease out to sit flat against the volume's face (a hair inside so it still counts as touching).
        float distance = Vector3.Dot(position - l.Center, n);
        float target = l.FaceHalf + radius * (MathF.Abs(n.X) + MathF.Abs(n.Z)) - 0.02f;
        Velocity += n * Math.Clamp((target - distance) * 8f, -StandoffSpeed, StandoffSpeed);
        return true;
    }

    protected override void UpdateFootsteps(float dt)
    {
        if (!IsOnLadder)
        {
            base.UpdateFootsteps(dt);
            return;
        }
        // Rung sounds every 0.35 s while moving; never a landing when stepping off the bottom.
        MarkWasGrounded();
        if (StepTimer > 0) StepTimer = MathF.Max(StepTimer - dt, 0);
        if (StepTimer <= 0 && Velocity.Length() > 0.5f)
        {
            StepTimer = LadderStepInterval;
            RaiseFootstep("ladder", FootstepKind.Custom);
        }
    }
}

using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// A camera boom (Unreal's USpringArmComponent): a point <see cref="TargetArmLength"/> behind a pivot along a view
/// rotation, pulled in by a sphere sweep so the camera never ends up inside a wall. The pivot is this component's
/// world location (or one given), raised by <see cref="TargetOffset"/> first so the view clears the head.
/// </summary>
public partial class SpringArmComponent : SceneComponent
{
    [Property(Category = "Camera", Min = 0)] public float TargetArmLength = 4f;
    /// <summary>World-space offset from the pivot to where the arm starts (above the head).</summary>
    [Property(Category = "Camera")] public Vector3 TargetOffset = new(0, 0.3f, 0);
    [Property(Category = "Camera Collision")] public bool DoCollisionTest = true;
    /// <summary>Radius of the probe swept along the arm: the camera stays this far from surfaces.</summary>
    [Property(Category = "Camera Collision", Min = 0.01)] public float ProbeSize = 0.2f;
    /// <summary>What pulls the arm in (level geometry and props, not pawns).</summary>
    public uint ProbeChannels = CollisionChannels.WorldStatic | CollisionChannels.WorldDynamic;

    /// <summary>Where the camera sits for the component's own location as the pivot.</summary>
    public Vector3 GetArmEnd(Quaternion viewRotation) => GetArmEnd(WorldLocation, viewRotation);

    /// <summary>Where the camera sits: behind <paramref name="pivot"/> along <paramref name="viewRotation"/>'s
    /// forward, short of anything in the way.</summary>
    public Vector3 GetArmEnd(Vector3 pivot, Quaternion viewRotation)
    {
        var start = pivot + TargetOffset;
        var forward = Vector3.Transform(-Vector3.UnitZ, viewRotation);
        var desired = start - forward * TargetArmLength;
        if (!DoCollisionTest || PhysicsScene.Of(Owner?.World) is not { } physics) return desired;
        if (!physics.SweepSphere(ProbeSize, start, desired, out var hit, ProbeChannels)) return desired;
        return start + (desired - start) * hit.Fraction;   // the probe's center at contact: ProbeSize off the surface
    }
}

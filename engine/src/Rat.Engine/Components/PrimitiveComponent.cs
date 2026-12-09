using System.Numerics;
using Rat.Core;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// A scene component that can be drawn and/or collide (Unreal's UPrimitiveComponent). Rendering registers a proxy
/// with the world's RenderScene and physics registers a body with the PhysicsScene (both from OnRegister).
/// </summary>
public abstract partial class PrimitiveComponent : SceneComponent
{
    [Property(Category = "Rendering")] public bool CastShadow = true;
    /// <summary>Named collision profile (BlockAll, OverlapAll, NoCollision, Pawn, Trigger... plus game-defined ones).</summary>
    [Property(Category = "Collision")] public string CollisionProfile = "BlockAll";
    [Property(Category = "Collision")] public bool GenerateOverlapEvents;

    /// <summary>World-space bounds for culling and queries.</summary>
    public Aabb Bounds => CalcBounds(ComponentTransform);

    /// <summary>Bounds of the local-space shape under the given transform.</summary>
    public abstract Aabb CalcBounds(Transform world);

    /// <summary>Transforms a local box (center ± extent) and returns the world AABB around it.</summary>
    protected static Aabb TransformBox(Transform world, Vector3 center, Vector3 extent)
    {
        var box = Aabb.Empty;
        for (int i = 0; i < 8; i++)
        {
            var corner = center + new Vector3((i & 1) != 0 ? extent.X : -extent.X, (i & 2) != 0 ? extent.Y : -extent.Y,
                (i & 4) != 0 ? extent.Z : -extent.Z);
            box.Include(world.TransformPosition(corner));
        }
        return box;
    }
}

/// <summary>
/// Base for simple collision/trigger shapes, drawn only as editor wireframes. While registered in a world with
/// physics, a shape whose <see cref="PrimitiveComponent.CollisionProfile"/> gives it a channel has a query body
/// there that follows the component (hitboxes, blockers, props).
/// </summary>
public abstract partial class ShapeComponent : PrimitiveComponent
{
    PhysicsScene _physics;
    PhysicsBodyId _body;

    protected ShapeComponent()
    {
        CastShadow = false;
    }

    /// <summary>The channel this shape's body is on (0 without one).</summary>
    public uint CollisionChannel => CollisionProfiles.ChannelFor(CollisionProfile, Mobility);
    public bool HasPhysicsBody => _physics != null;

    /// <summary>Adds this shape's body at <paramref name="world"/> (scale applied) and returns it.</summary>
    protected abstract PhysicsBodyId AddBody(PhysicsScene physics, Transform world, uint channel);

    public override void OnRegister()
    {
        base.OnRegister();
        CreatePhysicsState();
    }

    public override void OnUnregister()
    {
        DestroyPhysicsState();
        base.OnUnregister();
    }

    protected override void OnUpdateTransform()
    {
        base.OnUpdateTransform();
        if (_physics != null) _physics.SetBodyPose(_body, ComponentTransform.Location, ComponentTransform.Rotation);
    }

    public override void PostEditChange(RatProperty property)
    {
        base.PostEditChange(property);
        RecreatePhysicsState();
    }

    /// <summary>Rebuilds the body after a size or profile change made outside the editor.</summary>
    public void RecreatePhysicsState()
    {
        if (!IsRegistered) return;
        DestroyPhysicsState();
        CreatePhysicsState();
    }

    void CreatePhysicsState()
    {
        uint channel = CollisionChannel;
        if (channel == 0 || PhysicsScene.Of(World) is not { Simulation: not null } physics) return;
        _body = AddBody(physics, ComponentTransform, channel);
        _physics = physics;
    }

    void DestroyPhysicsState()
    {
        _physics?.RemoveBody(_body);
        _physics = null;
        _body = default;
    }
}

public partial class BoxComponent : ShapeComponent
{
    /// <summary>Half size in meters.</summary>
    [Property(Category = "Shape", Min = 0)] public Vector3 BoxExtent = new(0.5f);

    public override Aabb CalcBounds(Transform world) => TransformBox(world, Vector3.Zero, BoxExtent);

    protected override PhysicsBodyId AddBody(PhysicsScene physics, Transform world, uint channel)
    {
        var size = Vector3.Abs(BoxExtent * world.Scale) * 2;
        return physics.AddShape(new BepuPhysics.Collidables.Box(MathF.Max(size.X, 1e-4f), MathF.Max(size.Y, 1e-4f), MathF.Max(size.Z, 1e-4f)),
            world.Location, world.Rotation, channel, this);
    }
}

public partial class SphereComponent : ShapeComponent
{
    [Property(Category = "Shape", Min = 0)] public float SphereRadius = 0.5f;

    public override Aabb CalcBounds(Transform world)
    {
        float r = SphereRadius * MathF.Max(MathF.Abs(world.Scale.X), MathF.Max(MathF.Abs(world.Scale.Y), MathF.Abs(world.Scale.Z)));
        return new Aabb(world.Location - new Vector3(r), world.Location + new Vector3(r));
    }

    protected override PhysicsBodyId AddBody(PhysicsScene physics, Transform world, uint channel)
    {
        float r = SphereRadius * MathF.Max(MathF.Abs(world.Scale.X), MathF.Max(MathF.Abs(world.Scale.Y), MathF.Abs(world.Scale.Z)));
        return physics.AddShape(new BepuPhysics.Collidables.Sphere(MathF.Max(r, 1e-4f)), world.Location, world.Rotation, channel, this);
    }
}

/// <summary>Upright capsule along local +Y (pawns, player starts).</summary>
public partial class CapsuleComponent : ShapeComponent
{
    [Property(Category = "Shape", Min = 0)] public float CapsuleRadius = 0.35f;
    /// <summary>Half the total height, including the hemispherical caps.</summary>
    [Property(Category = "Shape", Min = 0)] public float CapsuleHalfHeight = 0.9f;

    public void SetCapsuleSize(float radius, float halfHeight)
    {
        CapsuleRadius = radius;
        CapsuleHalfHeight = MathF.Max(halfHeight, radius);
    }

    public override Aabb CalcBounds(Transform world) =>
        TransformBox(world, Vector3.Zero, new Vector3(CapsuleRadius, MathF.Max(CapsuleHalfHeight, CapsuleRadius), CapsuleRadius));

    protected override PhysicsBodyId AddBody(PhysicsScene physics, Transform world, uint channel)
    {
        float r = CapsuleRadius * MathF.Max(MathF.Abs(world.Scale.X), MathF.Abs(world.Scale.Z));
        float half = MathF.Max(CapsuleHalfHeight * MathF.Abs(world.Scale.Y), r);
        return physics.AddShape(new BepuPhysics.Collidables.Capsule(MathF.Max(r, 1e-4f), 2 * (half - r)), world.Location, world.Rotation, channel, this);
    }
}

/// <summary>A viewpoint (Unreal's UCameraComponent): the camera manager uses the first active one on its view target.</summary>
public partial class CameraComponent : SceneComponent
{
    /// <summary>Vertical field of view in degrees.</summary>
    [Property(Category = "Camera", Min = 5, Max = 170)] public float FieldOfView = 70f;
    [Property(Category = "Camera", Min = 0.001)] public float NearClip = 0.05f;
    /// <summary>Follow the owning pawn's control rotation (first-person cameras).</summary>
    [Property(Category = "Camera")] public bool UsePawnControlRotation;

    public virtual CameraView GetCameraView()
    {
        var rotation = WorldRotation;
        if (UsePawnControlRotation && Owner is Pawn pawn && pawn.Controller != null)
            rotation = pawn.Controller.ControlRotation.ToQuaternion();
        return new CameraView { Location = WorldLocation, Rotation = rotation, FieldOfView = FieldOfView, NearClip = NearClip };
    }
}

/// <summary>What a camera sees: produced by PlayerCameraManager, consumed by the renderer.</summary>
public struct CameraView
{
    public Vector3 Location;
    public Quaternion Rotation;
    /// <summary>Vertical field of view in degrees.</summary>
    public float FieldOfView;
    public float NearClip;

    public readonly Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Rotation);
    public readonly Vector3 Up => Vector3.Transform(Vector3.UnitY, Rotation);
    public readonly Matrix4x4 ViewMatrix => Matrix4x4.CreateLookAt(Location, Location + Forward, Up);
}

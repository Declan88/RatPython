using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuPhysics.Trees;
using BepuUtilities;
using BepuUtilities.Memory;
using Rat.Core;

namespace Rat.Framework;

/// <summary>
/// Collision channels: each body is on one channel, each query names the channels it hits (a mask). Bits 0-15 are
/// the engine's; games define theirs from bit 16 up (hitboxes, projectiles...).
/// </summary>
public static class CollisionChannels
{
    /// <summary>Level geometry.</summary>
    public const uint WorldStatic = 1u << 0;
    /// <summary>Movable props.</summary>
    public const uint WorldDynamic = 1u << 1;
    /// <summary>Character hulls.</summary>
    public const uint Pawn = 1u << 2;
    /// <summary>Invisible blockers that stop character movement but never a trace (Source's player clip).</summary>
    public const uint PlayerClip = 1u << 3;
    /// <summary>Geometry that traces hit but character movement ignores (a detailed mesh behind a simple clip).</summary>
    public const uint TraceOnly = 1u << 4;
    /// <summary>Small simulated pieces (gibs, shells) that bounce off the level and each other; traces and movement
    /// pass through them.</summary>
    public const uint Debris = 1u << 5;

    /// <summary>What a character's movement sweeps collide with.</summary>
    public const uint Movement = WorldStatic | WorldDynamic | PlayerClip;
    /// <summary>What a visibility/weapon trace stops at by default.</summary>
    public const uint Visibility = WorldStatic | WorldDynamic | TraceOnly;
    public const uint All = ~0u;
}

/// <summary>What a trace or sweep hit. Everything in world space.</summary>
public struct PhysicsHit
{
    public Vector3 Position;
    /// <summary>Surface normal, facing back toward where the trace came from.</summary>
    public Vector3 Normal;
    /// <summary>Meters from the start.</summary>
    public float Distance;
    /// <summary>0..1 along the trace.</summary>
    public float Fraction;
    /// <summary>Whatever registered the body (a component, usually).</summary>
    public object Owner;
    /// <summary>Surface type ("metal", "wood"...), or null for the default.</summary>
    public string PhysicalMaterial;
    public uint Channel;
    /// <summary>The trace started inside or touching the body: no position or normal could be found.</summary>
    public bool StartedInside;

    /// <summary>The component that owns the body, if a component registered it.</summary>
    public readonly PrimitiveComponent Component => Owner as PrimitiveComponent;
    /// <summary>The actor whose body was hit (the owner, or the owning component's actor).</summary>
    public readonly Actor Actor => Owner as Actor ?? (Owner as ActorComponent)?.Owner;
}

/// <summary>Handle of a body registered with a <see cref="PhysicsScene"/>.</summary>
public readonly record struct PhysicsBodyId(int Value)
{
    public bool IsValid => Value > 0;
}

/// <summary>A collision shape shared by many bodies (a gib chunk's hull), made once per scene.</summary>
public sealed class PhysicsShape
{
    internal TypedIndex Index;
    internal ConvexHull Hull;
    /// <summary>Where the shape's origin sits in the points it was made from (a hull's centroid).</summary>
    public Vector3 Center { get; internal init; }
    /// <summary>The farthest point from the origin.</summary>
    public float Radius { get; internal init; }
}

/// <summary>How a simulated body behaves: bounciness 0..1 (approximate: Bepu has springs, not restitution),
/// friction, how much speed and spin it loses each second, the extra spin it loses each second while touching
/// something (rolling resistance: friction can't stop a log rolling), and continuous collision for small fast pieces.</summary>
public readonly record struct DynamicBodySettings(float Bounce = 0f, float Friction = 0.8f, float LinearDamping = 0.04f,
    float AngularDamping = 0.12f, bool Continuous = true, float RollingDamping = 0f);

/// <summary>Something advanced at the physics scene's fixed tick (character movement).</summary>
public interface IPhysicsTickable
{
    /// <summary>One fixed step, before the simulation integrates it.</summary>
    void PhysicsSubstep(float dt);
    /// <summary>After all of this frame's steps; <paramref name="alpha"/> is how far real time is into the next step
    /// (for interpolating what is drawn).</summary>
    void PhysicsFrameDone(float alpha);
}

/// <summary>
/// The world's collision and simulation (a world subsystem on BepuPhysics 2): static level geometry, line traces and
/// shape sweeps, and a fixed-rate tick (120 Hz) that character movement runs in, so movement is frame-rate
/// independent (the Python game learned this the hard way with Bullet). Static meshes are two-sided by default, as
/// Bullet's were (Bepu triangles are one-sided, so both windings are added).
/// </summary>
public partial class PhysicsScene : WorldSubsystem
{
    public const float FixedTimestep = 1f / 120f;
    public const int MaxSubstepsPerFrame = 10;

    public Simulation Simulation { get; private set; }
    public BufferPool Pool { get; private set; }
    public Vector3 Gravity { get; private set; } = new(0, -9.81f, 0);

    sealed class BodyInfo
    {
        public StaticHandle Handle;
        public BodyHandle Body;
        public bool Dynamic, OwnsShape = true;
        public TypedIndex Shape;
        public uint Channel;
        /// <summary>The channels it touches (a static touches whatever wants to touch it).</summary>
        public uint CollidesWith = CollisionChannels.All;
        public object Owner;
        public string PhysicalMaterial;
        public float Bounce, Friction = 0.8f, LinearDamping, AngularDamping, RollingDamping;
        /// <summary>A dynamic body in contact this step (set by the narrow phase, cleared after the step).</summary>
        public bool Touching;
    }

    readonly Dictionary<int, BodyInfo> _bodies = new();
    BodyInfo[] _byStatic = new BodyInfo[64];   // indexed by StaticHandle.Value
    BodyInfo[] _byBody = new BodyInfo[64];     // indexed by BodyHandle.Value
    int _nextId = 1;
    float _accumulator;
    readonly List<IPhysicsTickable> _tickables = new();

    /// <summary>Fraction (0..1) of a fixed step that real time has run past the last simulated step.</summary>
    public float InterpolationAlpha => _accumulator / FixedTimestep;

    public static PhysicsScene Of(World world) => world?.GetSubsystem<PhysicsScene>();

    public override void Initialize()
    {
        Pool = new BufferPool();
        Simulation = Simulation.Create(Pool, new NarrowPhaseCallbacks { Scene = this }, new PoseIntegratorCallbacks { Scene = this, Gravity = Gravity },
            new SolveDescription(8, 1));
    }

    public override void Deinitialize()
    {
        Simulation?.Dispose();
        Simulation = null;
        Pool?.Clear();
        Pool = null;
        _bodies.Clear();
        Array.Clear(_byStatic);
        Array.Clear(_byBody);
        _tickables.Clear();
    }

    public override void OnWorldBeginPlay()
    {
        if (World.WorldSettings is { } ws && Simulation != null)
        {
            Gravity = ws.Gravity;
            ((PoseIntegrator<PoseIntegratorCallbacks>)Simulation.PoseIntegrator).Callbacks.Gravity = Gravity;
        }
        if (World.IsGameWorld) WarmUp();   // under the loading screen
    }

    static bool _warmedUp;

    /// <summary>
    /// Runs the simulation's code once, so the first real step doesn't (once per process). Bepu is generic over
    /// every shape pair, the narrow phase callbacks and the solver's constraint types, and the runtime compiles each
    /// of those on first use: the level's statics never step on their own, so the first dynamic body (a death's gibs)
    /// paid ~150 ms for it in one frame. A throwaway scene with the same callbacks drops convex hulls, continuous as
    /// gibs are, onto each static shape kind and onto each other, and steps a few times.
    /// </summary>
    public static void WarmUp()
    {
        if (_warmedUp) return;
        _warmedUp = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scene = new PhysicsScene();
        scene.Initialize();
        try
        {
            Vector3[] quad = [new(-2, 0, -2), new(2, 0, -2), new(2, 0, 2), new(-2, 0, 2)];
            uint[] tris = [0, 1, 2, 0, 2, 3];
            Vector3[] cube = [new(-0.2f, -0.2f, -0.2f), new(0.2f, -0.2f, -0.2f), new(-0.2f, 0.2f, -0.2f), new(0.2f, 0.2f, -0.2f),
                new(-0.2f, -0.2f, 0.2f), new(0.2f, -0.2f, 0.2f), new(-0.2f, 0.2f, 0.2f), new(0.2f, 0.2f, 0.2f)];
            var hull = scene.CreateConvexHull(cube);
            var falling = new DynamicBodySettings(Bounce: 0.3f, RollingDamping: 0.5f);
            // One spot per static kind (10 m apart), a hull resting on each and a second hull on top of the first.
            scene.AddStaticMesh(quad, tris);
            scene.AddStaticBox(new Vector3(10, -0.5f, 0), Quaternion.Identity, new Vector3(2, 0.5f, 2));
            scene.AddShape(new Sphere(1f), new Vector3(20, -1f, 0), Quaternion.Identity, CollisionChannels.WorldStatic);
            scene.AddShape(new Capsule(0.5f, 2f), new Vector3(30, -0.5f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), CollisionChannels.WorldStatic);
            foreach (float x in new[] { 0f, 10f, 20f, 30f })
            {
                var body = scene.AddDynamic(hull, new Vector3(x, 0.19f, 0), Quaternion.Identity, 1f, falling);
                scene.SetBodyVelocity(body, new Vector3(1, -3, 0), new Vector3(2, 0, 1));
                scene.AddDynamic(hull, new Vector3(x + 0.1f, 0.55f, 0), Quaternion.Identity, 1f, falling with { Continuous = false });
            }
            for (int i = 0; i < 6; i++) scene.Step(FixedTimestep);
        }
        finally
        {
            scene.Deinitialize();
        }
        Log.Info($"physics warmed up in {clock.Elapsed.TotalMilliseconds:F0} ms");
    }

    // ---------------------------------------------------------------- ticking

    public void AddTickable(IPhysicsTickable t)
    {
        if (!_tickables.Contains(t)) _tickables.Add(t);
    }

    public void RemoveTickable(IPhysicsTickable t) => _tickables.Remove(t);

    public override void OnTickGroup(TickGroup group, float deltaSeconds)
    {
        if (group == TickGroup.StartPhysics && World.IsGameWorld) Step(deltaSeconds);
    }

    /// <summary>Advances by whole fixed steps (at most <see cref="MaxSubstepsPerFrame"/>), keeping the remainder.</summary>
    public void Step(float deltaSeconds)
    {
        _accumulator = MathF.Min(_accumulator + deltaSeconds, MaxSubstepsPerFrame * FixedTimestep);
        while (_accumulator >= FixedTimestep)
        {
            for (int i = 0; i < _tickables.Count; i++) _tickables[i].PhysicsSubstep(FixedTimestep);
            if (Simulation.Bodies.ActiveSet.Count > 0)
            {
                Simulation.Timestep(FixedTimestep);
                if (_bounces.Count > 0) ApplyBounces();
                foreach (var info in _touching) info.Touching = false;
                _touching.Clear();
            }
            _accumulator -= FixedTimestep;
        }
        float alpha = InterpolationAlpha;
        for (int i = 0; i < _tickables.Count; i++) _tickables[i].PhysicsFrameDone(alpha);
    }

    // ---------------------------------------------------------------- static bodies

    /// <summary>A static triangle mesh in world space. <paramref name="twoSided"/> collides from both faces.</summary>
    public PhysicsBodyId AddStaticMesh(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, uint channel = CollisionChannels.WorldStatic,
        object owner = null, string physicalMaterial = null, bool twoSided = true)
    {
        int triCount = indices.Length / 3;
        if (triCount == 0) return default;
        int total = twoSided ? triCount * 2 : triCount;
        Pool.Take<Triangle>(total, out var tris);
        int n = 0;
        for (int i = 0; i < triCount; i++)
        {
            var a = positions[(int)indices[i * 3]];
            var b = positions[(int)indices[i * 3 + 1]];
            var c = positions[(int)indices[i * 3 + 2]];
            if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-14f) continue;   // degenerate
            // Bepu's front face is clockwise seen from outside; glTF's is counter-clockwise.
            tris[n++] = new Triangle(a, c, b);
            if (twoSided) tris[n++] = new Triangle(a, b, c);
        }
        if (n == 0)
        {
            Pool.Return(ref tris);
            return default;
        }
        var mesh = new Mesh(tris.Slice(n), Vector3.One, Pool);
        return AddStatic(Simulation.Shapes.Add(mesh), RigidPose.Identity, channel, owner, physicalMaterial);
    }

    public PhysicsBodyId AddStaticBox(Vector3 center, Quaternion rotation, Vector3 halfExtents, uint channel = CollisionChannels.WorldStatic,
        object owner = null, string physicalMaterial = null)
    {
        var box = new Box(halfExtents.X * 2, halfExtents.Y * 2, halfExtents.Z * 2);
        return AddStatic(Simulation.Shapes.Add(box), new RigidPose(center, rotation), channel, owner, physicalMaterial);
    }

    /// <summary>A query body of any convex shape (hitboxes, triggers, simple props) that <see cref="SetBodyPose"/>
    /// can move. Shape components register these for themselves (see <see cref="ShapeComponent"/>).</summary>
    public PhysicsBodyId AddShape<TShape>(TShape shape, Vector3 position, Quaternion rotation, uint channel, object owner = null,
        string physicalMaterial = null) where TShape : unmanaged, IConvexShape =>
        AddStatic(Simulation.Shapes.Add(shape), new RigidPose(position, rotation), channel, owner, physicalMaterial);

    /// <summary>Moves a body (a hitbox following its character).</summary>
    public void SetBodyPose(PhysicsBodyId id, Vector3 position, Quaternion rotation)
    {
        if (Simulation == null || !_bodies.TryGetValue(id.Value, out var info)) return;
        if (info.Dynamic)
        {
            var body = Simulation.Bodies[info.Body];
            body.Pose = new RigidPose(position, rotation);
            body.Awake = true;
            return;
        }
        Simulation.Statics.ApplyDescription(info.Handle, new StaticDescription(new RigidPose(position, rotation), info.Shape));
    }

    /// <summary>Where a body is now (false if it's gone).</summary>
    public bool GetBodyPose(PhysicsBodyId id, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (Simulation == null || !_bodies.TryGetValue(id.Value, out var info)) return false;
        var pose = info.Dynamic ? Simulation.Bodies[info.Body].Pose : Simulation.Statics[info.Handle].Pose;
        position = pose.Position;
        rotation = pose.Orientation;
        return true;
    }

    // ---------------------------------------------------------------- simulated bodies

    /// <summary>A convex hull around <paramref name="points"/>, for any number of bodies; its origin is the hull's
    /// centroid (<see cref="PhysicsShape.Center"/>). Lives as long as the scene unless removed.</summary>
    public PhysicsShape CreateConvexHull(ReadOnlySpan<Vector3> points)
    {
        var copy = points.ToArray();
        var hull = new ConvexHull(copy, Pool, out var center);
        float radius = 0;
        foreach (var p in points) radius = MathF.Max(radius, Vector3.Distance(p, center));
        return new PhysicsShape { Index = Simulation.Shapes.Add(hull), Hull = hull, Center = center, Radius = radius };
    }

    public void RemoveShape(PhysicsShape shape)
    {
        if (Simulation == null || shape == null || !shape.Index.Exists) return;
        Simulation.Shapes.RecursivelyRemoveAndDispose(shape.Index, Pool);
        shape.Index = default;
    }

    /// <summary>
    /// A simulated body of <paramref name="shape"/> (its origin at <paramref name="position"/>) on
    /// <paramref name="channel"/>, touching bodies on <paramref name="collidesWith"/> (and only those that touch it
    /// back). Moves with gravity and contacts until removed.
    /// </summary>
    public PhysicsBodyId AddDynamic(PhysicsShape shape, Vector3 position, Quaternion rotation, float mass, DynamicBodySettings settings,
        uint channel = CollisionChannels.Debris, uint collidesWith = CollisionChannels.WorldStatic | CollisionChannels.Debris, object owner = null)
    {
        var inertia = shape.Hull.ComputeInertia(MathF.Max(mass, 1e-3f));
        var continuity = settings.Continuous ? ContinuousDetection.Continuous(1e-3f, 1e-4f) : ContinuousDetection.Discrete;
        var description = BodyDescription.CreateDynamic(new RigidPose(position, rotation), inertia,
            new CollidableDescription(shape.Index, 0.02f, continuity), new BodyActivityDescription(0.01f));
        var handle = Simulation.Bodies.Add(description);
        var info = new BodyInfo
        {
            Body = handle, Dynamic = true, OwnsShape = false, Shape = shape.Index, Channel = channel, CollidesWith = collidesWith,
            Owner = owner, Bounce = Math.Clamp(settings.Bounce, 0f, 1f), Friction = settings.Friction,
            LinearDamping = settings.LinearDamping, AngularDamping = settings.AngularDamping, RollingDamping = settings.RollingDamping,
        };
        if (handle.Value >= _byBody.Length) Array.Resize(ref _byBody, Math.Max(_byBody.Length * 2, handle.Value + 1));
        _byBody[handle.Value] = info;
        int id = _nextId++;
        _bodies[id] = info;
        return new PhysicsBodyId(id);
    }

    /// <summary>Sets a simulated body moving (and wakes it).</summary>
    public void SetBodyVelocity(PhysicsBodyId id, Vector3 linear, Vector3 angular)
    {
        if (Simulation == null || !_bodies.TryGetValue(id.Value, out var info) || !info.Dynamic) return;
        var body = Simulation.Bodies[info.Body];
        body.Velocity = new BodyVelocity(linear, angular);
        body.Awake = true;
    }

    public bool GetBodyVelocity(PhysicsBodyId id, out Vector3 linear, out Vector3 angular)
    {
        linear = angular = default;
        if (Simulation == null || !_bodies.TryGetValue(id.Value, out var info) || !info.Dynamic) return false;
        var v = Simulation.Bodies[info.Body].Velocity;
        linear = v.Linear;
        angular = v.Angular;
        return true;
    }

    /// <summary>Changes the channel a body is on (a dead character's hitboxes stop taking hits).</summary>
    public void SetBodyChannel(PhysicsBodyId id, uint channel)
    {
        if (_bodies.TryGetValue(id.Value, out var info)) info.Channel = channel;
    }

    PhysicsBodyId AddStatic(TypedIndex shape, RigidPose pose, uint channel, object owner, string material)
    {
        var handle = Simulation.Statics.Add(new StaticDescription(pose, shape));
        var info = new BodyInfo { Handle = handle, Shape = shape, Channel = channel, Owner = owner, PhysicalMaterial = material };
        if (handle.Value >= _byStatic.Length) Array.Resize(ref _byStatic, Math.Max(_byStatic.Length * 2, handle.Value + 1));
        _byStatic[handle.Value] = info;
        int id = _nextId++;
        _bodies[id] = info;
        return new PhysicsBodyId(id);
    }

    public void RemoveBody(PhysicsBodyId id)
    {
        if (Simulation == null || !_bodies.Remove(id.Value, out var info)) return;
        if (info.Dynamic)
        {
            Simulation.Bodies.Remove(info.Body);
            _byBody[info.Body.Value] = null;
        }
        else
        {
            Simulation.Statics.Remove(info.Handle);
            _byStatic[info.Handle.Value] = null;
        }
        if (info.OwnsShape) Simulation.Shapes.RecursivelyRemoveAndDispose(info.Shape, Pool);
    }

    /// <summary>Whether a body belongs to <paramref name="ignore"/> (it, or one of its components, registered it).</summary>
    static bool Ignored(BodyInfo info, Actor ignore) =>
        ignore != null && (info.Owner == ignore || (info.Owner is ActorComponent c && c.Owner == ignore));

    BodyInfo Info(CollidableReference c) => c.Mobility == CollidableMobility.Static
        ? (c.StaticHandle.Value < _byStatic.Length ? _byStatic[c.StaticHandle.Value] : null)
        : (c.BodyHandle.Value < _byBody.Length ? _byBody[c.BodyHandle.Value] : null);

    /// <summary>Bounces owed after this step: the solver's contacts are rigid (Bepu has no restitution), so a body
    /// that hits something fast enough gets back <c>bounce</c> of the speed it hit with, along the contact normal.</summary>
    readonly Dictionary<int, (Vector3 Normal, float Speed)> _bounces = new();
    readonly List<BodyInfo> _touching = new();

    /// <summary>Marks the dynamic bodies of a pair whose contacts are actually touching (not just speculative), for
    /// their rolling resistance. The narrow phase runs before the solver integrates, so it applies this step.</summary>
    void NoteTouching<TManifold>(BodyInfo a, BodyInfo b, ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
    {
        if (a is not { RollingDamping: > 0, Touching: false } && b is not { RollingDamping: > 0, Touching: false }) return;
        bool touching = false;
        for (int i = 0; i < manifold.Count && !touching; i++)
        {
            manifold.GetContact(i, out _, out _, out float depth, out _);
            touching = depth > -0.005f;
        }
        if (!touching) return;
        foreach (var info in (ReadOnlySpan<BodyInfo>)[a, b])
            if (info is { Dynamic: true, RollingDamping: > 0, Touching: false })
            {
                info.Touching = true;
                _touching.Add(info);
            }
    }

    /// <summary>Below this approach speed (m/s) nothing bounces: resting contacts stay at rest.</summary>
    public float MinBounceSpeed = 0.6f;

    void NoteImpact<TManifold>(CollidablePair pair, ref TManifold manifold, float bounce) where TManifold : unmanaged, IContactManifold<TManifold>
    {
        manifold.GetContact(0, out _, out var normal, out float depth, out _);   // normal points from B to A
        var a = pair.A;
        var b = pair.B;
        Vector3 va = a.Mobility == CollidableMobility.Dynamic ? Simulation.Bodies[a.BodyHandle].Velocity.Linear : default;
        Vector3 vb = b.Mobility == CollidableMobility.Dynamic ? Simulation.Bodies[b.BodyHandle].Velocity.Linear : default;
        float approach = -Vector3.Dot(va - vb, normal);
        // Only contacts that close within this step (speculative ones further off may never be reached).
        if (approach < MinBounceSpeed || depth < -approach * FixedTimestep) return;
        void Owe(CollidableReference c, Vector3 n)
        {
            if (c.Mobility != CollidableMobility.Dynamic) return;
            float speed = approach * bounce;
            if (!_bounces.TryGetValue(c.BodyHandle.Value, out var owed) || owed.Speed < speed) _bounces[c.BodyHandle.Value] = (n, speed);
        }
        Owe(a, normal);
        Owe(b, -normal);
    }

    void ApplyBounces()
    {
        foreach (var (handle, (normal, speed)) in _bounces)
        {
            var body = Simulation.Bodies[new BodyHandle(handle)];
            if (!body.Exists) continue;
            var v = body.Velocity.Linear;
            float along = Vector3.Dot(v, normal);
            if (along < speed) body.Velocity.Linear = v + normal * (speed - along);
        }
        _bounces.Clear();
    }

    /// <summary>Whether two bodies touch: each must be on a channel the other collides with.</summary>
    bool Touch(CollidableReference a, CollidableReference b)
    {
        if (Info(a) is not { } ia || Info(b) is not { } ib) return false;
        return (ia.CollidesWith & ib.Channel) != 0 && (ib.CollidesWith & ia.Channel) != 0;
    }

    // ---------------------------------------------------------------- queries

    /// <summary>The closest thing on a channel in <paramref name="mask"/> between two points.</summary>
    public bool LineTrace(Vector3 from, Vector3 to, out PhysicsHit hit, uint mask = CollisionChannels.Visibility, Actor ignore = null)
    {
        hit = default;
        var delta = to - from;
        float length = delta.Length();
        if (length < 1e-7f) return false;
        var handler = new RayHandler { Scene = this, Mask = mask, T = float.MaxValue, Ignore = ignore };
        Simulation.RayCast(from, delta / length, length, ref handler);
        if (handler.Info == null) return false;
        hit = MakeHit(handler.Info, from + delta / length * handler.T, SafeNormalize(handler.Normal, delta), handler.T, length);
        // Ray normals face either way depending on the side hit; make it face the start.
        if (Vector3.Dot(hit.Normal, delta) > 0) hit.Normal = -hit.Normal;
        return true;
    }

    /// <summary>Whether nothing on a channel in <paramref name="mask"/> lies between two points.</summary>
    public bool LineOfSight(Vector3 from, Vector3 to, uint mask = CollisionChannels.WorldStatic, Actor ignore = null) =>
        !LineTrace(from, to, out _, mask, ignore);

    /// <summary>
    /// Sweeps an axis-aligned box (center <paramref name="from"/> → <paramref name="to"/>) and reports the first
    /// contact. A sweep that starts touching or inside something reports Fraction 0, StartedInside, and a normal
    /// opposite the motion.
    /// </summary>
    public bool SweepBox(Vector3 halfExtents, Vector3 from, Vector3 to, out PhysicsHit hit, uint mask = CollisionChannels.Movement, Actor ignore = null) =>
        Sweep(new Box(halfExtents.X * 2, halfExtents.Y * 2, halfExtents.Z * 2), from, to, out hit, mask, ignore);

    /// <summary>Sweeps a sphere from <paramref name="from"/> to <paramref name="to"/> (camera booms, thick traces);
    /// see <see cref="SweepBox"/> for the hit's meaning.</summary>
    public bool SweepSphere(float radius, Vector3 from, Vector3 to, out PhysicsHit hit, uint mask = CollisionChannels.Visibility, Actor ignore = null) =>
        Sweep(new Sphere(radius), from, to, out hit, mask, ignore);

    bool Sweep<TShape>(TShape shape, Vector3 from, Vector3 to, out PhysicsHit hit, uint mask, Actor ignore) where TShape : unmanaged, IConvexShape
    {
        hit = default;
        var delta = to - from;
        float length = delta.Length();
        if (length < 1e-7f) return false;
        var handler = new SweepHandler { Scene = this, Mask = mask, T = float.MaxValue, Ignore = ignore };
        var pose = new RigidPose(from);
        var velocity = new BodyVelocity(delta);
        Simulation.Sweep(shape, pose, velocity, 1f, Pool, ref handler);
        if (handler.Info == null) return false;
        if (handler.AtZero)
        {
            hit = MakeHit(handler.Info, from, -delta / length, 0, length);
            hit.StartedInside = true;
            return true;
        }
        var normal = SafeNormalize(handler.Normal, delta);
        if (Vector3.Dot(normal, delta) > 0) normal = -normal;
        hit = MakeHit(handler.Info, handler.Location, normal, handler.T * length, length);
        return true;
    }

    static Vector3 SafeNormalize(Vector3 n, Vector3 delta)
    {
        float l = n.Length();
        return l > 1e-12f ? n / l : -Vector3.Normalize(delta);
    }

    static PhysicsHit MakeHit(BodyInfo info, Vector3 position, Vector3 normal, float distance, float length) => new()
    {
        Position = position, Normal = normal, Distance = distance, Fraction = length > 0 ? distance / length : 0,
        Owner = info.Owner, PhysicalMaterial = info.PhysicalMaterial, Channel = info.Channel,
    };

    // ---------------------------------------------------------------- Bepu callbacks

    struct RayHandler : IRayHitHandler
    {
        public PhysicsScene Scene;
        public uint Mask;
        public float T;
        public Vector3 Normal;
        public BodyInfo Info;
        public Actor Ignore;

        public bool AllowTest(CollidableReference c) => Scene.Info(c) is { } i && (i.Channel & Mask) != 0 && !Ignored(i, Ignore);
        public bool AllowTest(CollidableReference c, int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal, CollidableReference c, int childIndex)
        {
            if (t >= T) return;
            T = t;
            maximumT = t;
            Normal = normal;
            Info = Scene.Info(c);
        }
    }

    struct SweepHandler : ISweepHitHandler
    {
        public PhysicsScene Scene;
        public uint Mask;
        public float T;
        public Vector3 Normal, Location;
        public BodyInfo Info;
        public bool AtZero;
        public Actor Ignore;

        public bool AllowTest(CollidableReference c) => Scene.Info(c) is { } i && (i.Channel & Mask) != 0 && !Ignored(i, Ignore);
        public bool AllowTest(CollidableReference c, int child) => true;

        public void OnHit(ref float maximumT, float t, in Vector3 hitLocation, in Vector3 hitNormal, CollidableReference c)
        {
            if (t >= T) return;
            T = t;
            maximumT = t;
            Normal = hitNormal;
            Location = hitLocation;
            Info = Scene.Info(c);
            AtZero = false;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference c)
        {
            T = 0;
            maximumT = 0;
            Info = Scene.Info(c);
            AtZero = true;
        }
    }

    struct NarrowPhaseCallbacks : INarrowPhaseCallbacks
    {
        public PhysicsScene Scene;

        public void Initialize(Simulation simulation) { }

        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) =>
            (a.Mobility == CollidableMobility.Dynamic || b.Mobility == CollidableMobility.Dynamic) && Scene.Touch(a, b);

        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            var a = Scene.Info(pair.A);
            var b = Scene.Info(pair.B);
            float friction = MathF.Sqrt((a?.Friction ?? 0.8f) * (b?.Friction ?? 0.8f));
            float bounce = MathF.Max(a?.Bounce ?? 0f, b?.Bounce ?? 0f);
            // Bepu caps a convex manifold's friction by its contacts' average push, not their sum (a box resting on a
            // face slid four times too far): scaled back up by the count. Nonconvex manifolds are per contact already.
            pairMaterial.FrictionCoefficient = manifold.Convex ? friction * Math.Max(1, manifold.Count) : friction;
            pairMaterial.MaximumRecoveryVelocity = 2f;
            pairMaterial.SpringSettings = new SpringSettings(30, 1);
            if (bounce > 0f && manifold.Count > 0) Scene.NoteImpact(pair, ref manifold, bounce);
            if (manifold.Count > 0) Scene.NoteTouching(a, b, ref manifold);
            return true;
        }

        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;

        public void Dispose() { }
    }

    struct PoseIntegratorCallbacks : IPoseIntegratorCallbacks
    {
        public PhysicsScene Scene;
        public Vector3 Gravity;
        Vector3Wide _gravityDt;
        Simulation _simulation;
        float _dt;

        public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public readonly bool AllowSubstepsForUnconstrainedBodies => false;
        public readonly bool IntegrateVelocityForKinematics => false;

        public void Initialize(Simulation simulation) => _simulation = simulation;

        public void PrepareForIntegration(float dt)
        {
            _gravityDt = Vector3Wide.Broadcast(Gravity * dt);
            _dt = dt;
        }

        public void IntegrateVelocity(System.Numerics.Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia,
            System.Numerics.Vector<int> integrationMask, int workerIndex, System.Numerics.Vector<float> dt, ref BodyVelocityWide velocity)
        {
            velocity.Linear += _gravityDt;
            // Each body's own damping (Bullet's: speed scales by (1 - d) every second).
            Span<float> linear = stackalloc float[System.Numerics.Vector<float>.Count];
            Span<float> angular = stackalloc float[System.Numerics.Vector<float>.Count];
            var handles = _simulation.Bodies.ActiveSet.IndexToHandle;
            for (int i = 0; i < linear.Length; i++)
            {
                linear[i] = angular[i] = 1f;
                if (integrationMask[i] == 0) continue;
                int handle = handles[bodyIndices[i]].Value;
                if (handle >= Scene._byBody.Length || Scene._byBody[handle] is not { } info) continue;
                linear[i] = MathF.Pow(1f - Math.Clamp(info.LinearDamping, 0f, 1f), _dt);
                float spin = info.Touching ? 1f - (1f - info.AngularDamping) * (1f - info.RollingDamping) : info.AngularDamping;
                angular[i] = MathF.Pow(1f - Math.Clamp(spin, 0f, 0.999f), _dt);
            }
            var lin = new System.Numerics.Vector<float>(linear);
            var ang = new System.Numerics.Vector<float>(angular);
            velocity.Linear *= lin;
            velocity.Angular *= ang;
        }
    }
}

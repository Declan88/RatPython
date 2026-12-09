using System.Numerics;

namespace Rat.Particles;

/// <summary>A spawned effect's facing: Source's control point 0 frame (X forward, Y left, Z up) in world space.</summary>
public readonly record struct ParticleBasis(Vector3 Forward, Vector3 Left, Vector3 Up)
{
    public static readonly ParticleBasis Identity = new(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
    /// <summary>Source's world axes (Z up, inches) as this engine's (Y up): X→X, Y→-Z, Z→Y.</summary>
    public static readonly ParticleBasis SourceWorld = new(Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY);

    public Vector3 Apply(Vector3 v) => Forward * v.X + Left * v.Y + Up * v.Z;

    /// <summary>The frame for a facing direction (spawn's forward/up).</summary>
    public static ParticleBasis Facing(Vector3 forward, Vector3 up)
    {
        var f = Vector3.Normalize(forward);
        var left = Vector3.Cross(up, f);
        if (left.LengthSquared() < 1e-8f) left = Vector3.Cross(Vector3.UnitZ, f);
        left = Vector3.Normalize(left);
        return new ParticleBasis(f, left, Vector3.Cross(f, left));
    }
}

/// <summary>Options for <see cref="ParticleWorld.Spawn"/>, passed on to child systems.</summary>
public sealed class ParticleSpawnOptions
{
    /// <summary>Drawn over the scene ignoring depth, with the first-person gun's projection (a muzzle flash).</summary>
    public bool Overlay;
    /// <summary>Replaces every Color Random range (0..255 rgb), or null.</summary>
    public (Vector3 A, Vector3 B)? Colors;
    /// <summary>Scales the whole effect: radii, offsets, speeds.</summary>
    public float Size = 1f;
    /// <summary>Scales Position Modify Offset (0 keeps particles on the spawn point).</summary>
    public float OffsetScale = 1f;
    /// <summary>Where the effect stays attached each step (null from it: the thing is gone, stay put).</summary>
    public Func<Vector3?> Follow;
    /// <summary>The facing it turns to as it follows (a flash pointed along a gun being aimed).</summary>
    public Func<(Vector3 Forward, Vector3 Up)?> FollowFrame;
    /// <summary>Already-emitted particles move with the anchor (false: left behind, blood trailing a gib).</summary>
    public bool FollowParticles = true;
    /// <summary>New particles take this much of the anchor's velocity.</summary>
    public float InheritVelocity;
    /// <summary>Several points the effect emits from at once (one effect for every gib of a death).</summary>
    public Func<IReadOnlyList<Vector3>> Anchors;
    /// <summary>A cap group (impacts): set by <see cref="ParticleWorld"/>.</summary>
    public (string Name, int Id)? Group;

    public ParticleSpawnOptions Clone() => (ParticleSpawnOptions)MemberwiseClone();
}

/// <summary>An emitter's progress (how much it still owes, and whether it's finished).</summary>
public sealed class EmitState
{
    public float Emitted;
    public int Total;
    public bool Done;
}

/// <summary>
/// One running instance of a <see cref="ParticleSystemDef"/> (particle_system.py's Effect): its particles in parallel
/// arrays, simulated by the definition's functions each step. Made by <see cref="ParticleWorld.Spawn"/>.
/// </summary>
public sealed class ParticleEffect
{
    public const int MaxParticles = 4096;

    public readonly ParticleWorld Manager;
    public readonly ParticleSystemDef Definition;
    public readonly ParticleSpawnOptions Options;
    public Vector3 Origin;
    public ParticleBasis Basis;
    public readonly float Delay;
    public readonly float RadiusScale, LifetimeScale;
    public readonly Random Rng;
    public float Time, LocalTime;
    public bool Stopped;
    public int Count;
    public readonly int Capacity;

    // Per particle.
    public readonly Vector3[] Pos, Vel, Color;
    public readonly Vector4[] Seed;
    public readonly float[] Age, Life, Radius, Radius0, Rotation, RotationSpeed, Alpha, Alpha0, Sequence, TrailTime, Created;
    public readonly bool[] Frozen;
    public bool HasFrozen;

    public Vector3 AnchorVelocity;
    public Vector3[] AnchorPoints, AnchorVelocities;
    Vector3[] _previousAnchors;
    Vector3 _syncedDelta;

    readonly (ParticleFunction Fn, ParticleModules.Emitter Impl, EmitState State)[] _emitters;
    readonly (ParticleFunction Fn, ParticleModules.Initializer Impl)[] _initializers;
    readonly (ParticleFunction Fn, ParticleModules.Operator Impl)[] _operators;
    readonly (ParticleFunction Fn, ParticleModules.Constraint Impl)[] _constraints;
    readonly float _maxDt;
    bool _childrenSpawned;
    Vector3[] _before = [];

    /// <summary>The first renderer's function name and settings (render_animated_sprites, render_sprite_trail).</summary>
    public readonly string Renderer;
    public readonly ParticleParams RendererParams;

    internal ParticleEffect(ParticleWorld manager, ParticleSystemDef def, Vector3 origin, ParticleBasis basis, float delay, ParticleSpawnOptions options)
    {
        Manager = manager;
        Definition = def;
        Origin = origin;
        Basis = basis;
        Delay = delay;
        Options = options;
        Rng = manager.Rng;
        var library = ParticleLibrary.Shared;
        RadiusScale = library.RadiusScaleFor(def.Material);
        LifetimeScale = library.LifetimeScaleFor(def.Material);
        Capacity = Math.Clamp(def.Params.I("max_particles", 1000), 1, MaxParticles);
        int n = Capacity;
        Pos = new Vector3[n]; Vel = new Vector3[n]; Color = new Vector3[n]; Seed = new Vector4[n];
        Age = new float[n]; Life = new float[n]; Radius = new float[n]; Radius0 = new float[n]; Rotation = new float[n];
        RotationSpeed = new float[n]; Alpha = new float[n]; Alpha0 = new float[n]; Sequence = new float[n];
        TrailTime = new float[n]; Created = new float[n]; Frozen = new bool[n];
        _maxDt = def.Params.F("maximum time step", 0.1f) is > 0 and var m ? m : 0.1f;
        var modules = library.Modules;
        _emitters = def.Emitters.Select(f => (f, modules.Emitters.GetValueOrDefault(f.Name), new EmitState())).ToArray();
        _initializers = def.Initializers.Select(f => (f, modules.Initializers.GetValueOrDefault(f.Name))).ToArray();
        _operators = def.Operators.Select(f => (f, modules.Operators.GetValueOrDefault(f.Name))).ToArray();
        _constraints = def.Constraints.Select(f => (f, modules.Constraints.GetValueOrDefault(f.Name))).ToArray();
        foreach (var f in def.Emitters.Concat(def.Initializers).Concat(def.Operators).Concat(def.Constraints))
            if (!modules.IsKnown(f.Name)) library.WarnUnsupported(f.Name);
        var renderer = def.Renderers.FirstOrDefault();
        Renderer = renderer?.Name ?? "render_animated_sprites";
        RendererParams = renderer?.Params ?? new ParticleParams();
    }

    /// <summary>Metres per Source unit for this effect (its size included).</summary>
    public float Scale => Manager.UnitScale * Options.Size;

    /// <summary>The matrix taking unscaled Source vectors to the world: the effect's frame, or Source's world axes.</summary>
    public ParticleBasis Frame(bool local) => local ? Basis : ParticleBasis.SourceWorld;

    /// <summary>A Source world-space vector in this engine's world, scaled.</summary>
    public Vector3 World(Vector3 v) => ParticleBasis.SourceWorld.Apply(v) * Scale;

    public bool Finished => Count == 0 && Time >= Delay && (Stopped || _emitters.All(e => e.State.Done || e.Impl == null));

    /// <summary>Started and has something to draw.</summary>
    public bool Visible => Count > 0 && Time >= Delay;

    /// <summary>Stops emitting; live particles finish.</summary>
    public void Stop() => Stopped = true;

    public void Emit(int amount)
    {
        amount = Math.Min(amount, Capacity - Count);
        if (amount <= 0) return;
        var p = Definition.Params;
        int start = Count, end = Count + amount;
        float radius = p.F("radius", 5f) * Scale * RadiusScale;
        float rotation = p.F("rotation"), rotationSpeed = p.F("rotation_speed");
        var color = p.Color("color", new Vector4(255));
        for (int i = start; i < end; i++)
        {
            if (AnchorPoints != null)
            {
                int which = Rng.Next(AnchorPoints.Length);
                Pos[i] = AnchorPoints[which];
                Vel[i] = AnchorVelocities[which] * Options.InheritVelocity;
            }
            else
            {
                Pos[i] = Origin;
                Vel[i] = AnchorVelocity * Options.InheritVelocity;
            }
            Age[i] = 0;
            Life[i] = 1;
            Radius[i] = radius;
            Rotation[i] = rotation;
            RotationSpeed[i] = rotationSpeed;
            Color[i] = new Vector3(color.X, color.Y, color.Z) / 255f;
            Alpha0[i] = color.W / 255f;
            Seed[i] = new Vector4(Rng.NextSingle(), Rng.NextSingle(), Rng.NextSingle(), Rng.NextSingle());
            Frozen[i] = false;
            Sequence[i] = 0;
            TrailTime[i] = 0.1f;
            Created[i] = LocalTime;
        }
        foreach (var (fn, impl) in _initializers) impl?.Invoke(this, fn.Params, start, amount);
        for (int i = start; i < end; i++)
        {
            Alpha[i] = Alpha0[i];
            Radius0[i] = Radius[i];
        }
        Count = end;
    }

    internal void Update(float dt)
    {
        dt = MathF.Min(dt, _maxDt);
        Time += dt;
        if (Time < Delay) return;
        LocalTime = Time - Delay;
        FollowAnchor(dt, sync: false);
        if (Options.Anchors != null) UpdateAnchors(dt);
        if (!_childrenSpawned)
        {
            _childrenSpawned = true;
            foreach (var (child, delay) in Definition.Children)
                Manager.SpawnDefinition(child, Origin, Basis, delay, Options);
        }
        if (!Stopped)
            foreach (var (fn, impl, state) in _emitters)
                if (impl != null && !state.Done) impl(this, fn.Params, state, LocalTime, dt);
        int n = Count;
        if (n == 0) return;
        for (int i = 0; i < n; i++)
        {
            Age[i] += dt;
            Rotation[i] += RotationSpeed[i] * dt;
            Alpha[i] = Alpha0[i];   // alpha operators multiply it down from the spawn value
        }
        bool collide = _constraints.Length > 0 && Manager.Raycast != null;
        if (collide)
        {
            if (_before.Length < Capacity) _before = new Vector3[Capacity];
            Array.Copy(Pos, _before, n);
        }
        foreach (var (fn, impl) in _operators) impl?.Invoke(this, fn.Params, n, dt);
        if (collide)
            foreach (var (fn, impl) in _constraints) impl?.Invoke(this, fn.Params, _before, n);
        Compact();
    }

    /// <summary>Drops the particles past their lifetime, keeping the rest in order.</summary>
    void Compact()
    {
        int k = 0;
        for (int i = 0; i < Count; i++)
        {
            if (Age[i] >= Life[i]) continue;
            if (k != i)
            {
                Pos[k] = Pos[i]; Vel[k] = Vel[i]; Color[k] = Color[i]; Seed[k] = Seed[i];
                Age[k] = Age[i]; Life[k] = Life[i]; Radius[k] = Radius[i]; Radius0[k] = Radius0[i];
                Rotation[k] = Rotation[i]; RotationSpeed[k] = RotationSpeed[i]; Alpha[k] = Alpha[i]; Alpha0[k] = Alpha0[i];
                Sequence[k] = Sequence[i]; TrailTime[k] = TrailTime[i]; Created[k] = Created[i]; Frozen[k] = Frozen[i];
            }
            k++;
        }
        Count = k;
    }

    void UpdateAnchors(float dt)
    {
        var points = Options.Anchors();
        if (points == null || points.Count == 0)
        {
            AnchorPoints = null;
            return;
        }
        var now = points.ToArray();
        var velocities = new Vector3[now.Length];
        if (_previousAnchors != null && _previousAnchors.Length == now.Length && dt > 1e-6f)
            for (int i = 0; i < now.Length; i++) velocities[i] = (now[i] - _previousAnchors[i]) / dt;
        _previousAnchors = now;
        AnchorPoints = now;
        AnchorVelocities = velocities;
    }

    /// <summary>
    /// Moves the effect (and, normally, its live particles) by however far its anchor moved, turning it to the anchor's
    /// facing if it has one. <paramref name="sync"/> is a catch-up between simulation steps before drawing: it moves
    /// things but leaves the anchor velocity to the next real step.
    /// </summary>
    internal void FollowAnchor(float dt, bool sync)
    {
        if (Options.Follow == null) return;
        if (Options.Follow() is not { } anchor)
        {
            Options.Follow = null;   // the thing it was attached to is gone: stay where it was
            return;
        }
        var delta = anchor - Origin;
        Origin = anchor;
        if (sync) _syncedDelta += delta;
        else
        {
            if (dt > 1e-6f) AnchorVelocity = (delta + _syncedDelta) / dt;
            _syncedDelta = Vector3.Zero;
        }
        bool carry = Count > 0 && Options.FollowParticles;
        if (carry)
            for (int i = 0; i < Count; i++) Pos[i] += delta;
        if (Options.FollowFrame?.Invoke() is { } facing)
        {
            var next = ParticleBasis.Facing(facing.Forward, facing.Up);
            if (carry)
            {
                // The rotation taking the old frame to the new, about the anchor.
                var old = Basis;
                Vector3 Turn(Vector3 v) => next.Apply(new Vector3(Vector3.Dot(v, old.Forward), Vector3.Dot(v, old.Left), Vector3.Dot(v, old.Up)));
                for (int i = 0; i < Count; i++)
                {
                    Pos[i] = anchor + Turn(Pos[i] - anchor);
                    Vel[i] = Turn(Vel[i]);
                }
            }
            Basis = next;
        }
    }
}

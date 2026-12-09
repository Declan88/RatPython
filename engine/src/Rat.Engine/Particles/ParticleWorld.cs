using System.Numerics;
using Rat.Framework;
using Rat.Graphics;
using Rat.Objects;

namespace Rat.Particles;

/// <summary>Where a particle's collision trace struck.</summary>
public readonly record struct ParticleHit(Vector3 Position, Vector3 Normal);

/// <summary>
/// A spiral of small sprites wound around a straight beam (a railgun's look): its shape, density and look. Particles
/// are placed at one density along the beam; a beam too long for <see cref="MaxParticles"/> has its spiral stop
/// partway, from the end nearer the camera.
/// </summary>
[RatStruct]
public partial class BeamSpiral
{
    [Property] public string Material = "particle/particle_glow_04";
    /// <summary>0..255 rgb multiplying the sprite (white: its own colour).</summary>
    [Property] public Vector3 Color = new(255);
    [Property(Min = 0)] public float TurnsPerMetre = 0.25f;
    [Property(Min = 0.01)] public float ParticlesPerMetre = 2f;
    [Property(Min = 1)] public int MaxParticles = 450;
    /// <summary>Metres from the beam.</summary>
    [Property(Min = 0)] public float Radius = 0.05f;
    [Property(Min = 0)] public float StarSize = 0.05f;
    /// <summary>Seconds it takes to fade.</summary>
    [Property(Min = 0.01)] public float Lifetime = 0.4f;
}

/// <summary>A colour range (0..255 rgb) replacing the ones a system's Color Random initializers pick between.</summary>
[RatStruct]
public partial class ParticleColorRange
{
    [Property] public Vector3 From = new(255);
    [Property] public Vector3 To = new(255);

    public ParticleColorRange() { }
    public ParticleColorRange(Vector3 from, Vector3 to)
    {
        From = from;
        To = to;
    }

    public (Vector3, Vector3) Pair => (From, To);
}

/// <summary>
/// The particles of one world (particle_system.py's ParticleManager, simulation half): spawns effects from the
/// <see cref="ParticleLibrary"/>'s definitions and steps them at most <see cref="SimRate"/> times a second (frames
/// faster than that add their time to the next step). Effects collide with the world through <see cref="Raycast"/>.
/// The world's <see cref="ParticleRenderer"/> draws them; without a GPU they still simulate (tests).
/// </summary>
public partial class ParticleWorld : WorldSubsystem
{
    /// <summary>Metres per Source unit (inch).</summary>
    public const float SourceUnit = 0.0254f;
    public const float SimRate = 60f;

    public float UnitScale = SourceUnit;
    public Random Rng = new();
    public readonly List<ParticleEffect> Effects = new();
    /// <summary>Most live effects a group may have; spawning past it removes its oldest.</summary>
    public readonly Dictionary<string, int> GroupLimits = new();
    /// <summary>What particle collision traces against (null: no collision).</summary>
    public Func<Vector3, Vector3, ParticleHit?> Raycast;
    /// <summary>Counts simulation steps (the renderer repacks only when it changes).</summary>
    public int SimTick { get; private set; }

    public ParticleLibrary Library => ParticleLibrary.Shared;

    float _pendingDt;
    int _groupSerial;
    readonly Dictionary<(string, int), ParticleSystemDef> _spiralDefs = new();
    ParticleRenderer _renderer;

    public static ParticleWorld Of(World world) => world?.GetSubsystem<ParticleWorld>();

    public override void Initialize()
    {
        Raycast = TracePhysics;
    }

    public override void OnWorldBeginPlay()
    {
        _renderer = RenderScene.Of(World)?.Feature<ParticleRenderer>();
        if (_renderer != null) _renderer.Particles = this;
    }

    public override void Deinitialize()
    {
        if (_renderer?.Particles == this) _renderer.Particles = null;
        _renderer = null;
        Effects.Clear();
    }

    ParticleHit? TracePhysics(Vector3 from, Vector3 to)
    {
        var physics = PhysicsScene.Of(World);
        if (physics == null || !physics.LineTrace(from, to, out var hit, CollisionChannels.WorldStatic | CollisionChannels.WorldDynamic)) return null;
        return new ParticleHit(hit.Position, hit.Normal);
    }

    public override void OnTickGroup(TickGroup group, float deltaSeconds)
    {
        if (group == TickGroup.PostPhysics) Update(deltaSeconds);
    }

    // ---------------------------------------------------------------- spawning

    /// <summary>
    /// Starts system <paramref name="name"/> at <paramref name="position"/> with its control point facing
    /// <paramref name="forward"/>/<paramref name="up"/> (default: -Z, +Y); null if it isn't loaded. Its group (see
    /// <see cref="GroupLimits"/>) is the options' Group name.
    /// </summary>
    public ParticleEffect Spawn(string name, Vector3 position, Vector3? forward = null, Vector3? up = null,
        ParticleSpawnOptions options = null, string group = null)
    {
        var def = Library.Find(name);
        if (def == null) return null;
        options = options?.Clone() ?? new ParticleSpawnOptions();
        if (group != null) options.Group = JoinGroup(group);
        var basis = ParticleBasis.Facing(forward ?? -Vector3.UnitZ, up ?? Vector3.UnitY);
        return SpawnDefinition(def, position, basis, 0f, options);
    }

    /// <summary>Starts <paramref name="name"/> on a surface: its control point's up (what impact effects throw their
    /// particles along) is the surface normal.</summary>
    public ParticleEffect SpawnSurface(string name, Vector3 position, Vector3 normal, ParticleSpawnOptions options = null, string group = null)
    {
        var n = Vector3.Normalize(normal);
        var helper = MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        return Spawn(name, position, Vector3.Cross(helper, n), n, options, group);
    }

    public ParticleEffect SpawnDefinition(ParticleSystemDef def, Vector3 origin, ParticleBasis basis, float delay, ParticleSpawnOptions options)
    {
        var effect = new ParticleEffect(this, def, origin, basis, delay, options ?? new ParticleSpawnOptions());
        Effects.Add(effect);
        return effect;
    }

    /// <summary>A new tag in <paramref name="group"/>, first removing its oldest effects (children too) while it's full.</summary>
    (string, int) JoinGroup(string group)
    {
        _groupSerial++;
        if (GroupLimits.TryGetValue(group, out int limit) && limit > 0)
        {
            var tags = new List<(string, int)>();
            foreach (var e in Effects)
                if (e.Options.Group is { } tag && tag.Name == group && !tags.Contains(tag)) tags.Add(tag);
            int drop = tags.Count - limit + 1;
            if (drop > 0)
            {
                var dropped = tags.Take(drop).ToHashSet();
                Effects.RemoveAll(e => e.Options.Group is { } t && dropped.Contains(t));
            }
        }
        return (group, _groupSerial);
    }

    ParticleSystemDef SpiralDefinition(string material, int max)
    {
        if (_spiralDefs.TryGetValue((material, max), out var def)) return def;
        def = new ParticleSystemDef { Name = $"_tracer_spiral[{material}, {max}]" };
        def.Params["material"] = material;
        def.Params["max_particles"] = max;
        def.Operators.Add(new ParticleFunction("Alpha Fade and Decay",
            ("start_alpha", 1f), ("end_alpha", 0f), ("start_fade_in_time", 0f), ("end_fade_in_time", 0f),
            ("start_fade_out_time", 0.1f), ("end_fade_out_time", 1f)));
        return _spiralDefs[(material, max)] = def;
    }

    /// <summary>A one-shot burst of sprites wound around the line from <paramref name="start"/> to
    /// <paramref name="end"/>, fading over the spiral's lifetime.</summary>
    public ParticleEffect SpawnBeamSpiral(Vector3 start, Vector3 end, BeamSpiral spiral, string group = null, Vector3? camera = null)
    {
        var delta = end - start;
        float length = delta.Length();
        if (length < 1e-4f) return null;
        var (t0, t1, n) = SpiralCoverage(length, start, end, camera, spiral.ParticlesPerMetre, spiral.MaxParticles);
        var basis = ParticleBasis.Facing(delta / length, Vector3.UnitY);
        Vector3 right = -basis.Left, up = basis.Up;
        var options = new ParticleSpawnOptions();
        if (group != null) options.Group = JoinGroup(group);
        var fx = SpawnDefinition(SpiralDefinition(spiral.Material, spiral.MaxParticles), start, ParticleBasis.Identity, 0f, options);
        fx.Stopped = true;   // every particle is placed here
        n = Math.Min(n, fx.Capacity);
        var color = spiral.Color / 255f;
        for (int i = 0; i < n; i++)
        {
            float t = n > 1 ? t0 + (t1 - t0) * i / (n - 1) : t0;
            float angle = t * length * spiral.TurnsPerMetre * 2f * MathF.PI;
            fx.Pos[i] = start + t * delta + (MathF.Cos(angle) * right + MathF.Sin(angle) * up) * spiral.Radius;
            fx.Vel[i] = Vector3.Zero;
            fx.Radius[i] = fx.Radius0[i] = spiral.StarSize;
            fx.Life[i] = spiral.Lifetime;
            fx.Age[i] = 0;
            fx.Alpha[i] = fx.Alpha0[i] = 1f;
            fx.Rotation[i] = Rng.NextSingle() * 360f;
            fx.RotationSpeed[i] = Rng.NextSingle() * 480f - 240f;
            fx.Color[i] = color;
            fx.Seed[i] = new Vector4(Rng.NextSingle(), Rng.NextSingle(), Rng.NextSingle(), Rng.NextSingle());
            fx.Sequence[i] = 0;
            fx.TrailTime[i] = 0;
            fx.Frozen[i] = false;
        }
        fx.Count = n;
        return fx;
    }

    /// <summary>(t0, t1, n): n particles evenly over the fraction [t0, t1] of the beam, at exactly the density asked
    /// for; a beam longer than the budget covers keeps the part nearer the camera (else the start).</summary>
    public static (float T0, float T1, int N) SpiralCoverage(float length, Vector3 start, Vector3 end, Vector3? camera, float perMetre, int max)
    {
        float covered = MathF.Min(length, max / perMetre);
        int n = (int)MathF.Min(max, MathF.Max(6, MathF.Round(covered * perMetre)));
        if (covered >= length) return (0f, 1f, n);
        float fraction = covered / length;
        bool nearStart = camera is not { } c || Vector3.DistanceSquared(start, c) <= Vector3.DistanceSquared(end, c);
        return nearStart ? (0f, fraction, n) : (1f - fraction, 1f, n);
    }

    public void Clear() => Effects.Clear();

    // ---------------------------------------------------------------- per frame

    /// <summary>Snaps every following overlay effect (a first-person muzzle flash) to where its anchor is now: the
    /// simulation steps at most <see cref="SimRate"/> a second, the gun moves every frame.</summary>
    public void SyncFollowers()
    {
        foreach (var e in Effects)
            if (e.Options.Overlay && e.Options.Follow != null && e.Time >= e.Delay) e.FollowAnchor(0f, sync: true);
    }

    /// <summary>Advances every effect by <paramref name="dt"/>, in steps no more often than <see cref="SimRate"/>.</summary>
    public void Update(float dt)
    {
        if (Effects.Count == 0)
        {
            _pendingDt = 0;
            return;
        }
        _pendingDt += dt;
        if (_pendingDt < 1f / SimRate) return;
        dt = _pendingDt;
        _pendingDt = 0;
        SimTick++;
        // (Effects spawned by a step, children, run from the next one.)
        for (int i = 0, n = Effects.Count; i < n; i++) Effects[i].Update(dt);
        Effects.RemoveAll(e => e.Finished);
    }

    public int ParticleCount
    {
        get
        {
            int n = 0;
            foreach (var e in Effects) n += e.Count;
            return n;
        }
    }
}

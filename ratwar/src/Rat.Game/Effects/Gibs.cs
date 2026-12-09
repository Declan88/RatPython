using System.Numerics;
using Rat.Assets;
using Rat.Audio;
using Rat.Framework;
using Rat.Particles;

namespace Rat.Game;

/// <summary>Rat life events for effects to plug into (a death's gibs or dissolve), raised by the characters.</summary>
public partial class RatEvents : WorldSubsystem
{
    /// <summary>A rat died (its <see cref="RatCharacter.DeathEvent"/> says how).</summary>
    public event Action<RatCharacter> Died;

    public static RatEvents Of(World world) => world?.GetSubsystem<RatEvents>();

    internal void RaiseDied(RatCharacter rat) => Died?.Invoke(rat);
}

/// <summary>One chunk of a burst body: the chunk's mesh, riding a simulated hull. Pooled by <see cref="Gibs"/>.</summary>
public partial class GibActor : Actor
{
    public StaticMeshComponent Mesh { get; }

    public GibActor()
    {
        RootComponent = CreateDefaultSubobject<SceneComponent>("Root");
        Mesh = CreateDefaultSubobject<StaticMeshComponent>("Mesh");
        Mesh.SetupAttachment(RootComponent);
        Mesh.Model = Gibs.Model;
        Mesh.TintMask = RatPlayerModel.TintMaskPath;
        Mesh.TintMaterials = [Gibs.FurMaterial];
        Mesh.MaterialSpecular = new() { [Gibs.FurMaterial] = 0f };   // flat, as the rat's own fur
    }

    /// <summary>Not destroyed below the level's KillZ: chunks are pooled for the next death, and the pool parks its
    /// spares far under the map. <see cref="Gibs"/> retires a live chunk that falls that far.</summary>
    public override void FellOutOfWorld() { }
}

/// <summary>
/// A killed rat bursting into chunks (gibs.py): the gib model's six pieces fly out with some of the body's momentum
/// and the shot's push, tumble and bounce off the level as simulated hulls with blood pumping from each, then shrink
/// away. Everything costly happens once per world (hulls, the meshes are shared assets) and the chunk actors are
/// pooled, so a death allocates nothing on the GPU. With gibs turned off a death is just the blood and the sound.
/// </summary>
public partial class Gibs : WorldSubsystem
{
    public const string Model = "models/gibs/gibs.glb";
    public const string FurMaterial = "funnyrat.001";
    public static readonly string[] GoreSounds = ["audio/player/gore.wav", "audio/player/gore2.wav"];

    /// <summary>Seconds a gib exists, the last <see cref="ShrinkTime"/> of them shrinking away.</summary>
    public float Lifetime = 6f, ShrinkTime = 0.9f;
    /// <summary>More than this (several deaths at once) retires the oldest early.</summary>
    public int MaxLive = 25;
    /// <summary>A chunk's mass from its bounding volume: light, so it flies.</summary>
    public float MassPerCubicMetre = 60f;
    public DynamicBodySettings Body = new(Bounce: 0.38f, Friction: 0.8f, LinearDamping: 0.04f, AngularDamping: 0.12f, RollingDamping: 0.9f);
    /// <summary>Where a body's blood comes from, above its feet.</summary>
    public float CentreHeight = 0.8f;

    sealed class Piece
    {
        public string Node;
        public Vector3 Center;
        public PhysicsShape Shape;
        public float Mass, Size;
        public readonly Stack<GibActor> Free = new();
    }

    sealed class Live
    {
        public Piece Piece;
        public GibActor Actor;
        public PhysicsBodyId Body;
        public float Age;
        public Vector3 Position;
        public bool Alive = true;
    }

    readonly List<Piece> _pieces = new();
    readonly List<Live> _live = new();
    RatEvents _events;
    PhysicsScene _physics;
    public Random Random = new();

    public static Gibs Of(World world) => world?.GetSubsystem<Gibs>();

    public int LiveCount => _live.Count;
    public IEnumerable<GibActor> LiveActors => _live.Select(l => l.Actor);

    public override void OnWorldBeginPlay()
    {
        _events = RatEvents.Of(World);
        if (_events != null) _events.Died += OnDied;
        _physics = PhysicsScene.Of(World);
        if (_physics?.Simulation == null) return;
        Build();
        Prime();
    }

    /// <summary>
    /// Does now what a first death would (gibs.py's prime): one body's chunks made and pooled hidden (their meshes
    /// load, and register so the renderer compiles their pipelines under the loading screen) and the gore sounds
    /// read. The blood's textures are the particle renderer's to upload.
    /// </summary>
    void Prime()
    {
        foreach (var sound in GoreSounds) SoundWave.Load(sound);
        // A real burst, far under the map and gone again before any physics step, runs the whole path once (bodies,
        // chunk placement, the blood) so its code is ready too; its chunks are what's left in the pool.
        Spawn(new Vector3(0, -10000, 0), sound: false);
        Clear();
        ParticleWorld.Of(World)?.Clear();   // its blood (the level's own effects begin after the subsystems)
        foreach (var piece in _pieces)
        {
            if (piece.Free.Count > 0) continue;
            var actor = Take(piece);
            actor.HiddenInGame = true;
            piece.Free.Push(actor);
        }
    }

    /// <summary>Chunks pooled and ready (tests).</summary>
    public int PooledCount => _pieces.Sum(p => p.Free.Count);

    public override void Deinitialize()
    {
        if (_events != null) _events.Died -= OnDied;
        _events = null;
        _live.Clear();
        _pieces.Clear();
        _physics = null;
    }

    /// <summary>The pieces: each node of the gib model, its hull and where it sits in the assembled body.</summary>
    void Build()
    {
        GltfModel model;
        try
        {
            model = GltfLoader.Load(Model);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Rat.Core.Log.Warn($"[Gibs] {Model}: {e.Message}");
            return;
        }
        foreach (var group in model.Parts.GroupBy(p => p.NodeName))
        {
            var points = group.SelectMany(p => p.Mesh.Positions.Select(v => Vector3.Transform(v, p.World))).ToArray();
            if (points.Length < 4) continue;
            var low = points.Aggregate(Vector3.Min);
            var high = points.Aggregate(Vector3.Max);
            var extent = high - low;
            var shape = _physics.CreateConvexHull(points);
            _pieces.Add(new Piece
            {
                Node = group.Key, Center = shape.Center, Shape = shape,
                Mass = MathF.Max(1f, extent.X * extent.Y * extent.Z * MassPerCubicMetre), Size = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)),
            });
        }
    }

    void OnDied(RatCharacter rat)
    {
        if (RatDamageType.Of(rat.DeathEvent).DeathEffect != DeathEffect.Gibs) return;
        rat.HiddenInGame = true;   // the body is the gibs now
        var feet = rat.ActorLocation - new Vector3(0, rat.CharacterMovement.CurrentHeight * 0.5f, 0);
        Spawn(feet, rat.DeathVelocity, rat.DeathEvent.Direction, rat.PlayerModel.Tint);
    }

    /// <summary>
    /// Bursts a body standing at <paramref name="feet"/>: its own <paramref name="velocity"/> (the chunks keep some),
    /// an extra <paramref name="push"/> for all of them (the shot), and the dead rat's fur <paramref name="tint"/>.
    /// Also throws the blood and plays the gore sound.
    /// </summary>
    public void Spawn(Vector3 feet, Vector3 velocity = default, Vector3 push = default, Vector3? tint = null, bool sound = true)
    {
        var centre = feet + new Vector3(0, CentreHeight, 0);
        var particles = ParticleWorld.Of(World);
        if (sound) PlayGore(centre);
        particles?.Spawn(RatParticles.Blood.Burst, centre);
        particles?.Spawn(RatParticles.Blood.Cloud, centre);
        if (!RatSettings.Current.Gibs || _pieces.Count == 0 || _physics == null) return;

        var inherited = velocity * 0.6f + push;
        var group = new List<Live>();
        foreach (var piece in _pieces)
        {
            if (_live.Count >= MaxLive) Retire(_live[0]);
            var position = feet + piece.Center;
            var outward = new Vector3(piece.Center.X, 0, piece.Center.Z) * 3f;
            float theta = Random.NextSingle() * MathF.Tau;
            outward += new Vector3(MathF.Cos(theta), 0, MathF.Sin(theta));
            outward = outward.LengthSquared() > 1e-8f ? Vector3.Normalize(outward) : Vector3.UnitX;
            float light = piece.Mass < 5f ? 1f : 0.6f;
            var linear = outward * Range(2.5f, 6f) * light + new Vector3(0, Range(3.5f, 7.5f) * (0.6f + 0.4f * light), 0) + inherited;
            var spin = new Vector3(Range(-1, 1), Range(-1, 1), Range(-1, 1));
            var angular = (spin.LengthSquared() > 1e-8f ? Vector3.Normalize(spin) : Vector3.UnitY) * Range(7f, 16f);

            var body = _physics.AddDynamic(piece.Shape, position, Quaternion.Identity, piece.Mass, Body with { Continuous = true });
            _physics.SetBodyVelocity(body, linear, angular);
            var actor = Take(piece);
            actor.Mesh.Tint = tint;
            var live = new Live { Piece = piece, Actor = actor, Body = body, Position = position };
            Place(live, position, Quaternion.Identity, 1f);
            _live.Add(live);
            group.Add(live);
        }
        // Blood pumps from every chunk of this body that's still around, trailing behind it.
        particles?.Spawn(RatParticles.Blood.Spurt, centre, options: new ParticleSpawnOptions
        {
            Anchors = () => group.Where(g => g.Alive).Select(g => g.Position).ToList() is { Count: > 0 } points ? points : null,
            FollowParticles = false,
            InheritVelocity = 0.6f,
        });
    }

    float Range(float low, float high) => low + (high - low) * Random.NextSingle();

    void PlayGore(Vector3 at) =>
        GameplayStatics.PlaySoundAtLocation(World, GoreSounds[Random.Next(GoreSounds.Length)], at, new SoundParams
        {
            Attenuation = new SoundAttenuation(6f, 90f, SoundFalloff.Inverse, muffle: true),
        });

    GibActor Take(Piece piece)
    {
        while (piece.Free.TryPop(out var pooled))
        {
            if (pooled.IsPendingKill) continue;   // destroyed while pooled (a level reset): it would never move again
            pooled.HiddenInGame = false;
            return pooled;
        }
        GibActor actor;
        actor = World.SpawnActor<GibActor>(Transform.Identity, new SpawnParameters { Name = "Gib", Transient = true, Deferred = true });
        actor.Mesh.Nodes = [piece.Node];   // before the mesh loads
        actor.Mesh.RelativeLocation = -piece.Center;   // the body's origin is the hull's centre
        World.FinishSpawning(actor);
        return actor;
    }

    static void Place(Live live, Vector3 position, Quaternion rotation, float scale)
    {
        live.Position = position;
        live.Actor.ActorTransform = new Transform(position, rotation, new Vector3(scale));
    }

    /// <summary>Moves the chunks to their bodies, shrinks the expiring and retires the finished.</summary>
    public override void OnTickGroup(TickGroup group, float dt)
    {
        if (group != TickGroup.PostPhysics || _live.Count == 0 || _physics == null) return;
        float killZ = World.WorldSettings?.KillZ ?? float.NegativeInfinity;
        for (int i = _live.Count - 1; i >= 0; i--)
        {
            var live = _live[i];
            live.Age += dt;
            if (live.Age >= Lifetime || !_physics.GetBodyPose(live.Body, out var position, out var rotation) || position.Y < killZ)
            {
                Retire(live);
                continue;
            }
            float remaining = Lifetime - live.Age, scale = 1f;
            if (remaining < ShrinkTime)
            {
                float t = remaining / ShrinkTime;
                scale = t * t * (3f - 2f * t);
            }
            Place(live, position, rotation, scale);
        }
    }

    void Retire(Live live)
    {
        live.Alive = false;
        _physics?.RemoveBody(live.Body);
        live.Actor.HiddenInGame = true;
        if (!live.Actor.IsPendingKill) live.Piece.Free.Push(live.Actor);
        _live.Remove(live);
    }

    /// <summary>Removes every live gib at once.</summary>
    public void Clear()
    {
        while (_live.Count > 0) Retire(_live[0]);
    }
}

using System.Numerics;
using Rat.Audio;
using Rat.Framework;
using Rat.Particles;

namespace Rat.Game;

/// <summary>
/// A Zap-killed body dissolving (remote_player.py's dissolve, after Source's C_EntityDissolve): over
/// <see cref="Seconds"/> it turns black and then breaks up (the lit shader's dissolve), drifts gently upward, sheds
/// sparks and glow from all over itself and throws tesla arcs ever more often, then is gone. A /smite death is the same
/// with a lightning strike where the rat stood. All local presentation, driven by <see cref="RatEvents.Died"/>.
/// </summary>
public partial class Dissolves : WorldSubsystem
{
    public const string ExplosionSound = "audio/effects/lightning/explosion3.wav";
    public const string ThunderSound = "audio/effects/lightning/thunder1.wav";

    /// <summary>How long a body takes to go entirely.</summary>
    public float Seconds = 1.2f;
    /// <summary>Sparks and glow every this often, from this many points on the body at once.</summary>
    public float SparkInterval = 0.025f;
    public int SparkPoints = 4;
    /// <summary>Arcs come slowly at first and fast at the end (Source's DoSparks ramp), this many points at a time.</summary>
    public float ArcIntervalStart = 0.4f, ArcIntervalEnd = 0.03f;
    public int ArcPoints = 3;
    /// <summary>Metres a second the body rises (Source cancels a dissolving ragdoll's gravity).</summary>
    public float RiseSpeed = 0.4f;
    /// <summary>The box (from the feet) the sparks come from: the rat's height and half its width.</summary>
    public float BodyHeight = 1.39f, BodyRadius = 0.3f;
    /// <summary>Metres within which the strike's crack and its thunder are at full volume, and past which they're silent.</summary>
    public float ExplosionRange = 16f, ThunderRange = 160_000f;

    sealed class Body
    {
        public RatCharacter Rat;
        public float Time, SparkTimer, ArcTimer;
    }

    readonly List<Body> _bodies = new();
    RatEvents _events;
    public Random Random = new();

    public static Dissolves Of(World world) => world?.GetSubsystem<Dissolves>();

    public int Count => _bodies.Count;

    public override void OnWorldBeginPlay()
    {
        _events = RatEvents.Of(World);
        if (_events != null) _events.Died += OnDied;
    }

    public override void Deinitialize()
    {
        if (_events != null) _events.Died -= OnDied;
        _events = null;
        _bodies.Clear();
    }

    void OnDied(RatCharacter rat)
    {
        var type = RatDamageType.Of(rat.DeathEvent);
        if (type.DeathEffect != DeathEffect.Dissolve) return;
        if (type is SmiteDamage) Strike(Feet(rat));
        Start(rat);
    }

    static Vector3 Feet(RatCharacter rat) => rat.ActorLocation - new Vector3(0, rat.CharacterMovement.CurrentHeight * 0.5f, 0);

    /// <summary>Starts <paramref name="rat"/>'s body dissolving (again from the start if it already was).</summary>
    public void Start(RatCharacter rat)
    {
        _bodies.RemoveAll(b => b.Rat == rat);
        rat.PlayerModel.Lift = 0f;
        _bodies.Add(new Body { Rat = rat });
    }

    /// <summary>The /smite lightning: the strike's particles at <paramref name="feet"/>, its crack and the thunder.</summary>
    public void Strike(Vector3 feet)
    {
        var particles = ParticleWorld.Of(World);
        foreach (var name in RatParticles.Lightning.Strike) particles?.Spawn(name, feet);
        foreach (var (sound, range) in new[] { (ExplosionSound, ExplosionRange), (ThunderSound, ThunderRange) })
            GameplayStatics.PlaySoundAtLocation(World, sound, feet, new SoundParams
            {
                Attenuation = new SoundAttenuation(1f, range, SoundFalloff.Inverse),
            });
    }

    public override void OnTickGroup(TickGroup group, float dt)
    {
        if (group != TickGroup.PostPhysics || _bodies.Count == 0) return;
        var particles = ParticleWorld.Of(World);
        for (int i = _bodies.Count - 1; i >= 0; i--)
        {
            var body = _bodies[i];
            var rat = body.Rat;
            if (rat.IsPendingKill || !rat.IsDead)
            {
                _bodies.RemoveAt(i);
                continue;
            }
            body.Time += dt;
            var model = rat.PlayerModel;
            if (body.Time >= Seconds)
            {
                rat.HiddenInGame = true;
                model.Dissolve = 0f;
                _bodies.RemoveAt(i);
                continue;
            }
            float progress = body.Time / Seconds;
            model.Dissolve = progress;
            model.Lift += RiseSpeed * dt;
            if (particles == null) continue;

            var feet = Feet(rat) + new Vector3(0, model.Lift, 0);
            body.SparkTimer -= dt;
            if (body.SparkTimer <= 0f)
            {
                body.SparkTimer = SparkInterval;
                for (int k = 0; k < SparkPoints; k++)
                {
                    var at = PointOn(feet);
                    particles.Spawn(RatParticles.Dissolve.Spark, at);
                    particles.Spawn(RatParticles.Dissolve.Glow, at);
                }
            }
            body.ArcTimer -= dt;
            if (body.ArcTimer <= 0f)
            {
                float eased = progress * progress * (3f - 2f * progress);
                body.ArcTimer = ArcIntervalStart + (ArcIntervalEnd - ArcIntervalStart) * eased;
                for (int k = 0; k < ArcPoints; k++) particles.Spawn(RatParticles.Dissolve.Arc, PointOn(feet));
            }
        }
    }

    /// <summary>A random point on a body standing at <paramref name="feet"/>.</summary>
    Vector3 PointOn(Vector3 feet) => feet + new Vector3(
        (Random.NextSingle() * 2f - 1f) * BodyRadius,
        0.1f + Random.NextSingle() * (BodyHeight - 0.2f),
        (Random.NextSingle() * 2f - 1f) * BodyRadius);
}

using System.Numerics;
using Rat.Framework;
using Rat.Graphics;
using Rat.Objects;

namespace Rat.Game;

/// <summary>Which stretch of a tracer's path shows, and how brightly: metres <see cref="A"/> to <see cref="B"/> from the
/// muzzle, with the shader's along-coordinate running <see cref="U0"/> → <see cref="U1"/> over it.</summary>
public readonly record struct TracerSegment(float A, float B, float U0, float U1, float Fade);

/// <summary>
/// A tracer look (tracer_styles/base.py), picked per projectile by <see cref="WeaponProjectile.TracerStyle"/>. Two
/// halves: the timing here (<see cref="Segment"/>: which part of the path shows at what age), and the shading in
/// <see cref="Shader"/>, a fragment shader that includes tracer.hlsli and defines <c>ShadeTracer()</c>. A new look is
/// a subclass plus a shader listed in assets/shaders/shaders.json. Settings live on the class default object.
/// </summary>
public abstract partial class TracerStyle : RatObject
{
    /// <summary>The compiled fragment stage that shades it, e.g. "tracer_streak.frag".</summary>
    [Property(Category = "Look")] public string Shader = "tracer_streak.frag";
    /// <summary>Multiplier on the beam renderer's base ribbon width.</summary>
    [Property(Category = "Look", Min = 0)] public float Width = 1f;
    /// <summary>How much thinner the ribbon gets as it fades (0: constant width).</summary>
    [Property(Category = "Look", Min = 0, Max = 1)] public float Shrink = 0.65f;

    BeamStyle _beam;

    /// <summary>The engine beam style drawing it, kept in step with the settings above.</summary>
    public BeamStyle Beam
    {
        get
        {
            _beam ??= new BeamStyle { Name = Class.Name };
            _beam.FragmentShader = Shader;
            _beam.Width = Width;
            _beam.Shrink = Shrink;
            return _beam;
        }
    }

    /// <summary>What shows <paramref name="age"/> seconds after the shot along a path <paramref name="distance"/>
    /// metres long; false once the tracer is over.</summary>
    public abstract bool Segment(float age, float distance, out TracerSegment segment);
}

/// <summary>The standard tracer: a short bright streak flying from the muzzle to the impact (default.py).</summary>
public partial class StreakTracer : TracerStyle
{
    /// <summary>Metres per second the head travels.</summary>
    [Property(Category = "Timing", Min = 0.01)] public float Speed = 320f;
    /// <summary>Metres from head to tail.</summary>
    [Property(Category = "Timing", Min = 0.01)] public float Length = 9f;

    public override bool Segment(float age, float distance, out TracerSegment segment)
    {
        float head = Speed * (age + 1f / 60f), tail = head - Length;   // a frame's head start, so it shows at once
        segment = default;
        if (tail >= distance) return false;
        float a = MathF.Max(tail, 0f), b = MathF.Min(head, distance);
        segment = new TracerSegment(a, b, (a - tail) / Length, (b - tail) / Length, 1f);
        return true;
    }
}

/// <summary>A beam over the whole path at once that fades out: the base for <see cref="LaserTracer"/> and
/// <see cref="LightningTracer"/>.</summary>
public abstract partial class FadingBeamTracer : TracerStyle
{
    /// <summary>Seconds until it has faded completely.</summary>
    [Property(Category = "Timing", Min = 0.01)] public float Lifetime = 0.45f;

    public override bool Segment(float age, float distance, out TracerSegment segment)
    {
        segment = default;
        if (age >= Lifetime) return false;
        float fade = 1f - age / Lifetime;
        segment = new TracerSegment(0f, distance, 0f, 1f, fade * fade);
        return true;
    }
}

/// <summary>A static noisy beam from the muzzle to the impact that fades quickly (laser.py; the Gouda Gun).</summary>
public partial class LaserTracer : FadingBeamTracer
{
    public LaserTracer()
    {
        Shader = "tracer_laser.frag";
        Width = 1.7f;
        Shrink = 0f;
        Lifetime = 0.45f;
    }
}

/// <summary>A small crackling lightning bolt (lightning.py; the Corroder). The ribbon is wide to leave room for the
/// zigzag drawn inside it.</summary>
public partial class LightningTracer : FadingBeamTracer
{
    public LightningTracer()
    {
        Shader = "tracer_lightning.frag";
        Width = 8f;
        Shrink = 0f;
        Lifetime = 0.22f;
    }
}

/// <summary>One tracer in flight.</summary>
public sealed class Tracer
{
    public Vector3 Start, Direction;
    public float Distance;
    public double Born;
    public TracerStyle Style;
    public float Seed;
}

/// <summary>
/// Bullet tracers (tracers.py), Garry's Mod style: every pellet of every shot sends a streak (or whatever its
/// projectile's style is) from the muzzle to where the trace ended. Listens to <see cref="ShotEvents"/>, so weapons
/// know nothing about it, and is a source for the world's <see cref="BeamRenderer"/>, which asks for the live ones as
/// it draws. Runs without a GPU too (no drawing), so tests can follow tracers.
/// </summary>
public partial class TracerSystem : WorldSubsystem, IBeamSource
{
    /// <summary>Tracers alive at once; the oldest goes first.</summary>
    public const int MaxTracers = 96;
    /// <summary>Shorter paths get no tracer (a shot into a wall at point blank).</summary>
    public const float MinDistance = 0.5f;

    public readonly List<Tracer> Active = new();
    ShotEvents _events;

    public static TracerSystem Of(World world) => world?.GetSubsystem<TracerSystem>();

    BeamRenderer _beams;

    public override void OnWorldBeginPlay()
    {
        _events = ShotEvents.Of(World);
        if (_events != null) _events.ShotFired += OnShot;
        _beams = RenderScene.Of(World)?.Feature<BeamRenderer>();
        _beams?.Sources.Add(this);
        // Every style's beam made now, so the renderer precaches their pipelines under the loading screen rather
        // than at each one's first shot.
        foreach (var style in RatClasses.DerivedFrom(TracerStyle.StaticClass)) _ = (style.Default as TracerStyle)?.Beam;
    }

    public override void Deinitialize()
    {
        if (_events != null) _events.ShotFired -= OnShot;
        _events = null;
        _beams?.Sources.Remove(this);
        _beams = null;
        Active.Clear();
    }

    void OnShot(Shot shot)
    {
        foreach (var pellet in shot.Pellets)
            Add(shot.Muzzle, pellet.End, pellet.Projectile.TracerStyle.Default);
    }

    /// <summary>Starts a tracer from <paramref name="start"/> to <paramref name="end"/> (the default streak when
    /// <paramref name="style"/> is null).</summary>
    public Tracer Add(Vector3 start, Vector3 end, TracerStyle style = null)
    {
        var offset = end - start;
        float distance = offset.Length();
        if (distance < MinDistance) return null;
        if (Active.Count >= MaxTracers) Active.RemoveAt(0);
        var t = new Tracer
        {
            Start = start, Direction = offset / distance, Distance = distance, Born = World.TimeSeconds,
            Style = style ?? (StreakTracer)StreakTracer.StaticClass.Default, Seed = Random.Shared.NextSingle(),
        };
        Active.Add(t);
        return t;
    }

    /// <summary>After everything else has moved and fired this frame: drops the finished tracers.</summary>
    public override void OnTickGroup(TickGroup group, float deltaSeconds)
    {
        if (group != TickGroup.PostUpdateWork || Active.Count == 0) return;
        double now = World.TimeSeconds;
        Active.RemoveAll(t => !t.Style.Segment((float)(now - t.Born), t.Distance, out _));
    }

    /// <summary>Each live tracer's stretch of path as it stands now.</summary>
    public void SubmitBeams(BeamRenderer beams)
    {
        double now = World.TimeSeconds;
        foreach (var t in Active)
        {
            if (!t.Style.Segment((float)(now - t.Born), t.Distance, out var s) || s.B <= s.A) continue;
            beams.Submit(t.Style.Beam, new Beam
            {
                Tail = t.Start + t.Direction * s.A, Head = t.Start + t.Direction * s.B,
                U0 = s.U0, U1 = s.U1, Metres0 = s.A, Metres1 = s.B, Total = t.Distance, Fade = s.Fade, Seed = t.Seed,
            });
        }
    }
}

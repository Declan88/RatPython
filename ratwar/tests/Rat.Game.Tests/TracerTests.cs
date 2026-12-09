using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>Tracers follow shots through ShotEvents, time themselves by style, and stay within their budget.</summary>
[Collection("Engine")]
public class TracerTests
{
    [Fact]
    public void StreakFliesFromTailToHeadThenEnds()
    {
        var streak = (StreakTracer)StreakTracer.StaticClass.Default;
        Assert.True(streak.Segment(0f, 100f, out var s));
        Assert.Equal(0f, s.A);
        Assert.Equal(320f / 60f, s.B, 3);                 // a frame's head start
        Assert.True(streak.Segment(0.3f, 100f, out s));   // head clamped at the impact, tail 9 m behind it
        Assert.Equal(100f, s.B);
        Assert.InRange(s.A, 100f - 9f, 100f);
        Assert.InRange(s.U1, 0f, 1f);
        Assert.False(streak.Segment(1f, 100f, out _));     // the tail has reached the impact
    }

    [Fact]
    public void BeamsFadeOverTheirLifetime()
    {
        var laser = (LaserTracer)LaserTracer.StaticClass.Default;
        var bolt = (LightningTracer)LightningTracer.StaticClass.Default;
        Assert.True(laser.Segment(0f, 30f, out var s));
        Assert.Equal((0f, 30f, 1f), (s.A, s.B, s.Fade));
        Assert.True(laser.Segment(laser.Lifetime / 2, 30f, out s));
        Assert.Equal(0.25f, s.Fade, 3);                    // squared fade
        Assert.False(laser.Segment(laser.Lifetime, 30f, out _));
        Assert.True(bolt.Lifetime < laser.Lifetime);
        Assert.Equal("tracer_lightning.frag", bolt.Beam.FragmentShader);
        Assert.Equal(8f, bolt.Beam.Width);
    }

    [Fact]
    public void EachShotLeavesATracerFromTheMuzzleToTheHit()
    {
        using var m = Match.StartWith(p => p.AddStaticBox(new(0, 1, -20), Quaternion.Identity, new(5, 5, 0.5f)));
        m.Run(1f);
        var tracers = TracerSystem.Of(m.World);
        var rat = m.LocalRat;
        rat.GetActorEyesViewPoint(out var eye, out _);
        var shot = rat.Weapon.Fire(eye, -Vector3.UnitZ);
        Assert.NotNull(shot);
        var t = Assert.Single(tracers.Active);
        Assert.Equal(shot.Muzzle, t.Start);
        Assert.InRange(Vector3.Distance(t.Start, eye), 0.5f, 0.75f);   // off the eye where the gun is
        Assert.InRange((t.Start + t.Direction * t.Distance).Z, -19.6f, -19.4f);   // the wall's face
        Assert.IsType<StreakTracer>(t.Style);

        m.Run(0.2f);                                       // 20 m at 320 m/s is long gone
        Assert.Empty(tracers.Active);
    }

    [Fact]
    public void OldestTracersMakeWayAndPointBlankShotsMakeNone()
    {
        using var m = Match.Start();
        m.Run(0.1f);
        var tracers = TracerSystem.Of(m.World);
        Assert.Null(tracers.Add(Vector3.Zero, new Vector3(0, 0, 0.3f)));
        var first = tracers.Add(Vector3.Zero, new Vector3(0, 0, 50));
        for (int i = 0; i < TracerSystem.MaxTracers; i++) tracers.Add(Vector3.Zero, new Vector3(i, 0, 50));
        Assert.Equal(TracerSystem.MaxTracers, tracers.Active.Count);
        Assert.DoesNotContain(first, tracers.Active);
    }
}

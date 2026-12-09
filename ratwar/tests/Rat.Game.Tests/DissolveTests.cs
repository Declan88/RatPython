using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Rat.Particles;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>Zapped rats dissolve (black, rising, crackling, then gone); a smite adds the lightning strike.</summary>
[Collection("Engine")]
public class DissolveTests(ITestOutputHelper log)
{
    static Match Floor() => Match.StartWith(ps => ps.AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(60, 0.5f, 60)), new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -5));

    static (Match, RatCharacter, ParticleWorld) Kill(Rat.Objects.RatClass damage)
    {
        var m = Floor();
        var bob = m.AddPlayer("Bob");
        m.Run(0.3f);
        var rat = (RatCharacter)bob.Pawn;
        var particles = ParticleWorld.Of(m.World);
        particles.Clear();
        GameplayStatics.ApplyDamage(rat, 500f, new DamageEvent(damage), m.Local, null);
        Assert.True(rat.IsDead);
        return (m, rat, particles);
    }

    [Fact]
    public void AZappedBodyBlackensRisesCracklesAndIsGone()
    {
        var (m, rat, particles) = Kill(ZapDamage.StaticClass);
        using var _ = m;
        var dissolves = Dissolves.Of(m.World);
        Assert.Equal(1, dissolves.Count);
        Assert.False(rat.HiddenInGame);

        var names = new HashSet<string>();
        for (int k = 0; k < 30; k++)
        {
            m.Run(0.02f);
            names.UnionWith(particles.Effects.Select(e => e.Definition.Name));
        }
        var model = rat.PlayerModel;
        log.WriteLine($"about 0.5 s in: dissolve {model.Dissolve:F2}, lift {model.Lift:F2}, {particles.ParticleCount} particles");
        Assert.InRange(model.Dissolve, 0.35f, 0.6f);
        Assert.InRange(model.Lift, 0.15f, 0.28f);   // 0.4 m/s
        Assert.Contains(RatParticles.Dissolve.Spark, names);
        Assert.Contains(RatParticles.Dissolve.Glow, names);
        Assert.Contains(RatParticles.Dissolve.Arc, names);
        Assert.True(particles.ParticleCount > 0);
        Assert.DoesNotContain(RatParticles.Lightning.Bolt, names);
        Assert.Equal(0, Gibs.Of(m.World).LiveCount);

        m.Run(0.8f);
        Assert.True(rat.HiddenInGame);
        Assert.Equal(0, dissolves.Count);
        Assert.Equal(0f, model.Dissolve);
    }

    [Fact]
    public void ASmiteStrikesLightningAndDissolves()
    {
        var (m, rat, particles) = Kill(SmiteDamage.StaticClass);
        using var _ = m;
        var names = particles.Effects.Select(e => e.Definition.Name).ToList();
        foreach (var system in RatParticles.Lightning.Strike) Assert.Contains(system, names);
        Assert.Equal(1, Dissolves.Of(m.World).Count);
        m.Run(0.05f);
        // The bolt falls onto the rat: its lowest trails reach down near the feet.
        var bolt = particles.Effects.First(e => e.Definition.Name == RatParticles.Lightning.Bolt);
        float feet = rat.ActorLocation.Y - rat.CharacterMovement.CurrentHeight * 0.5f, lowest = float.MaxValue;
        for (int i = 0; i < bolt.Count; i++) lowest = MathF.Min(lowest, bolt.Pos[i].Y);
        log.WriteLine($"{bolt.Count} bolt trails, lowest {lowest - feet:F2} m above the feet");
        Assert.InRange(lowest - feet, -1f, 2f);
    }

    [Fact]
    public void ARespawnEndsADissolve()
    {
        var (m, rat, _) = Kill(ZapDamage.StaticClass);
        using var __ = m;
        rat.Destroy();
        m.Run(0.1f);
        Assert.Equal(0, Dissolves.Of(m.World).Count);
    }
}

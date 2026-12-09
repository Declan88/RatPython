using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Rat.Particles;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>Deaths by bullet burst the body into gibs that fly, bleed, land and shrink away; zapped bodies don't.</summary>
[Collection("Engine")]
public class GibTests(ITestOutputHelper log)
{
    static Match Floor() => Match.StartWith(ps => ps.AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(60, 0.5f, 60)), new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -5));

    [Fact]
    public void ABulletDeathBurstsIntoGibsThatLandAndShrinkAway()
    {
        using var m = Floor();
        var bob = m.AddPlayer("Bob");
        m.Run(0.3f);
        var rat = (RatCharacter)bob.Pawn;
        var gibs = Gibs.Of(m.World);
        Assert.NotNull(gibs);
        gibs.Random = new Random(11);   // the same throw every run
        var particles = ParticleWorld.Of(m.World);
        particles.Clear();
        var died = rat.ActorLocation;
        GameplayStatics.ApplyDamage(rat, 500f, new DamageEvent(BulletDamage.StaticClass) { Direction = new Vector3(0, 0, -6) }, m.Local, null);
        Assert.True(rat.IsDead);
        Assert.True(rat.HiddenInGame);
        Assert.Equal(6, gibs.LiveCount);
        var names = particles.Effects.Select(e => e.Definition.Name).ToList();
        Assert.Contains(RatParticles.Blood.Burst, names);
        Assert.Contains(RatParticles.Blood.Spurt, names);

        m.Run(0.3f);
        var flying = gibs.LiveActors.Select(a => a.ActorLocation - died with { Y = 0 }).ToList();
        log.WriteLine("after 0.3 s: " + string.Join(" ", flying.Select(p => $"({p.X:F1},{p.Y:F1},{p.Z:F1})")));
        Assert.True(flying.Average(p => p.Z) < -0.5f, "pushed along the shot");
        Assert.True(flying.Max(p => p.Y) > 1.2f, "thrown up");
        Assert.True(particles.ParticleCount > 0, "bleeding");

        m.Run(3f);
        var landed = gibs.LiveActors.Select(a => a.ActorLocation - died with { Y = 0 }).ToList();
        log.WriteLine("after 3.3 s: " + string.Join(" ", landed.Select(p => $"({p.X:F1},{p.Y:F2},{p.Z:F1})")));
        Assert.All(landed, p => Assert.InRange(p.Y, 0f, 0.6f));
        // And come to rest there (a round piece may still be rolling): most stay put over the next half second.
        m.Run(0.5f);
        var later = gibs.LiveActors.Select(a => a.ActorLocation - died with { Y = 0 }).ToList();
        Assert.True(landed.Zip(later).Count(p => Vector3.Distance(p.First, p.Second) < 0.2f) >= 4, "settled");

        m.Run(2.5f);
        Assert.Equal(0, gibs.LiveCount);
        Assert.All(m.World.GetActors<GibActor>(), a => Assert.True(a.HiddenInGame));
    }

    [Fact]
    public void GibActorsArePooledAndCapped()
    {
        using var m = Floor();
        m.Run(0.2f);
        var gibs = Gibs.Of(m.World);
        for (int i = 0; i < 6; i++) gibs.Spawn(new Vector3(i * 2, 0, 0), sound: false);
        Assert.Equal(gibs.MaxLive, gibs.LiveCount);
        int actors = m.World.GetActors<GibActor>().Count();
        m.Run(7f);
        Assert.Equal(0, gibs.LiveCount);
        gibs.Spawn(Vector3.Zero, sound: false);
        Assert.Equal(actors, m.World.GetActors<GibActor>().Count());   // reused, none new
        foreach (var a in gibs.LiveActors) Assert.Single(a.Mesh.ModelAsset.Parts.Select(p => p.Node).Distinct());
    }

    [Fact]
    public void PooledGibsSurviveTheKillZAndStillShow()
    {
        // The pool's spares are parked far under the map, below the level's KillZ: the world's out-of-world check
        // used to destroy them, and a death then reused dead actors whose meshes stayed under the map (no gibs).
        using var m = Floor();
        var bob = m.AddPlayer("Bob");
        m.Run(0.5f);
        var gibs = Gibs.Of(m.World);
        Assert.Equal(6, gibs.PooledCount);
        Assert.All(m.World.GetActors<GibActor>(), g => Assert.False(g.IsPendingKill));

        var rat = (RatCharacter)bob.Pawn;
        GameplayStatics.ApplyDamage(rat, 500f, new DamageEvent(BulletDamage.StaticClass), m.Local, null);
        Assert.Equal(6, gibs.LiveCount);
        Assert.All(gibs.LiveActors, g =>
        {
            Assert.False(g.IsPendingKill);
            Assert.True(g.Mesh.IsRegistered);   // so its renderers follow it
            Assert.True(Vector3.Distance(g.ActorLocation, rat.ActorLocation) < 3f);
        });

        // A chunk that falls off the map is retired back to the pool, not destroyed.
        m.World.WorldSettings.KillZ = 50f;   // every chunk is now "below the world"
        m.Run(0.5f);
        Assert.Equal(0, gibs.LiveCount);
        Assert.Equal(6, gibs.PooledCount);
        Assert.All(m.World.GetActors<GibActor>(), g => Assert.False(g.IsPendingKill));
    }

    [Fact]
    public void AZappedRatKeepsItsBody()
    {
        using var m = Floor();
        var bob = m.AddPlayer("Bob");
        m.Run(0.3f);
        var rat = (RatCharacter)bob.Pawn;
        GameplayStatics.ApplyDamage(rat, 500f, new DamageEvent(ZapDamage.StaticClass), m.Local, null);
        Assert.True(rat.IsDead);
        Assert.False(rat.HiddenInGame);
        Assert.Equal(0, Gibs.Of(m.World).LiveCount);
    }
}

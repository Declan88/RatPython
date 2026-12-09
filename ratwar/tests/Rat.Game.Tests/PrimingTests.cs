using Rat.Framework;
using Rat.Game;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>Loading in loads everything a first switch or first death would: every carried weapon's first- and
/// third-person models, a weapon given mid-match at once, one body's worth of gib chunks, and the physics code (the
/// first death was the simulation's first step).</summary>
[Collection("Engine")]
public class PrimingTests
{
    [Fact]
    public void EveryCarriedWeaponIsLoadedOnLoadIn()
    {
        using var m = Match.Start();
        var rat = m.LocalRat;
        Assert.Equal(5, rat.Inventory.Count);
        foreach (var weapon in rat.Inventory.Weapons) Assert.True(rat.ViewModel.IsPrimed(weapon), weapon.Name);
        Assert.Equal(5, rat.GetComponents<SkeletalMeshComponent>().Count(c => c.Name.StartsWith("WorldModel_")));
        // Loaded but out of sight: only the one in hand shows (from its first frame).
        m.Run(Match.Dt);
        Assert.Single(rat.GetComponents<SkeletalMeshComponent>(), c => c.Name.StartsWith("WorldModel_") && c.Visible);
    }

    [Fact]
    public void AWeaponGivenMidMatchLoadsAtOnce()
    {
        using var m = Match.Start();
        m.Run(0.2f);
        var inventory = m.LocalRat.Inventory;
        inventory.Remove(inventory.Weapons.First(w => w is PencilWeapon));
        var pencil = inventory.Add(PencilWeapon.StaticClass);
        Assert.True(m.LocalRat.ViewModel.IsPrimed(pencil));
        Assert.NotSame(pencil, inventory.Current);
    }

    [Fact]
    public void ThePhysicsIsWarmedUpOnceAndLeavesNothingBehind()
    {
        Rat.Framework.PhysicsScene.WarmUp();   // done already by any game world; must stay harmless when called again
        using var m = Match.Start();
        var rat = m.LocalRat;
        m.Run(0.5f);
        Assert.True(rat.CharacterMovement.IsGrounded);   // the match's own scene is untouched by the throwaway one
    }

    [Fact]
    public void ABodysGibsArePooledBeforeAnyoneDies()
    {
        using var m = Match.Start();
        var gibs = Gibs.Of(m.World);
        Assert.Equal(6, gibs.PooledCount);
        Assert.Equal(0, gibs.LiveCount);
        Assert.All(m.World.GetActors<GibActor>(), g => Assert.True(g.HiddenInGame));
        Assert.Equal(6, m.World.GetActors<GibActor>().Count());
        Assert.Empty(Rat.Particles.ParticleWorld.Of(m.World).Effects);   // the priming burst's blood is gone too
    }
}

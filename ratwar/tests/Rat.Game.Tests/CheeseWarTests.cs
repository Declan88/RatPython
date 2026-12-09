using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>Cheese War: piles drain into whoever stands in them and shrink, spawns face them, shots hit the wedge
/// while walking meets the proxy, and other modes don't keep them.</summary>
[Collection("Engine")]
public class CheeseWarTests(ITestOutputHelper log)
{
    static readonly Vector3 PileAt = new(0, 0, -10);

    static Match Start(Rat.Objects.RatClass mode = null) =>
        Match.StartMode(mode ?? CheeseWarGameMode.StaticClass, w => w.SpawnActor<CheesePile>(new Transform(PileAt)), new Vector3(0, 0.9f, 0));

    static CheesePile Pile(Match m) => m.World.GetActors<CheesePile>().Single(p => !p.IsPendingKill);

    [Fact]
    public void YouSpawnFacingThePileAndStandingInItFillsYourCheese()
    {
        using var m = Start();
        m.Run(0.2f);
        var mode = Assert.IsType<CheeseWarGameMode>(m.World.AuthGameMode);
        var state = Assert.IsType<CheeseWarGameState>(m.World.GameState);
        var me = Assert.IsType<CheeseWarPlayerState>(m.Local.PlayerState);
        var pile = Pile(m);
        m.LocalRat.GetActorEyesViewPoint(out _, out var view);
        var forward = Vector3.Transform(-Vector3.UnitZ, view);
        Assert.True(Vector3.Dot(Vector3.Normalize(forward with { Y = 0 }), -Vector3.UnitZ) > 0.99f, $"facing {forward}");
        Assert.Equal(-1f, pile.Pile.MorphWeight, 3);

        m.Run(1f);
        Assert.Equal(0f, me.Cheese);   // 10 m away: not in it
        m.LocalRat.ActorLocation = PileAt + new Vector3(4.5f, 0.9f, 0);
        m.Run(2f);
        log.WriteLine($"cheese {me.Cheese:F2}, pile {state.PileValue:F1}, morph {pile.Pile.MorphWeight:F3}, rat at {m.LocalRat.ActorLocation}");
        Assert.InRange(me.Cheese, 5.5f, 6.5f);   // 3 a second
        Assert.Equal(500f - me.Cheese, state.PileValue, 3);
        Assert.InRange(pile.Pile.MorphWeight, -0.98f, -0.97f);
        Assert.Equal([(CheeseWarGameMode.CheeseStat, "Cheese")], mode.StatColumns);
        Assert.Equal(me.Cheese, mode.GetStat(me, CheeseWarGameMode.CheeseStat));
    }

    [Fact]
    public void AnEmptyPileGivesNoMoreAndRoundsStartOver()
    {
        using var m = Start();
        m.Run(0.2f);
        var state = (CheeseWarGameState)m.World.GameState;
        var me = (CheeseWarPlayerState)m.Local.PlayerState;
        state.CheeseTotal = 4f;
        m.LocalRat.ActorLocation = PileAt + new Vector3(4.5f, 0.9f, 0);
        m.Run(3f);
        Assert.Equal(4f, me.Cheese, 3);
        Assert.Equal(0f, state.PileValue);
        Assert.Equal(1f, Pile(m).Pile.MorphWeight, 3);   // empty
        m.Mode.RestartRound();
        Assert.Equal(0f, me.Cheese);
    }

    [Fact]
    public void ShotsHitTheWedgeAndWalkingMeetsTheProxy()
    {
        using var m = Start();
        m.Run(0.2f);
        var pile = Pile(m);
        var physics = PhysicsScene.Of(m.World);
        var from = new Vector3(0, 0.3f, -2);   // clear of the rat at the start
        var to = PileAt + new Vector3(0, 0.3f, 0);
        Assert.True(physics.LineTrace(from, to, out var shot, RatCollision.WeaponTrace), "a shot hits the pile");
        Assert.Same(pile.Pile, shot.Component);
        Assert.True(physics.LineTrace(from, to, out var walk, CollisionChannels.Movement), "walking meets the pile");
        Assert.Same(pile.Proxy, walk.Component);
        log.WriteLine($"shot stops {Vector3.Distance(from, shot.Position):F2} m out, walking {Vector3.Distance(from, walk.Position):F2} m");
    }

    [Fact]
    public void OtherModesDontKeepPiles()
    {
        using var m = Start(DeathmatchGameMode.StaticClass);
        m.Run(0.1f);
        Assert.DoesNotContain(m.World.GetActors<CheesePile>(), p => !p.IsPendingKill);
        Assert.Empty(m.Mode.StatColumns);
    }
}

using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>Health, death, scoring and respawning under the Deathmatch rules (physics only, no GPU).</summary>
[Collection("Engine")]
public class GameModeTests(ITestOutputHelper log)
{
    static float Shoot(Pawn victim, float amount, Controller by) =>
        GameplayStatics.ApplyDamage(victim, amount, new DamageEvent(BulletDamage.StaticClass), by, by?.Pawn);

    [Fact]
    public void DamageKillsAndTheModeRespawns()
    {
        using var m = Match.Start();
        Assert.IsType<DeathmatchGameMode>(m.World.AuthGameMode);
        Assert.Equal(MatchState.InProgress, m.Mode.MatchState);
        m.Run(0.5f);
        var rat = m.LocalRat;
        Assert.Equal(100f, rat.Health);

        Assert.Equal(60f, Shoot(rat, 60, null));
        Assert.Equal(40f, rat.Health);
        Assert.False(rat.IsDead);
        Assert.False(rat.IsLowHealth);
        rat.Heal(500);
        Assert.Equal(100f, rat.Health);

        Assert.Equal(100f, Shoot(rat, 250, null));   // only what it had
        Assert.True(rat.IsDead);
        Assert.Equal(0f, Shoot(rat, 10, null));     // the dead take no more
        var ps = (RatPlayerState)m.Local.PlayerState;
        Assert.Equal(1, ps.Deaths);
        Assert.Equal(0, ps.Kills);
        Assert.Single(m.Kills);
        Assert.True(m.Kills[0].IsSuicide);
        Assert.Same(rat, m.Local.Pawn);              // still watching the body

        // The view sinks and pulls back behind the body.
        rat.GetActorEyesViewPoint(out var eye0, out _);
        m.Run(1f);
        rat.GetActorEyesViewPoint(out var eye1, out _);
        Assert.True(rat.ThirdPerson);
        Assert.NotEqual(eye0, eye1);

        m.Run(2.5f);                                 // past the 3 s respawn delay
        var fresh = Assert.IsType<RatCharacter>(m.Local.Pawn);
        Assert.NotSame(rat, fresh);
        Assert.True(rat.IsPendingKill);
        Assert.False(fresh.IsDead);
        Assert.Equal(100f, fresh.Health);
        Assert.False(fresh.ThirdPerson);
    }

    [Fact]
    public void KillsAreCreditedAndStandingsSorted()
    {
        using var m = Match.Start(new(0, 0.9f, 0), new(10, 0.9f, 0), new(-10, 0.9f, 0));
        var bob = m.AddPlayer("Bob");
        m.Run(0.5f);
        Assert.IsType<RatCharacter>(bob.Pawn);

        Shoot(m.LocalRat, 100, bob);
        var bobState = (RatPlayerState)bob.PlayerState;
        Assert.Equal(1, bobState.Kills);
        Assert.Equal("Bob", m.Kills[0].KillerName);
        Assert.False(m.Kills[0].IsSuicide);
        Assert.Same(bobState, m.State.Standings()[0]);

        m.Run(3.5f);
        Shoot(bob.Pawn, 100, m.Local);
        Shoot(bob.Pawn, 100, m.Local);                // already dead: no double kill
        var localState = (RatPlayerState)m.Local.PlayerState;
        Assert.Equal(1, localState.Kills);
        Assert.Equal(1, bobState.Deaths);
        Assert.Equal(2, m.Kills.Count);
    }

    [Fact]
    public void FallingOutOfTheWorldIsADeath()
    {
        using var m = Match.Start();
        m.Run(0.5f);
        var rat = m.LocalRat;
        rat.ActorLocation = new Vector3(0, -30, 0);
        m.Run(0.1f);
        Assert.True(rat.IsDead);
        Assert.Equal(1, ((RatPlayerState)m.Local.PlayerState).Deaths);
        Assert.True(m.Kills[0].DamageType is OutOfWorldDamage);
        m.Run(3.5f);
        Assert.False(m.LocalRat.IsDead);
        Assert.True(m.LocalRat.ActorLocation.Y > -1f);
    }

    [Fact]
    public void KillLimitEndsTheRoundAndANewOneStarts()
    {
        using var m = Match.Start(new(0, 0.9f, 0), new(10, 0.9f, 0));
        m.Mode.KillLimit = 2;
        m.Mode.PostMatchDuration = 1f;
        var bob = m.AddPlayer("Bob");
        m.Run(0.5f);
        Shoot(m.LocalRat, 100, bob);
        m.Run(3.5f);
        Assert.Equal(MatchState.InProgress, m.Mode.MatchState);
        Shoot(m.LocalRat, 100, bob);
        Assert.Equal(MatchState.WaitingPostMatch, m.Mode.MatchState);
        m.Run(4f);                                  // no respawn while the round is over...
        Assert.Equal(MatchState.InProgress, m.Mode.MatchState);   // ...then a fresh one
        Assert.Equal(0, ((RatPlayerState)bob.PlayerState).Kills);
        Assert.False(m.LocalRat.IsDead);
        Assert.IsType<RatCharacter>(bob.Pawn);
    }

    [Fact]
    public void RoundClockEndsTheRound()
    {
        using var m = Match.Start();
        Assert.InRange(m.State.RoundRemaining ?? 0, 14 * 60, 15 * 60);
        m.State.RoundEndsAt = m.World.TimeSeconds + 0.5;
        m.Run(0.8f);
        Assert.Equal(MatchState.WaitingPostMatch, m.Mode.MatchState);
    }

    [Fact]
    public void RespawnsAwayFromOtherPlayers()
    {
        // Bob stands on the first start; respawns pick from the best third, which here is only the far start.
        using var m = Match.Start(new(0, 0.9f, 0), new(4, 0.9f, 0), new(40, 0.9f, 0));
        var bob = m.AddPlayer("Bob");
        m.Run(0.2f);
        bob.Pawn.ActorLocation = new Vector3(0, 0.9f, 0);
        for (int i = 0; i < 5; i++)
        {
            Shoot(m.LocalRat, 100, bob);
            m.Run(3.5f);
            log.WriteLine($"respawned at {m.LocalRat.ActorLocation}");
            Assert.InRange(m.LocalRat.ActorLocation.X, 39f, 41f);
        }
    }
}

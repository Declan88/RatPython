using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>The slash commands and the test dummy: /adddummy puts a rat down that dies like one (scoring nothing)
/// and gets back up; /kill and /smite reach you, the dummy and others; /give hands out weapons.</summary>
[Collection("Engine")]
public class ChatCommandTests(ITestOutputHelper log)
{
    static string Run(Match m, string line)
    {
        var reply = ChatCommands.Run(m.Local, line);
        return reply;
    }

    [Fact]
    public void TheRegistryListsAndCompletes()
    {
        Assert.Equal(["adddummy", "give", "kill", "smite"], ChatCommands.All.Select(c => c.Name));
        Assert.Equal("/kill [player]", ChatCommands.Find("KILL").Usage);
        var weapons = ChatCommands.WeaponIds();
        log.WriteLine(string.Join(", ", weapons.Keys.Order()));
        Assert.Equal(["corroder", "farm_sweeper", "gouda_gun", "pencil", "usp"], weapons.Keys.Order());
        using var m = Match.Start();
        Assert.StartsWith("Unknown command: /dance", Run(m, "/dance"));
        Assert.StartsWith("Type a command", Run(m, "/"));
    }

    [Fact]
    public void TheDummyStandsInFrontDiesForNothingAndGetsBackUp()
    {
        using var m = Match.Start();
        m.Run(0.2f);
        Assert.Equal("Test dummy spawned.", Run(m, "/adddummy"));
        var dummy = TestDummyController.Find(m.World);
        var body = Assert.IsType<RatCharacter>(dummy.Pawn);
        var me = m.LocalRat;
        m.Run(0.3f);
        log.WriteLine($"me at {me.ActorLocation}, dummy at {body.ActorLocation}");
        Assert.InRange(Vector3.Distance(me.ActorLocation, body.ActorLocation), 2.5f, 3.5f);
        Assert.True(body.CharacterMovement.IsGrounded);
        Assert.Contains(TestDummyController.DummyName, ChatCommands.Find("kill").Completions(new ChatCommandContext(m.Local)));

        // Shot to death like anyone: gibs, a kill feed line, no score.
        GameplayStatics.ApplyDamage(body, 60f, new DamageEvent(BulletDamage.StaticClass), m.Local, null);
        Assert.False(body.IsDead);
        GameplayStatics.ApplyDamage(body, 60f, new DamageEvent(BulletDamage.StaticClass), m.Local, null);
        Assert.True(body.IsDead);
        Assert.Equal(6, Gibs.Of(m.World).LiveCount);
        var kill = Assert.Single(m.Kills);
        Assert.Equal(TestDummyController.DummyName, kill.VictimName);
        Assert.Equal(0, ((RatPlayerState)m.Local.PlayerState).Kills);
        Assert.Equal(1, dummy.Deaths);

        m.Run(dummy.RespawnDelay + 0.1f);
        var again = Assert.IsType<RatCharacter>(dummy.Pawn);
        Assert.NotSame(body, again);
        Assert.False(again.IsDead);
        Assert.InRange(Vector3.Distance(again.ActorLocation, body.ActorLocation), 0f, 0.3f);

        // A second /adddummy replaces it.
        Run(m, "/adddummy");
        m.Run(0.1f);
        Assert.Single(m.World.GetActors<TestDummyController>(), d => !d.IsPendingKill);
    }

    [Fact]
    public void KillAndSmiteReachYouTheDummyAndOthers()
    {
        using var m = Match.Start(new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -8));
        var bob = m.AddPlayer("Bob");
        m.Run(0.3f);
        Run(m, "/adddummy");
        Assert.Equal("Test dummy killed.", Run(m, "/smite dummy"));
        Assert.Equal("The test dummy is already down.", Run(m, "/kill test dummy"));
        Assert.Equal(1, Dissolves.Of(m.World).Count);   // smitten: it dissolves

        Assert.Equal("Killed Bob.", Run(m, "/kill bob"));
        Assert.True(((RatCharacter)bob.Pawn).IsDead);
        Assert.Equal("Bob is already dead.", Run(m, "/kill Bob"));
        Assert.Equal("No connected player named 'nobody'.", Run(m, "/kill nobody"));

        Assert.Equal("You died.", Run(m, "/kill"));
        Assert.True(m.LocalRat.IsDead);
        Assert.Equal("You're already dead.", Run(m, "/smite me"));
        var mine = m.Kills.Last();
        Assert.True(mine.IsSuicide);   // nobody gets the credit
    }

    [Fact]
    public void GiveHandsOutWeapons()
    {
        using var m = Match.Start();
        m.Run(0.2f);
        var inventory = m.LocalRat.Inventory;
        var usp = inventory.Weapons.First(w => w is UspWeapon);
        inventory.Remove(usp);
        Assert.Equal("Gave USP.", Run(m, "/give usp"), ignoreCase: true);
        Assert.Contains(inventory.Weapons, w => w is UspWeapon);
        Assert.Equal("You already have that (or the inventory is full).", Run(m, "/give usp"));
        Assert.StartsWith("No weapon 'bazooka'", Run(m, "/give bazooka"));
        Assert.StartsWith("Usage: /give <weapon>", Run(m, "/give"));
    }
}

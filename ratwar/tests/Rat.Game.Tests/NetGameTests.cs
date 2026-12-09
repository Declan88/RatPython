using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Rat.Net;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>A RatWar host and one client over the loopback network: a Deathmatch on a flat floor, ticked in step.</summary>
sealed class NetMatch
{
    public const float Dt = 1f / 60f;
    public readonly LoopbackNetwork Network = new();
    public readonly RatGameInstance HostGame, ClientGame;
    public readonly World Host, Client;
    public readonly List<string> ClientErrors = new();

    /// <param name="hostOnly">Adds to the host's world only (a wall the client doesn't have).</param>
    public NetMatch(Action<World> hostOnly = null)
    {
        HostGame = MakeGame(1, "Host");
        Host = MakeWorld(HostGame);
        hostOnly?.Invoke(Host);
        HostGame.StartWorld(Host, NetMode.ListenServer);
        ClientGame = MakeGame(2, "Guest");
        ClientGame.NetHost = 1;
        Client = MakeWorld(ClientGame);
        ClientGame.StartWorld(Client, NetMode.Client);
        Client.NetDriver.Disconnected += ClientErrors.Add;
    }

    RatGameInstance MakeGame(ulong id, string name)
    {
        var game = new RatGameInstance();
        game.Init();
        game.LocalPlayers[0].Nickname = name;
        game.NetTransport = Network.Join(id);
        return game;
    }

    static World MakeWorld(GameInstance game)
    {
        var w = World.CreateEmpty(WorldType.Game, game, "netmap");
        PhysicsScene.Of(w).AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(100, 0.5f, 100));
        w.SpawnActor<PlayerStart>(new Transform(new Vector3(0, 0.9f, 0)), new SpawnParameters { Name = "Start" });
        w.SpawnActor<PlayerStart>(new Transform(new Vector3(0, 0.9f, -5)), new SpawnParameters { Name = "Start2" });
        w.WorldSettings.KillZ = -20;
        return w;
    }

    public void Run(float seconds)
    {
        for (int i = 0, n = (int)MathF.Round(seconds / Dt); i < n; i++)
        {
            Host.Tick(Dt);
            Client.Tick(Dt);
        }
    }

    public RatPlayerController HostPlayer => (RatPlayerController)HostGame.LocalPlayers[0].PlayerController;
    public RatPlayerController ClientPlayer => (RatPlayerController)ClientGame.LocalPlayers[0].PlayerController;
    /// <summary>The client's player as the host has it.</summary>
    public RatPlayerController Remote => (RatPlayerController)Host.PlayerControllers.First(pc => !pc.IsLocalController);
    public RatCharacter HostRat => (RatCharacter)HostPlayer.Pawn;
    public RatCharacter ClientRat => (RatCharacter)ClientPlayer.Pawn;
    public RatGameState HostState => (RatGameState)Host.GameState;
    public RatGameState ClientState => (RatGameState)Client.GameState;

    /// <summary>The client's copy of a host actor.</summary>
    public T OnClient<T>(T hostActor) where T : Actor => (T)Client.NetDriver.Resolve(hostActor.NetGuid);

    /// <summary>The client's rat at the origin facing -Z (down the line to the host's, 5 m away, facing back), both
    /// sides agreeing on where everyone is, weapons drawn.</summary>
    public void Duel()
    {
        Run(0.5f);
        ClientRat.ActorLocation = new Vector3(0, RatCharacter.Height / 2, 0);
        ClientPlayer.ControlRotation = Rotator.Zero;
        HostRat.ActorLocation = new Vector3(0, RatCharacter.Height / 2, -5);
        HostPlayer.ControlRotation = new Rotator(0, 180, 0);
        Run(1.2f);
    }

    /// <summary>The client's rat fires at <paramref name="target"/>.</summary>
    public Shot ClientFiresAt(Vector3 target)
    {
        ClientRat.GetActorEyesViewPoint(out var eye, out _);
        return ClientRat.Weapon.Fire(eye, Vector3.Normalize(target - eye));
    }
}

/// <summary>RatWar played online: the client's own rat, shots as host-checked claims, deaths and the kill feed, chat
/// and commands through the host, and what each player picks (weapon, look) shown to the others.</summary>
[Collection("Engine")]
public class NetGameTests
{
    [Fact]
    public void AClientGetsItsRatWithTheLoadoutAndTheHud()
    {
        var m = new NetMatch();
        m.Run(0.5f);
        Assert.Empty(m.ClientErrors);
        var rat = m.ClientRat;
        Assert.NotNull(rat);
        Assert.Equal(NetRole.AutonomousProxy, rat.Role);
        Assert.IsType<RatHUD>(m.ClientPlayer.MyHUD);
        Assert.Equal(5, rat.Inventory.Count);
        Assert.IsType<UspWeapon>(rat.Weapon);
        Assert.True(rat.Weapon.IsEquipped);
        Assert.Equal(rat.MaxHealth, rat.Health);
        // Everyone else's rat, and its gun, on the client too.
        var hostRat = m.OnClient(m.HostRat);
        Assert.Equal(5, hostRat.Inventory.Count);
        Assert.True(hostRat.Weapon.IsEquipped);
        // The scoreboard's columns come from the mode's class (clients have no game mode).
        Assert.IsType<DeathmatchGameMode>(m.ClientState.GameModeDefaults);
    }

    [Fact]
    public void AClientsShotIsCheckedAndAppliedByTheHost()
    {
        var m = new NetMatch();
        m.Duel();
        var predicted = new List<ShotHit>();
        ShotEvents.Of(m.Client).Hit += predicted.Add;
        var seenOnHost = new List<Shot>();
        ShotEvents.Of(m.Host).ShotFired += seenOnHost.Add;
        float before = m.HostRat.Health;

        var shot = m.ClientFiresAt(new Vector3(0, 0.7f, -5));
        Assert.Same(m.OnClient(m.HostRat), shot.Pellets[0].Victim);
        Assert.Single(predicted);   // the hitmarker doesn't wait for the host
        Assert.Equal(before, m.OnClient(m.HostRat).Health);   // ...but the damage does
        m.Run(0.2f);

        Assert.True(m.HostRat.Health < before);
        Assert.Equal(m.HostRat.Health, m.OnClient(m.HostRat).Health);
        Assert.Single(seenOnHost);   // the host saw and heard it
        Assert.Same(m.HostRat, seenOnHost[0].Pellets[0].Victim);
    }

    [Fact]
    public void AShotThroughAWallTheHostHasDoesNoDamage()
    {
        // The client's world is missing the wall between them (as if the claim were forged).
        var m = new NetMatch(host => PhysicsScene.Of(host).AddStaticBox(new(0, 1, -2.5f), Quaternion.Identity, new(3, 2, 0.2f)));
        m.Duel();
        float before = m.HostRat.Health;
        var shot = m.ClientFiresAt(new Vector3(0, 0.7f, -5));
        Assert.NotNull(shot.Pellets[0].Victim);
        m.Run(0.2f);
        Assert.Equal(before, m.HostRat.Health);
    }

    [Fact]
    public void TheHostsShotHurtsTheClientWhoSeesWhereItCameFrom()
    {
        var m = new NetMatch();
        m.Duel();
        var damaged = new List<(float Amount, Vector3? Source)>();
        m.ClientRat.Damaged += (_, amount, source) => damaged.Add((amount, source));
        var seenOnClient = new List<Shot>();
        ShotEvents.Of(m.Client).ShotFired += seenOnClient.Add;

        m.HostRat.GetActorEyesViewPoint(out var eye, out _);
        var target = new Vector3(0, 0.7f, 0);
        m.HostRat.Weapon.Fire(eye, Vector3.Normalize(target - eye));
        m.Run(0.2f);

        Assert.True(m.ClientRat.Health < m.ClientRat.MaxHealth);
        var (amount, source) = Assert.Single(damaged);
        Assert.Equal(m.ClientRat.MaxHealth - m.ClientRat.Health, amount, 3);
        Assert.NotNull(source);
        Assert.True(source.Value.Z < -4);   // from the host's side
        Assert.Single(seenOnClient);   // its tracer and sound
        Assert.Same(m.OnClient(m.HostRat).Weapon, seenOnClient[0].Weapon);
    }

    [Fact]
    public void AKillReachesTheClientsKillFeedAndTheBodyDies()
    {
        var m = new NetMatch();
        m.Duel();
        var feed = new List<KillInfo>();
        m.ClientState.KillOccurred += feed.Add;
        for (int i = 0; i < 20 && !m.HostRat.IsDead; i++)
        {
            m.ClientFiresAt(new Vector3(0, 0.7f, -5));
            m.Run(0.5f);
        }
        Assert.True(m.HostRat.IsDead);
        m.Run(0.1f);
        var hostBody = m.OnClient(m.HostRat);
        Assert.True(hostBody is null or { IsDead: true });
        var kill = Assert.Single(feed);
        Assert.Equal(("Guest", "Host"), (kill.KillerName, kill.VictimName));
        Assert.Same(m.ClientPlayer.PlayerState, kill.Killer);
        Assert.Equal(1, ((RatPlayerState)m.ClientPlayer.PlayerState).Kills);

        // The respawn comes over too.
        m.Run(m.HostGame.World.AuthGameMode is RatGameMode mode ? mode.RespawnDelay + 0.5f : 3.5f);
        Assert.False(m.HostRat.IsDead);
        Assert.False(m.OnClient(m.HostRat).IsDead);
    }

    [Fact]
    public void ChatGoesThroughTheHostWithJoinLines()
    {
        var m = new NetMatch();
        var onHost = new List<ChatLine>();
        m.HostState.ChatReceived += onHost.Add;
        m.Run(0.5f);
        Assert.Contains(onHost, l => l.IsSystem && l.Text == "Guest joined the game");

        var onClient = new List<ChatLine>();
        m.ClientState.ChatReceived += onClient.Add;
        m.ClientPlayer.Say("squeak");
        m.HostPlayer.Say("hello");
        m.Run(0.2f);
        // In the order the host heard them (its own at once), the same for everyone.
        Assert.Equal(["Host: hello", "Guest: squeak"], onHost.Where(l => !l.IsSystem).Select(l => $"{l.Sender}: {l.Text}"));
        Assert.Equal(["Host: hello", "Guest: squeak"], onClient.Select(l => $"{l.Sender}: {l.Text}"));
        Assert.Same(m.ClientPlayer.PlayerState, onClient[1].From);
    }

    [Fact]
    public void CommandsRunOnTheHostForAdminsOnly()
    {
        var m = new NetMatch();
        m.Run(0.5f);
        var replies = new List<string>();
        m.ClientPlayer.CommandReplied += replies.Add;
        Assert.True(ChatCommands.IsAdmin(m.HostPlayer));
        Assert.False(ChatCommands.IsAdmin(m.ClientPlayer));

        Assert.Null(m.ClientPlayer.RunCommand("/adddummy"));   // the answer comes from the host
        m.Run(0.2f);
        Assert.Equal(["Only an admin can use commands."], replies);

        m.Remote.PlayerState.UniqueId = ChatCommands.AdminSteamId;   // the admin's Steam account
        m.Run(0.2f);
        Assert.True(ChatCommands.IsAdmin(m.ClientPlayer));
        m.ClientPlayer.RunCommand("/adddummy");
        m.Run(0.3f);
        Assert.Equal("Test dummy spawned.", replies[^1]);
        var dummy = Assert.Single(m.Client.GetActors<RatCharacter>(), r => r.NameTag.Length > 0);
        Assert.Equal(TestDummyController.DummyName, NameTags.NameOf(dummy));
    }

    [Fact]
    public void WeaponSwitchesAndLooksShowOnTheOtherSide()
    {
        var m = new NetMatch();
        m.Run(0.5f);
        m.ClientRat.SelectWeapon(2);
        Assert.Equal(2, m.ClientRat.Inventory.CurrentIndex);   // at once here
        ((RatPlayerState)m.ClientPlayer.PlayerState).SetLook("tophat", new Vector3(10, 20, 30));
        m.HostRat.SelectWeapon(1);
        m.Run(0.3f);

        var ours = (RatCharacter)m.Remote.Pawn;
        Assert.Equal(2, ours.Inventory.CurrentIndex);
        Assert.True(ours.Weapon.IsEquipped);
        Assert.Equal(1, m.OnClient(m.HostRat).Inventory.CurrentIndex);
        Assert.Equal(2, m.ClientRat.Inventory.CurrentIndex);   // the host's state didn't undo our pick
        var look = (RatPlayerState)m.Remote.PlayerState;
        Assert.Equal(("tophat", (Vector3?)new Vector3(10, 20, 30)), (look.Hat, look.Fur));
    }

    [Fact]
    public void LeavingTellsTheHostsChat()
    {
        var m = new NetMatch();
        m.Run(0.5f);
        var onHost = new List<ChatLine>();
        m.HostState.ChatReceived += onHost.Add;
        m.Client.NetDriver.Shutdown(sendGoodbye: true);
        m.Run(0.3f);
        Assert.Contains(onHost, l => l.IsSystem && l.Text == "Guest left the game");
        Assert.Single(m.Host.GetActors<RatCharacter>());
    }
}

using System.Numerics;
using Rat.Framework;
using Rat.Net;
using Rat.Objects;
using Xunit;

namespace Rat.Engine.Tests;

public partial class NetTestActor : Actor
{
    [Property(Replicated = true, Transient = true)] public int Score;
    [Property(Replicated = true, Transient = true)] public string Label = "";
    /// <summary>Custom replicated state: a reference to another actor.</summary>
    public Actor Buddy;
    public readonly List<string> Heard = new();

    public NetTestActor()
    {
        Replicates = true;
    }

    public override void NetSerializeState(NetWriter w)
    {
        base.NetSerializeState(w);
        w.WriteActor(Buddy);
    }

    public override void NetReceiveState(NetReader r)
    {
        base.NetReceiveState(r);
        if (r.TryReadActor(out var buddy)) Buddy = buddy;
    }

    public override void OnRep(string property) => Heard.Add($"rep:{property}");

    static readonly Rpc<NetTestActor, string> ShoutRpc = new("Shout", RpcKind.Multicast, (a, s) => a.Heard.Add($"shout:{s}"));
    static readonly Rpc<NetTestActor, int> AddRpc = new("Add", RpcKind.Server, (a, n) => a.Score += n);
    static readonly Rpc<NetTestActor, string, Vector3> TellRpc = new("Tell", RpcKind.Client, (a, s, v) => a.Heard.Add($"tell:{s}:{v.Y}"));

    public void Shout(string s) => ShoutRpc.Call(this, s);
    public void ServerAdd(int n) => AddRpc.Call(this, n);
    public void Tell(string s, Vector3 v) => TellRpc.Call(this, s, v);
}

/// <summary>Players walk as plain characters.</summary>
public partial class NetTestGameMode : GameMode
{
    public NetTestGameMode()
    {
        DefaultPawnClass = Character.StaticClass;
    }
}

public partial class NetTestGameInstance : GameInstance
{
    public string Version = "1";
    public override string NetVersion => Version;
}

/// <summary>A host and a client in one process over a <see cref="LoopbackNetwork"/>, each with its own game instance
/// and copy of the same little level (a floor and a player start).</summary>
sealed class NetRig
{
    public const float Dt = 1f / 60f;
    public readonly LoopbackNetwork Network = new();
    public GameInstance HostGame, ClientGame;
    public World Host, Client;
    public readonly List<string> ClientErrors = new();

    public NetRig(string clientVersion = "1")
    {
        HostGame = MakeGame("1", 1);
        Host = MakeWorld(HostGame);
        HostGame.StartWorld(Host, NetMode.ListenServer);
        ClientGame = MakeGame(clientVersion, 2);
        ClientGame.NetHost = 1;
        Client = MakeWorld(ClientGame);
        ClientGame.StartWorld(Client, NetMode.Client);
        Client.NetDriver.Disconnected += ClientErrors.Add;
    }

    GameInstance MakeGame(string version, ulong id)
    {
        var game = new NetTestGameInstance { Version = version, DefaultGameMode = NetTestGameMode.StaticClass };
        game.Init();
        game.LocalPlayers[0].Nickname = id == 1 ? "Host" : "Guest";
        game.NetTransport = Network.Join(id);
        return game;
    }

    static World MakeWorld(GameInstance game)
    {
        var w = World.CreateEmpty(WorldType.Game, game, "netmap");
        PhysicsScene.Of(w).AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(50, 0.5f, 50));
        w.SpawnActor<PlayerStart>(new Transform(new Vector3(0, 1, 0)), new SpawnParameters { Name = "Start" });
        w.SpawnActor<PlayerStart>(new Transform(new Vector3(10, 1, 0)), new SpawnParameters { Name = "Start2" });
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

    public PlayerController HostPlayer => HostGame.LocalPlayers[0].PlayerController;
    public PlayerController ClientPlayer => ClientGame.LocalPlayers[0].PlayerController;
    /// <summary>The client's player as the host has it.</summary>
    public PlayerController RemotePlayer => Host.PlayerControllers.First(pc => !pc.IsLocalController);

    /// <summary>The client's copy of a host actor.</summary>
    public T OnClient<T>(T hostActor) where T : Actor => (T)Client.NetDriver.Resolve(hostActor.NetGuid);
}

public class NetTests
{
    [Fact]
    public void AClientJoinsWithItsOwnControllerPawnAndHud()
    {
        var rig = new NetRig();
        rig.Run(0.5f);
        Assert.True(rig.Client.NetDriver.IsConnected);
        var pc = rig.ClientPlayer;
        Assert.NotNull(pc);
        Assert.True(pc.IsLocalController);
        Assert.Equal(NetRole.AutonomousProxy, pc.Role);
        Assert.NotNull(pc.MyHUD);   // sent by the host's login (a client RPC)
        Assert.NotNull(pc.PlayerCameraManager);
        Assert.Equal("Guest", pc.PlayerState.PlayerName);
        Assert.IsType<Character>(pc.Pawn);
        Assert.Equal(NetRole.AutonomousProxy, pc.Pawn.Role);
        Assert.Same(pc, pc.Pawn.Controller);
        Assert.True(pc.Pawn.IsLocallyControlled);

        // Both players' states are on both scoreboards; only our own controller came over.
        Assert.NotNull(rig.Client.GameState);
        Assert.Equal(["Guest", "Host"], rig.Client.GameState.PlayerArray.Select(p => p.PlayerName).Order());
        Assert.Equal(2, rig.Host.GameState.PlayerArray.Count);
        Assert.Single(rig.Client.GetActors<PlayerController>());
        Assert.Equal(2, rig.Client.GetActors<Character>().Count());
        var hostsPawnThere = rig.OnClient(rig.HostPlayer.Pawn);
        Assert.Equal(NetRole.SimulatedProxy, hostsPawnThere.Role);
        Assert.Equal("Host", hostsPawnThere.PlayerState.PlayerName);
        Assert.Null(rig.Client.AuthGameMode);
    }

    [Fact]
    public void PropertiesAndReferencesReplicateAndChangesNotify()
    {
        var rig = new NetRig();
        rig.Run(0.2f);
        var buddy = rig.Host.SpawnActor<NetTestActor>(Vector3.Zero);
        var a = rig.Host.SpawnActor<NetTestActor>(new Vector3(3, 2, 1));
        a.Score = 5;
        a.Label = "cheese";
        a.Buddy = buddy;
        rig.Run(0.1f);
        var copy = rig.OnClient(a);
        Assert.NotNull(copy);
        Assert.Equal((5, "cheese"), (copy.Score, copy.Label));
        Assert.Same(rig.OnClient(buddy), copy.Buddy);
        Assert.Equal(new Vector3(3, 2, 1), copy.ActorLocation);
        Assert.Empty(copy.Heard);   // arrival values aren't changes

        a.Score = 6;
        rig.Run(0.1f);
        Assert.Equal(6, copy.Score);
        Assert.Equal(["rep:Score"], copy.Heard);

        a.Destroy();
        rig.Run(0.1f);
        Assert.True(copy.IsPendingKill);
        Assert.Null(rig.OnClient(a));
    }

    [Fact]
    public void RpcsRunWhereTheirKindSays()
    {
        var rig = new NetRig();
        rig.Run(0.3f);
        var mine = rig.Host.SpawnActor<NetTestActor>(Vector3.Zero, new SpawnParameters { Owner = rig.RemotePlayer });
        var theirs = rig.Host.SpawnActor<NetTestActor>(Vector3.Zero);
        rig.Run(0.1f);
        var myCopy = rig.OnClient(mine);
        var theirCopy = rig.OnClient(theirs);
        Assert.Equal(NetRole.AutonomousProxy, myCopy.Role);
        Assert.Equal(NetRole.SimulatedProxy, theirCopy.Role);

        theirs.Shout("hi");   // multicast: here and there
        Assert.Equal(["shout:hi"], theirs.Heard);
        rig.Run(0.05f);
        Assert.Equal(["shout:hi"], theirCopy.Heard);

        myCopy.ServerAdd(3);   // a server call on an actor the client owns
        theirCopy.ServerAdd(100);   // ...and on one it doesn't: dropped
        rig.Run(0.1f);
        Assert.Equal(3, mine.Score);
        Assert.Equal(0, theirs.Score);
        Assert.Equal(3, myCopy.Score);   // back by replication

        mine.Tell("you", new Vector3(0, 7, 0));   // a client call: runs on its owner only
        rig.Run(0.05f);
        Assert.Contains("tell:you:7", myCopy.Heard);
        Assert.DoesNotContain(myCopy.Heard, h => h.StartsWith("shout"));
        Assert.Empty(mine.Heard);
        theirs.Tell("host", Vector3.Zero);   // owned by the host: runs here
        Assert.Contains("tell:host:0", theirs.Heard);
    }

    [Fact]
    public void MovementTravelsBothWaysAndIsSmoothedEvenWithLoss()
    {
        var rig = new NetRig();
        rig.Network.UnreliableLoss = 0.3f;
        rig.Run(0.5f);
        var guest = (Character)rig.ClientPlayer.Pawn;
        var guestOnHost = (Character)rig.RemotePlayer.Pawn;
        var host = (Character)rig.HostPlayer.Pawn;
        var hostOnClient = rig.OnClient(host);
        int jumpsSeen = 0;
        hostOnClient.CharacterMovement.Jumped += _ => jumpsSeen++;

        rig.ClientPlayer.ControlRotation = new Rotator(20, 90, 0);
        for (int i = 0; i < 60; i++)
        {
            guest.AddMovementInput(Vector3.UnitX);
            host.AddMovementInput(-Vector3.UnitZ);
            rig.Run(NetRig.Dt);
        }
        host.Jump();
        rig.Run(0.1f);
        host.StopJumping();
        rig.Run(2f);   // landed, stopped and settled

        Assert.True(guest.ActorLocation.X > 2f, $"{guest.ActorLocation}");
        Assert.True(Vector3.Distance(guest.ActorLocation, guestOnHost.ActorLocation) < 0.05f, $"{guest.ActorLocation} vs {guestOnHost.ActorLocation}");
        Assert.Equal(90f, Rotator.FromQuaternion(guestOnHost.ActorRotation).Yaw, 1);
        Assert.Equal(20f, rig.RemotePlayer.ControlRotation.Pitch, 1);   // the host's copy aims where the client looks
        Assert.True(Vector3.Distance(host.ActorLocation, hostOnClient.ActorLocation) < 0.05f, $"{host.ActorLocation} vs {hostOnClient.ActorLocation}");
        Assert.Equal(1, jumpsSeen);
        Assert.True(hostOnClient.CharacterMovement.IsNetProxy);
        Assert.False(guest.CharacterMovement.IsNetProxy);
    }

    [Fact]
    public void AnotherVersionIsRefused()
    {
        var rig = new NetRig(clientVersion: "2");
        rig.Run(0.3f);
        Assert.False(rig.Client.NetDriver.IsConnected);
        Assert.Single(rig.ClientErrors);
        Assert.Contains("version 1", rig.ClientErrors[0]);
        Assert.Single(rig.Host.GameState.PlayerArray);
    }

    [Fact]
    public void LeavingOrGoingSilentLogsThePlayerOut()
    {
        var rig = new NetRig();
        rig.Run(0.3f);
        Assert.Equal(2, rig.Host.GameState.PlayerArray.Count);
        rig.Client.CleanupWorld();   // says goodbye
        rig.Host.Tick(NetRig.Dt);
        Assert.Single(rig.Host.GameState.PlayerArray);
        Assert.Single(rig.Host.GetActors<Character>());

        var second = new NetRig();
        second.Run(0.3f);
        second.Host.NetDriver.Timeout = 1f;
        for (int i = 0; i < 90; i++) second.Host.Tick(NetRig.Dt);   // the client stops answering
        Assert.Single(second.Host.GameState.PlayerArray);
        second.Client.Tick(NetRig.Dt);
        Assert.Single(second.Client.GameState.PlayerArray, p => p.PlayerName == "Host");   // its player was closed

        var third = new NetRig();
        third.Run(0.3f);
        third.Host.CleanupWorld();   // the host quits
        third.Client.Tick(NetRig.Dt);
        Assert.Equal(["the host left the game"], third.ClientErrors);
    }
}

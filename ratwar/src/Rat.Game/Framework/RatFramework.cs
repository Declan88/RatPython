using Rat.Framework;
using Rat.Net;
using Rat.Objects;

namespace Rat.Game;

/// <summary>Hooks RatWar's rules into engine registries once, when the game assembly loads.</summary>
static class RatGameModule
{
#pragma warning disable CA2255   // a game library hooking engine registries on load is what module initializers are for
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Init()
    {
        ImportedSceneActor.MarkerRules.Add(LadderVolume.MarkerRule);
        ImportedSceneActor.MarkerRules.Add(CheesePile.MarkerRule);
        Rat.Building.LadderActor.MakeClimbVolume = LadderVolume.ForLadderActor;
        RatCollision.Register();
    }
#pragma warning restore CA2255
}

/// <summary>RatWar's session object: picks the game mode and (later) holds the Steam lobby, settings and profile.</summary>
public partial class RatGameInstance : GameInstance
{
    /// <summary>Players fly around as spectators instead of walking (screenshots, benchmarks, level checks).</summary>
    public bool SpectatorOnly;

    public RatGameInstance()
    {
        DefaultGameMode = DeathmatchGameMode.StaticClass;
    }

    /// <summary>The loading screen's running rat (loading_screen.py's sheet).</summary>
    public static readonly LoadingSprite LoadingRat = new("textures/icons/loadingsheet.png", Columns: 4, Rows: 5, Frames: 18);

    protected override LoadingScreen ShowLoadingScreen(GameViewport viewport, string level) =>
        LoadingScreen.Show(viewport, "Loading...", LoadingRat);

    /// <summary>The game's version: lobbies only take players on the same one. (The C# port speaks its own
    /// protocol, so it doesn't share the Python game's numbers.)</summary>
    public const string Version = "0.2.0";
    public const string MenuLevel = "levels/mainmenu.ratlevel";

    /// <summary>RatWar on Steam (network_manager.py): the app (a playtest launch keeps its own via SteamAppId), the
    /// tag our lobbies are listed under, our version, and the admin who may start a lobby alone.</summary>
    public static readonly Rat.Online.SteamOptions Steam = new(5436290, "Rat King", Version, ChatCommands.AdminSteamId);

    /// <summary>
    /// Starts a match of <paramref name="modeId"/> on <paramref name="mapKey"/> (MatchCatalog ids), at the start of
    /// the next frame (this is called from the menu's own widgets). From a lobby it's played online: the lobby's host
    /// hosts it and everyone else joins them.
    /// </summary>
    public void StartMatch(string mapKey, string modeId)
    {
        var map = MatchCatalog.Map(mapKey) ?? MatchCatalog.Maps[0];
        GameModeOverride = MatchCatalog.Mode(modeId)?.Class ?? DeathmatchGameMode.StaticClass;
        var netMode = NetMode.Standalone;
        if (Online is { InLobby: true } online && online.CreateTransport() is { } transport)
        {
            StopNetwork();
            NetTransport = transport;
            NetHost = online.HostId;
            netMode = online.IsHost ? NetMode.ListenServer : NetMode.Client;
            if (online.LocalName is { Length: > 0 } name && LocalPlayers.FirstOrDefault() is { } player) player.Nickname = name;
        }
        Travel(map.Level, netMode: netMode);
    }

    /// <summary>Back to the main menu (the pause menu's DISCONNECT), leaving any lobby.</summary>
    public virtual void Disconnect()
    {
        Online?.LeaveLobby();
        OpenMenu();
    }

    /// <summary>The main menu, at the start of the next frame (offline: the network closes as the match ends).</summary>
    public void OpenMenu()
    {
        GameModeOverride = default;   // the menu level's own (MainMenuGameMode)
        Travel(MenuLevel, netMode: NetMode.Standalone);
    }

    /// <summary>Why the last online match ended early (the menu shows it once), or null.</summary>
    public string LastNetworkError { get; set; }

    public override string NetVersion => Version;

    /// <summary>Refused, the host left, or the connection dropped: back to the menu, saying why.</summary>
    protected override void OnNetworkError(string reason)
    {
        base.OnNetworkError(reason);
        LastNetworkError = reason;
        Online?.LeaveLobby();
        OpenMenu();
    }

    protected override void OnWorldChanged(World oldWorld, World newWorld)
    {
        base.OnWorldChanged(oldWorld, newWorld);
        // The old match has said goodbye (its net driver shut down with it): an offline world needs no network.
        if (newWorld is { NetMode: NetMode.Standalone }) StopNetwork();
    }

    void StopNetwork()
    {
        NetTransport?.Dispose();
        NetTransport = null;
        NetHost = 0;
    }
}

public partial class RatPlayerController : PlayerController
{
    /// <summary>The camera kick from this player's shots (whichever gun fired them).</summary>
    public RecoilComponent Recoil { get; }

    public RatPlayerController()
    {
        PlayerCameraManagerClass = RatCameraManager.StaticClass;
        Recoil = CreateDefaultSubobject<RecoilComponent>("Recoil");
    }

    public override void BeginPlay()
    {
        if (PlayerInput is { } mappings) RatInputMappings.AddDefaults(mappings);
        base.BeginPlay();
    }

    /// <summary>The keys that work whatever the pawn (and with a menu open): pause, the scoreboard, chat and the emote
    /// wheel.</summary>
    protected override void SetupInputComponent(InputComponent input)
    {
        input.BindAction("EmoteWheel", InputEventKind.Pressed, () => (MyHUD as RatHUD)?.OpenEmoteWheel());
        input.BindAction("EmoteWheel", InputEventKind.Released, () => (MyHUD as RatHUD)?.ReleaseEmoteWheel());
        input.BindAction("Chat", InputEventKind.Pressed, () => (MyHUD as RatHUD)?.OpenChat());
        input.BindAction("ChatCommand", InputEventKind.Pressed, () => (MyHUD as RatHUD)?.OpenChat("/"));
        input.BindAction("Pause", InputEventKind.Pressed, () => (MyHUD as RatHUD)?.TogglePause());
        input.BindAction("Scoreboard", InputEventKind.Pressed, () => (MyHUD as RatHUD)?.ShowScoreboard(true));
        input.BindAction("Scoreboard", InputEventKind.Released, () => (MyHUD as RatHUD)?.ShowScoreboard(false));
    }

    protected override void OnPossess(Pawn pawn)
    {
        base.OnPossess(pawn);
        Recoil.Reset();   // a new life starts with the view the spawn gave it
        // Our look from the wardrobe (over the network: sent to the host, which replicates it to everyone).
        if (IsLocalController && PlayerState is RatPlayerState ps) ps.SetLook(RatSettings.Current.Hat, RatSettings.Current.Fur);
        if (IsLocalController && pawn is RatCharacter rat) rat.PrimeLoadout();
    }

    /// <summary>Says <paramref name="text"/> to everyone in the match (a client's goes through the host).</summary>
    public void Say(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return;
        if (text.Length > ChatBox.MaxLength) text = text[..ChatBox.MaxLength];
        if (!HasAuthority) ServerSayRpc.Call(this, text);
        else (World?.GameState as RatGameState)?.BroadcastChat(new ChatLine(PlayerState, PlayerState?.PlayerName ?? Name, text));
    }

    static readonly Rpc<RatPlayerController, string> ServerSayRpc = new(nameof(ServerSayRpc), RpcKind.Server, (pc, text) => pc.Say(text));

    /// <summary>Runs an admin command typed into chat. Here (the host, or offline) the reply comes straight back; a
    /// client's command runs on the host and its reply arrives later as <see cref="CommandReplied"/>.</summary>
    public string RunCommand(string line)
    {
        if (HasAuthority) return ChatCommands.Run(this, line);
        ServerRunCommandRpc.Call(this, line ?? "");
        return null;
    }

    /// <summary>The host's reply to a command this client sent.</summary>
    public event Action<string> CommandReplied;

    static readonly Rpc<RatPlayerController, string> ServerRunCommandRpc = new(nameof(ServerRunCommandRpc), RpcKind.Server, (pc, line) =>
    {
        if (line.Length > ChatBox.MaxLength) return;
        if (ChatCommands.Run(pc, line) is { Length: > 0 } reply) ClientCommandReplyRpc.Call(pc, reply);
    });

    static readonly Rpc<RatPlayerController, string> ClientCommandReplyRpc = new(nameof(ClientCommandReplyRpc), RpcKind.Client,
        (pc, reply) => pc.CommandReplied?.Invoke(reply));
}

/// <summary>RatWar's camera: the Python game's 58.7 degree vertical field of view (app.py's WORLD_FOV; first-person
/// guns keep the 45 they were posed at) and 0.1 m near plane.</summary>
public partial class RatCameraManager : PlayerCameraManager
{
    public RatCameraManager()
    {
        DefaultFOV = 58.7f;
        DefaultNearClip = 0.1f;
    }

    public override void BeginPlay()
    {
        base.BeginPlay();
        AddModifier<ScopeZoomModifier>();
    }
}

using Rat.Core;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// The process-wide engine (Unreal's UEngine / GEngine): owns the game instance and the worlds and ticks them.
/// Platform, renderer, audio and networking hook in here as they are ported onto this structure.
/// </summary>
public sealed class Engine
{
    public static Engine Instance { get; private set; }

    public GameInstance GameInstance { get; private set; }
    /// <summary>The window's game viewport, once there is one (null headless and in tests).</summary>
    public GameViewport Viewport { get; internal set; }
    readonly List<World> _worlds = new();
    public IReadOnlyList<World> Worlds => _worlds;
    public long FrameNumber { get; private set; }

    Engine() { }

    /// <summary>Creates the engine and initializes the game instance (the game's subclass, e.g. RatGameInstance).</summary>
    public static Engine Init(GameInstance gameInstance)
    {
        var engine = new Engine { GameInstance = gameInstance };
        Instance = engine;
        gameInstance.Engine = engine;
        gameInstance.Init();
        return engine;
    }

    internal void AddWorld(World world)
    {
        if (!_worlds.Contains(world)) _worlds.Add(world);
    }

    internal void RemoveWorld(World world) => _worlds.Remove(world);

    public void Tick(float deltaSeconds)
    {
        FrameNumber++;
        GameInstance?.TickTravel();
        GameInstance?.Online?.Tick(deltaSeconds);
        foreach (var world in _worlds.ToArray()) world.Tick(deltaSeconds);
    }

    public void Shutdown()
    {
        GameInstance?.Shutdown();
        foreach (var world in _worlds.ToArray()) world.CleanupWorld(EndPlayReason.Quit);
        _worlds.Clear();
        if (Instance == this) Instance = null;
    }
}

/// <summary>
/// Lives for the whole session, across map changes (Unreal's UGameInstance): local players, the current game world,
/// and game-wide state (settings, Steam session). The game subclasses it (RatGameInstance).
/// </summary>
public partial class GameInstance : RatObject
{
    /// <summary>GameMode used when a level's WorldSettings does not name one.</summary>
    [Property] public ClassRef<GameMode> DefaultGameMode;
    /// <summary>The mode for the next maps whatever their own default says (Unreal's ?game=: the lobby's pick).</summary>
    [Property] public ClassRef<GameMode> GameModeOverride;
    [Property] public ClassRef<LocalPlayer> LocalPlayerClass = LocalPlayer.StaticClass;

    public Engine Engine { get; internal set; }
    public World World { get; private set; }
    readonly List<LocalPlayer> _localPlayers = new();
    public IReadOnlyList<LocalPlayer> LocalPlayers => _localPlayers;

    public event Action<World> WorldChanged;
    /// <summary>The widget layer drawn over the game (menus, HUD widgets). The game viewport connects it to the
    /// window and draws it; it outlives worlds, so a HUD adds its widgets on BeginPlay and removes them on EndPlay.</summary>
    public Rat.UI.UIManager UI { get; } = new();

    /// <summary>A controller navigates the menus while the first local player's controller has given the input to
    /// them (UI-only input: the pause menu, the main menu, chat), and plays the game otherwise. The viewport calls
    /// this before each event and each UI tick.</summary>
    public void SyncUINavigation() =>
        UI.NavigationEnabled = _localPlayers.Count > 0 && _localPlayers[0].PlayerController?.UIOnlyInput == true;
    /// <summary>The platform's online services (offline until the game sets its platform's).</summary>
    public Rat.Online.OnlineSession Online { get; set; } = new();

    /// <summary>Called once at startup. The base creates the first local player.</summary>
    public virtual void Init()
    {
        if (_localPlayers.Count == 0) CreateLocalPlayer(0);
    }

    public virtual void Shutdown()
    {
        SetWorld(null);   // a match says goodbye as its net driver shuts down
        NetTransport?.Dispose();
        NetTransport = null;
        Online?.Shutdown();
    }

    public LocalPlayer CreateLocalPlayer(int controllerId)
    {
        var player = (LocalPlayer)(LocalPlayerClass.Class ?? LocalPlayer.StaticClass).Create($"LocalPlayer{controllerId}");
        player.ControllerId = controllerId;
        player.Outer = this;
        player.GameInstance = this;
        _localPlayers.Add(player);
        return player;
    }

    /// <summary>Loads a .ratlevel (virtual path) as the game world and starts play, behind a loading screen when
    /// there's a window. <paramref name="configure"/> sees the loaded world before play begins.</summary>
    public World OpenLevel(string virtualPath, NetMode netMode = NetMode.Standalone, Action<World> configure = null)
    {
        Log.Info($"opening level {virtualPath}");
        using var loading = Engine?.Viewport is { Window: not null } viewport ? ShowLoadingScreen(viewport, virtualPath) : null;
        var world = World.Load(virtualPath, WorldType.Game, this);
        configure?.Invoke(world);
        var started = StartWorld(world, netMode);   // the lighting bake is part of starting
        if (netMode == NetMode.Client) WaitForHost(started, loading);
        // Everything begun (the players' pawns and what they primed included): compile its pipelines now, under the
        // loading screen, rather than at each thing's first draw.
        Engine?.Viewport?.PrecachePipelines(started);
        return started;
    }

    /// <summary>How long a joining client keeps the loading screen up waiting for the host's welcome and its pawn.</summary>
    public const float JoinWaitSeconds = 15f;

    /// <summary>
    /// A client's level is loaded but its game arrives from the host: keeps the loading screen up (the world ticking,
    /// so the join goes through) until our controller has its pawn, the host has said no, or
    /// <see cref="JoinWaitSeconds"/> pass. Then the precache sees the players and guns the host sent, and the first
    /// frame isn't an empty view or a stall compiling them.
    /// </summary>
    void WaitForHost(World world, LoadingScreen loading)
    {
        if (world.NetDriver is not { } driver) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double last = 0, controllerAt = -1;
        while (!driver.IsShutDown && clock.Elapsed.TotalSeconds < JoinWaitSeconds)
        {
            double now = clock.Elapsed.TotalSeconds;
            if (LocalPlayers.FirstOrDefault()?.PlayerController is { } pc)
            {
                if (pc.Pawn != null) break;
                if (controllerAt < 0) controllerAt = now;
                else if (now - controllerAt > 2) break;   // in, but no pawn coming (between rounds, a spectator)
            }
            Online?.Tick((float)(now - last));
            world.Tick((float)(now - last));
            last = now;
            loading?.Pulse();
            Thread.Sleep(5);
        }
        Log.Info($"joined in {clock.Elapsed.TotalSeconds:F2}s{(driver.IsShutDown ? " (refused)" : "")}");
    }

    string _travelTo;
    Action<World> _travelConfigure;
    NetMode? _travelNetMode;

    /// <summary>Opens <paramref name="virtualPath"/> at the start of the next frame (Unreal's travel): safe from
    /// code running in the current world, such as a menu button, which the switch would otherwise pull out from
    /// under itself. <paramref name="netMode"/>: host it or join it (default: as the current world is).</summary>
    public void Travel(string virtualPath, Action<World> configure = null, NetMode? netMode = null) =>
        (_travelTo, _travelConfigure, _travelNetMode) = (virtualPath, configure, netMode);

    public bool TravelPending => _travelTo != null;
    /// <summary>The level a pending <see cref="Travel"/> goes to (null: none).</summary>
    public string TravelDestination => _travelTo;

    /// <summary>Does a pending <see cref="Travel"/> (the engine calls this before ticking the worlds).</summary>
    internal void TickTravel()
    {
        if (_travelTo is not { } path) return;
        var configure = _travelConfigure;
        var netMode = _travelNetMode ?? World?.NetMode ?? NetMode.Standalone;
        (_travelTo, _travelConfigure, _travelNetMode) = (null, null, null);
        OpenLevel(path, netMode, configure);
    }

    /// <summary>The screen shown while <paramref name="level"/> loads (null: none). By default its name on black;
    /// the game's instance dresses it up.</summary>
    protected virtual LoadingScreen ShowLoadingScreen(GameViewport viewport, string level) =>
        LoadingScreen.Show(viewport, $"Loading {Path.GetFileNameWithoutExtension(level)}...");

    /// <summary>Makes <paramref name="world"/> (already loaded) the game world and starts play: hosting it, or
    /// joining <see cref="NetHost"/>'s copy, when <paramref name="netMode"/> says so and there is a
    /// <see cref="NetTransport"/>.</summary>
    public World StartWorld(World world, NetMode netMode = NetMode.Standalone)
    {
        world.GameInstance = this;
        world.NetMode = netMode;
        SetWorld(world);
        if (netMode != NetMode.Standalone) CreateNetDriver(world, netMode);
        world.BeginPlay();
        return world;
    }

    // ------------------------------------------------------------------ online play

    /// <summary>How online play reaches the other machines (Steam's networking, or the LAN one for development);
    /// null offline. Outlives worlds: the game sets it when a lobby forms.</summary>
    public Rat.Net.INetTransport NetTransport { get; set; }
    /// <summary>The host to join when a level starts as a client.</summary>
    public ulong NetHost { get; set; }
    /// <summary>Players only play others on the same one (the game's version).</summary>
    public virtual string NetVersion => "";

    /// <summary>The host (listen server) or a client for <paramref name="world"/>, before it begins play.</summary>
    protected virtual Rat.Net.NetDriver CreateNetDriver(World world, NetMode netMode)
    {
        if (NetTransport == null)
        {
            Log.Warn($"{netMode} without a network transport: playing offline");
            world.NetMode = NetMode.Standalone;
            return null;
        }
        var driver = netMode == NetMode.ListenServer
            ? Rat.Net.NetDriver.Listen(world, NetTransport, NetVersion)
            : Rat.Net.NetDriver.Connect(world, NetTransport, NetHost, NetVersion, LocalPlayers.FirstOrDefault()?.Nickname, JoinOptions());
        if (!driver.IsServer) driver.Disconnected += OnNetworkError;
        return driver;
    }

    /// <summary>What a client tells the host about itself when joining (its look, say).</summary>
    protected virtual Dictionary<string, string> JoinOptions() => new();

    /// <summary>A client's game ended (refused, the host left, the connection dropped). The game goes back to
    /// its menu; the base only says so.</summary>
    protected virtual void OnNetworkError(string reason) => Log.Warn($"network: {reason}");

    void SetWorld(World world)
    {
        var old = World;
        if (old == world) return;
        if (old != null)
        {
            old.CleanupWorld(EndPlayReason.LevelTransition);
            Engine?.RemoveWorld(old);
            foreach (var p in _localPlayers) p.PlayerController = null;
        }
        World = world;
        if (world != null) Engine?.AddWorld(world);
        OnWorldChanged(old, world);
        WorldChanged?.Invoke(world);
    }

    protected virtual void OnWorldChanged(World oldWorld, World newWorld) { }
}

/// <summary>A player on this machine (Unreal's ULocalPlayer): survives map changes; gets a PlayerController per world.</summary>
public partial class LocalPlayer : RatObject
{
    public int ControllerId;
    public string Nickname = "Player";
    /// <summary>This player's raw input and key mappings (the game viewport feeds platform events in).</summary>
    public readonly PlayerInput Input = new();
    public GameInstance GameInstance { get; internal set; }
    public PlayerController PlayerController { get; internal set; }

    /// <summary>Joins the world through the GameMode's login (creates this player's PlayerController).</summary>
    public virtual bool SpawnPlayActor(World world)
    {
        var mode = world.AuthGameMode;
        if (mode == null) return false;
        PlayerController = mode.Login(this);
        if (PlayerController == null) return false;
        mode.PostLogin(PlayerController);
        return true;
    }
}

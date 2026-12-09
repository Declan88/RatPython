using Rat.Core;
using Rat.Objects;

namespace Rat.Framework;

public enum MatchState
{
    EnteringMap,
    WaitingToStart,
    InProgress,
    WaitingPostMatch,
    LeavingMap,
}

/// <summary>
/// Replicated per-player state that outlives pawns (Unreal's APlayerState). Games subclass it for scores, team,
/// cosmetics.
/// </summary>
public partial class PlayerState : Actor
{
    [Property(Replicated = true, Transient = true)] public string PlayerName = "Player";
    [Property(Replicated = true, Transient = true)] public int PlayerId;
    [Property(Replicated = true, Transient = true)] public bool IsSpectator;
    [Property(Replicated = true, Transient = true)] public int PingMs;
    /// <summary>Who the player is on the network (their Steam id online; 0 offline).</summary>
    public ulong UniqueId;

    public PlayerState()
    {
        Replicates = true;
    }

    public override void NetSerializeState(Rat.Net.NetWriter w)
    {
        base.NetSerializeState(w);
        w.WriteUInt64(UniqueId);
    }

    public override void NetReceiveState(Rat.Net.NetReader r)
    {
        base.NetReceiveState(r);
        UniqueId = r.ReadUInt64();
    }

    // On clients the host's player states arrive one by one: each puts itself on the scoreboard (the host's
    // GameMode does that on the server).
    public override void BeginPlay()
    {
        base.BeginPlay();
        if (!HasAuthority) World.GameState?.AddPlayerState(this);
    }

    public override void EndPlay(EndPlayReason reason)
    {
        if (!HasAuthority) World?.GameState?.RemovePlayerState(this);
        base.EndPlay(reason);
    }
}

/// <summary>Replicated game-wide state visible to every player (Unreal's AGameStateBase/AGameState).</summary>
public partial class GameState : Actor
{
    [Property(Replicated = true, Transient = true)] public MatchState MatchState = MatchState.EnteringMap;
    [Property(Replicated = true, Transient = true)] public double ServerWorldTimeSeconds;
    /// <summary>The rules being played (Unreal's GameModeClass): clients have no game mode, so they read its settings
    /// from the class defaults (<see cref="GameModeDefaults"/>).</summary>
    [Property(Replicated = true, Transient = true)] public ClassRef<GameMode> GameModeClass;

    /// <summary>The game mode's class defaults (on the host too: the mode as configured, not as it is now).</summary>
    public GameMode GameModeDefaults => GameModeClass.Default;

    readonly List<PlayerState> _players = new();
    public IReadOnlyList<PlayerState> PlayerArray => _players;
    public GameMode AuthorityGameMode { get; internal set; }

    public GameState()
    {
        Replicates = true;
        PrimaryActorTick.CanEverTick = true;
        PrimaryActorTick.Interval = 0.1f;
    }

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (HasAuthority) ServerWorldTimeSeconds = World.TimeSeconds;
        else ServerWorldTimeSeconds += deltaSeconds;   // runs on between the host's updates
    }

    /// <summary>A client's copy is the match state as soon as it exists.</summary>
    public override void PostInitializeComponents()
    {
        base.PostInitializeComponents();
        if (!HasAuthority) World.GameState = this;
    }

    public override void BeginPlay()
    {
        base.BeginPlay();
        if (!HasAuthority)
            foreach (var ps in World.GetActors<PlayerState>()) AddPlayerState(ps);   // any that came first
    }

    public virtual void AddPlayerState(PlayerState ps)
    {
        if (!_players.Contains(ps)) _players.Add(ps);
    }

    public virtual void RemovePlayerState(PlayerState ps) => _players.Remove(ps);
}

/// <summary>
/// The rules of the game, existing only on the authority (Unreal's AGameModeBase/AGameMode): which classes players
/// get, logging players in, spawning and respawning pawns at player starts, and the match flow.
/// Games subclass it (DeathmatchGameMode...) and set the class properties in their constructor.
/// </summary>
public partial class GameMode : Actor
{
    [Property(Category = "Classes")] public ClassRef<Pawn> DefaultPawnClass = SpectatorPawn.StaticClass;
    [Property(Category = "Classes")] public ClassRef<PlayerController> PlayerControllerClass = PlayerController.StaticClass;
    [Property(Category = "Classes")] public ClassRef<PlayerState> PlayerStateClass = PlayerState.StaticClass;
    [Property(Category = "Classes")] public ClassRef<GameState> GameStateClass = GameState.StaticClass;
    [Property(Category = "Classes")] public ClassRef<HUD> HUDClass = HUD.StaticClass;
    /// <summary>Wait for <see cref="StartMatch"/> instead of starting as soon as play begins (lobbies, warmup).</summary>
    [Property(Category = "Match")] public bool DelayedStart;

    int _nextPlayerId = 1;
    readonly Random _random = new();

    public GameState GameState { get; private set; }
    public MatchState MatchState => GameState?.MatchState ?? MatchState.EnteringMap;
    public int NumPlayers => GameState?.PlayerArray.Count ?? 0;

    /// <summary>Called right after the GameMode is spawned: creates the GameState.</summary>
    public virtual void InitGame()
    {
        var cls = GameStateClass.Class ?? GameState.StaticClass;
        GameState = (GameState)World.SpawnActor(cls, Transform.Identity, new SpawnParameters { Name = "GameState", Transient = true, Owner = this });
        if (GameState != null) GameState.GameModeClass = Class;
        GameState.AuthorityGameMode = this;
        World.GameState = GameState;
        InitGameState();
    }

    protected virtual void InitGameState() { }

    /// <summary>A player joins: creates its PlayerController and PlayerState. Return null to refuse.</summary>
    public virtual PlayerController Login(LocalPlayer player)
    {
        var pc = SpawnPlayerController(player?.Nickname);
        pc.Player = player;
        if (player != null) pc.PlayerState.PlayerName = player.Nickname;
        pc.PlayerState.UniqueId = World.NetDriver?.Transport.LocalId ?? 0;
        pc.SpawnPlayerCameraManager();
        return pc;
    }

    /// <summary>A client joins over the network: its own PlayerController (no local player) and PlayerState. Return
    /// null to refuse. <paramref name="options"/> are what the client sent along (its look, say).</summary>
    public virtual PlayerController LoginRemote(Rat.Net.NetConnection connection, string playerName, IReadOnlyDictionary<string, string> options)
    {
        var pc = SpawnPlayerController(playerName);
        pc.Connection = connection;
        pc.PlayerState.UniqueId = connection.PeerId;
        return pc;
    }

    /// <summary>Creates a PlayerController with a PlayerState (also used for remote players by the net code).</summary>
    public virtual PlayerController SpawnPlayerController(string playerName)
    {
        var cls = PlayerControllerClass.Class ?? PlayerController.StaticClass;
        var pc = (PlayerController)World.SpawnActor(cls, Transform.Identity, new SpawnParameters { Name = "PlayerController", Transient = true });
        var psClass = PlayerStateClass.Class ?? PlayerState.StaticClass;
        var ps = (PlayerState)World.SpawnActor(psClass, Transform.Identity, new SpawnParameters { Owner = pc, Name = "PlayerState", Transient = true });
        ps.PlayerId = _nextPlayerId++;
        ps.PlayerName = string.IsNullOrEmpty(playerName) ? $"Player {ps.PlayerId}" : playerName;
        pc.PlayerState = ps;
        return pc;
    }

    /// <summary>The player is in: give it a HUD, and a pawn if the match is running.</summary>
    public virtual void PostLogin(PlayerController pc)
    {
        GameState?.AddPlayerState(pc.PlayerState);
        pc.ClientSetHUD(HUDClass.Class);
        if (MatchState == MatchState.InProgress) RestartPlayer(pc);
    }

    public virtual void Logout(Controller exiting)
    {
        if (exiting.PlayerState != null)
        {
            GameState?.RemovePlayerState(exiting.PlayerState);
            exiting.PlayerState.Destroy();
        }
        exiting.Pawn?.Destroy();
        exiting.Destroy();
    }

    /// <summary>All actors have begun play.</summary>
    public virtual void StartPlay()
    {
        if (GameState != null) GameState.MatchState = MatchState.WaitingToStart;
        if (!DelayedStart) StartMatch();
    }

    public virtual void StartMatch()
    {
        if (MatchState == MatchState.InProgress) return;
        if (GameState != null) GameState.MatchState = MatchState.InProgress;
        foreach (var pc in World.PlayerControllers.ToArray())
            if (pc.Pawn == null && !pc.IsPendingKill) RestartPlayer(pc);
        // Placed pawns set to auto-possess a local player take over from the default pawn.
        foreach (var pawn in World.GetActors<Pawn>().Where(p => p.AutoPossessPlayer != AutoPossess.Disabled && p.Controller == null).ToArray())
        {
            int index = (int)pawn.AutoPossessPlayer - 1;
            var player = World.GameInstance?.LocalPlayers.ElementAtOrDefault(index);
            if (player?.PlayerController == null) continue;
            var old = player.PlayerController.Pawn;
            player.PlayerController.Possess(pawn);
            old?.Destroy();
        }
        OnMatchStarted();
    }

    protected virtual void OnMatchStarted() { }

    public virtual void EndMatch()
    {
        if (GameState != null) GameState.MatchState = MatchState.WaitingPostMatch;
        OnMatchEnded();
    }

    protected virtual void OnMatchEnded() { }

    /// <summary>Spawns a new pawn for <paramref name="controller"/> at a player start and possesses it.</summary>
    public virtual void RestartPlayer(Controller controller)
    {
        if (controller == null || controller.IsPendingKill) return;
        var start = FindPlayerStart(controller);
        var pawn = SpawnDefaultPawnFor(controller, start);
        if (pawn == null)
        {
            Log.Warn($"{this}: failed to spawn a pawn for {controller}");
            return;
        }
        controller.Possess(pawn);
        if (start != null) controller.ControlRotation = Rotator.FromQuaternion(start.ActorRotation).YawOnly;
    }

    public virtual RatClass GetDefaultPawnClassForController(Controller controller) => DefaultPawnClass.Class;

    public virtual Pawn SpawnDefaultPawnFor(Controller controller, Actor start)
    {
        var cls = GetDefaultPawnClassForController(controller);
        if (cls == null) return null;
        var t = start != null ? new Transform(start.ActorLocation, Rotator.FromQuaternion(start.ActorRotation).YawOnly.ToQuaternion())
                              : Transform.Identity;
        return (Pawn)World.SpawnActor(cls, t, new SpawnParameters { Owner = controller, Transient = true });
    }

    /// <summary>Picks where a player spawns; override for teams or spawn rules.</summary>
    public virtual Actor FindPlayerStart(Controller controller, string tag = null)
    {
        var starts = World.GetActors<PlayerStart>()
            .Where(s => string.IsNullOrEmpty(tag) || string.Equals(s.PlayerStartTag, tag, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (starts.Count == 0)
        {
            Log.Warn($"{World}: no PlayerStart{(tag == null ? "" : $" tagged '{tag}'")}; spawning at the origin");
            return null;
        }
        return ChoosePlayerStart(controller, starts);
    }

    protected virtual Actor ChoosePlayerStart(Controller controller, List<PlayerStart> starts)
    {
        // Prefer starts no pawn is standing near.
        var pawns = World.GetActors<Pawn>().Where(p => p != controller.Pawn).ToList();
        var free = starts.Where(s => pawns.All(p => System.Numerics.Vector3.Distance(p.ActorLocation, s.ActorLocation) > 1.5f)).ToList();
        var pool = free.Count > 0 ? free : starts;
        return pool[_random.Next(pool.Count)];
    }
}

/// <summary>A local player's on-screen interface (Unreal's AHUD). The UI system draws through it.</summary>
public partial class HUD : Actor
{
    [Property] public bool ShowHUD = true;
    public PlayerController PlayerOwner { get; internal set; }
    /// <summary>The game's widget layer (add widgets in BeginPlay, remove them in EndPlay).</summary>
    public Rat.UI.UIManager UI => World?.GameInstance?.UI;

    /// <summary>Immediate-mode drawing over the frame, after the widget layer (called each drawn frame while
    /// <see cref="ShowHUD"/>).</summary>
    public virtual void DrawHUD(Rat.UI.Canvas canvas) { }
}

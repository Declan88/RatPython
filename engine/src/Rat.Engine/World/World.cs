using Rat.Core;
using Rat.Objects;

namespace Rat.Framework;

public enum WorldType
{
    /// <summary>The running game.</summary>
    Game,
    /// <summary>A level open in the editor: components are registered (visible) but nothing plays or ticks.</summary>
    Editor,
    /// <summary>Play In Editor: a game copy of the editor world.</summary>
    PIE,
}

public enum NetMode
{
    Standalone,
    /// <summary>Hosting: authority over the game and also a local player.</summary>
    ListenServer,
    Client,
}

public sealed class SpawnParameters
{
    public string Name;
    public Actor Owner;
    public Pawn Instigator;
    /// <summary>Not saved with the level (true by default for actors spawned while playing).</summary>
    public bool? Transient;
    /// <summary>Stop before construction/BeginPlay so properties can be set; then call <see cref="World.FinishSpawning"/>.</summary>
    public bool Deferred;
}

/// <summary>
/// A per-world service created automatically for every world (Unreal's UWorldSubsystem): the render scene,
/// physics scene and audio scene are subsystems. Subclasses are found through the class registry.
/// </summary>
public abstract partial class WorldSubsystem : RatObject
{
    public World World { get; internal set; }

    /// <summary>Return false to skip this world (e.g. physics in editor worlds).</summary>
    public virtual bool ShouldCreateForWorld(World world) => true;
    public virtual void Initialize() { }
    public virtual void Deinitialize() { }
    /// <summary>Called at the start of every tick group (physics steps at StartPhysics, for example).</summary>
    public virtual void OnTickGroup(TickGroup group, float deltaSeconds) { }
    /// <summary>Called when a game world begins play.</summary>
    public virtual void OnWorldBeginPlay() { }
}

/// <summary>
/// The running game, or a level open in the editor (Unreal's UWorld). Owns the persistent level and its actors,
/// ticking, timers, game time, subsystems and (on the authority) the GameMode.
/// </summary>
public sealed class World
{
    public string Name;
    public WorldType WorldType { get; }
    public NetMode NetMode { get; set; } = NetMode.Standalone;
    public GameInstance GameInstance { get; internal set; }
    public Level PersistentLevel { get; private set; }
    public WorldSettings WorldSettings => PersistentLevel.WorldSettings;
    public TimerManager TimerManager { get; } = new();
    internal TickManager Ticks { get; } = new();

    /// <summary>Game time (stops while paused, scaled by time dilation).</summary>
    public double TimeSeconds { get; private set; }
    public double RealTimeSeconds { get; private set; }
    public float DeltaSeconds { get; private set; }
    public bool IsPaused { get; set; }
    public bool HasBegunPlay { get; private set; }
    public bool IsTearingDown { get; private set; }
    /// <summary>Longest step a single frame may advance game time (hitches don't explode the simulation).</summary>
    public float MaxDeltaSeconds = 0.25f;

    public GameMode AuthGameMode { get; internal set; }
    GameState _gameState;
    /// <summary>The match state (on clients, once the host's has arrived).</summary>
    public GameState GameState
    {
        get => _gameState;
        internal set
        {
            if (_gameState == value) return;
            _gameState = value;
            GameStateChanged?.Invoke(value);
        }
    }
    /// <summary>The GameState arrived (clients get it from the host some time after play begins).</summary>
    public event Action<GameState> GameStateChanged;
    /// <summary>Replication for online play (null offline).</summary>
    public Rat.Net.NetDriver NetDriver { get; internal set; }
    readonly List<PlayerController> _playerControllers = new();
    public IReadOnlyList<PlayerController> PlayerControllers => _playerControllers;

    readonly List<WorldSubsystem> _subsystems = new();
    readonly Dictionary<Guid, Actor> _actorsById = new();
    readonly Dictionary<string, int> _nameCounters = new(StringComparer.OrdinalIgnoreCase);

    public event Action<Actor> ActorSpawned;
    public event Action<Actor> ActorDestroyed;

    public bool IsGameWorld => WorldType is WorldType.Game or WorldType.PIE;
    public bool IsEditorWorld => WorldType == WorldType.Editor;
    public bool IsServer => NetMode != NetMode.Client;
    public IReadOnlyList<Actor> Actors => PersistentLevel.Actors;

    World(WorldType type, string name, GameInstance gameInstance)
    {
        WorldType = type;
        Name = name;
        GameInstance = gameInstance;
    }

    // ---------------------------------------------------------------- creation

    /// <summary>A new world with an empty level (just its WorldSettings).</summary>
    public static World CreateEmpty(WorldType type, GameInstance gameInstance = null, string name = "Untitled")
    {
        var world = new World(type, name, gameInstance);
        world.PersistentLevel = new Level { Name = name, OwningWorld = world, Outer = null };
        world.InitializeSubsystems();
        world.EnsureWorldSettings();
        return world;
    }

    /// <summary>A world holding the level read from <paramref name="json"/> (a .ratlevel document).</summary>
    public static World CreateFromLevel(string json, WorldType type, GameInstance gameInstance = null, string name = null, string source = null)
    {
        var world = new World(type, name ?? Path.GetFileNameWithoutExtension(source ?? "Untitled"), gameInstance);
        world.PersistentLevel = new Level { Name = world.Name, OwningWorld = world, AssetPath = source };
        world.InitializeSubsystems();
        LevelSerializer.LoadInto(world, json, source);
        world.EnsureWorldSettings();
        return world;
    }

    /// <summary>Loads a .ratlevel from the virtual file system (loose assets or the pack).</summary>
    public static World Load(string virtualPath, WorldType type, GameInstance gameInstance = null) =>
        CreateFromLevel(Vfs.ReadAllText(virtualPath), type, gameInstance, Path.GetFileNameWithoutExtension(virtualPath), virtualPath);

    /// <summary>Play In Editor: a game copy of this (editor) world, made by saving and reloading the level in memory.</summary>
    public World DuplicateForPIE(GameInstance gameInstance)
    {
        string json = LevelSerializer.SaveToString(PersistentLevel);
        var pie = CreateFromLevel(json, WorldType.PIE, gameInstance, Name, PersistentLevel.AssetPath);
        return pie;
    }

    void InitializeSubsystems()
    {
        foreach (var cls in RatClasses.DerivedFrom(WorldSubsystem.StaticClass))
        {
            var sub = (WorldSubsystem)cls.Create();
            if (!sub.ShouldCreateForWorld(this)) continue;
            sub.World = this;
            _subsystems.Add(sub);
        }
        foreach (var sub in _subsystems) sub.Initialize();
    }

    public T GetSubsystem<T>() where T : WorldSubsystem
    {
        foreach (var s in _subsystems)
            if (s is T t) return t;
        return null;
    }

    void EnsureWorldSettings()
    {
        if (PersistentLevel.WorldSettings != null) return;
        PersistentLevel.WorldSettings = SpawnActor<WorldSettings>(Transform.Identity, new SpawnParameters { Name = "WorldSettings", Transient = false });
    }

    // ---------------------------------------------------------------- spawning

    public T SpawnActor<T>(Transform transform, SpawnParameters p = null) where T : Actor =>
        (T)SpawnActor(RatClasses.Of<T>(), transform, p);

    public T SpawnActor<T>(System.Numerics.Vector3 location, SpawnParameters p = null) where T : Actor =>
        SpawnActor<T>(new Transform(location), p);

    public Actor SpawnActor(RatClass actorClass, Transform transform, SpawnParameters p = null)
    {
        if (actorClass == null || !actorClass.IsChildOf(Actor.StaticClass))
            throw new ArgumentException($"{actorClass?.Name ?? "null"} is not an actor class");
        if (actorClass.IsAbstract) throw new ArgumentException($"{actorClass.Name} is abstract");
        if (IsTearingDown) return null;

        var actor = (Actor)actorClass.Create();
        actor.Name = MakeUniqueActorName(p?.Name ?? actorClass.Name);
        actor.Owner = p?.Owner;
        actor.Instigator = p?.Instigator;
        actor.IsTransient = p?.Transient ?? (IsGameWorld && HasBegunPlay);
        actor.EnsureRootComponent();
        actor.RootComponent.SetRelativeTransform(transform);
        AddToLevel(actor);
        if (p is { Deferred: true }) return actor;
        FinishSpawning(actor);
        return actor;
    }

    /// <summary>Completes a deferred spawn after its properties were set.</summary>
    public void FinishSpawning(Actor actor)
    {
        if (actor.IsActorInitialized || actor.IsPendingKill) return;
        InitializeActor(actor);
        ActorSpawned?.Invoke(actor);
    }

    internal void AddToLevel(Actor actor)
    {
        actor.World = this;
        actor.Outer = PersistentLevel;
        PersistentLevel.Actors.Add(actor);
        _actorsById[actor.Id] = actor;
    }

    /// <summary>Registers components, runs construction, initializes, and begins play if the world already has.</summary>
    internal void InitializeActor(Actor actor)
    {
        actor.RegisterAllComponents();
        actor.RunConstruction();
        if (IsGameWorld)
        {
            actor.InitializeComponents();
            if (HasBegunPlay && !actor.IsPendingKill) actor.DispatchBeginPlay();
        }
    }

    internal string MakeUniqueActorName(string baseName)
    {
        if (FindActorByName(baseName) == null && !_nameCounters.ContainsKey(baseName))
        {
            _nameCounters[baseName] = 0;
            return baseName;
        }
        int n = _nameCounters.GetValueOrDefault(baseName);
        string name;
        do name = $"{baseName}_{++n}"; while (FindActorByName(name) != null);
        _nameCounters[baseName] = n;
        return name;
    }

    public void DestroyActor(Actor actor)
    {
        if (actor == null || actor.IsPendingKill || actor.World != this) return;
        if (actor == PersistentLevel.WorldSettings && !IsTearingDown)
        {
            Log.Warn("WorldSettings cannot be destroyed");
            return;
        }
        actor.DispatchEndPlay(EndPlayReason.Destroyed);
        // Actors attached to this one stay where they are.
        if (actor.RootComponent != null)
            foreach (var child in actor.RootComponent.AttachChildren.Where(c => c.Owner != actor).ToArray())
                child.DetachFromComponent(AttachmentRule.KeepWorld);
        actor.UninitializeComponents();
        actor.UnregisterAllComponents();
        PersistentLevel.Actors.Remove(actor);
        _actorsById.Remove(actor.Id);
        if (actor is PlayerController pc) _playerControllers.Remove(pc);
        actor.MarkDestroyed();
        actor.Destroyed();
        ActorDestroyed?.Invoke(actor);
    }

    internal void AddPlayerController(PlayerController pc)
    {
        if (!_playerControllers.Contains(pc)) _playerControllers.Add(pc);
    }

    // ---------------------------------------------------------------- queries

    public Actor FindActor(Guid id) => _actorsById.GetValueOrDefault(id);

    public Actor FindActorByName(string name)
    {
        foreach (var a in PersistentLevel.Actors)
            if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
        return null;
    }

    public IEnumerable<T> GetActors<T>() where T : Actor
    {
        foreach (var a in PersistentLevel.Actors.ToArray())
            if (a is T t && !a.IsPendingKill) yield return t;
    }

    public T GetActor<T>() where T : Actor
    {
        foreach (var a in PersistentLevel.Actors)
            if (a is T t && !a.IsPendingKill) return t;
        return null;
    }

    public PlayerController FirstPlayerController => _playerControllers.FirstOrDefault(pc => pc.IsLocalController);

    // ---------------------------------------------------------------- play

    /// <summary>
    /// Starts the game: the authority spawns the GameMode (which spawns the GameState), local players log in and
    /// get PlayerControllers, every actor begins play, then the match starts (players get pawns).
    /// </summary>
    public void BeginPlay()
    {
        if (HasBegunPlay || !IsGameWorld) return;
        if (IsServer)
        {
            var modeClass = GameInstance?.GameModeOverride.Class ?? WorldSettings.DefaultGameMode.Class ?? GameInstance?.DefaultGameMode.Class
                ?? GameMode.StaticClass;
            AuthGameMode = (GameMode)SpawnActor(modeClass, Transform.Identity, new SpawnParameters { Name = "GameMode", Transient = true });
            AuthGameMode.InitGame();
            if (GameInstance != null)
                foreach (var player in GameInstance.LocalPlayers)
                    player.SpawnPlayActor(this);
        }
        HasBegunPlay = true;
        foreach (var sub in _subsystems) sub.OnWorldBeginPlay();
        foreach (var actor in PersistentLevel.Actors.ToArray())
            if (!actor.IsPendingKill) actor.DispatchBeginPlay();
        AuthGameMode?.StartPlay();
    }

    public void Tick(float deltaSeconds)
    {
        if (IsTearingDown) return;
        RealTimeSeconds += deltaSeconds;
        NetDriver?.TickReceive();
        float dt = MathF.Min(deltaSeconds, MaxDeltaSeconds) * (WorldSettings?.TimeDilation ?? 1f);
        DeltaSeconds = dt;
        bool playing = IsGameWorld && HasBegunPlay;
        bool paused = IsPaused || !playing;
        if (!paused) TimeSeconds += dt;

        foreach (TickGroup group in TickGroups)
        {
            foreach (var sub in _subsystems)
            {
                if (!Rat.Core.SlowSteps.Enabled)
                {
                    sub.OnTickGroup(group, paused ? 0 : dt);
                    continue;
                }
                long start = Rat.Core.SlowSteps.Start();
                sub.OnTickGroup(group, paused ? 0 : dt);
                Rat.Core.SlowSteps.End(start, sub, group);
            }
            if (playing) Ticks.RunGroup(group, dt, IsPaused);
        }
        if (!paused)
        {
            long start = Rat.Core.SlowSteps.Enabled ? Rat.Core.SlowSteps.Start() : 0;
            TimerManager.Tick(dt);
            if (start != 0) Rat.Core.SlowSteps.End(start, "timers");
            CheckKillZ();
        }
        NetDriver?.TickSend();
    }

    static readonly TickGroup[] TickGroups = Enum.GetValues<TickGroup>();

    void CheckKillZ()
    {
        var ws = WorldSettings;
        if (ws == null || !ws.EnableWorldBoundsChecks) return;
        foreach (var actor in PersistentLevel.Actors.ToArray())
        {
            var root = actor.RootComponent;
            if (actor.IsPendingKill || root == null || root.Mobility != Mobility.Movable || !actor.HasBegunPlay) continue;
            if (root.WorldLocation.Y < ws.KillZ) actor.FellOutOfWorld();
        }
    }

    /// <summary>Ends play for every actor and shuts the world down.</summary>
    public void CleanupWorld(EndPlayReason reason = EndPlayReason.LevelTransition)
    {
        if (IsTearingDown) return;
        NetDriver?.Shutdown();
        IsTearingDown = true;
        if (HasBegunPlay)
            foreach (var actor in PersistentLevel.Actors.ToArray())
                actor.DispatchEndPlay(reason);
        foreach (var actor in PersistentLevel.Actors.ToArray())
        {
            actor.UninitializeComponents();
            actor.UnregisterAllComponents();
            actor.MarkDestroyed();
        }
        foreach (var sub in _subsystems) sub.Deinitialize();
        HasBegunPlay = false;
    }

    public override string ToString() => $"World '{Name}' ({WorldType})";
}

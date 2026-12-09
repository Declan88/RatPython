using System.Numerics;
using Rat.Core;
using Rat.Framework;
using Rat.Net;
using Rat.Objects;

namespace Rat.Game;

/// <summary>A player's score in the match (the Python NetworkManager's local_kills/local_deaths and RemotePlayer's
/// replicated kills/deaths).</summary>
public partial class RatPlayerState : PlayerState
{
    [Property(Replicated = true, Transient = true)] public int Kills;
    [Property(Replicated = true, Transient = true)] public int Deaths;
    /// <summary>The player's look, picked in the main menu's wardrobe: a hat ("" for none) and a fur colour.</summary>
    [Property(Replicated = true, Transient = true)] public string Hat = "";
    [Property(Replicated = true, Transient = true)] public bool HasFurColor;
    [Property(Replicated = true, Transient = true)] public Vector3 FurColor;

    public Vector3? Fur => HasFurColor ? FurColor : null;

    /// <summary>Wears <paramref name="hat"/> (null or "": none) and <paramref name="fur"/> (null: the natural colour).
    /// A client's own player asks the host, which shows everyone.</summary>
    public void SetLook(string hat, Vector3? fur)
    {
        if (!HasAuthority)
        {
            ServerSetLookRpc.Call(this, hat ?? "", fur.HasValue, fur ?? default);
            return;
        }
        Hat = hat ?? "";
        HasFurColor = fur.HasValue;
        FurColor = fur ?? default;
    }

    static readonly Rpc<RatPlayerState, string, bool, Vector3> ServerSetLookRpc = new(nameof(ServerSetLookRpc), RpcKind.Server, (ps, hat, hasFur, fur) =>
    {
        if (hat.Length > 64 || !float.IsFinite(fur.X + fur.Y + fur.Z)) return;
        ps.SetLook(hat, hasFur ? Vector3.Clamp(fur, Vector3.Zero, new Vector3(255)) : null);
    });

    public virtual void ResetScore()
    {
        Kills = 0;
        Deaths = 0;
    }
}

/// <summary>One kill, for the kill feed and sounds: who killed whom, with what.</summary>
public readonly record struct KillInfo(
    RatPlayerState Killer, RatPlayerState Victim, string KillerName, string VictimName, string WeaponName,
    bool Headshot, RatDamageType DamageType)
{
    /// <summary>A death nobody gets credit for (falling, killing yourself).</summary>
    public bool IsSuicide => Killer == null || Killer == Victim;
}

/// <summary>One chat line: who said it (their player state, null for the game itself) and what.</summary>
public readonly record struct ChatLine(PlayerState From, string Sender, string Text)
{
    /// <summary>The game's own line ("Bob joined the game"), shown without a sender.</summary>
    public bool IsSystem => From == null && string.IsNullOrEmpty(Sender);
}

/// <summary>RatWar's shared match state: the scoreboard, the round clock, and kill and chat notifications.</summary>
public partial class RatGameState : GameState
{
    /// <summary>Server world time the round ends at, or below zero for a round with no time limit.</summary>
    [Property(Replicated = true, Transient = true)] public double RoundEndsAt = -1;

    /// <summary>Raised for every kill (the kill feed, the kill sound).</summary>
    public event Action<KillInfo> KillOccurred;

    /// <summary>Seconds left in the round, or null when the mode has no timer.</summary>
    public double? RoundRemaining => RoundEndsAt < 0 ? null : Math.Max(0, RoundEndsAt - ServerWorldTimeSeconds);

    /// <summary>Players best first: most kills, then fewest deaths (game_mode.py's standings).</summary>
    public List<RatPlayerState> Standings() =>
        PlayerArray.OfType<RatPlayerState>().OrderByDescending(p => p.Kills).ThenBy(p => p.Deaths).ToList();

    /// <summary>Tells everyone about a kill (authority).</summary>
    internal void NotifyKill(in KillInfo kill) => MulticastKillRpc.Call(this, new NetKill(kill));

    /// <summary>Raised for every chat line said in the match.</summary>
    public event Action<ChatLine> ChatReceived;

    /// <summary>Shows a chat line to everyone (authority).</summary>
    internal void BroadcastChat(in ChatLine line) => MulticastChatRpc.Call(this, line.From, line.Sender ?? "", line.Text ?? "");

    static readonly Rpc<RatGameState, PlayerState, string, string> MulticastChatRpc = new(nameof(MulticastChatRpc), RpcKind.Multicast,
        (gs, from, sender, text) => gs.ChatReceived?.Invoke(new ChatLine(from, sender, text)));

    static readonly Rpc<RatGameState, NetKill> MulticastKillRpc = new(nameof(MulticastKillRpc), RpcKind.Multicast,
        (gs, kill) => gs.KillOccurred?.Invoke(kill.ToKill()));

    /// <summary>A kill as it travels: the players (as their player states), the names (kept for a player who has
    /// left by the time it arrives), the weapon, and the damage type by class name.</summary>
    struct NetKill : INetSerializable
    {
        Actor _killer, _victim;
        string _killerName, _victimName, _weapon, _damageType;
        bool _headshot;

        public NetKill(in KillInfo k)
        {
            (_killer, _victim, _killerName, _victimName, _weapon, _headshot) = (k.Killer, k.Victim, k.KillerName, k.VictimName, k.WeaponName, k.Headshot);
            _damageType = k.DamageType?.Class?.Name ?? "";
        }

        public readonly KillInfo ToKill()
        {
            var type = RatClasses.Find(_damageType ?? "") is { } c && c.IsChildOf(RatDamageType.StaticClass) ? (RatDamageType)c.Default : null;
            return new KillInfo(_killer as RatPlayerState, _victim as RatPlayerState, _killerName, _victimName, _weapon, _headshot,
                type ?? (RatDamageType)BulletDamage.StaticClass.Default);
        }

        public readonly void NetWrite(NetWriter w)
        {
            w.WriteActor(_killer);
            w.WriteActor(_victim);
            w.WriteString(_killerName);
            w.WriteString(_victimName);
            w.WriteString(_weapon);
            w.WriteString(_damageType);
            w.WriteBool(_headshot);
        }

        public void NetRead(NetReader r)
        {
            _killer = r.ReadActor();
            _victim = r.ReadActor();
            _killerName = r.ReadString();
            _victimName = r.ReadString();
            _weapon = r.ReadString();
            _damageType = r.ReadString();
            _headshot = r.ReadBool();
        }
    }
}

/// <summary>
/// RatWar's rules shared by every mode (game_mode.py): players spawn as rats (or spectators when the game instance
/// says so), respawn <see cref="RespawnDelay"/> seconds after dying at a start well away from everyone else, and
/// score a kill per kill. A mode with a <see cref="RoundDuration"/> or a win condition (<see cref="IsMatchOver"/>)
/// ends the round; after <see cref="PostMatchDuration"/> a fresh round starts.
/// </summary>
public partial class RatGameMode : GameMode
{
    /// <summary>The name the mode picker and scoreboard show.</summary>
    [Property(Category = "Rules")] public string DisplayName = "Game Mode";
    /// <summary>The maps (MatchCatalog keys) this mode can be played on; null: every map.</summary>
    public virtual IReadOnlyList<string> PlayableMaps => null;
    /// <summary>Round length in seconds; 0 for no time limit.</summary>
    [Property(Category = "Rules", Min = 0)] public float RoundDuration;
    [Property(Category = "Rules", Min = 0)] public float RespawnDelay = 3f;
    /// <summary>How long the final standings show before the next round.</summary>
    [Property(Category = "Rules", Min = 0)] public float PostMatchDuration = 10f;
    /// <summary>The weapons every rat spawns with, in slot order (app.py's STARTING_LOADOUT).</summary>
    [Property(Category = "Rules")] public List<ClassRef<RatWeapon>> DefaultLoadout =
        [UspWeapon.StaticClass, GoudaGunWeapon.StaticClass, PencilWeapon.StaticClass, CorroderWeapon.StaticClass, FarmSweeperWeapon.StaticClass];

    double _nextRoundAt = -1;

    public RatGameMode()
    {
        PrimaryActorTick.CanEverTick = true;
        PlayerControllerClass = RatPlayerController.StaticClass;
        PlayerStateClass = RatPlayerState.StaticClass;
        GameStateClass = RatGameState.StaticClass;
        DefaultPawnClass = RatCharacter.StaticClass;
        HUDClass = RatHUD.StaticClass;
    }

    public RatGameState RatGameState => GameState as RatGameState;

    /// <summary>Someone joined over the network: everyone is told in chat (app.py's on_player_joined).</summary>
    public override void PostLogin(PlayerController pc)
    {
        base.PostLogin(pc);
        if (pc.Connection != null) RatGameState?.BroadcastChat(new ChatLine(null, "", $"{pc.PlayerState?.PlayerName} joined the game"));
    }

    public override void Logout(Controller exiting)
    {
        string name = exiting.PlayerState?.PlayerName;
        bool remote = exiting is PlayerController { Connection: not null };
        base.Logout(exiting);
        if (remote) RatGameState?.BroadcastChat(new ChatLine(null, "", $"{name} left the game"));
    }

    public override RatClass GetDefaultPawnClassForController(Controller controller) =>
        World?.GameInstance is RatGameInstance { SpectatorOnly: true } ? SpectatorPawn.StaticClass : base.GetDefaultPawnClassForController(controller);

    /// <summary>Spawns the pawn and, for a rat, hands it the loadout with the first weapon drawn.</summary>
    public override Pawn SpawnDefaultPawnFor(Controller controller, Actor start)
    {
        var pawn = base.SpawnDefaultPawnFor(controller, start);
        if (pawn is RatCharacter rat) GiveDefaultInventory(rat);
        return pawn;
    }

    protected virtual void GiveDefaultInventory(RatCharacter rat)
    {
        foreach (var weapon in DefaultLoadout)
            rat.Inventory.Add(weapon.Class);
        rat.Inventory.Select(0);
    }

    protected override void OnMatchStarted()
    {
        if (RatGameState is { } gs) gs.RoundEndsAt = RoundDuration > 0 ? World.TimeSeconds + RoundDuration : -1;
    }

    /// <summary>
    /// <paramref name="victim"/>'s pawn died. Scores it (a death for the victim, a kill for anyone else who did it;
    /// the test dummy scores nothing), tells everyone, and schedules the victim's respawn.
    /// </summary>
    public virtual void Killed(Controller killer, Controller victim, Pawn victimPawn, in DamageEvent damageEvent, Actor causer)
    {
        var victimState = victim?.PlayerState as RatPlayerState;
        var killerState = killer?.PlayerState as RatPlayerState;
        var dummy = victim as TestDummyController;
        if (dummy != null) dummy.Deaths++;
        else
        {
            if (victimState != null) victimState.Deaths++;
            if (killerState != null && killerState != victimState) killerState.Kills++;
            ScoreKill(killerState, victimState, damageEvent);
        }

        var victimName = victimState?.PlayerName ?? dummy?.DisplayName ?? victimPawn?.Name ?? "";
        var kill = new KillInfo(killerState, victimState, killerState?.PlayerName ?? "", victimName,
            WeaponNameOf(causer), damageEvent.HitBone == "head", RatDamageType.Of(damageEvent));
        Log.Info(kill.IsSuicide ? $"[{DisplayName}] {kill.VictimName} died" : $"[{DisplayName}] {kill.KillerName} killed {kill.VictimName} ({kill.WeaponName})");
        RatGameState?.NotifyKill(kill);

        if (victim != null && RespawnDelay >= 0)
            World.TimerManager.SetTimer(() => RespawnPlayer(victim), Math.Max(dummy?.RespawnDelay ?? RespawnDelay, 0.001f), owner: this);
        if (MatchState == MatchState.InProgress && IsMatchOver()) EndMatch();
    }

    /// <summary>Extra scoreboard columns the mode adds after K / D / KD (Cheese War's cheese): a key for
    /// <see cref="GetStat"/> and the column heading.</summary>
    public virtual IReadOnlyList<(string Key, string Label)> StatColumns => [];

    /// <summary>A player's value for one of the mode's <see cref="StatColumns"/>.</summary>
    public virtual float GetStat(RatPlayerState player, string key) => 0;

    /// <summary>Anything a mode scores on top of a kill and a death (bonus points, mode stats).</summary>
    protected virtual void ScoreKill(RatPlayerState killer, RatPlayerState victim, in DamageEvent damageEvent) { }

    /// <summary>The kill feed's weapon name for whatever dealt the damage (weapons name themselves; later).</summary>
    protected virtual string WeaponNameOf(Actor causer) => causer is RatWeapon weapon ? weapon.DisplayName : "";

    /// <summary>Brings a dead player back: clears the old body away and spawns a fresh rat at a start.</summary>
    public virtual void RespawnPlayer(Controller controller)
    {
        if (controller == null || controller.IsPendingKill || MatchState != MatchState.InProgress) return;
        if (controller is TestDummyController dummy)
        {
            dummy.Respawn();   // at its own spot
            return;
        }
        if (controller.Pawn is RatCharacter { IsDead: false }) return;   // already back (a round restart)
        var old = controller.Pawn;
        controller.UnPossess();
        old?.Destroy();
        RestartPlayer(controller);
    }

    /// <summary>Whether the round is over (the clock ran out, or a mode's own win condition).</summary>
    public virtual bool IsMatchOver() => RatGameState?.RoundRemaining is <= 0;

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (MatchState == MatchState.InProgress && IsMatchOver()) EndMatch();
        else if (MatchState == MatchState.WaitingPostMatch && _nextRoundAt >= 0 && World.TimeSeconds >= _nextRoundAt) RestartRound();
    }

    protected override void OnMatchEnded()
    {
        _nextRoundAt = World.TimeSeconds + PostMatchDuration;
        if (RatGameState?.Standings().FirstOrDefault() is { } winner)
            Log.Info($"[{DisplayName}] round over: {winner.PlayerName} wins with {winner.Kills} kills");
    }

    /// <summary>A fresh round: scores cleared, everyone respawned at new starts.</summary>
    public virtual void RestartRound()
    {
        _nextRoundAt = -1;
        foreach (var ps in GameState?.PlayerArray.OfType<RatPlayerState>() ?? [])
            ps.ResetScore();
        foreach (var pc in World.PlayerControllers.ToArray())
        {
            var pawn = pc.Pawn;
            pc.UnPossess();
            pawn?.Destroy();
        }
        if (GameState != null) GameState.MatchState = MatchState.WaitingToStart;
        StartMatch();
    }

    /// <summary>
    /// Spawns away from the action (game_mode.py's choose_spawn_position): ranks the starts by distance to the nearest
    /// other living player, keeps the best third, and picks one of those at random, so a respawn is never in a fight
    /// but isn't always the same farthest (campable) spot. With nobody else around, any start will do.
    /// </summary>
    protected override Actor ChoosePlayerStart(Controller controller, List<PlayerStart> starts)
    {
        if (starts.Count <= 1) return starts.FirstOrDefault();
        var others = World.GetActors<Pawn>()
            .Where(p => p != controller.Pawn && !p.IsPendingKill && p is not SpectatorPawn && p is not RatCharacter { IsDead: true })
            .Select(p => p.ActorLocation).ToList();
        if (others.Count == 0) return starts[Random.Shared.Next(starts.Count)];
        float Clearance(PlayerStart s) => others.Min(o => Vector3.DistanceSquared(o, s.ActorLocation));
        var best = starts.OrderByDescending(Clearance).Take(Math.Max(1, (starts.Count + 2) / 3)).ToList();
        return best[Random.Shared.Next(best.Count)];
    }
}

/// <summary>Free-for-all (deathmatch.py): everyone against everyone, a point per kill, 15 minute rounds, and an
/// optional kill limit.</summary>
public partial class DeathmatchGameMode : RatGameMode
{
    /// <summary>First to this many kills wins the round; 0 for no limit.</summary>
    [Property(Category = "Rules", Min = 0)] public int KillLimit;

    public DeathmatchGameMode()
    {
        DisplayName = "Deathmatch";
        RoundDuration = 15 * 60;
    }

    public override bool IsMatchOver() =>
        base.IsMatchOver() || (KillLimit > 0 && GameState?.PlayerArray.OfType<RatPlayerState>().Any(p => p.Kills >= KillLimit) == true);
}

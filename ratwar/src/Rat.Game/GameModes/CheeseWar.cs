using System.Numerics;
using System.Text.RegularExpressions;
using Rat.Assets;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>A Cheese War player's score: kills and deaths plus the cheese they've taken from the pile.</summary>
public partial class CheeseWarPlayerState : RatPlayerState
{
    [Property(Replicated = true, Transient = true)] public float Cheese;

    public override void ResetScore()
    {
        base.ResetScore();
        Cheese = 0;
    }
}

/// <summary>
/// Cheese War's shared state. The pile is never stored: it is the total supply minus everyone's cheese, so every
/// machine agrees on it from the replicated player states alone, and a player who leaves gives theirs back.
/// </summary>
public partial class CheeseWarGameState : RatGameState
{
    /// <summary>The universal supply: the pile plus all players' cheese.</summary>
    [Property(Replicated = true, Transient = true)] public float CheeseTotal = 500f;

    /// <summary>Cheese held by players.</summary>
    public float CheeseInPlay => PlayerArray.OfType<CheeseWarPlayerState>().Sum(p => p.Cheese);

    /// <summary>What's left in the pile.</summary>
    public float PileValue => Math.Clamp(CheeseTotal - CheeseInPlay, 0f, CheeseTotal);

    /// <summary>The pile as 0 (empty) .. 1 (full).</summary>
    public float PileFraction => CheeseTotal > 0 ? PileValue / CheeseTotal : 0f;
}

/// <summary>
/// Cheese War (cheese_war.py): Deathmatch's rules (a point per kill, spawns away from the action, 15 minute rounds)
/// around the map's cheese piles. Standing in a pile slowly drains it into your own cheese, a scoreboard column; the
/// piles shrink as it goes. Players spawn facing the nearest pile.
/// </summary>
public partial class CheeseWarGameMode : DeathmatchGameMode
{
    public const string CheeseStat = "cheese";

    /// <summary>The supply shared by the piles and the players.</summary>
    [Property(Category = "Rules", Min = 0)] public float CheeseTotal = 500f;
    /// <summary>Cheese a second a player standing in a pile takes from it.</summary>
    [Property(Category = "Rules", Min = 0)] public float PullRate = 3f;

    public CheeseWarGameMode()
    {
        DisplayName = "Cheese War";
        PlayerStateClass = CheeseWarPlayerState.StaticClass;
        GameStateClass = CheeseWarGameState.StaticClass;
    }

    public CheeseWarGameState CheeseState => GameState as CheeseWarGameState;

    /// <summary>Only maps with cheese piles.</summary>
    public override IReadOnlyList<string> PlayableMaps => ["mainmap"];

    public override IReadOnlyList<(string Key, string Label)> StatColumns => [(CheeseStat, "Cheese")];

    public override float GetStat(RatPlayerState player, string key) =>
        key == CheeseStat && player is CheeseWarPlayerState cheese ? cheese.Cheese : base.GetStat(player, key);

    protected override void OnMatchStarted()
    {
        base.OnMatchStarted();
        if (CheeseState is { } state) state.CheeseTotal = CheeseTotal;
        var piles = World.GetActors<CheesePile>().Where(p => !p.IsPendingKill).Select(p => p.ActorLocation).ToList();
        Rat.Core.Log.Info($"[{DisplayName}] {piles.Count} cheese pile(s){(piles.Count > 0 ? " at " + string.Join(", ", piles) : "; nothing to fight over")}");
    }

    /// <summary>Everyone alive in a pile takes their share of it this tick (never more than is left).</summary>
    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (MatchState != MatchState.InProgress || CheeseState is not { } state) return;
        var piles = World.GetActors<CheesePile>().Where(p => !p.IsPendingKill).ToList();
        if (piles.Count == 0) return;
        foreach (var rat in World.GetActors<RatCharacter>())
        {
            if (rat.IsDead || rat.IsPendingKill || rat.PlayerState is not CheeseWarPlayerState player) continue;
            if (!piles.Exists(p => p.Contains(rat.ActorLocation))) continue;
            player.Cheese += MathF.Min(PullRate * deltaSeconds, state.PileValue);
        }
    }

    /// <summary>Spawns as usual, then turns to face the nearest pile (level, no pitch).</summary>
    public override void RestartPlayer(Controller controller)
    {
        base.RestartPlayer(controller);
        if (controller?.Pawn is not { } pawn) return;
        var at = pawn.ActorLocation;
        var pile = World.GetActors<CheesePile>().Where(p => !p.IsPendingKill)
            .MinBy(p => new Vector2(p.ActorLocation.X - at.X, p.ActorLocation.Z - at.Z).LengthSquared());
        if (pile == null) return;
        var to = pile.ActorLocation - at;
        if (to.X * to.X + to.Z * to.Z < 1e-6f) return;
        var facing = new Rotator(0, MathF.Atan2(-to.X, -to.Z) * (180f / MathF.PI), 0);
        controller.ControlRotation = facing;
        pawn.ActorRotation = facing.ToQuaternion();
    }
}

/// <summary>
/// Cheese War's cheese pile (cheesepile.py), placed by an "actor_cheesepile" node in a map. The visible wedge shrinks
/// (its morph target) as the shared pile empties and is what shots hit; walking on it uses the simple hidden cylinder
/// beside it, which shots pass through. Players within <see cref="Radius"/> of it are standing in it. In any other mode
/// it removes itself.
/// </summary>
public partial class CheesePile : Actor
{
    public const string PileModel = "models/cheese/cheesepile.glb", ProxyModel = "models/cheese/cheese_col.glb";

    [Property] public float Radius = 6f;

    public StaticMeshComponent Pile { get; }
    public StaticMeshComponent Proxy { get; }

    public CheesePile()
    {
        PrimaryActorTick.CanEverTick = true;
        var root = CreateDefaultSubobject<SceneComponent>("Root");
        root.Mobility = Mobility.Static;
        RootComponent = root;
        Pile = CreateDefaultSubobject<StaticMeshComponent>("Pile");
        Pile.SetupAttachment(root);
        Pile.Model = PileModel;
        Pile.MorphWeight = -1f;   // full (the file runs -1 full .. 1 empty)
        Pile.MeshCollision = true;
        Pile.CollisionProfile = "TraceOnly";
        Proxy = CreateDefaultSubobject<StaticMeshComponent>("Proxy");
        Proxy.SetupAttachment(root);
        Proxy.Model = ProxyModel;
        Proxy.VisibleInColor = false;
        Proxy.CastShadow = false;
        Proxy.MeshCollision = true;
        Proxy.CollisionProfile = "PlayerClip";
    }

    /// <summary>Whether a player at <paramref name="position"/> is standing in the pile.</summary>
    public bool Contains(Vector3 position) => Vector3.DistanceSquared(position, ActorLocation) <= Radius * Radius;

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        // No game state yet (the first frames of a map load) isn't "another mode": wait for it.
        switch (World?.GameState)
        {
            case null: return;
            case CheeseWarGameState state:
                Pile.MorphWeight = 1f - 2f * state.PileFraction;
                return;
            default:
                Destroy();
                return;
        }
    }

    /// <summary>"actor_cheesepile", "actor_cheesepile.001"... nodes of an imported map.</summary>
    internal static readonly ImportedMarkerRule MarkerRule =
        new(new Regex(@"^actor_cheesepile(?:[._\-].*)?$", RegexOptions.IgnoreCase), FromMarker);

    static Actor FromMarker(ImportedSceneActor scene, NodeMarker node, Match _)
    {
        Matrix4x4.Decompose(node.World, out var scale, out var rotation, out var position);
        scene.SpawnGenerated<CheesePile>(new Transform(position, rotation, scale), "CheesePile");
        return null;   // SpawnGenerated already tracks it
    }
}

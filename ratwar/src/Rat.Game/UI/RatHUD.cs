using System.Numerics;
using Rat.Framework;
using Rat.Objects;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// RatWar's HUD for the local player (app.py's HUD wiring). Widgets in the game's UI layer: health bar, round timer,
/// weapon card, kill feed, chat, emote wheel, death screen, scoreboard and pause menu. Drawn straight onto the canvas
/// each frame: name tags, the crosshair (gapped to the weapon's real spread), hitmarker, damage direction glow and
/// damage numbers.
/// Fed by events (shot hits, kills, damage to our rat) and by reading the pawn each tick.
/// </summary>
public partial class RatHUD : HUD
{
    [Property] public float LowHealthFraction = 0.3f;

    Panel _layer;
    ProgressBar _health;
    Label _roundTimer;
    WeaponHud _weapon;
    KillFeed _killFeed;
    DeathScreen _death;
    Scoreboard _scoreboard;
    PauseMenu _pause;
    ChatBox _chat;
    EmoteWheel _emoteWheel;
    IReadOnlyList<string> _emoteCatalogue;
    readonly Crosshair _crosshair = new();
    readonly ScopeOverlay _scope = new();
    readonly Hitmarker _hitmarker = new();
    readonly DamageIndicator _damageIndicator = new();
    readonly DamageNumbers _damageNumbers = new();
    readonly NameTags _nameTags = new();

    static readonly InputKey RightStickX = InputKey.Parse("Gamepad_RightX"), RightStickY = InputKey.Parse("Gamepad_RightY");

    ShotEvents _events;
    RatGameState _state;
    RatCharacter _pawn;
    Shot _lastHitShot;
    bool _scoreboardHeld;

    public RatHUD()
    {
        PrimaryActorTick.CanEverTick = true;
    }

    public bool IsPaused => _pause?.Visible == true;
    double Now => World?.RealTimeSeconds ?? 0;
    RatCharacter LocalRat => PlayerOwner?.Pawn as RatCharacter;
    public KillFeed KillFeed => _killFeed;
    public ChatBox Chat => _chat;
    public EmoteWheel EmoteWheel => _emoteWheel;
    public PauseMenu PauseMenu => _pause;
    public DamageNumbers DamageNumbers => _damageNumbers;
    public NameTags NameTags => _nameTags;

    public override void BeginPlay()
    {
        base.BeginPlay();
        BuildWidgets();
        _events = ShotEvents.Of(World);
        if (_events != null) _events.Hit += OnShotHit;
        World.GameStateChanged += WatchState;   // a client's arrives from the host
        WatchState(World.GameState);
        if (PlayerOwner is RatPlayerController pc) pc.CommandReplied += OnCommandReplied;
    }

    void WatchState(GameState state)
    {
        if (_state != null)
        {
            _state.KillOccurred -= OnKill;
            _state.ChatReceived -= OnChat;
        }
        _state = state as RatGameState;
        if (_state != null)
        {
            _state.KillOccurred += OnKill;
            _state.ChatReceived += OnChat;
        }
    }

    public override void EndPlay(EndPlayReason reason)
    {
        if (_events != null) _events.Hit -= OnShotHit;
        World.GameStateChanged -= WatchState;
        WatchState(null);
        if (PlayerOwner is RatPlayerController pc) pc.CommandReplied -= OnCommandReplied;
        WatchPawn(null);
        if (UI is { } ui)
        {
            ui.RequestCursor(this, false);
            ui.RequestCursor(_chat, false);
            ui.RequestCursor(_emoteWheel, false);
            ui.Root.Remove(_layer);
        }
        PlayerOwner?.SetUIOnlyInput(false);
        HoldPawnInput(false);
        base.EndPlay(reason);
    }

    void BuildWidgets()
    {
        _layer = new Panel { Name = "hud", SizeFraction = Vector2.One };
        _health = _layer.Add(new ProgressBar
        {
            Anchor = Rat.UI.Anchor.BottomLeft, Offset = new Vector2(130, -49), Size = new Vector2(300, 26), FillColor = Theme.HealthGood,
            LabelFormat = (v, _, max, _) => $"{v:0} / {max:0}",
        });
        _roundTimer = _layer.Add(new Label("", 30) { TextAlign = TextAlign.Right, Anchor = Rat.UI.Anchor.TopRight, Offset = new Vector2(-16, 16) });
        _weapon = _layer.Add(new WeaponHud { Visible = false });
        _killFeed = _layer.Add(new KillFeed());
        _chat = _layer.Add(new ChatBox
        {
            Send = text => (PlayerOwner as RatPlayerController)?.Say(text),
            RunCommand = line => (PlayerOwner as RatPlayerController)?.RunCommand(line),
            CommandContext = () => new ChatCommandContext(PlayerOwner),
            IsAdmin = () => ChatCommands.IsAdmin(PlayerOwner),
        });
        _chat.OpenChanged += open =>
        {
            UI?.RequestCursor(_chat, open);
            PlayerOwner?.SetUIOnlyInput(open || IsPaused);
        };
        _scoreboard = _layer.Add(new Scoreboard());
        _death = _layer.Add(new DeathScreen());
        _emoteWheel = _layer.Add(new EmoteWheel());
        _pause = _layer.Add(new PauseMenu(onResume: () => SetPaused(false), onDisconnect: Disconnect, onQuit: () => Engine.Instance?.Viewport?.RequestQuit()));
        UI?.Root.Add(_layer);
    }

    // ------------------------------------------------------------------ menus

    public void TogglePause() => SetPaused(!IsPaused);

    public void SetPaused(bool paused)
    {
        if (paused)
        {
            _chat.Close();
            DropEmoteWheel();
        }
        _pause.SetOpen(paused);
        UI?.RequestCursor(this, paused);
        PlayerOwner?.SetUIOnlyInput(paused);
    }

    /// <summary>Opens the chat input (with <paramref name="initial"/> typed: "/" for commands). Not over the pause menu.</summary>
    public void OpenChat(string initial = "")
    {
        if (IsPaused || _chat == null || _chat.IsOpen) return;
        DropEmoteWheel();
        _chat.Open(initial);
    }

    /// <summary>The emote wheel's button went down: open it over the game (alive, in play, nothing else open). The
    /// cursor is freed for picking and the rat stops moving and looking, but keys stay held (letting go of the
    /// button is what picks).</summary>
    public void OpenEmoteWheel()
    {
        if (IsPaused || _chat.IsOpen || _emoteWheel.Visible || LocalRat is not { IsDead: false } rat || rat.PlayerModel.Emotes.Count == 0) return;
        if (_emoteCatalogue != rat.PlayerModel.Emotes) _emoteWheel.SetEmotes(_emoteCatalogue = rat.PlayerModel.Emotes);
        _emoteWheel.Open();
        UI?.RequestCursor(_emoteWheel, true);
        HoldPawnInput(true);
    }

    /// <summary>The button came up: close the wheel and play what was picked (from a standstill on the ground).</summary>
    public void ReleaseEmoteWheel()
    {
        if (!_emoteWheel.IsOpen) return;
        var name = _emoteWheel.Close();
        UI?.RequestCursor(_emoteWheel, false);
        HoldPawnInput(false);
        if (name != null) LocalRat?.TryEmote(name);
    }

    /// <summary>Puts the wheel away at once, playing nothing (pausing, chatting, dying).</summary>
    void DropEmoteWheel()
    {
        if (_emoteWheel == null || !_emoteWheel.Visible) return;
        _emoteWheel.Hide();
        UI?.RequestCursor(_emoteWheel, false);
        HoldPawnInput(false);
    }

    void HoldPawnInput(bool hold)
    {
        if (PlayerOwner is { } pc) pc.IgnoreMoveInput = pc.IgnoreLookInput = hold;
    }

    public void ShowScoreboard(bool held) => _scoreboardHeld = held;

    /// <summary>Back to the main menu.</summary>
    protected virtual void Disconnect()
    {
        if (World?.GameInstance is RatGameInstance gi) gi.Disconnect();
        else Engine.Instance?.Viewport?.RequestQuit();
    }

    // ------------------------------------------------------------------ events

    static bool IsLocal(Controller c) => c is PlayerController { IsLocalController: true };

    void OnShotHit(ShotHit hit)
    {
        if (!IsLocal(hit.Shot.Weapon.OwnerCharacter?.Controller)) return;
        if (hit.Shot != _lastHitShot)
        {
            _lastHitShot = hit.Shot;
            _hitmarker.Trigger(hit.Shot.Pellets.Exists(p => p.Victim != null && p.Headshot), Now);
        }
        if (RatSettings.Current.DamageNumbers)
        {
            var at = hit.Victim is RatCharacter rat ? rat.ActorLocation + Vector3.UnitY * (RatCharacter.Height * 0.5f) : hit.Position;
            // A rat both hit and caught in the blast: one number for the total, or the two separately.
            if (RatSettings.Current.CombineExplosionDamage) _damageNumbers.Add(at, hit.Total, hit.Headshot, Now);
            else
            {
                if (hit.Damage > 0) _damageNumbers.Add(at, hit.Damage, hit.Headshot, Now);
                if (hit.Splash > 0) _damageNumbers.Add(at, hit.Splash, false, Now);
            }
        }
    }

    void OnKill(KillInfo kill)
    {
        string icon = WeaponIcon(kill.WeaponName);
        _killFeed.AddKill(kill.IsSuicide ? "" : kill.KillerName, kill.VictimName, kill.IsSuicide ? null : icon, kill.Headshot,
            IsLocal(kill.Killer?.Owner as Controller), IsLocal(kill.Victim?.Owner as Controller), Now);
    }

    void OnChat(ChatLine line)
    {
        if (line.IsSystem) _chat.PushSystem(line.Text);
        else _chat.PushMessage(line.Sender, line.Text, IsLocal(line.From?.Owner as Controller));
    }

    void OnCommandReplied(string reply) => _chat.PushSystem(reply);

    /// <summary>The icon of the weapon class whose display name is <paramref name="name"/>.</summary>
    static string WeaponIcon(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var cls in RatClasses.All)
            if (cls.IsChildOf(RatWeapon.StaticClass) && cls.Default is RatWeapon weapon && weapon.DisplayName == name) return weapon.Icon;
        return null;
    }

    void WatchPawn(RatCharacter pawn)
    {
        if (pawn == _pawn) return;
        if (_pawn != null) _pawn.Damaged -= OnDamaged;
        _pawn = pawn;
        if (_pawn != null) _pawn.Damaged += OnDamaged;
        _damageIndicator.Clear();
    }

    void OnDamaged(RatCharacter rat, float amount, Vector3? source)
    {
        if (source is { } s) _damageIndicator.Trigger(new Vector2(s.X - rat.ActorLocation.X, s.Z - rat.ActorLocation.Z), Now);
    }

    // ------------------------------------------------------------------ per frame

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (_layer == null) return;
        double now = Now;
        var rat = LocalRat;
        WatchPawn(rat);
        bool alive = rat is { IsDead: false };
        bool inMatch = rat != null;

        _health.Visible = alive;
        if (rat != null)
        {
            (_health.Value, _health.Max) = (rat.Health, rat.MaxHealth);
            _health.FillColor = rat.Health <= rat.MaxHealth * LowHealthFraction ? Theme.Danger : Theme.HealthGood;
        }
        _weapon.Visible = alive && rat.Weapon != null;
        if (_weapon.Visible) _weapon.Refresh(rat.Inventory);

        var remaining = _state?.RoundRemaining;
        _roundTimer.Visible = inMatch && remaining != null;
        if (remaining is { } r)
        {
            int secs = (int)Math.Ceiling(r);
            _roundTimer.Text = $"{secs / 60}:{secs % 60:00}";
        }

        if (rat is { IsDead: true })
        {
            if (!_death.Showing)
            {
                _death.RespawnSeconds = Mode?.RespawnDelay ?? 3f;
                _death.Show(now);
            }
            _death.Update(now);
        }
        else if (_death.Showing) _death.Hide();

        _killFeed.Update(now);
        if (PlayerOwner?.PlayerCameraManager is { } camera)
            _nameTags.Update(World, camera.CameraCache.Location, camera.CameraCache.Forward, PlayerOwner.Pawn);

        if (_emoteWheel.IsOpen)
        {
            if (rat is not { IsDead: false }) DropEmoteWheel();
            else if (PlayerOwner?.PlayerInput is { } input)
            {
                // The right stick points at a slot (the mouse does it through hover).
                var stick = new Vector2(input.GetValue(RightStickX), input.GetValue(RightStickY));
                if (stick.LengthSquared() > 0.25f) _emoteWheel.Point(stick * (EmoteWheel.Radius * 0.9f));
            }
        }

        _scoreboard.Visible = _scoreboardHeld && _state != null && !IsPaused;
        if (_scoreboard.Visible) RefreshScoreboard();
    }

    /// <summary>The rules being played: the host's own mode, else (a client) its class defaults.</summary>
    RatGameMode Mode => World.AuthGameMode as RatGameMode ?? _state?.GameModeDefaults as RatGameMode;

    void RefreshScoreboard()
    {
        var mode = Mode;
        var columns = mode?.StatColumns ?? [];
        var rows = _state.Standings().Select(ps => new Scoreboard.Row(
            string.IsNullOrEmpty(ps.PlayerName) ? "Player" : ps.PlayerName, IsLocal(ps.Owner as Controller), ps.Kills, ps.Deaths,
            columns.Select(c => (int)MathF.Round(mode.GetStat(ps, c.Key))).ToArray())).ToList();
        _scoreboard.Refresh(rows, columns.Select(c => c.Label).ToList());
    }

    public override void DrawHUD(Canvas canvas)
    {
        double now = Now;
        var rat = LocalRat;
        if (rat is { IsDead: false, Weapon: { } weapon } && !IsPaused && !_emoteWheel.Visible)
        {
            // Fully scoped in, the sight picture replaces the crosshair.
            if (weapon.IsScoped && !rat.ThirdPerson) _scope.Draw(canvas);
            else _crosshair.Draw(canvas, Crosshair.Gap(weapon.SpreadDegrees() + weapon.PelletSpread, PlayerOwner?.PlayerCameraManager?.CameraCache.FieldOfView ?? 45f));
        }
        _nameTags.Draw(canvas);
        _damageNumbers.Draw(canvas, now);
        _damageIndicator.Draw(canvas, now);
        _hitmarker.Draw(canvas, now);
    }
}

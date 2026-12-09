using System.Numerics;
using Rat.Online;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// The waiting room between "a lobby exists" and "the match starts" (lobby_room.py). The settings card shows the
/// lobby's name, mode and map: editable by the host (live, to the lobby), plain text for everyone else. The players
/// card lists the members (avatar, name, "(you)" / "(host)"). The host's START needs
/// <see cref="OnlineSession.MinPlayersToStart"/> players; once anyone sees the match started, the room hands over to
/// <c>onStart</c> with the lobby's map and mode. LEAVE leaves the lobby. Polls the lobby once a second.
/// </summary>
public sealed class LobbyRoom : Panel
{
    public const float PollSeconds = 1, CardWidth = 520, AvatarSize = 56;
    const float Inner = CardWidth - 44;

    readonly OnlineSession _online;
    readonly Action<string, string> _onStart;
    readonly Action _onLeave;
    readonly Panel _settingsCard;
    readonly ScrollBox _players;
    readonly Button _start;
    readonly Label _startHint;
    Label _nameLabel, _modeLabel, _mapLabel, _countLabel, _passwordLabel;
    Dropdown _modeDropdown, _mapDropdown;
    IReadOnlyList<RatMap> _maps = [];
    bool? _builtForHost;
    string _playersSignature, _hostMode, _hostMap;
    bool _startHandled, _rebuildPending;
    float _sincePoll;

    public LobbyRoom(OnlineSession online, Action<string, string> onStart, Action onLeave)
    {
        (_online, _onStart, _onLeave) = (online, onStart, onLeave);
        Name = "lobby_room";
        // Translucent, so the menu's sky and rat still show through behind it.
        Color = Theme.Sidebar;
        SizeFraction = Vector2.One;
        Visible = false;
        Add(new Label("LOBBY", 64) { Color = Theme.Accent, Font = Font.Title, Anchor = Rat.UI.Anchor.TopCenter, Offset = new Vector2(0, 36) });
        var body = Add(new Panel { Layout = StackLayout.Horizontal, Spacing = 40, FitContent = true, Anchor = Rat.UI.Anchor.Center, Offset = new Vector2(0, 10) });
        _settingsCard = body.Add(new Panel { Color = Theme.Card, Layout = StackLayout.Vertical, Spacing = 12, Padding = 22, FitContent = true, Size = new Vector2(CardWidth, 0) });
        var playersCard = body.Add(new Panel { Color = Theme.Card, Layout = StackLayout.Vertical, Spacing = 12, Padding = 22, FitContent = true, Size = new Vector2(CardWidth, 0) });
        playersCard.Add(new Label("PLAYERS", 26) { Color = Theme.Accent });
        _players = playersCard.Add(new ScrollBox { Size = new Vector2(Inner, 380), Padding = 6, Spacing = 8 });
        _startHint = Add(new Label("", 24) { Color = Theme.Warn, Anchor = Rat.UI.Anchor.BottomCenter, Offset = new Vector2(0, -130) });
        var footer = Add(new Panel { Layout = StackLayout.Horizontal, Spacing = 20, FitContent = true, Anchor = Rat.UI.Anchor.BottomCenter, Offset = new Vector2(0, -40) });
        _start = footer.Add(new Button("START", PressStart, 32) { Size = new Vector2(220, 70) });
        footer.Add(new Button("LEAVE", PressLeave, 32) { Size = new Vector2(220, 70) });
    }

    // ------------------------------------------------------------------ for tests

    public bool HostControls => _builtForHost == true;
    public bool StartShown => _start.Visible;
    public string StartHint => _startHint.Text;
    /// <summary>The player rows' texts: name, then "(you)" / "(host)" where it applies.</summary>
    public IReadOnlyList<string> PlayerRows => _players.Children.Select(r => string.Join(" ", Texts(r))).ToList();

    static IEnumerable<string> Texts(Widget w) => w is Label l ? [l.Text] : w.Children.SelectMany(Texts);
    public string ReadOnlySummary => _nameLabel == null ? "" : string.Join(" | ", new[] { _nameLabel, _modeLabel, _mapLabel, _countLabel }.Select(l => l.Text));
    public IReadOnlyList<string> MapChoices => _maps.Select(m => m.DisplayName).ToList();

    public void PickMode(string id) => _modeDropdown?.SetSelected(MatchCatalog.Modes.ToList().FindIndex(m => m.Id == id));
    public void PressStart()
    {
        if (!_online.StartGame()) UpdateStartHint();
    }

    public void PressLeave()
    {
        _online.LeaveLobby();
        Visible = false;
        _onLeave?.Invoke();
    }

    // ------------------------------------------------------------------ lifecycle

    /// <summary>Shows the room for the lobby just hosted or joined (its settings from then on are the lobby's).</summary>
    public void Show()
    {
        _online.ClearGameStarted();
        (_startHandled, _sincePoll, _playersSignature, _builtForHost, _hostMode, _hostMap) = (false, 0, null, null, null, null);
        BuildSettings(_online.IsHost);
        RefreshPlayers();
        UpdateStartHint();
        Visible = true;
    }

    public void Update(float dt)
    {
        if (!Visible) return;
        if (_rebuildPending)
        {
            _rebuildPending = false;
            BuildSettings(_online.IsHost);
        }
        // The match starting is checked every frame (everyone should go together); the rest once a second.
        if (!_startHandled && _online.GameStarted)
        {
            _startHandled = true;
            var lobby = _online.CurrentLobby;
            var mode = MatchCatalog.Mode(lobby?.Mode)?.Id ?? MatchCatalog.DefaultMode;
            Visible = false;
            _onStart?.Invoke(MatchCatalog.CoerceMap(mode, lobby?.Map), mode);
            return;
        }
        _sincePoll += dt;
        if (_sincePoll < PollSeconds) return;
        _sincePoll = 0;
        if (!_online.InLobby)
        {
            // The lobby went away under us (the host left and nobody took over).
            Visible = false;
            _onLeave?.Invoke();
            return;
        }
        if (_online.IsHost != _builtForHost) BuildSettings(_online.IsHost);   // the host left: someone else is it now
        if (_builtForHost == false) ApplyReadOnly(_online.CurrentLobby);
        RefreshPlayers();
        UpdateStartHint();
    }

    // ------------------------------------------------------------------ settings

    /// <summary>The host gets live controls, everyone else labels with the same values (two sets of children rather
    /// than a disabled mode the widgets don't have).</summary>
    void BuildSettings(bool host)
    {
        _builtForHost = host;
        _settingsCard.ClearChildren();
        _nameLabel = _modeLabel = _mapLabel = _countLabel = _passwordLabel = null;
        _modeDropdown = _mapDropdown = null;
        _settingsCard.Add(new Label("SETTINGS", 26) { Color = Theme.Accent });
        var lobby = _online.CurrentLobby;
        if (host)
        {
            _settingsCard.Add(new Label("Lobby name", 20) { Color = Theme.Muted });
            var name = _settingsCard.Add(new TextInput(lobby?.Name ?? MainMenu.DefaultLobbyName, "", 24) { MaxLength = 24, Size = new Vector2(Inner, 50) });
            name.OnSubmit = text => _online.SetLobbySetting(OnlineSession.NameKey, string.IsNullOrWhiteSpace(text) ? MainMenu.DefaultLobbyName : text);
            // The mode first: it decides which maps the map dropdown offers.
            var modes = MatchCatalog.Modes;
            var mode = _hostMode ?? MatchCatalog.Mode(lobby?.Mode)?.Id ?? modes[0].Id;
            _maps = MatchCatalog.MapsFor(mode);
            var map = _hostMap ?? lobby?.Map;
            if (!_maps.Any(m => m.Key == map))
            {
                map = _maps[0].Key;
                _online.SetLobbySetting(OnlineSession.MapKey, map);
            }
            (_hostMode, _hostMap) = (mode, map);
            _settingsCard.Add(new Label("Game mode", 20) { Color = Theme.Muted });
            _modeDropdown = _settingsCard.Add(new Dropdown(modes.Select(m => m.DisplayName), modes.ToList().FindIndex(m => m.Id == mode), OnModeChange, 24) { Size = new Vector2(Inner, 50) });
            _settingsCard.Add(new Label("Map", 20) { Color = Theme.Muted });
            _mapDropdown = _settingsCard.Add(new Dropdown(_maps.Select(m => m.DisplayName), _maps.ToList().FindIndex(m => m.Key == map), OnMapChange, 24) { Size = new Vector2(Inner, 50) });
            if (lobby?.HasPassword == true) _settingsCard.Add(new Label("Password protected (set at creation)", 18) { Color = Theme.Muted });
        }
        else
        {
            _nameLabel = _settingsCard.Add(new Label("", 24) { Color = Theme.Text });
            _mapLabel = _settingsCard.Add(new Label("", 24) { Color = Theme.Text });
            _modeLabel = _settingsCard.Add(new Label("", 24) { Color = Theme.Text });
            _countLabel = _settingsCard.Add(new Label("", 24) { Color = Theme.Text });
            _passwordLabel = _settingsCard.Add(new Label("", 20) { Color = Theme.Muted });
            ApplyReadOnly(lobby);
        }
        _start.Visible = host;
    }

    void OnModeChange(int index, string _)
    {
        var mode = MatchCatalog.Modes[index].Id;
        _hostMode = mode;
        _online.SetLobbySetting(OnlineSession.ModeKey, mode);
        var map = MatchCatalog.CoerceMap(mode, _hostMap);
        if (map != _hostMap)
        {
            _hostMap = map;
            _online.SetLobbySetting(OnlineSession.MapKey, map);
        }
        // The map dropdown's choices follow the mode: rebuilt next update, not inside the dropdown's own click.
        _rebuildPending = true;
    }

    void OnMapChange(int index, string _)
    {
        _hostMap = _maps[index].Key;
        _online.SetLobbySetting(OnlineSession.MapKey, _hostMap);
    }

    void ApplyReadOnly(LobbyInfo lobby)
    {
        if (_nameLabel == null) return;
        _nameLabel.Text = lobby?.Name ?? "...";
        _mapLabel.Text = $"Map: {MatchCatalog.Map(lobby?.Map)?.DisplayName ?? lobby?.Map ?? "..."}";
        _modeLabel.Text = $"Mode: {MatchCatalog.Mode(lobby?.Mode)?.DisplayName ?? lobby?.Mode ?? "..."}";
        _countLabel.Text = $"Players: {lobby?.Players ?? 0}/{(lobby?.MaxPlayers > 0 ? lobby.MaxPlayers : "?")}";
        _passwordLabel.Text = lobby?.HasPassword == true ? "Password protected" : "";
    }

    // ------------------------------------------------------------------ players

    void RefreshPlayers()
    {
        var members = _online.Members.Count > 0 ? _online.Members : [new LobbyMember(_online.LocalId, _online.LocalName)];
        var rows = members.Select(m => (m.Id, Name: (m.Id == _online.LocalId ? _online.LocalName : m.Name ?? _online.NameOf(m.Id)) ?? "...",
            Avatar: _online.AvatarRgba(m.Id))).ToList();
        var signature = _online.HostId + "#" + string.Join("|", rows.Select(r => $"{r.Id},{r.Name},{r.Avatar != null}"));
        if (signature == _playersSignature) return;
        _playersSignature = signature;
        _players.ClearChildren();
        foreach (var (id, name, avatar) in rows) _players.Add(PlayerRow(id, name, avatar));
    }

    Panel PlayerRow(ulong id, string name, byte[] avatar)
    {
        bool mine = id == _online.LocalId;
        var row = new Panel { Color = mine ? Rgba.Of(34, 38, 56, 240) : Rgba.Of(24, 27, 42, 240), Size = new Vector2(Inner - 12, AvatarSize + 16) };
        if (avatar is { Length: 64 * 64 * 4 })
            row.Add(new Image { Texture = Rat.Graphics.Texture2D.FromRgba(64, 64, avatar, mipmaps: false, repeat: false), Size = new Vector2(AvatarSize), Anchor = Rat.UI.Anchor.MiddleLeft, Offset = new Vector2(8, 0) });
        else
            row.Add(new Panel { Color = Theme.CardBorder, Size = new Vector2(AvatarSize), Anchor = Rat.UI.Anchor.MiddleLeft, Offset = new Vector2(8, 0) });
        var label = row.Add(new Label(name, 24) { Color = Theme.Text, Anchor = Rat.UI.Anchor.MiddleLeft, Offset = new Vector2(8 + AvatarSize + 14, 0) });
        var tag = mine ? "(you)" : id == _online.HostId ? "(host)" : null;
        if (tag != null)
        {
            var tags = row.Add(new Panel { Layout = StackLayout.Horizontal, Spacing = 6, FitContent = true, Anchor = Rat.UI.Anchor.MiddleLeft, Offset = label.Offset });
            row.Remove(label);
            tags.Add(label);
            label.Offset = Vector2.Zero;
            tags.Add(new Label(tag, 18) { Color = Theme.Muted, Anchor = Rat.UI.Anchor.MiddleLeft });
        }
        return row;
    }

    /// <summary>Dims START and says why while the host can't start yet.</summary>
    void UpdateStartHint()
    {
        bool waiting = _builtForHost == true && !_online.CanStartGame;
        _startHint.Text = waiting ? $"Waiting for players - at least {_online.MinPlayersToStart} are needed to start" : "";
        _start.Enabled = !waiting;
    }
}

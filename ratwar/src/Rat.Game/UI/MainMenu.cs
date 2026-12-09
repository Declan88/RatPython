using System.Numerics;
using Rat.Online;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// The main menu (lobby_menu.py). A sidebar on the left holds the logo, who you are (or why online play is off, with
/// Reconnect), and HOST / JOIN (with online play) over START SINGLEPLAYER; the right is left to the 3D rat, with the
/// wardrobe (hat) under it and buttons for the fur colour and settings cards. JOIN opens a full-screen, searchable
/// list of lobbies (refreshed every few seconds while open, a password asked for where there is one). A hosted or
/// joined lobby goes to the lobby room (<c>onLobbyReady</c>); singleplayer starts the main map straight away.
/// The wardrobe's picks are saved in the settings.
/// </summary>
public sealed class MainMenu : Panel
{
    public const float RefreshSeconds = 6, PlayButtonHeight = 84, PlayButtonSpacing = 14, DefaultBrightness = 0.45f;
    public const int MaxPlayers = 10;
    public const string DefaultLobbyName = "Rat King Lobby";
    const float W = 700, Inset = 80;

    readonly OnlineSession _online;
    readonly IReadOnlyList<string> _hats;
    readonly Action<string, string> _onStart;
    readonly Action _onLobbyReady;

    readonly Panel _sidebar, _stage, _profile, _mpButtons, _colorCard, _settingsCard, _joinPanel, _passwordPanel;
    readonly Button _palette, _gear;
    readonly ScrollBox _list;
    readonly TextInput _search, _password;
    readonly Label _status, _listStatus, _passwordPrompt;
    readonly ColorWheel _wheel;
    readonly Slider _brightness;
    readonly Vector4 _buttonColor = new Button().Color;
    Label _nameLabel;
    IReadOnlyList<LobbyInfo> _lobbies = [];
    LobbyInfo _selected;   // a listed lobby waiting on its password
    bool _searching, _busy;
    float _sinceRefresh;

    public MainMenu(OnlineSession online, IReadOnlyList<string> hats, Action<string, string> onStart, Action onLobbyReady)
    {
        (_online, _hats, _onStart, _onLobbyReady) = (online, hats, onStart, onLobbyReady);
        Name = "main_menu";
        SizeFraction = Vector2.One;

        // Left: the sidebar, with an accent edge.
        _sidebar = Add(new Panel { Color = Theme.Sidebar, Size = new Vector2(Theme.SidebarWidth, 0), SizeFraction = new Vector2(0, 1) });
        _sidebar.Add(new Panel { Color = Theme.Accent, Size = new Vector2(4, 0), SizeFraction = new Vector2(0, 1), Anchor = Rat.UI.Anchor.TopRight });
        var column = _sidebar.Add(new Panel { Offset = new Vector2(Inset, 50), Layout = StackLayout.Vertical, Spacing = 14, FitContent = true });
        column.Add(new Image("icon/logo.png") { Size = new Vector2(480, 270) });
        _profile = column.Add(new Panel { Layout = StackLayout.Horizontal, Spacing = 12, FitContent = true });
        RebuildProfile();

        var middle = _sidebar.Add(new Panel
        {
            Anchor = Rat.UI.Anchor.MiddleLeft, Offset = new Vector2(Inset, 0), Layout = StackLayout.Vertical, Spacing = PlayButtonSpacing, FitContent = true,
        });
        _mpButtons = middle.Add(new Panel { Layout = StackLayout.Vertical, Spacing = PlayButtonSpacing, FitContent = true });
        _mpButtons.Add(new Button("HOST", Host, 40) { Size = new Vector2(W + 36, PlayButtonHeight) });
        _mpButtons.Add(new Button("JOIN", ToggleJoin, 40) { Size = new Vector2(W + 36, PlayButtonHeight) });
        middle.Add(new Button("START SINGLEPLAYER", StartSingleplayer, 36) { Size = new Vector2(W + 36, PlayButtonHeight) });
        _status = _sidebar.Add(new Label("", 26) { Color = Theme.Warn, Anchor = Rat.UI.Anchor.MiddleLeft, Pivot = Vector2.Zero });
        _sidebar.Add(new Label($"v{RatGameInstance.Version}", 22) { Color = Theme.Muted, Anchor = Rat.UI.Anchor.BottomLeft, Offset = new Vector2(Inset, -30) });

        // Right: the stage around the 3D rat.
        _stage = Add(new Panel { Anchor = Rat.UI.Anchor.TopRight, Size = new Vector2(-Theme.SidebarWidth, 0), SizeFraction = Vector2.One });
        BuildWardrobe();
        _colorCard = _stage.Add(Card(Rat.UI.Anchor.MiddleRight, new Vector2(-40, 0), center: true));
        _colorCard.Pivot = new Vector2(1, 0.5f);
        _palette = _stage.Add(IconButton("textures/ui/palette.png", () => OpenCard(_colorCard, !_colorCard.Visible), new Vector2(-40, 40)));
        _settingsCard = _stage.Add(Card(Rat.UI.Anchor.TopRight, new Vector2(-40, 140), center: false));
        _gear = _stage.Add(IconButton("textures/ui/settings.png", () => OpenCard(_settingsCard, !_settingsCard.Visible), new Vector2(-140, 40)));
        SettingsPanel.AddTo(_settingsCard);
        _colorCard.Add(new Label("FUR COLOR", 28) { Color = Theme.Accent });
        _wheel = _colorCard.Add(new ColorWheel(0, 0, DefaultBrightness, (_, _) => ApplyColor()) { Size = new Vector2(260, 260) });
        _colorCard.Add(new Label("Brightness", 22) { Color = Theme.Muted });
        _brightness = _colorCard.Add(new Slider(DefaultBrightness, 0.15f, 1f, onChange: v =>
        {
            _wheel.Value = v;
            ApplyColor();
        }) { Size = new Vector2(260, 34) });
        _colorCard.Add(new Button("Default colors", ResetColor, 26) { Size = new Vector2(260, 54) });
        if (RatSettings.Current.Fur is { } fur)
        {
            var (h, s, v) = RgbToHsv(fur);
            _wheel.SetHS(h, s);
            _wheel.Value = v;
            _brightness.SetValue(v, notify: false);
        }

        // The join window: full screen over everything (added last).
        _joinPanel = Add(new Panel { Color = Theme.Sidebar, SizeFraction = Vector2.One, Visible = false });
        var card = _joinPanel.Add(new Panel
        {
            Color = Theme.Card, Layout = StackLayout.Vertical, Spacing = 10, Padding = 18, Size = new Vector2(-160, -240), SizeFraction = Vector2.One,
            Anchor = Rat.UI.Anchor.Center,
        });
        var searchRow = card.Add(new Panel { Layout = StackLayout.Horizontal, Spacing = 10, FitContent = true, SizeFraction = new Vector2(1, 0) });
        _search = searchRow.Add(new TextInput("", "Search lobby name...", 26) { MaxLength = 24, Size = new Vector2(-170, 54), SizeFraction = new Vector2(1, 0) });
        _search.OnChange = _ => RebuildRows();
        searchRow.Add(new Button("Refresh", Refresh, 26) { Size = new Vector2(150, 54) });
        var header = card.Add(new Panel { Size = new Vector2(-22, 26), SizeFraction = new Vector2(1, 0), Offset = new Vector2(6, 0) });
        header.Add(new Label("Lobby", 22) { Color = Theme.Muted, Anchor = new Vector2(0, 0.5f), Offset = new Vector2(12, 0) });
        header.Add(new Label("Map", 22) { Color = Theme.Muted, Anchor = new Vector2(0.56f, 0.5f), Pivot = new Vector2(0, 0.5f) });
        header.Add(new Label("Players", 22) { Color = Theme.Muted, Anchor = new Vector2(0.86f, 0.5f), Pivot = new Vector2(0, 0.5f) });
        _list = card.Add(new ScrollBox { Size = new Vector2(0, -150), SizeFraction = Vector2.One, Padding = 6, Spacing = 8 });
        _listStatus = card.Add(new Label("", 24) { Color = Theme.Muted });
        _passwordPanel = card.Add(new Panel { Layout = StackLayout.Vertical, Spacing = 8, FitContent = true, Visible = false });
        _passwordPrompt = _passwordPanel.Add(new Label("", 24) { Color = Theme.Warn });
        var entry = _passwordPanel.Add(new Panel { Layout = StackLayout.Horizontal, Spacing = 10, FitContent = true });
        _password = entry.Add(new TextInput("", "Password", 26) { Password = true, MaxLength = 24, Size = new Vector2(W - 240, 54) });
        _password.OnSubmit = _ => SubmitPassword();
        entry.Add(new Button("Join", SubmitPassword, 26) { Size = new Vector2(110, 54) });
        entry.Add(new Button("Cancel", CancelPassword, 26) { Size = new Vector2(110, 54) });
        _joinPanel.Add(new Button("Back", ToggleJoin, 30) { Size = new Vector2(160, 60), Offset = new Vector2(40, 40) });

        UpdatePlayButtons();
    }

    // ------------------------------------------------------------------ for tests and the HUD

    /// <summary>The line under the play buttons (what went wrong, or what's happening).</summary>
    public string Status
    {
        get => _status.Text;
        set => _status.Text = value ?? "";
    }
    public bool JoinOpen => _joinPanel.Visible;
    public bool MultiplayerShown => _mpButtons.Visible;
    public bool PasswordAsked => _passwordPanel.Visible;
    public string ListStatus => _listStatus.Text;
    /// <summary>The lobby rows as shown (their names).</summary>
    public IReadOnlyList<string> Rows => _list.Children.Select(r => ((Label)r.Children[0]).Text).ToList();
    public bool ColorCardOpen => _colorCard.Visible;
    public bool SettingsCardOpen => _settingsCard.Visible;

    /// <summary>Picks a listed lobby, as clicking its row does.</summary>
    public void Select(string name) => Select(VisibleLobbies().First(l => l.Name == name));

    public void Search(string text) => _search.SetText(text);

    public void EnterPassword(string text)
    {
        _password.SetText(text, notify: false);
        SubmitPassword();
    }

    /// <summary>The wardrobe's hat dropdown picks <paramref name="index"/> (0: none).</summary>
    public void PickHat(int index) => _hatDropdown.SetSelected(index);

    public void PickColor(float hue, float saturation, float brightness)
    {
        _wheel.SetHS(hue, saturation);
        _brightness.SetValue(brightness);
    }

    public void ResetColor()
    {
        _wheel.SetHS(0, 0);
        _wheel.Value = DefaultBrightness;
        _brightness.SetValue(DefaultBrightness, notify: false);
        SaveLook(RatSettings.Current.Hat, null);
    }

    public void OpenColorCard(bool open) => OpenCard(_colorCard, open);
    public void OpenSettingsCard(bool open) => OpenCard(_settingsCard, open);

    /// <summary>Goes to the lobby room (we're in a lobby already: back from its match).</summary>
    public void ShowLobby() => _onLobbyReady?.Invoke();

    // ------------------------------------------------------------------ profile

    void RebuildProfile()
    {
        _profile.ClearChildren();
        _nameLabel = null;
        if (_online.Available)
        {
            var avatar = _profile.Add(new Image { Size = new Vector2(48, 48), Anchor = Rat.UI.Anchor.MiddleLeft });
            if (_online.AvatarRgba(_online.LocalId) is { Length: 64 * 64 * 4 } rgba)
                avatar.Texture = Rat.Graphics.Texture2D.FromRgba(64, 64, rgba, mipmaps: false, repeat: false);
            _nameLabel = _profile.Add(new Label(_online.LocalName ?? "...", 24) { Color = Theme.Text, Anchor = Rat.UI.Anchor.MiddleLeft });
            return;
        }
        var warn = _profile.Add(new Panel { Layout = StackLayout.Vertical, Spacing = 8, FitContent = true });
        warn.Add(new Label("Online play is off: open Steam and press Reconnect", 20) { Color = Theme.Warn });
        if (_online.InitError is { Length: > 0 } error) warn.Add(new Label($"({error})", 16) { Color = Theme.Warn });
        warn.Add(new Button("Reconnect", Reconnect, 22) { Size = new Vector2(220, 44) });
    }

    /// <summary>The Reconnect button.</summary>
    public void Reconnect()
    {
        if (!_online.Reconnect()) return;
        RebuildProfile();
        UpdatePlayButtons();
    }

    /// <summary>HOST and JOIN only with online play; singleplayer always, under them. The status line hangs under
    /// however many buttons show (the stack is centred on the sidebar's middle), so showing it never moves them.</summary>
    void UpdatePlayButtons()
    {
        bool online = _online.Available;
        _mpButtons.Visible = online;
        if (!online) SetJoinVisible(false);
        int count = online ? 3 : 1;
        float height = count * PlayButtonHeight + (count - 1) * PlayButtonSpacing;
        _status.Offset = new Vector2(Inset, height / 2 + PlayButtonSpacing);
    }

    public void StartSingleplayer()
    {
        var mode = MatchCatalog.Mode(MatchCatalog.DefaultMode)?.Id ?? MatchCatalog.Modes[0].Id;
        _onStart?.Invoke(MatchCatalog.CoerceMap(mode, MatchCatalog.DefaultMap), mode);
    }

    // ------------------------------------------------------------------ wardrobe, colour, settings

    Dropdown _hatDropdown;

    void BuildWardrobe()
    {
        var card = _stage.Add(new Panel
        {
            Color = Theme.Card, Anchor = new Vector2(0.5f, 0.84f), Pivot = new Vector2(0.5f, 0), Layout = StackLayout.Vertical, Spacing = 10,
            Padding = 22, Align = StackAlign.Center, FitContent = true,
        });
        card.Add(new Label("WARDROBE", 28) { Color = Theme.Accent });
        int current = Math.Max(0, _hats.ToList().IndexOf(RatSettings.Current.Hat ?? "") + 1);
        _hatDropdown = card.Add(new Dropdown(["No hat", .. _hats.Select(HatDisplayName)], current,
            (index, _) => SaveLook(index > 0 ? _hats[index - 1] : "", RatSettings.Current.Fur), 30)
        {
            Size = new Vector2(400, 62), HighlightColor = Theme.AccentDim,
        });
    }

    /// <summary>"cowboy_hat" as "Cowboy Hat".</summary>
    public static string HatDisplayName(string hat) =>
        string.Join(' ', hat.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    static void SaveLook(string hat, Vector3? fur)
    {
        var s = RatSettings.Current;
        s.Hat = hat ?? "";
        s.Fur = fur;
        s.Save();
    }

    void ApplyColor() => SaveLook(RatSettings.Current.Hat, ColorWheel.HsvToRgb(_wheel.Hue, _wheel.Saturation, _wheel.Value));

    Panel Card(Vector2 anchor, Vector2 offset, bool center) => new()
    {
        Color = Theme.Card, Anchor = anchor, Offset = offset, Layout = StackLayout.Vertical, Spacing = 12, Padding = 22, FitContent = true,
        Align = center ? StackAlign.Center : StackAlign.Start, Visible = false,
    };

    Button IconButton(string icon, Action onClick, Vector2 offset)
    {
        var b = new Button("", onClick) { Size = new Vector2(80, 80), Anchor = Rat.UI.Anchor.TopRight, Offset = offset };
        b.Add(new Image(icon) { Size = new Vector2(56, 56), Anchor = Rat.UI.Anchor.Center });
        return b;
    }

    /// <summary>B: the password prompt, then the lobby list, then an open card.</summary>
    public override bool OnBack()
    {
        if (_passwordPanel.Visible) CancelPassword();
        else if (_joinPanel.Visible) SetJoinVisible(false);
        else if (_colorCard.Visible || _settingsCard.Visible) OpenCard(_colorCard.Visible ? _colorCard : _settingsCard, false);
        else return false;
        return true;
    }

    /// <summary>The colour and settings cards share the space: one open at a time.</summary>
    void OpenCard(Panel card, bool open)
    {
        foreach (var (c, b) in new[] { (_colorCard, _palette), (_settingsCard, _gear) })
        {
            c.Visible = c == card ? open : c.Visible && !open;
            b.Color = c.Visible ? Theme.AccentDim : _buttonColor;
        }
    }

    public static (float H, float S, float V) RgbToHsv(Vector3 rgb)
    {
        float max = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z)), min = MathF.Min(rgb.X, MathF.Min(rgb.Y, rgb.Z)), d = max - min;
        float h = 0;
        if (d > 1e-6f)
        {
            if (max == rgb.X) h = (rgb.Y - rgb.Z) / d % 6f;
            else if (max == rgb.Y) h = (rgb.Z - rgb.X) / d + 2f;
            else h = (rgb.X - rgb.Y) / d + 4f;
            h /= 6f;
            if (h < 0) h += 1f;
        }
        return (h, max > 0 ? d / max : 0, max);
    }

    // ------------------------------------------------------------------ host / join

    void SetJoinVisible(bool show)
    {
        // The join window is translucent like the sidebar: hide the rest so it doesn't show through.
        _joinPanel.Visible = show;
        _sidebar.Visible = !show;
        _stage.Visible = !show;
    }

    /// <summary>Both need online play: checked before anything opens, so nobody fills a form in for nothing.</summary>
    bool OnlineReady()
    {
        if (_online.Available) return true;
        SetJoinVisible(false);
        CancelPassword();
        _status.Text = "Online play is off - start Steam, then press Reconnect";
        return false;
    }

    public void Host()
    {
        if (!OnlineReady() || _busy) return;
        SetJoinVisible(false);
        CancelPassword();
        var mode = MatchCatalog.Mode("cheese_war")?.Id ?? MatchCatalog.Modes[0].Id;
        var map = MatchCatalog.CoerceMap(mode, MatchCatalog.DefaultMap);
        _busy = true;
        _status.Text = "Creating lobby...";
        _online.HostLobby(new LobbySettings(DefaultLobbyName, map, mode, MaxPlayers), (ok, info) =>
        {
            _busy = false;
            _status.Text = ok ? "" : $"Couldn't create lobby: {info}";
            if (ok) _onLobbyReady?.Invoke();
        });
    }

    public void ToggleJoin()
    {
        if (!OnlineReady()) return;
        bool show = !_joinPanel.Visible;
        SetJoinVisible(show);
        _status.Text = "";
        CancelPassword();
        if (show) Refresh();
    }

    public void Refresh()
    {
        _searching = true;
        _sinceRefresh = 0;
        UpdateListStatus();
        _online.FindLobbies((lobbies, error) =>
        {
            _searching = false;
            if (error != null) _status.Text = $"Couldn't search for lobbies: {error}";
            _lobbies = error != null ? [] : lobbies;
            RebuildRows();
        });
    }

    /// <summary>Lobbies on maps we have, matching the search, by name.</summary>
    IEnumerable<LobbyInfo> VisibleLobbies()
    {
        var query = _search.Text.Trim();
        return _lobbies.Where(l => MatchCatalog.Map(l.Map) != null && l.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase);
    }

    void RebuildRows()
    {
        _list.ClearChildren();
        foreach (var lobby in VisibleLobbies()) _list.Add(Row(lobby));
        UpdateListStatus();
    }

    void UpdateListStatus()
    {
        int count = _list.Children.Count;
        _listStatus.Text = count > 0 ? $"{count} lobb{(count == 1 ? "y" : "ies")}"
            : _searching ? "Searching..."
            : _search.Text.Trim().Length == 0 ? "No lobbies found" : "No lobbies match your search";
    }

    Button Row(LobbyInfo lobby)
    {
        var color = lobby.IsFull || !lobby.Compatible ? Theme.Muted : Vector4.One;
        var row = new Button("", () => Select(lobby)) { Size = new Vector2(0, 52), SizeFraction = new Vector2(1, 0) };
        row.Remove(row.Label);
        // Another version's lobby stays listed (so it's clear it exists and why it can't be joined), greyed out.
        row.Add(new Label(lobby.Name + (lobby.Compatible ? "" : $"  (v{lobby.Version ?? "?"})"), 26) { Color = color, Anchor = new Vector2(0, 0.5f), Offset = new Vector2(12, 0) });
        row.Add(new Label(MatchCatalog.Map(lobby.Map)?.DisplayName ?? lobby.Map, 24) { Color = color, Anchor = new Vector2(0.56f, 0.5f), Pivot = new Vector2(0, 0.5f) });
        row.Add(new Label($"{lobby.Players}/{(lobby.MaxPlayers > 0 ? lobby.MaxPlayers : "?")}", 24) { Color = color, Anchor = new Vector2(0.86f, 0.5f), Pivot = new Vector2(0, 0.5f) });
        if (lobby.HasPassword) row.Add(new Label("PW", 22) { Color = Theme.Warn, Anchor = new Vector2(1, 0.5f), Offset = new Vector2(-8, 0) });
        return row;
    }

    void Select(LobbyInfo lobby)
    {
        if (_busy) return;
        if (!lobby.Compatible)
        {
            _status.Text = $"That lobby is on version {lobby.Version ?? "older"} - you're on {RatGameInstance.Version} (everyone needs the same version)";
            return;
        }
        if (lobby.IsFull)
        {
            _status.Text = "That lobby is full";
            return;
        }
        _status.Text = "";
        if (!lobby.HasPassword)
        {
            Join(lobby);
            return;
        }
        _selected = lobby;
        _passwordPrompt.Text = $"Password for {lobby.Name}";
        _password.SetText("", notify: false);
        _passwordPanel.Visible = true;
        _list.Size = new Vector2(0, -256);   // room for the prompt
        Manager?.SetFocus(_password);
    }

    void SubmitPassword()
    {
        if (_selected is not { } lobby) return;
        if (_online.CheckPassword(lobby, _password.Text))
        {
            CancelPassword();
            Join(lobby);
        }
        else
        {
            _status.Text = "Wrong password";
            _password.SetText("", notify: false);
        }
    }

    void CancelPassword()
    {
        _selected = null;
        _passwordPanel.Visible = false;
        _list.Size = new Vector2(0, -150);
        if (Manager?.Focus == _password) Manager.SetFocus(null);
    }

    void Join(LobbyInfo lobby)
    {
        _busy = true;
        _status.Text = $"Joining {lobby.Name}...";
        _online.JoinLobby(lobby, (ok, result) =>
        {
            _busy = false;
            _status.Text = ok ? "" : $"Couldn't join: {result}";
            if (ok)
            {
                SetJoinVisible(false);
                _onLobbyReady?.Invoke();
            }
        });
    }

    // ------------------------------------------------------------------ per frame

    /// <summary>Keeps the name current (it loads lazily) and refreshes the lobby list every few seconds while the join
    /// window is open (not mid-click: a rebuilt row would swallow the press).</summary>
    public void Update(float dt)
    {
        if (_nameLabel != null) _nameLabel.Text = _online.LocalName ?? "...";
        if (!Visible || !_joinPanel.Visible || _busy || _searching || Manager?.IsPressing == true) return;
        _sinceRefresh += dt;
        if (_sinceRefresh >= RefreshSeconds) Refresh();
    }
}

using System.Numerics;
using Rat.Framework;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// The player options as controls (settings_panel.py), shared by the main menu and the pause menu so both offer the
/// same ones. Changes apply at once and are saved. One tab per category; the page area is as big as the biggest
/// tab's, so switching tabs never resizes the card.
/// </summary>
public static class SettingsPanel
{
    const float Width = 440, TabGap = 8, CheckSize = 34, TextSize = 24, NoteSize = 18, HeadingSize = 18;
    const int FpsMin = 30, FpsMax = 300, FpsStep = 10, FpsUncappedStop = FpsMax + FpsStep;

    /// <summary>Measures as the biggest of its pages, shown or not.</summary>
    sealed class Pages : Panel
    {
        public override Vector2 Measure(Canvas canvas, Vector2 parent)
        {
            var size = Vector2.Zero;
            foreach (var page in Children)
            {
                bool shown = page.Visible;
                page.Visible = true;
                size = Vector2.Max(size, page.Measure(canvas, parent));
                page.Visible = shown;
            }
            return size;
        }
    }

    /// <summary>Adds a title, the category tabs, and the first category's page to <paramref name="card"/> (a vertical
    /// panel).</summary>
    public static void AddTo(Panel card)
    {
        var s = RatSettings.Current;
        card.Add(new Label("SETTINGS", 30) { Color = Theme.Accent, Font = Font.Title });
        var tabs = card.Add(new Panel { Layout = StackLayout.Horizontal, Spacing = TabGap, FitContent = true });
        card.Add(new Panel { Size = new Vector2(Width, 2), Color = Theme.CardBorder });
        var pages = card.Add(new Pages());
        (string Title, Action<Panel> Build)[] categories = [("VIDEO", Video), ("HUD", Hud), ("CONTROLLER", Controller)];
        float tabWidth = (Width - TabGap * (categories.Length - 1)) / categories.Length;
        var buttons = new List<Button>();
        var normal = new Button().Color;
        void Show(int index)
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                pages.Children[i].Visible = i == index;
                buttons[i].Color = i == index ? Theme.AccentDim : normal;
            }
        }
        for (int i = 0; i < categories.Length; i++)
        {
            int index = i;
            buttons.Add(tabs.Add(new Button(categories[i].Title, () => Show(index), 21) { Size = new Vector2(tabWidth, 44) }));
            var page = pages.Add(new Panel { Layout = StackLayout.Vertical, Spacing = 10, FitContent = true });
            categories[i].Build(page);
        }
        Show(0);
    }

    static void Heading(Panel page, string text)
    {
        if (page.Children.Count > 0) page.Add(new Panel { Size = new Vector2(1, 6) });
        page.Add(new Label(text.ToUpperInvariant(), HeadingSize) { Color = Theme.Accent });
    }

    static Label Note(Panel parent, string text, float indent = 0) =>
        parent.Add(new Label(text, NoteSize) { Color = Theme.Muted, Offset = new Vector2(indent, 0) });

    static Checkbox Option(Panel page, string text, Func<bool> get, Action<bool> set, string note = null)
    {
        var row = page.Add(new Panel { Layout = StackLayout.Vertical, FitContent = true });
        var box = row.Add(new Checkbox(text, get(), v =>
        {
            set(v);
            RatSettings.Current.Changed();
        }, TextSize) { Size = new Vector2(Width, CheckSize) });
        if (note != null) Note(row, note, CheckSize + 10);
        return box;
    }

    static (Slider Slider, Label Value) SliderRow(Panel page, string text, Slider slider, string note = null)
    {
        var head = page.Add(new Panel { Size = new Vector2(Width, 30) });
        head.Add(new Label(text, TextSize) { Anchor = Anchor.MiddleLeft });
        var value = head.Add(new Label("", TextSize) { Color = Theme.Accent, Anchor = Anchor.MiddleRight });
        slider.Size = new Vector2(Width, 28);
        page.Add(slider);
        if (note != null) Note(page, note);
        return (slider, value);
    }

    static void Video(Panel page)
    {
        var s = RatSettings.Current;
        Heading(page, "Frame rate");
        FrameRate(page);
        Heading(page, "Graphics");
        Option(page, "Reflections (SSR)", () => s.Ssr, v => s.Ssr = v, "Off: water uses a cheap reflection.");
        Option(page, "Gibs on death", () => s.Gibs, v => s.Gibs = v, "Off: deaths are a blood burst instead.");
        Option(page, "Bloom", () => s.Bloom, v => s.Bloom = v, "Off: lights and bright effects don't glow.");
    }

    /// <summary>A slider from 30 to 300 (its last stop: uncapped) and a "match the monitor" box, the default.</summary>
    static void FrameRate(Panel page)
    {
        var s = RatSettings.Current;
        int MonitorRate() => Math.Clamp((int)MathF.Round(Engine.Instance?.Viewport?.Window.RefreshRate ?? 60), FpsMin, FpsMax);
        Label value = null;
        Checkbox match = null;
        Slider slider = null;
        void ShowValue() => value.Text = s.FpsLimit < 0 ? "Uncapped" : s.FpsLimit == 0 ? $"Monitor ({MonitorRate()} FPS)" : $"{s.FpsLimit} FPS";
        int start = s.FpsLimit < 0 ? FpsUncappedStop : s.FpsLimit == 0 ? MonitorRate() : s.FpsLimit;
        (slider, value) = SliderRow(page, "Max frame rate", new Slider(start, FpsMin, FpsUncappedStop, FpsStep, position =>
        {
            s.FpsLimit = position >= FpsUncappedStop ? -1 : (int)position;
            match.Checked = false;
            ShowValue();
            s.Changed();
        }));
        match = page.Add(new Checkbox("Match monitor refresh rate", s.FpsLimit == 0, on =>
        {
            s.FpsLimit = on ? 0 : MonitorRate();
            slider.SetValue(MonitorRate(), notify: false);
            ShowValue();
            s.Changed();
        }, TextSize) { Size = new Vector2(Width, CheckSize) });
        ShowValue();
    }

    static void Hud(Panel page)
    {
        var s = RatSettings.Current;
        Heading(page, "Damage numbers");
        Option(page, "Show damage numbers", () => s.DamageNumbers, v => s.DamageNumbers = v, "The damage each hit does, over the player hit.");
        Option(page, "Combine hit + explosion damage", () => s.CombineExplosionDamage, v => s.CombineExplosionDamage = v,
            "One total for a hit and its blast, not two numbers.");
    }

    static void Controller(Panel page)
    {
        var s = RatSettings.Current;
        Heading(page, "Aiming");
        Label value = null;
        (_, value) = SliderRow(page, "Look sensitivity", new Slider(s.ControllerSensitivity, 0.3f, 2.5f, 0.05f, v =>
        {
            s.ControllerSensitivity = MathF.Round(v, 2);
            value.Text = $"{s.ControllerSensitivity:0.00}x";
            s.Changed();
        }), "How fast the right stick turns the view.");
        value.Text = $"{s.ControllerSensitivity:0.00}x";
        Option(page, "Invert look up/down", () => s.ControllerInvertY, v => s.ControllerInvertY = v, "Pushing the stick up looks down.");
        Option(page, "Aim assist", () => s.AimAssist, v => s.AimAssist = v, "Pulls your aim onto players near the crosshair.");
        Heading(page, "Feedback");
        Option(page, "Vibration", () => s.ControllerVibration, v => s.ControllerVibration = v, "Rumble when you shoot, hit, get hit and die.");
    }
}

/// <summary>The in-game pause menu (pause_menu.py): resume, settings, disconnect, quit. The game keeps running behind
/// it (it is a multiplayer game; nothing can be frozen).</summary>
public class PauseMenu : Panel
{
    readonly Panel _settings;
    readonly Action _onResume;

    public PauseMenu(Action onResume, Action onDisconnect, Action onQuit)
    {
        _onResume = onResume;
        SizeFraction = Vector2.One;
        Color = Rgba.Of(0, 0, 0, 150);
        Visible = false;
        var card = Add(new Panel
        {
            Color = Theme.Card, Anchor = UI.Anchor.Center, Layout = StackLayout.Vertical, Spacing = 14, Padding = 28,
            Align = StackAlign.Center, FitContent = true,
        });
        card.Add(new Label("PAUSED", 64) { Color = Theme.Accent, Font = Font.Title });
        card.Add(new Panel { Size = new Vector2(1, 8) });
        _settings = Add(new Panel
        {
            Color = Theme.Card, Anchor = UI.Anchor.Center, Offset = new Vector2(480, 0), Layout = StackLayout.Vertical,
            Spacing = 14, Padding = 22, FitContent = true, Visible = false,
        });
        SettingsPanel.AddTo(_settings);
        foreach (var (text, action) in new[] { ("RESUME", onResume), ("SETTINGS", ToggleSettings), ("DISCONNECT", onDisconnect), ("QUIT GAME", onQuit) })
            card.Add(new Button(text, action, 34) { Size = new Vector2(420, 72) });
    }

    public void ToggleSettings() => _settings.Visible = !_settings.Visible;
    public bool SettingsOpen => _settings.Visible;

    /// <summary>B: closes the settings card, then resumes.</summary>
    public override bool OnBack()
    {
        if (_settings.Visible) _settings.Visible = false;
        else _onResume?.Invoke();
        return true;
    }

    public void SetOpen(bool open)
    {
        Visible = open;
        if (!open) _settings.Visible = false;   // reopens without the settings card
    }
}

/// <summary>
/// The hold-Tab player list (scoreboard.py): everyone in the match, best first, with kills, deaths and K/D in
/// fixed-width centred columns (so 3 and 12 line up), plus any columns the mode adds. Rebuilt only when a row
/// changes.
/// </summary>
public class Scoreboard : Panel
{
    const float StatWidth = 56, StatGap = 10, StatInset = 10, StatFont = 22, AvatarSize = 48, AvatarPad = 6;
    const float NameWidth = 190, NameFont = 24, NameMinFont = 14, YouTagWidth = 56, ExtraWidth = 72, ValueNudge = 4;
    const float NameX = AvatarPad + AvatarSize + 14;
    string _signature;

    public Scoreboard()
    {
        Color = Theme.Card;
        Anchor = UI.Anchor.TopCenter;
        Offset = new Vector2(0, 140);
        Layout = StackLayout.Vertical;
        Spacing = 8;
        Padding = 18;
        FitContent = true;
        Visible = false;
    }

    /// <summary>A row of the board: name, whether it is us, kills, deaths, and the mode's extra values.</summary>
    public readonly record struct Row(string Name, bool Mine, int Kills, int Deaths, int[] Extras);

    /// <summary>Rebuilds the rows if anything in them changed. <paramref name="columns"/> are the mode's extra column
    /// headings.</summary>
    public void Refresh(IReadOnlyList<Row> rows, IReadOnlyList<string> columns)
    {
        var sig = string.Join("|", columns) + "#" + string.Join("|", rows.Select(r => $"{r.Name},{r.Mine},{r.Kills},{r.Deaths},{string.Join(",", r.Extras)}"));
        if (sig == _signature) return;
        _signature = sig;
        ClearChildren();
        int extra = columns.Count;
        var (k, d, kd, extras) = ColumnOffsets(extra);
        float rowW = RowWidth(extra);
        Add(new Label($"Players ({rows.Count})", 26) { Color = Theme.Accent });
        var header = Add(new Panel { Size = new Vector2(rowW, 22) });
        header.Add(StatBox("K", Theme.Muted, 16, k));
        header.Add(StatBox("D", Theme.Muted, 16, d));
        header.Add(StatBox("KD", Theme.Muted, 16, kd));
        for (int i = 0; i < extra; i++) header.Add(StatBox(columns[i], Theme.Muted, 16, extras[i], ExtraWidth));
        foreach (var r in rows) Add(BuildRow(r, extra));
    }

    static float RowWidth(int extra) =>
        NameX + NameWidth + StatInset + 3 * StatWidth + extra * ExtraWidth + (3 + extra - 1) * StatGap;

    static (float K, float D, float KD, float[] Extras) ColumnOffsets(int extra)
    {
        float offset = -StatInset;
        var extras = new float[extra];
        for (int i = extra - 1; i >= 0; i--)
        {
            extras[i] = offset;
            offset -= ExtraWidth + StatGap;
        }
        float kd = offset, d = kd - StatWidth - StatGap, k = d - StatWidth - StatGap;
        return (k, d, kd, extras);
    }

    /// <summary>A fixed-width box with its text centred, its right edge <paramref name="right"/> from the row's.</summary>
    static Label StatBox(string text, Vector4 color, float size, float right, float width = StatWidth) => new FittedLabel(text, size)
    {
        Color = color, TextAlign = TextAlign.Center, BoxWidth = width,
        Anchor = new Vector2(1, 0.5f), Pivot = new Vector2(1, 0.5f), Offset = new Vector2(right, 0),
    };

    Panel BuildRow(Row r, int extra)
    {
        var (k, d, kd, extras) = ColumnOffsets(extra);
        var row = new Panel { Color = r.Mine ? Rgba.Of(34, 38, 56, 240) : Rgba.Of(24, 27, 42, 240), Padding = 6, Size = new Vector2(RowWidth(extra), 60) };
        row.Add(new Panel { Color = Theme.CardBorder, Size = new Vector2(AvatarSize, AvatarSize), Anchor = new Vector2(0, 0.5f), Offset = new Vector2(AvatarPad, 0) });
        var name = row.Add(new FittedLabel(r.Name, NameFont) { Color = Theme.Text, Anchor = new Vector2(0, 0.5f), Offset = new Vector2(NameX, 0), FitWidth = NameWidth - (r.Mine ? YouTagWidth : 0), MinSize = NameMinFont });
        if (r.Mine) row.Add(new YouTag(name) { Anchor = new Vector2(0, 0.5f) });
        string ratio = r.Deaths > 0 ? (r.Kills / (float)r.Deaths).ToString("0.00") : r.Kills.ToString("0.00");
        row.Add(StatBox(r.Kills.ToString(), Theme.Text, StatFont, k + ValueNudge));
        row.Add(StatBox(r.Deaths.ToString(), Theme.Muted, StatFont, d + ValueNudge));
        row.Add(StatBox(ratio, Theme.Accent, StatFont, kd + ValueNudge));
        for (int i = 0; i < extra; i++) row.Add(StatBox(r.Extras.ElementAtOrDefault(i).ToString(), Theme.Text, StatFont, extras[i] + ValueNudge, ExtraWidth));
        return row;
    }

    /// <summary>A label that shrinks (down to <see cref="MinSize"/>) to fit <see cref="FitWidth"/>, and/or sits in a
    /// box <see cref="BoxWidth"/> wide.</summary>
    sealed class FittedLabel : Label
    {
        public float FitWidth, MinSize, BoxWidth;
        float _base;

        public FittedLabel(string text, float size) : base(text, size) => _base = size;

        public override Vector2 Measure(Canvas canvas, Vector2 parent)
        {
            FontSize = _base;
            if (FitWidth > 0)
            {
                float w = canvas.MeasureText(Text, _base, Font).X;
                if (w > FitWidth && w > 0) FontSize = MathF.Max(MinSize, _base * FitWidth / w);
            }
            var size = canvas.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, FontSize, Font);
            return BoxWidth > 0 ? new Vector2(BoxWidth, canvas.LineHeight(FontSize, Font)) : size;
        }
    }

    /// <summary>"(you)", just after the name's own (possibly shrunk) width.</summary>
    sealed class YouTag : Label
    {
        readonly Label _name;
        public YouTag(Label name) : base("(you)", 18) => (_name, Color) = (name, Theme.Muted);

        public override Vector2 Measure(Canvas canvas, Vector2 parent)
        {
            Offset = new Vector2(NameX + _name.Measure(canvas, parent).X + 8, 0);
            return base.Measure(canvas, parent);
        }
    }
}

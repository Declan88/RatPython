using System.Numerics;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// Bottom-right weapon card (weapon_hud.py): the drawn weapon's icon, name and ammo, with a strip of every slot above
/// it (dim, the drawn one bright in an accent frame) once there is more than one to switch between.
/// </summary>
public class WeaponHud : Panel
{
    const float IconAspect = 2, IconSize = 60, SlotIconSize = 30, SlotBorder = 3;
    static readonly Vector4 DimTint = Rgba.Of(160, 160, 160, 140);

    readonly Panel _slotsRow;
    readonly List<(Panel Frame, Image Icon)> _slots = new();
    readonly List<RatWeapon> _slotWeapons = new();
    readonly Image _icon;
    readonly Label _name, _ammo;

    public WeaponHud()
    {
        Anchor = UI.Anchor.BottomRight;
        Offset = new Vector2(-24, -24);
        Layout = StackLayout.Vertical;
        Spacing = 8;
        Align = StackAlign.End;
        FitContent = true;
        _slotsRow = Add(new Panel { Layout = StackLayout.Horizontal, Spacing = 8, FitContent = true, Align = StackAlign.End });
        var card = Add(new Panel { Color = Theme.Card, Layout = StackLayout.Horizontal, Spacing = 14, Padding = 14, Align = StackAlign.Center, FitContent = true });
        _icon = card.Add(new Image { Size = new Vector2(IconSize * IconAspect, IconSize) });
        var text = card.Add(new Panel { Layout = StackLayout.Vertical, Spacing = 2, FitContent = true, Align = StackAlign.End });
        _name = text.Add(new Label("", 20) { Color = Theme.Muted });
        _ammo = text.Add(new Label("", 34) { Color = Theme.Text });
    }

    /// <summary>Shows <paramref name="inventory"/>'s drawn weapon; call each frame while one is out.</summary>
    public void Refresh(WeaponInventoryComponent inventory)
    {
        if (!_slotWeapons.SequenceEqual(inventory.Weapons))
        {
            _slotWeapons.Clear();
            _slotWeapons.AddRange(inventory.Weapons);
            _slotsRow.ClearChildren();
            _slots.Clear();
            foreach (var w in _slotWeapons)
            {
                var frame = _slotsRow.Add(new Panel
                {
                    Padding = SlotBorder,
                    Size = new Vector2(SlotIconSize * IconAspect + 2 * SlotBorder, SlotIconSize + 2 * SlotBorder),
                });
                var icon = frame.Add(new Image(w.Icon) { Size = new Vector2(SlotIconSize * IconAspect, SlotIconSize), Tint = DimTint });
                _slots.Add((frame, icon));
            }
        }
        for (int i = 0; i < _slots.Count; i++)
        {
            bool active = i == inventory.CurrentIndex;
            _slots[i].Frame.Color = active ? Theme.Accent : Rgba.Clear;
            _slots[i].Icon.Tint = active ? Rgba.White : DimTint;
        }
        _slotsRow.Visible = _slots.Count > 1;

        var weapon = inventory.Current;
        if (weapon == null) return;
        _icon.Path = weapon.Icon;
        _name.Text = weapon.DisplayName;
        if (weapon.IsReloading) (_ammo.Text, _ammo.Color) = ("RELOADING", Theme.Warn);
        else if (weapon.MagazineSize > 0) (_ammo.Text, _ammo.Color) = ($"{weapon.Ammo} / {weapon.MagazineSize}", weapon.Ammo > 0 ? Theme.Accent : Theme.Danger);
        else _ammo.Text = "";
    }
}

/// <summary>
/// The kill feed, top left (killfeed.py): "Killer [weapon icon] [headshot] Victim" rows, newest on top, each fading
/// out a few seconds after it appears. Every kill shows, not just ours; our own name is in the accent colour.
/// </summary>
public class KillFeed : Panel
{
    public const float DisplaySeconds = 5, FadeSeconds = 0.6f;
    const int MaxRows = 5;
    const float RowHeight = 48, RowSpacing = 6, IconSize = 32, NameFontSize = 26;
    public string HeadshotIcon = "textures/icons/headshot/headshot.png";

    sealed class Entry
    {
        public double Start;
        public Panel Row;
        public List<(Label Label, Vector4 Color)> Labels = new();
        public List<Image> Images = new();
    }

    readonly List<Entry> _entries = new();   // newest first

    public KillFeed()
    {
        Anchor = UI.Anchor.TopLeft;
        Offset = new Vector2(16, 16);
        Size = new Vector2(460, MaxRows * (RowHeight + RowSpacing));
    }

    public int Count => _entries.Count;

    public void AddKill(string killer, string victim, string weaponIcon, bool headshot, bool killerMine, bool victimMine, double now)
    {
        var e = new Entry { Start = now };
        e.Row = new Panel
        {
            Color = Rgba.Of(10, 11, 18, 160), Layout = StackLayout.Horizontal, Spacing = 10, Padding = 8, Align = StackAlign.Center,
            Size = new Vector2(0, RowHeight), SizeFraction = new Vector2(1, 0),
        };
        void Name(string text, bool mine)
        {
            if (string.IsNullOrEmpty(text)) return;
            var color = mine ? Theme.Accent : Theme.Text;
            e.Labels.Add((e.Row.Add(new Label(text, NameFontSize) { Color = color }), color));
        }
        Name(killer, killerMine);
        if (!string.IsNullOrEmpty(weaponIcon)) e.Images.Add(e.Row.Add(new Image(weaponIcon) { Size = new Vector2(IconSize * 2, IconSize) }));
        if (headshot) e.Images.Add(e.Row.Add(new Image(HeadshotIcon) { Size = new Vector2(IconSize, IconSize) }));
        Name(victim, victimMine);
        Add(e.Row);
        _entries.Insert(0, e);
        while (_entries.Count > MaxRows)
        {
            Remove(_entries[^1].Row);
            _entries.RemoveAt(_entries.Count - 1);
        }
        Reflow();
    }

    /// <summary>Fades rows out and drops the expired ones.</summary>
    public void Update(double now)
    {
        bool changed = false;
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            double age = now - e.Start;
            if (age >= DisplaySeconds + FadeSeconds)
            {
                Remove(e.Row);
                _entries.RemoveAt(i);
                changed = true;
                continue;
            }
            float alpha = age > DisplaySeconds ? 1 - (float)((age - DisplaySeconds) / FadeSeconds) : 1;
            e.Row.Color = e.Row.Color with { W = 140 / 255f * alpha };
            foreach (var (label, color) in e.Labels) label.Color = Rgba.WithAlpha(color, alpha);
            foreach (var image in e.Images) image.Tint = new Vector4(1, 1, 1, alpha);
        }
        if (changed) Reflow();
    }

    void Reflow()
    {
        for (int i = 0; i < _entries.Count; i++) _entries[i].Row.Offset = new Vector2(0, i * (RowHeight + RowSpacing));
    }
}

/// <summary>"YOU DIED" (death_screen.py): the view darkens to red, the title fades in, and a countdown with a bar runs
/// down to the respawn.</summary>
public class DeathScreen : Panel
{
    public float RespawnSeconds = 3, FadeSeconds = 0.6f;
    readonly Label _title, _subtitle;
    readonly ProgressBar _bar;
    double _shownAt = -1;

    public DeathScreen()
    {
        SizeFraction = Vector2.One;
        Visible = false;
        _title = Add(new Label("YOU DIED", 150) { Font = Font.Title, TextAlign = TextAlign.Center, Anchor = UI.Anchor.Center, Offset = new Vector2(0, -70) });
        _subtitle = Add(new Label("", 44) { TextAlign = TextAlign.Center, Anchor = UI.Anchor.Center, Offset = new Vector2(0, 70) });
        _bar = Add(new ProgressBar { Anchor = UI.Anchor.Center, Offset = new Vector2(0, 130), Size = new Vector2(360, 6) });
    }

    public bool Showing => _shownAt >= 0;

    public void Show(double now)
    {
        _shownAt = now;
        Visible = true;
        Update(now);
    }

    public void Hide()
    {
        _shownAt = -1;
        Visible = false;
    }

    public void Update(double now)
    {
        if (_shownAt < 0) return;
        float t = (float)(now - _shownAt);
        float fade = MathF.Min(1, t / FadeSeconds), eased = fade * fade * (3 - 2 * fade);
        Color = new Vector4(30 / 255f, 0, 0, 175 / 255f * eased);
        _title.Color = new Vector4(200 / 255f, 24 / 255f, 24 / 255f, eased);
        float remaining = MathF.Max(0, RespawnSeconds - t);
        _subtitle.Text = remaining > 0 ? $"Respawning in {MathF.Ceiling(remaining)}" : "Respawning...";
        _subtitle.Color = new Vector4(235 / 255f, 225 / 255f, 225 / 255f, 235 / 255f * eased);
        (_bar.Value, _bar.Max) = (t, RespawnSeconds);
        _bar.Color = new Vector4(0, 0, 0, 140 / 255f * eased);
        _bar.FillColor = new Vector4(200 / 255f, 40 / 255f, 40 / 255f, eased);
    }
}

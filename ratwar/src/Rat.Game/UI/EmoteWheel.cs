using System.Numerics;
using Rat.Graphics;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// The radial emote wheel (emote_wheel.py): while its button is held, up to <see cref="SlotsPerPage"/> emote names sit
/// in a ring around the screen centre on a soft disc, and the one in the direction of the mouse (or right stick) from
/// the centre is highlighted; letting go plays it (<see cref="Selected"/>). More emotes make more pages, turned with
/// the mouse wheel. Opening and closing ease one shared progress value, so flicking it open and shut reverses smoothly
/// from wherever it is rather than popping.
/// </summary>
public sealed class EmoteWheel : Widget
{
    public const int SlotsPerPage = 5;
    public const float Radius = 170, DeadZone = 40, FontSize = 30, AnimSeconds = 0.16f, HoverPush = 1.1f;
    const float RingDiameter = Radius * 2 + 110, BackdropAlpha = 60f / 255f;

    static Texture2D _ring;
    readonly Label[] _labels = new Label[SlotsPerPage];
    List<string[]> _pages = [[]];
    int _page;
    int? _hovered;
    float _progress, _from, _target, _animTime = AnimSeconds;

    public EmoteWheel()
    {
        Name = "emote_wheel";
        SizeFraction = Vector2.One;
        Visible = false;
        for (int i = 0; i < SlotsPerPage; i++)
            _labels[i] = Add(new Label("", FontSize) { Anchor = Rat.UI.Anchor.Center, TextAlign = TextAlign.Center });
        Layout();
    }

    /// <summary>Takes the mouse while open (hover picks, the wheel turns pages); not while closing.</summary>
    public override bool Interactive => Visible && !IsClosing;

    public bool IsOpen => Visible && !IsClosing;
    /// <summary>Easing shut: shown, but no longer picking.</summary>
    public bool IsClosing => Visible && _target <= 0f;
    public int Page => _page;
    public int PageCount => _pages.Count;
    /// <summary>The names on the page showing.</summary>
    public IReadOnlyList<string> Slots => _pages[_page];
    /// <summary>The highlighted emote, or null (the pointer in the middle, or an empty page).</summary>
    public string Selected => _hovered is { } i && i < _pages[_page].Length ? _pages[_page][i] : null;

    /// <summary>The emote catalogue, in pages of <see cref="SlotsPerPage"/>.</summary>
    public void SetEmotes(IEnumerable<string> names)
    {
        _pages = names.Chunk(SlotsPerPage).ToList();
        if (_pages.Count == 0) _pages.Add([]);
        _page = 0;
        _hovered = null;
        Layout();
    }

    public void Open()
    {
        _hovered = null;
        Animate(1f);
        Visible = true;
        Layout();
    }

    /// <summary>Starts easing shut (it hides itself when done). Returns the emote that was highlighted.</summary>
    public string Close()
    {
        if (!Visible || IsClosing) return null;
        var selected = Selected;
        Animate(0f);
        return selected;
    }

    /// <summary>Hidden at once (pausing, dying).</summary>
    public void Hide()
    {
        Visible = false;
        _progress = _from = _target = 0f;
        _animTime = AnimSeconds;
        _hovered = null;
    }

    void Animate(float target)
    {
        _from = _progress;
        _target = target;
        _animTime = 0f;
    }

    /// <summary>Highlights the slot in <paramref name="direction"/> from the centre (screen axes, y down); within
    /// <see cref="DeadZone"/> of it, none.</summary>
    public void Point(Vector2 direction)
    {
        if (IsClosing) return;
        int n = _pages[_page].Length;
        int? index = null;
        if (n > 0 && direction.LengthSquared() >= DeadZone * DeadZone)
        {
            float degrees = MathF.Atan2(direction.X, -direction.Y) * (180f / MathF.PI);   // 0 straight up, clockwise
            if (degrees < 0) degrees += 360f;
            index = (int)MathF.Round(degrees / (360f / n)) % n;
        }
        if (index == _hovered) return;
        _hovered = index;
        Layout();
    }

    public override void OnHover(Vector2 p) => Point(p - Rect.Center);
    public override void OnDrag(Vector2 p) => Point(p - Rect.Center);
    public override Widget PickScroll(Vector2 p) => Interactive ? this : null;

    /// <summary>The mouse wheel turns the page (down: next).</summary>
    public override void ScrollBy(float dy)
    {
        if (IsClosing || _pages.Count <= 1 || dy == 0) return;
        _page = (_page + (dy > 0 ? 1 : -1) + _pages.Count) % _pages.Count;
        _hovered = null;
        Layout();
    }

    protected override void Tick(float dt)
    {
        if (!Visible) return;
        if (_animTime < AnimSeconds)
        {
            _animTime = MathF.Min(AnimSeconds, _animTime + dt);
            float t = _animTime / AnimSeconds;
            _progress = _from + (_target - _from) * (t * t * (3f - 2f * t));
        }
        else _progress = _target;
        Layout();
        if (_target <= 0f && _progress <= 0f) Hide();
    }

    /// <summary>Each slot's name, colour and place for the current progress (the ring grows out of the centre).</summary>
    void Layout()
    {
        var page = _pages[_page];
        int n = Math.Max(1, page.Length);
        for (int i = 0; i < SlotsPerPage; i++)
        {
            var label = _labels[i];
            label.Visible = i < page.Length;
            if (!label.Visible) continue;
            label.Text = page[i];
            bool hovered = i == _hovered;
            float radius = Radius * _progress * (hovered ? HoverPush : 1f);
            float angle = i * MathF.Tau / n;
            label.Offset = new Vector2(radius * MathF.Sin(angle), -radius * MathF.Cos(angle));
            var color = hovered ? Theme.Accent : Theme.Text;
            label.Color = color with { W = color.W * _progress };
        }
    }

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawRect(Rect, new Vector4(0, 0, 0, BackdropAlpha * _progress));
        float d = RingDiameter * _progress;
        var c = Rect.Center;
        canvas.DrawTexture(Ring(), new UIRect(c.X - d / 2, c.Y - d / 2, d, d), new Vector4(1, 1, 1, _progress));
    }

    /// <summary>A soft dark disc fading out at its edge, with a thin accent rim just inside it.</summary>
    static Texture2D Ring()
    {
        if (_ring != null) return _ring;
        const int n = 256;
        const float rimAt = 0.86f, rimWidth = 0.05f, edgeSoften = 0.12f;
        var fill = Theme.Card * 255f;
        var rimColor = Theme.Accent * 255f;
        var rgba = new byte[n * n * 4];
        float c = (n - 1) / 2f;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dist = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
                float a = Math.Clamp((1f - dist) / edgeSoften, 0f, 1f);
                float rim = Math.Clamp(1f - MathF.Abs(dist - rimAt) / rimWidth, 0f, 1f);
                var rgb = Vector4.Lerp(fill, rimColor, rim);
                int i = (y * n + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = ((byte)rgb.X, (byte)rgb.Y, (byte)rgb.Z, (byte)(a * 215));
            }
        return _ring = Texture2D.FromRgba(n, n, rgba, mipmaps: false, repeat: false);
    }
}

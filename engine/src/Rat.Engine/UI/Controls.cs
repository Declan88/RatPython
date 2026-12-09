using System.Numerics;
using Rat.Graphics;
using Rat.Platform;

namespace Rat.UI;

static class UIMath
{
    public static float Fraction(float value, float lo, float hi) => hi == lo ? 0 : Math.Clamp((value - lo) / (hi - lo), 0, 1);
}

/// <summary>A filled bar showing <see cref="Value"/> in [Min, Max] (health, a reload, a loading screen); left to right
/// or bottom to top. <see cref="LabelFormat"/> draws centred text from the value (controls.py).</summary>
public class ProgressBar : Widget
{
    public float Value = 1, Min, Max = 1;
    public bool Vertical;
    public Vector4 Color = Rgba.Of(15, 15, 20, 200), FillColor = Rgba.Of(90, 200, 110);
    /// <summary>Builds the centred label from (value, min, max, percent); null: no label.</summary>
    public Func<float, float, float, float, string> LabelFormat;
    public readonly Label Label;

    public ProgressBar(bool vertical = false, float fontSize = 18)
    {
        Vertical = vertical;
        Size = vertical ? new Vector2(22, 160) : new Vector2(240, 22);
        Label = Add(new Label("", fontSize) { Anchor = UI.Anchor.Center, Visible = false });
    }

    public float Fraction => UIMath.Fraction(Value, Min, Max);

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawRect(Rect, Color);
        float f = Fraction;
        if (f > 0)
            canvas.DrawRect(Vertical ? new UIRect(Rect.X, Rect.Y + Rect.H * (1 - f), Rect.W, Rect.H * f)
                : new UIRect(Rect.X, Rect.Y, Rect.W * f, Rect.H), FillColor);
    }

    protected override void ArrangeChildren(Canvas canvas)
    {
        Label.Visible = LabelFormat != null;
        if (LabelFormat != null) Label.Text = LabelFormat(Value, Min, Max, Fraction * 100);
        base.ArrangeChildren(canvas);
    }
}

/// <summary>A horizontal draggable value in [Min, Max], optionally snapped to <see cref="Step"/>.</summary>
public class Slider : Widget
{
    const float KnobWidth = 14;
    public float Min, Max = 1, Step;
    public Action<float> OnChange;
    public Vector4 TrackColor = Rgba.Of(255, 255, 255, 60), FillColor = Rgba.Of(90, 160, 255),
        KnobColor = Rgba.Of(225, 225, 232), KnobActiveColor = Rgba.White;
    public float Value { get; private set; } = float.NaN;
    public override bool Interactive => true;

    public Slider(float value = 0.5f, float min = 0, float max = 1, float step = 0, Action<float> onChange = null)
    {
        (Min, Max, Step) = (min, max, step);
        Size = new Vector2(240, 28);
        SetValue(value, notify: false);
        OnChange = onChange;
    }

    public void SetValue(float value, bool notify = true)
    {
        value = Math.Clamp(value, Min, Max);
        if (Step > 0) value = Math.Clamp(Min + MathF.Round((value - Min) / Step) * Step, Min, Max);
        bool changed = value != Value;
        Value = value;
        if (changed && notify) OnChange?.Invoke(value);
    }

    (float X0, float W) Track => (Rect.X + KnobWidth / 2, Rect.W - KnobWidth);

    void SetFromX(float x)
    {
        var (x0, tw) = Track;
        SetValue(Min + (tw <= 0 ? 0 : (x - x0) / tw) * (Max - Min));
    }

    public override void OnPress(Vector2 p) => SetFromX(p.X);
    public override void OnDrag(Vector2 p) => SetFromX(p.X);
    public override void OnRelease(Vector2 p, bool inside) { }

    protected override void OnDraw(Canvas canvas)
    {
        var (x0, tw) = Track;
        float kx = x0 + tw * UIMath.Fraction(Value, Min, Max);
        float barH = MathF.Min(6, Rect.H), by = Rect.Y + (Rect.H - barH) / 2;
        canvas.DrawRect(new UIRect(x0, by, tw, barH), TrackColor);
        canvas.DrawRect(new UIRect(x0, by, kx - x0, barH), FillColor);
        canvas.DrawRect(new UIRect(kx - KnobWidth / 2, Rect.Y, KnobWidth, Rect.H), Hovered || Pressed ? KnobActiveColor : KnobColor);
    }
}

/// <summary>A toggle with its label to the right.</summary>
public class Checkbox : Widget
{
    public bool Checked;
    public Action<bool> OnToggle;
    public Vector4 BoxColor = Rgba.Of(30, 30, 40, 230), HoverColor = Rgba.Of(60, 60, 78, 240), CheckColor = Rgba.Of(90, 200, 110),
        BorderColor = Rgba.Of(255, 255, 255, 90);
    public readonly Label Label;
    public override bool Interactive => true;

    public Checkbox(string text = "", bool isChecked = false, Action<bool> onToggle = null, float fontSize = 22)
    {
        Checked = isChecked;
        OnToggle = onToggle;
        Size = new Vector2(240, 28);
        Label = Add(new Label(text, fontSize) { Anchor = UI.Anchor.MiddleLeft, Offset = new Vector2(Size.Y + 10, 0) });
    }

    public override void Click()
    {
        Checked = !Checked;
        OnToggle?.Invoke(Checked);
    }

    protected override void OnDraw(Canvas canvas)
    {
        float h = Rect.H;
        canvas.DrawRect(new UIRect(Rect.X, Rect.Y, h, h), Hovered ? HoverColor : BoxColor);
        canvas.DrawFrame(new UIRect(Rect.X, Rect.Y, h, h), 2, BorderColor);   // so an empty box shows on a dark card
        if (Checked)
        {
            float pad = h * 0.25f;
            canvas.DrawRect(new UIRect(Rect.X + pad, Rect.Y + pad, h - 2 * pad, h - 2 * pad), CheckColor);
        }
    }
}

/// <summary>
/// A vertically scrolling list: children stack top to bottom (like a vertical <see cref="Panel"/>), clipped to the
/// box, scrolled by the wheel or the scrollbar (drag the thumb, click the track to page). Children keep working while
/// scrolled: hit tests only reach inside the box.
/// </summary>
public class ScrollBox : Panel
{
    public float ScrollbarWidth = 10;
    public float Scroll;
    public float ContentHeight { get; private set; }
    float? _grab;
    public override bool Interactive => true;

    public ScrollBox()
    {
        Color = Rgba.Of(0, 0, 0, 120);
        Layout = StackLayout.Vertical;
        Spacing = Padding = 6;
        Size = new Vector2(300, 200);
    }

    UIRect Viewport
    {
        get
        {
            var c = ContentRect;
            return c with { W = MathF.Max(0, c.W - ScrollbarWidth) };
        }
    }

    float MaxScroll => MathF.Max(0, ContentHeight - Viewport.H);

    /// <summary>Scrolls so the end of the list is in view (a chat log following new lines).</summary>
    public void ScrollToEnd() => Scroll = float.MaxValue;

    protected override void ArrangeChildren(Canvas canvas)
    {
        var v = Viewport;
        float pos = 0;
        int n = 0;
        Span<Vector2> sizes = Children.Count <= 256 ? stackalloc Vector2[Children.Count] : new Vector2[Children.Count];
        for (int i = 0; i < Children.Count; i++)
        {
            if (!Children[i].Visible) continue;
            sizes[i] = Children[i].Measure(canvas, new Vector2(v.W, v.H));
            pos += sizes[i].Y;
            n++;
        }
        ContentHeight = pos + Spacing * Math.Max(0, n - 1);
        Scroll = Math.Clamp(Scroll, 0, MaxScroll);
        pos = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            var c = Children[i];
            if (!c.Visible) continue;
            var size = sizes[i];
            float shift = Align switch { StackAlign.Center => (v.W - size.X) / 2, StackAlign.End => v.W - size.X, _ => 0 };
            c.Arrange(canvas, new UIRect(v.X + shift + c.Offset.X, v.Y - Scroll + pos + c.Offset.Y, size.X, size.Y));
            pos += size.Y + Spacing;
        }
    }

    public override void ScrollBy(float dy) => Scroll = Math.Clamp(Scroll + dy, 0, MaxScroll);

    /// <summary>The list itself isn't a stop for controller navigation; its rows are.</summary>
    public override bool Navigable => false;

    /// <summary>Scrolls just enough that <paramref name="r"/> (a child's rect as last laid out) is in view. Returns
    /// how far the content moved up.</summary>
    public float ScrollIntoView(UIRect r)
    {
        var v = Viewport;
        float before = Scroll;
        if (r.Y < v.Y) ScrollBy(r.Y - v.Y);
        else if (r.Bottom > v.Bottom) ScrollBy(MathF.Min(r.Bottom - v.Bottom, r.Y - v.Y));
        return Scroll - before;
    }

    (float X, float Y, float H)? Thumb
    {
        get
        {
            var v = Viewport;
            float max = MaxScroll;
            if (max <= 0) return null;
            float th = MathF.Max(24, v.H * v.H / ContentHeight);
            return (v.Right, v.Y + (v.H - th) * (Scroll / max), th);
        }
    }

    public override Widget Pick(Vector2 p) => Rect.Contains(p) ? base.Pick(p) : null;
    public override Widget PickScroll(Vector2 p) => Rect.Contains(p) ? base.PickScroll(p) ?? this : null;

    public override void OnPress(Vector2 p)
    {
        if (Thumb is not { } t || p.X < t.X) return;
        if (p.Y >= t.Y && p.Y < t.Y + t.H) _grab = p.Y - t.Y;
        else ScrollBy(Viewport.H * (p.Y > t.Y ? 1 : -1));
    }

    public override void OnDrag(Vector2 p)
    {
        if (_grab is not { } grab || Thumb is not { } t) return;
        var v = Viewport;
        float travel = v.H - t.H;
        if (travel > 0) Scroll = Math.Clamp((p.Y - grab - v.Y) / travel, 0, 1) * MaxScroll;
    }

    public override void OnRelease(Vector2 p, bool inside) => _grab = null;

    protected override void DrawChildren(Canvas canvas)
    {
        canvas.PushClip(Viewport);
        base.DrawChildren(canvas);
        canvas.PopClip();
    }

    protected override void OnDrawOver(Canvas canvas)
    {
        if (Thumb is not { } t) return;
        var v = Viewport;
        canvas.DrawRect(new UIRect(t.X, v.Y, ScrollbarWidth, v.H), Rgba.Of(255, 255, 255, 25));
        canvas.DrawRect(new UIRect(t.X + 2, t.Y, ScrollbarWidth - 4, t.H), Rgba.Of(215, 215, 225, _grab != null || Hovered ? 200 : 130));
    }
}

/// <summary>A hue/saturation disc (angle = hue, red at the right going counter-clockwise; distance from the centre =
/// saturation). Brightness is separate (<see cref="Value"/>; a slider beside it drives that).</summary>
public class ColorWheel : Widget
{
    const int TextureSize = 256;
    public float Hue, Saturation, Value = 1;
    public Action<float, float> OnChange;
    static Texture2D _disc;
    public override bool Interactive => true;

    public ColorWheel(float hue = 0, float saturation = 0, float value = 1, Action<float, float> onChange = null)
    {
        (Hue, Saturation, Value, OnChange) = (hue, saturation, value, onChange);
        Size = new Vector2(240, 240);
    }

    public void SetHS(float hue, float saturation)
    {
        Hue = ((hue % 1) + 1) % 1;
        Saturation = Math.Clamp(saturation, 0, 1);
    }

    static Texture2D Disc()
    {
        if (_disc != null) return _disc;
        const int n = TextureSize;
        var rgba = new byte[n * n * 4];
        float c = (n - 1) / 2f;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = x - c, dy = y - c, r = MathF.Sqrt(dx * dx + dy * dy) / c;
                float hue = (MathF.Atan2(-dy, dx) / (2 * MathF.PI) % 1 + 1) % 1;
                var rgb = HsvToRgb(hue, Math.Clamp(r, 0, 1), 1);
                float alpha = Math.Clamp((1 - r) * c, 0, 1);
                int i = (y * n + x) * 4;
                rgba[i] = (byte)(rgb.X * 255 + 0.5f);
                rgba[i + 1] = (byte)(rgb.Y * 255 + 0.5f);
                rgba[i + 2] = (byte)(rgb.Z * 255 + 0.5f);
                rgba[i + 3] = (byte)(alpha * 255 + 0.5f);
            }
        return _disc = Texture2D.FromRgba(n, n, rgba, mipmaps: false, repeat: false);
    }

    public static Vector3 HsvToRgb(float h, float s, float v)
    {
        float h6 = h * 6;
        int i = (int)MathF.Floor(h6) % 6;
        float f = h6 - MathF.Floor(h6), p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return i switch
        {
            0 => new(v, t, p), 1 => new(q, v, p), 2 => new(p, v, t),
            3 => new(p, q, v), 4 => new(t, p, v), _ => new(v, p, q),
        };
    }

    void SetFromPoint(Vector2 p)
    {
        var centre = Rect.Center;
        float radius = MathF.Min(Rect.W, Rect.H) / 2;
        var d = p - centre;
        if (d != Vector2.Zero) Hue = (MathF.Atan2(-d.Y, d.X) / (2 * MathF.PI) % 1 + 1) % 1;
        Saturation = radius > 0 ? MathF.Min(1, d.Length() / radius) : 0;
        OnChange?.Invoke(Hue, Saturation);
    }

    public override Widget Pick(Vector2 p) =>
        Vector2.Distance(p, Rect.Center) <= MathF.Min(Rect.W, Rect.H) / 2 ? this : null;

    public override void OnPress(Vector2 p) => SetFromPoint(p);
    public override void OnDrag(Vector2 p) => SetFromPoint(p);
    public override void OnRelease(Vector2 p, bool inside) { }

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawTexture(Disc(), Rect, new Vector4(Value, Value, Value, 1));
        float radius = MathF.Min(Rect.W, Rect.H) / 2;
        float a = Hue * 2 * MathF.PI;
        var m = Rect.Center + new Vector2(MathF.Cos(a), -MathF.Sin(a)) * Saturation * radius;
        var picked = new Vector4(HsvToRgb(Hue, Saturation, Value), 1);
        foreach (var (size, color) in new[] { (16f, Rgba.Black), (12f, Rgba.White), (8f, picked) })
            canvas.DrawRect(new UIRect(m.X - size / 2, m.Y - size / 2, size, size), color);
    }
}

/// <summary>
/// Single-line editable text (inputs.py): caret (click to place, arrows, Home/End, Backspace/Delete), selection (drag,
/// Shift+arrows, Ctrl+A), clipboard (Ctrl+C/X/V), horizontal scroll keeping the caret in view, a length limit,
/// password masking, and a placeholder while empty and unfocused. Click it (or <see cref="UIManager.SetFocus"/>) to
/// type; Escape gives focus up.
/// </summary>
public class TextInput : Widget
{
    const float Pad = 10;
    public string Placeholder = "";
    public bool Password;
    public int MaxLength = 64;
    public Action<string> OnChange, OnSubmit;
    public Vector4 Color = Rgba.Of(20, 20, 28, 235), FocusColor = Rgba.Of(34, 34, 52, 245), BorderColor = Rgba.Of(90, 160, 255);
    public readonly Label Label;
    public override bool Interactive => true;

    string _text = "";
    int _cursor, _anchor;
    float _scroll, _caretX, _blink;
    (float X0, float X1)? _selX;
    // Prefix widths of the displayed text in logical units, rebuilt when the text, size or scale change.
    float[] _prefix = [0];
    (string Text, float Scale) _prefixKey;

    public TextInput(string text = "", string placeholder = "", float fontSize = 22)
    {
        Size = new Vector2(240, 38);
        Placeholder = placeholder;
        Label = Add(new Label("", fontSize) { Anchor = UI.Anchor.MiddleLeft, Offset = new Vector2(Pad, 0), Shadow = false });
        SetText(text, notify: false);
    }

    public string Text => _text;
    public int Cursor => _cursor;

    public void SetText(string text, bool notify = true)
    {
        _text = text.Length > MaxLength ? text[..MaxLength] : text;
        _cursor = _anchor = _text.Length;
        if (notify) OnChange?.Invoke(_text);
    }

    string Display => Password ? new string('*', _text.Length) : _text;

    (int Lo, int Hi)? Selection => _cursor == _anchor ? null : (Math.Min(_cursor, _anchor), Math.Max(_cursor, _anchor));

    bool DeleteSelection()
    {
        if (Selection is not var (lo, hi)) return false;
        _text = _text[..lo] + _text[hi..];
        _cursor = _anchor = lo;
        return true;
    }

    void Move(int index, bool extend)
    {
        _cursor = index;
        if (!extend) _anchor = index;
        _blink = 0;
    }

    int IndexAt(float x)
    {
        float target = x - (Rect.X + Pad) + _scroll;
        int best = 0;
        float bestD = float.MaxValue;
        for (int i = 0; i < _prefix.Length; i++)
        {
            float d = MathF.Abs(_prefix[i] - target);
            if (d < bestD) (best, bestD) = (i, d);
        }
        return Math.Min(best, _text.Length);
    }

    protected override void ArrangeChildren(Canvas canvas)
    {
        var display = Display;
        if (_prefixKey != (display, canvas.Scale))
        {
            _prefixKey = (display, canvas.Scale);
            _prefix = new float[display.Length + 1];
            for (int i = 1; i <= display.Length; i++) _prefix[i] = canvas.MeasureText(display[..i], Label.FontSize, Label.Font).X;
        }
        float caret = _prefix[Math.Min(_cursor, _prefix.Length - 1)];
        float avail = MathF.Max(1, Rect.W - 2 * Pad);
        if (caret - _scroll > avail) _scroll = caret - avail;
        if (caret < _scroll) _scroll = caret;
        _scroll = MathF.Max(0, _scroll);
        _caretX = caret - _scroll;
        _selX = Selection is var (lo, hi) ? (_prefix[lo] - _scroll, _prefix[hi] - _scroll) : null;
        Label.Offset = new Vector2(Pad - _scroll, 0);
        if (display.Length > 0 || Focused) (Label.Text, Label.Color) = (display, Rgba.White);
        else (Label.Text, Label.Color) = (Placeholder, Rgba.Of(140, 140, 152));
        base.ArrangeChildren(canvas);
    }

    protected override void Tick(float dt) => _blink += dt;

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawRect(Rect, Focused ? FocusColor : Color);
        if (Focused) canvas.DrawFrame(Rect, 2, BorderColor);
    }

    protected override void DrawChildren(Canvas canvas)
    {
        canvas.PushClip(Rect.Inset(2));
        if (_selX is var (x0, x1))
            canvas.DrawRect(new UIRect(Rect.X + Pad + x0, Rect.Y + Rect.H * 0.15f, x1 - x0, Rect.H * 0.7f), Rgba.Of(70, 110, 190, 200));
        base.DrawChildren(canvas);
        if (Focused && (int)(_blink * 2) % 2 == 0)
            canvas.DrawRect(new UIRect(Rect.X + Pad + _caretX, Rect.Y + Rect.H * 0.2f, 2, Rect.H * 0.6f), Rgba.White);
        canvas.PopClip();
    }

    public override void OnFocus() => _blink = 0;

    public override void OnPress(Vector2 p)
    {
        Manager?.SetFocus(this);
        Move(IndexAt(p.X), extend: false);
    }

    public override void OnDrag(Vector2 p) => Move(IndexAt(p.X), extend: true);
    public override void OnRelease(Vector2 p, bool inside) { }

    public override bool OnKey(in InputEvent e)
    {
        _blink = 0;
        if (e.Type == InputEventType.Text)
        {
            InsertText(e.Text);
            return true;
        }
        bool extend = (e.Mods & KeyMods.Shift) != 0;
        bool ctrl = (e.Mods & (OperatingSystem.IsMacOS() ? KeyMods.Gui : KeyMods.Ctrl)) != 0;
        int c = _cursor;
        var sel = Selection;
        switch (e.Key)
        {
            case Key.Backspace:
                if (DeleteSelection()) OnChange?.Invoke(_text);
                else if (c > 0)
                {
                    _text = _text[..(c - 1)] + _text[c..];
                    _cursor = _anchor = c - 1;
                    OnChange?.Invoke(_text);
                }
                break;
            case Key.Delete:
                if (DeleteSelection()) OnChange?.Invoke(_text);
                else if (c < _text.Length)
                {
                    _text = _text[..c] + _text[(c + 1)..];
                    OnChange?.Invoke(_text);
                }
                break;
            case Key.Left: Move(sel is var (lo, _) && !extend ? lo : Math.Max(0, c - 1), extend); break;
            case Key.Right: Move(sel is var (_, hi) && !extend ? hi : Math.Min(_text.Length, c + 1), extend); break;
            case Key.Home: Move(0, extend); break;
            case Key.End: Move(_text.Length, extend); break;
            case Key.A when ctrl:
                _anchor = 0;
                _cursor = _text.Length;
                break;
            case Key.C when ctrl && !Password:
                if (sel is var (a, b)) Window.Clipboard = _text[a..b];
                break;
            case Key.X when ctrl && !Password:
                if (sel is var (a2, b2))
                {
                    Window.Clipboard = _text[a2..b2];
                    DeleteSelection();
                    OnChange?.Invoke(_text);
                }
                break;
            case Key.V when ctrl:
                InsertText(Window.Clipboard.Replace("\r", "").Replace('\n', ' '));
                break;
            case Key.Return or Key.KpEnter:
                OnSubmit?.Invoke(_text);
                break;
            case Key.Escape:
                Manager?.SetFocus(null);
                break;
            default:
                return false;
        }
        return true;
    }

    void InsertText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var clean = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
            if (!char.IsControl(ch)) clean.Append(ch);
        if (clean.Length == 0) return;
        bool removed = DeleteSelection();
        var add = clean.ToString();
        if (add.Length > MaxLength - _text.Length) add = add[..Math.Max(0, MaxLength - _text.Length)];
        if (add.Length > 0)
        {
            _text = _text[.._cursor] + add + _text[_cursor..];
            _cursor = _anchor = _cursor + add.Length;
        }
        if (add.Length > 0 || removed) OnChange?.Invoke(_text);
    }
}

/// <summary>A box showing the current option; click to open the list of the others below it (above it when it would
/// run off the screen) and click one to choose it. The list is drawn on top of everything (a deferred draw) and
/// wins hit tests while open (<see cref="UIManager.Popup"/>).</summary>
public class Dropdown : Widget
{
    const float TextPad = 10;
    public readonly List<string> Options;
    public int Selected { get; private set; }
    public Action<int, string> OnChange;
    public Vector4 Color = Rgba.Of(30, 30, 40, 235), HoverColor = Rgba.Of(60, 60, 78, 245),
        PopupColor = Rgba.Of(22, 22, 32, 252), HighlightColor = Rgba.Of(70, 110, 190);
    public bool IsOpen { get; private set; }
    public readonly Label Label;
    readonly float _fontSize;
    int _hoverIndex = -1;
    public override bool Interactive => true;

    public Dropdown(IEnumerable<string> options, int selected = 0, Action<int, string> onChange = null, float fontSize = 22)
    {
        Options = options.ToList();
        Selected = Math.Clamp(selected, 0, Math.Max(0, Options.Count - 1));
        OnChange = onChange;
        _fontSize = fontSize;
        Size = new Vector2(240, 38);
        Label = Add(new Label(Options.Count > 0 ? Options[Selected] : "", fontSize) { Anchor = UI.Anchor.MiddleLeft, Offset = new Vector2(TextPad, 0) });
        Add(new Label("v", fontSize) { Anchor = UI.Anchor.MiddleRight, Offset = new Vector2(-12, 0) });
    }

    public string Value => Options.Count > 0 ? Options[Selected] : null;

    public void SetSelected(int index, bool notify = true)
    {
        if (index == Selected || index < 0 || index >= Options.Count) return;
        Selected = index;
        Label.Text = Options[index];
        if (notify) OnChange?.Invoke(index, Options[index]);
    }

    /// <summary>The options listed in the open popup: all but the selected one (it is in the box).</summary>
    int RowCount => Math.Max(0, Options.Count - 1);
    int RowOption(int row) => row < Selected ? row : row + 1;

    float PopupTop
    {
        get
        {
            float screenH = Manager?.Root.Rect.H ?? float.MaxValue;
            float listH = Rect.H * RowCount;
            return Rect.Bottom + listH > screenH && Rect.Y - listH >= 0 ? Rect.Y - listH : Rect.Bottom;
        }
    }

    UIRect PopupRect => new(Rect.X, PopupTop, Rect.W, Rect.H * RowCount);

    int RowAt(Vector2 p) => PopupContains(p) ? (int)((p.Y - PopupTop) / Rect.H) : -1;

    /// <summary>Logical centre of each popup row, top to bottom (controller navigation moves the cursor between them).</summary>
    public IEnumerable<Vector2> RowCentres()
    {
        float top = PopupTop;
        for (int i = 0; i < RowCount; i++) yield return new Vector2(Rect.X + Rect.W / 2, top + Rect.H * (i + 0.5f));
    }

    /// <summary>Chooses the highlighted row, if any, and closes the list.</summary>
    public void PickHovered()
    {
        if (_hoverIndex >= 0 && _hoverIndex < RowCount) SetSelected(RowOption(_hoverIndex));
        Close();
    }

    public override bool PopupContains(Vector2 p) => IsOpen && PopupRect.Contains(p);

    public void Close()
    {
        IsOpen = false;
        _hoverIndex = -1;
        if (Manager is { } m && m.Popup == this) m.Popup = null;
    }

    public override void OnPopupClosed()
    {
        IsOpen = false;
        _hoverIndex = -1;
    }

    public override void OnPress(Vector2 p)
    {
        if (IsOpen)
        {
            int row = RowAt(p);
            if (row >= 0) SetSelected(RowOption(row));
            Close();
        }
        else if (RowCount > 0 && Manager != null)
        {
            Manager.ClosePopup();
            IsOpen = true;
            Manager.Popup = this;
        }
    }

    public override void OnRelease(Vector2 p, bool inside) { }
    public override void OnHover(Vector2 p) => _hoverIndex = RowAt(p);

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawRect(Rect, Hovered || IsOpen ? HoverColor : Color);
        if (IsOpen) canvas.Defer(DrawPopup);
    }

    void DrawPopup(Canvas canvas)
    {
        canvas.DrawRect(PopupRect, PopupColor);
        float top = PopupTop, h = Rect.H;
        for (int i = 0; i < RowCount; i++)
        {
            float y = top + h * i;
            if (i == _hoverIndex) canvas.DrawRect(new UIRect(Rect.X, y, Rect.W, h), HighlightColor);
            float lh = canvas.LineHeight(_fontSize);
            canvas.DrawText(Options[RowOption(i)], new Vector2(Rect.X + TextPad, y + (h - lh) / 2), _fontSize, Rgba.White);
        }
    }
}

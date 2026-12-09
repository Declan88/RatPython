using System.Numerics;
using Rat.Graphics;

namespace Rat.UI;

/// <summary>Named anchor/pivot points: fractions of a rectangle, (0,0) top-left to (1,1) bottom-right.</summary>
public static class Anchor
{
    public static readonly Vector2 TopLeft = new(0, 0), TopCenter = new(0.5f, 0), TopRight = new(1, 0);
    public static readonly Vector2 MiddleLeft = new(0, 0.5f), Center = new(0.5f, 0.5f), MiddleRight = new(1, 0.5f);
    public static readonly Vector2 BottomLeft = new(0, 1), BottomCenter = new(0.5f, 1), BottomRight = new(1, 1);
}

public enum StackLayout { None, Vertical, Horizontal }
public enum StackAlign { Start, Center, End }

/// <summary>
/// A node of the retained UI tree (widgets.py): placed in its parent's content rectangle by
/// <see cref="Anchor"/> (a point on the parent), <see cref="Pivot"/> (the point on itself pinned there, the anchor by
/// default, so a corner-anchored widget sits inside the corner), <see cref="Offset"/> (y down), and size =
/// <see cref="Size"/> + <see cref="SizeFraction"/> x parent size. All in logical units (see <see cref="Canvas"/>).
/// Subclasses draw themselves in <see cref="OnDraw"/>; interactive ones handle presses through the
/// <see cref="UIManager"/>.
/// </summary>
public class Widget
{
    public string Name;
    public Vector2 Anchor = UI.Anchor.TopLeft;
    Vector2? _pivot;
    public Vector2 Pivot { get => _pivot ?? Anchor; set => _pivot = value; }
    public Vector2 Offset;
    public Vector2 Size;
    public Vector2 SizeFraction;
    public bool Visible = true;
    /// <summary>Takes mouse presses (buttons, sliders); <see cref="UIManager.Pick"/> finds these.</summary>
    public virtual bool Interactive => false;
    /// <summary>A controller can move onto it (interactive controls; not a whole scrolling list).</summary>
    public virtual bool Navigable => Interactive;
    public bool Hovered { get; internal set; }
    public bool Pressed { get; internal set; }
    /// <summary>Has keyboard focus (see <see cref="UIManager.SetFocus"/>).</summary>
    public bool Focused { get; internal set; }

    public Widget Parent { get; private set; }
    UIManager _manager;
    /// <summary>The manager of the tree this widget is in (null while detached).</summary>
    public UIManager Manager
    {
        get
        {
            for (var w = this; w != null; w = w.Parent)
                if (w._manager != null) return w._manager;
            return null;
        }
        internal set => _manager = value;
    }
    public IReadOnlyList<Widget> Children => _children;
    readonly List<Widget> _children = new();
    /// <summary>Where layout put it, in logical units.</summary>
    public UIRect Rect { get; private set; }

    public T Add<T>(T child) where T : Widget
    {
        child.Parent?.Remove(child);
        child.Parent = this;
        _children.Add(child);
        return child;
    }

    public void Remove(Widget child)
    {
        if (_children.Remove(child)) child.Parent = null;
    }

    public void ClearChildren()
    {
        foreach (var c in _children) c.Parent = null;
        _children.Clear();
    }

    // ------------------------------------------------------------------ layout

    /// <summary>Its size inside a parent content area of <paramref name="parent"/>.</summary>
    public virtual Vector2 Measure(Canvas canvas, Vector2 parent) =>
        Vector2.Max(Vector2.Zero, Size + SizeFraction * parent);

    public void Arrange(Canvas canvas, UIRect rect)
    {
        Rect = rect;
        ArrangeChildren(canvas);
    }

    protected virtual UIRect ContentRect => Rect;

    protected virtual void ArrangeChildren(Canvas canvas)
    {
        var c = ContentRect;
        foreach (var child in _children)
        {
            if (!child.Visible) continue;
            var size = child.Measure(canvas, new Vector2(c.W, c.H));
            var pos = new Vector2(c.X, c.Y) + child.Anchor * new Vector2(c.W, c.H) + child.Offset - child.Pivot * size;
            child.Arrange(canvas, new UIRect(pos.X, pos.Y, size.X, size.Y));
        }
    }

    // ------------------------------------------------------------------ drawing and input

    public void Draw(Canvas canvas)
    {
        if (!Visible) return;
        OnDraw(canvas);
        DrawChildren(canvas);
        OnDrawOver(canvas);
    }

    protected virtual void DrawChildren(Canvas canvas)
    {
        for (int i = 0; i < _children.Count; i++) _children[i].Draw(canvas);
    }

    /// <summary>Drawing on top of the children (a caret, a scrollbar).</summary>
    protected virtual void OnDrawOver(Canvas canvas) { }

    protected virtual void OnDraw(Canvas canvas) { }

    /// <summary>Per-frame update (fades, timers); hidden widgets are not ticked.</summary>
    protected virtual void Tick(float dt) { }

    internal void TickTree(float dt)
    {
        if (!Visible) return;
        Tick(dt);
        for (int i = 0; i < _children.Count; i++) _children[i].TickTree(dt);
    }

    /// <summary>The topmost visible interactive widget under <paramref name="p"/> (logical units).</summary>
    public virtual Widget Pick(Vector2 p)
    {
        for (int i = _children.Count - 1; i >= 0; i--)
        {
            var c = _children[i];
            if (c.Visible && c.Pick(p) is { } hit) return hit;
        }
        return Interactive && Rect.Contains(p) ? this : null;
    }

    /// <summary>The topmost visible widget under <paramref name="p"/> that scrolls with the wheel.</summary>
    public virtual Widget PickScroll(Vector2 p)
    {
        for (int i = _children.Count - 1; i >= 0; i--)
        {
            var c = _children[i];
            if (c.Visible && c.PickScroll(p) is { } hit) return hit;
        }
        return null;
    }

    public virtual void OnPress(Vector2 p) { }
    public virtual void OnDrag(Vector2 p) { }
    public virtual void OnRelease(Vector2 p, bool inside)
    {
        if (inside) Click();
    }
    public virtual void OnHover(Vector2 p) { }
    public virtual void ScrollBy(float dy) { }
    public virtual void Click() { }
    /// <summary>Typed text and editing keys while focused (text inputs). Returns whether it was used.</summary>
    public virtual bool OnKey(in Rat.Platform.InputEvent e) => false;
    public virtual void OnFocus() { }
    public virtual void OnBlur() { }
    /// <summary>For a widget open as <see cref="UIManager.Popup"/>: whether its floating part covers <paramref name="p"/>.</summary>
    public virtual bool PopupContains(Vector2 p) => false;
    public virtual void OnPopupClosed() { }
    /// <summary>A controller's B (back) while this is shown: close a card, leave a menu. Returns whether it did
    /// anything (the children on top get the first chance; see <see cref="UIManager.Back"/>).</summary>
    public virtual bool OnBack() => false;

    internal bool HandleBack()
    {
        if (!Visible) return false;
        for (int i = _children.Count - 1; i >= 0; i--)
            if (_children[i].HandleBack()) return true;
        return OnBack();
    }
}

/// <summary>A rectangle of colour that can also stack its children vertically or horizontally.</summary>
public class Panel : Widget
{
    public Vector4 Color;
    public StackLayout Layout;
    public float Spacing, Padding;
    public StackAlign Align;
    /// <summary>Grow to fit the stacked children (plus padding).</summary>
    public bool FitContent;

    protected override UIRect ContentRect => Rect.Inset(Padding);

    public override Vector2 Measure(Canvas canvas, Vector2 parent)
    {
        var size = base.Measure(canvas, parent);
        if (!FitContent || Layout == StackLayout.None) return size;
        bool vertical = Layout == StackLayout.Vertical;
        float main = 0, cross = 0;
        int n = 0;
        foreach (var c in Children)
        {
            if (!c.Visible) continue;
            var k = c.Measure(canvas, size);
            main += vertical ? k.Y : k.X;
            cross = MathF.Max(cross, vertical ? k.X + c.Offset.X : k.Y + c.Offset.Y);   // an indented child still fits
            n++;
        }
        if (n == 0) return size;
        main += Spacing * (n - 1);
        var fit = vertical ? new Vector2(cross, main) : new Vector2(main, cross);
        return Vector2.Max(size, fit + new Vector2(2 * Padding));
    }

    protected override void ArrangeChildren(Canvas canvas)
    {
        if (Layout == StackLayout.None)
        {
            base.ArrangeChildren(canvas);
            return;
        }
        var c = ContentRect;
        bool vertical = Layout == StackLayout.Vertical;
        float pos = 0;
        foreach (var child in Children)
        {
            if (!child.Visible) continue;
            var size = child.Measure(canvas, new Vector2(c.W, c.H));
            float cross = vertical ? size.X : size.Y, avail = vertical ? c.W : c.H;
            float shift = Align switch { StackAlign.Center => (avail - cross) / 2, StackAlign.End => avail - cross, _ => 0 };
            var p = vertical
                ? new Vector2(c.X + shift + child.Offset.X, c.Y + pos + child.Offset.Y)
                : new Vector2(c.X + pos + child.Offset.X, c.Y + shift + child.Offset.Y);
            child.Arrange(canvas, new UIRect(p.X, p.Y, size.X, size.Y));
            pos += (vertical ? size.Y : size.X) + Spacing;
        }
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (Color.W > 0) canvas.DrawRect(Rect, Color);
    }
}

/// <summary>Text. With no size set it is as big as its text.</summary>
public class Label : Widget
{
    public string Text = "";
    public float FontSize = 24;
    public Vector4 Color = Vector4.One;
    public TextAlign TextAlign;
    public bool Shadow = true;
    public Font Font;

    public Label() { }
    public Label(string text, float fontSize = 24) => (Text, FontSize) = (text, fontSize);

    public override Vector2 Measure(Canvas canvas, Vector2 parent)
    {
        if (Size != Vector2.Zero || SizeFraction != Vector2.Zero) return base.Measure(canvas, parent);
        return canvas.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, FontSize, Font);
    }

    protected override void OnDraw(Canvas canvas)
    {
        float x = TextAlign switch { TextAlign.Center => Rect.X + Rect.W / 2, TextAlign.Right => Rect.Right, _ => Rect.X };
        canvas.DrawText(Text, new Vector2(x, Rect.Y), FontSize, Color, TextAlign, Shadow, Font);
    }
}

/// <summary>A picture, from an asset path or a texture made in code. With no size set it is the image's pixel size.</summary>
public class Image : Widget
{
    public Vector4 Tint = Vector4.One;
    string _path;
    Texture2D _texture;
    bool _owned;

    public Image() { }
    public Image(string path) => Path = path;

    public string Path
    {
        get => _path;
        set
        {
            if (value == _path) return;
            _path = value;
            if (_owned) _texture?.Dispose();
            _texture = null;
            _owned = false;
        }
    }

    public Texture2D Texture
    {
        get
        {
            if (_texture == null && !string.IsNullOrEmpty(_path) && Rat.Core.Vfs.Exists(_path))
            {
                _texture = TextureCache.Get(_path);
            }
            return _texture;
        }
        set
        {
            if (_owned) _texture?.Dispose();
            _texture = value;
            _owned = false;
            _path = null;
        }
    }

    public override Vector2 Measure(Canvas canvas, Vector2 parent)
    {
        if ((Size != Vector2.Zero || SizeFraction != Vector2.Zero) || Texture == null) return base.Measure(canvas, parent);
        return new Vector2(Texture.Width, Texture.Height);
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (Texture != null) canvas.DrawTexture(Texture, Rect, Tint);
    }
}

/// <summary>Textures for UI images, loaded once per path (no mipmaps, clamped).</summary>
public static class TextureCache
{
    static readonly Dictionary<string, Texture2D> Cache = new();

    public static Texture2D Get(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string key = Rat.Core.Vfs.Normalize(path);
        if (Cache.TryGetValue(key, out var t)) return t;
        try
        {
            t = Texture2D.FromEncoded(Rat.Core.Vfs.ReadAllBytes(key), mipmaps: true, repeat: false);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException)
        {
            Rat.Core.Log.Warn($"[UI] {path}: {e.Message}");
            t = null;
        }
        return Cache[key] = t;
    }
}

/// <summary>A clickable panel with a centred label (theme.py's button colours by default).</summary>
public class Button : Panel
{
    public readonly Label Label;
    public Action OnClick;
    public Vector4 HoverColor = Rgba.Of(48, 82, 140, 250), PressedColor = Rgba.Of(32, 54, 96, 255);
    public bool Enabled = true;

    public override bool Interactive => Enabled;

    public Button(string text = "Button", Action onClick = null, float fontSize = 24)
    {
        Color = Rgba.Of(34, 38, 56, 240);
        OnClick = onClick;
        Size = new Vector2(240, 52);
        Label = Add(new Label(text, fontSize) { Anchor = UI.Anchor.Center, Shadow = false });
    }

    protected override void OnDraw(Canvas canvas)
    {
        var c = !Enabled ? Rgba.WithAlpha(Color, 0.5f) : Pressed ? PressedColor : Hovered ? HoverColor : Color;
        canvas.DrawRect(Rect, c);
        Label.Color = Enabled ? Vector4.One : new Vector4(1, 1, 1, 0.5f);
    }

    public override void Click() => OnClick?.Invoke();
}

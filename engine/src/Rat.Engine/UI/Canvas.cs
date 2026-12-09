using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Graphics;

namespace Rat.UI;

public enum TextAlign { Left, Center, Right }

/// <summary>A rectangle in logical UI units (or pixels, where noted).</summary>
public readonly record struct UIRect(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public Vector2 Center => new(X + W / 2, Y + H / 2);
    public bool Contains(Vector2 p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;
    public UIRect Inset(float d) => new(X + d, Y + d, MathF.Max(0, W - 2 * d), MathF.Max(0, H - 2 * d));

    public UIRect Intersect(UIRect o)
    {
        float x0 = MathF.Max(X, o.X), y0 = MathF.Max(Y, o.Y), x1 = MathF.Min(Right, o.Right), y1 = MathF.Min(Bottom, o.Bottom);
        return new UIRect(x0, y0, MathF.Max(0, x1 - x0), MathF.Max(0, y1 - y0));
    }
}

/// <summary>Colours for the UI: 0-255 components as Python's widgets took them, stored as 0..1.</summary>
public static class Rgba
{
    public static Vector4 Of(int r, int g, int b, int a = 255) => new(r / 255f, g / 255f, b / 255f, a / 255f);
    public static readonly Vector4 White = Vector4.One, Black = new(0, 0, 0, 1), Clear = Vector4.Zero;
    public static Vector4 WithAlpha(Vector4 c, float a) => c with { W = c.W * a };
}

/// <summary>One quad as the UI shader reads it (ui.hlsl UIQuad): four corners and their uvs, in pixels.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct UIQuad
{
    public Vector4 C01, C23, Uv01, Uv23, Color;
}

/// <summary>
/// Immediate-mode 2D drawing for one frame (Unreal's UCanvas; renderer.py's DrawList): solid rects, textured quads
/// (rotated too), and text, in draw order, in LOGICAL units: one unit is a pixel on a window
/// <see cref="ReferenceHeight"/> pixels tall, and edges snap to whole pixels so they stay crisp. Clip rectangles
/// nest. <see cref="Graphics.UIRenderer"/> draws the result after the 3D frame, one call per run of quads sharing a
/// texture and clip.
/// </summary>
public sealed class Canvas
{
    public const float ReferenceHeight = 1080f;

    /// <summary>Pixels per logical unit.</summary>
    public float Scale { get; private set; } = 1f;
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    /// <summary>The screen in logical units.</summary>
    public Vector2 Size => new(PixelWidth / Scale, PixelHeight / Scale);
    /// <summary>The camera the frame under this canvas was drawn from (null: none).</summary>
    public Camera Camera;

    /// <summary>A world point on the screen in logical units, or null if it is behind the camera (or there is
    /// none).</summary>
    public Vector2? Project(Vector3 world) =>
        Camera?.WorldToScreen(world, PixelWidth, PixelHeight) is { } px ? px / Scale : null;

    enum Kind : byte { Quad, Text }

    struct Command
    {
        public Kind Kind;
        public Texture2D Texture;   // null: solid colour (the white texture)
        public UIQuad Quad;         // pixel corners, normalised uvs
        public Font Font;
        public int Size;
        public string Text;
        public Vector2 Pen;         // pixels, top-left of the line box
        public Vector4 Color;
        public (int X, int Y, int W, int H) Clip;
    }

    readonly List<Command> _commands = new();
    readonly Stack<(int, int, int, int)> _clips = new();
    (int X, int Y, int W, int H) _clip;

    /// <summary>Starts a frame for a <paramref name="width"/> x <paramref name="height"/> pixel target.</summary>
    public void Begin(int width, int height)
    {
        PixelWidth = Math.Max(1, width);
        PixelHeight = Math.Max(1, height);
        Scale = PixelHeight / ReferenceHeight;
        _commands.Clear();
        _clips.Clear();
        _clip = (0, 0, PixelWidth, PixelHeight);
        _deferred.Clear();
    }

    readonly List<Action<Canvas>> _deferred = new();

    /// <summary>Draws <paramref name="draw"/> after everything else this frame (an open dropdown's list, a tooltip),
    /// so it sits on top of widgets drawn later than its owner.</summary>
    public void Defer(Action<Canvas> draw) => _deferred.Add(draw);

    /// <summary>Runs the deferred draws (and any they defer in turn), unclipped.</summary>
    public void DrawDeferred()
    {
        for (int i = 0; i < _deferred.Count; i++)
        {
            var saved = _clip;
            _clip = (0, 0, PixelWidth, PixelHeight);
            _deferred[i](this);
            _clip = saved;
        }
        _deferred.Clear();
    }

    public bool IsEmpty => _commands.Count == 0;

    int Px(float logical) => (int)MathF.Round(logical * Scale);

    // ------------------------------------------------------------------ clipping

    /// <summary>Everything drawn until the matching <see cref="PopClip"/> is cut off outside <paramref name="r"/>
    /// (nested clips intersect).</summary>
    public void PushClip(UIRect r)
    {
        _clips.Push(_clip);
        int x0 = Math.Max(_clip.X, Px(r.X)), y0 = Math.Max(_clip.Y, Px(r.Y));
        int x1 = Math.Min(_clip.X + _clip.W, Px(r.Right)), y1 = Math.Min(_clip.Y + _clip.H, Px(r.Bottom));
        _clip = (x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    public void PopClip()
    {
        if (_clips.Count > 0) _clip = _clips.Pop();
    }

    // ------------------------------------------------------------------ shapes and images

    public void DrawRect(UIRect r, Vector4 color) => DrawTexture(null, r, color);

    /// <summary>A rectangle outline <paramref name="thickness"/> units wide, inside <paramref name="r"/>.</summary>
    public void DrawFrame(UIRect r, float thickness, Vector4 color)
    {
        DrawRect(new UIRect(r.X, r.Y, r.W, thickness), color);
        DrawRect(new UIRect(r.X, r.Bottom - thickness, r.W, thickness), color);
        DrawRect(new UIRect(r.X, r.Y + thickness, thickness, r.H - 2 * thickness), color);
        DrawRect(new UIRect(r.Right - thickness, r.Y + thickness, thickness, r.H - 2 * thickness), color);
    }

    /// <summary><paramref name="texture"/> stretched over <paramref name="r"/> (null: a solid rect).</summary>
    public void DrawTexture(Texture2D texture, UIRect r, Vector4 color, Vector4? uv = null)
    {
        if (color.W <= 0) return;
        float x0 = Px(r.X), y0 = Px(r.Y), x1 = Px(r.Right), y1 = Px(r.Bottom);
        var u = uv ?? new Vector4(0, 0, 1, 1);
        Add(texture, new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1),
            new Vector2(u.X, u.Y), new Vector2(u.Z, u.Y), new Vector2(u.Z, u.W), new Vector2(u.X, u.W), color);
    }

    /// <summary><paramref name="texture"/> scaled to cover <paramref name="r"/> keeping its aspect, cropped to it.</summary>
    public void DrawTextureCover(Texture2D texture, UIRect r, Vector4 color)
    {
        if (texture == null || texture.Width == 0) return;
        float imageAspect = texture.Width / (float)texture.Height, rectAspect = r.W / MathF.Max(r.H, 1e-6f);
        var uv = imageAspect > rectAspect
            ? new Vector4(0.5f - rectAspect / imageAspect / 2, 0, 0.5f + rectAspect / imageAspect / 2, 1)
            : new Vector4(0, 0.5f - imageAspect / rectAspect / 2, 1, 0.5f + imageAspect / rectAspect / 2);
        DrawTexture(texture, r, color, uv);
    }

    /// <summary><paramref name="texture"/> of <paramref name="size"/> centred on <paramref name="center"/>, rotated so
    /// its top points along <paramref name="up"/> (screen space, y down).</summary>
    public void DrawTextureRotated(Texture2D texture, Vector2 center, Vector2 size, Vector2 up, Vector4 color)
    {
        if (color.W <= 0) return;
        up = up.LengthSquared() > 1e-8f ? Vector2.Normalize(up) : -Vector2.UnitY;
        var right = new Vector2(-up.Y, up.X);
        var c = center * Scale;
        var hx = right * (size.X * Scale / 2);
        var hy = up * (size.Y * Scale / 2);
        Add(texture, c - hx + hy, c + hx + hy, c + hx - hy, c - hx - hy,
            new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), color);
    }

    /// <summary>A line <paramref name="width"/> units thick from <paramref name="a"/> to <paramref name="b"/>.</summary>
    public void DrawLine(Vector2 a, Vector2 b, float width, Vector4 color)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1e-4f) return;
        var n = new Vector2(-d.Y, d.X) / len * (width * Scale / 2);
        a *= Scale;
        b *= Scale;
        Add(null, a + n, b + n, b - n, a - n, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, color);
    }

    void Add(Texture2D tex, Vector2 c0, Vector2 c1, Vector2 c2, Vector2 c3, Vector2 t0, Vector2 t1, Vector2 t2, Vector2 t3, Vector4 color)
    {
        if (_clip.W <= 0 || _clip.H <= 0) return;
        _commands.Add(new Command
        {
            Kind = Kind.Quad, Texture = tex, Color = color, Clip = _clip,
            Quad = new UIQuad
            {
                C01 = new Vector4(c0, c1.X, c1.Y), C23 = new Vector4(c2, c3.X, c3.Y),
                Uv01 = new Vector4(t0, t1.X, t1.Y), Uv23 = new Vector4(t2, t3.X, t3.Y), Color = color,
            },
        });
    }

    // ------------------------------------------------------------------ text

    /// <summary>Line height in logical units for text of logical size <paramref name="size"/>.</summary>
    public float LineHeight(float size, Font font = null) => (font ?? Font.Default)?.LineHeight(Px(size)) / Scale ?? size;

    /// <summary>Width and height in logical units of <paramref name="text"/> (lines split on '\n').</summary>
    public Vector2 MeasureText(string text, float size, Font font = null)
    {
        font ??= Font.Default;
        if (font == null || string.IsNullOrEmpty(text)) return new Vector2(0, LineHeight(size, font));
        int px = Px(size);
        float w = 0;
        int lines = 0;
        foreach (var line in text.Split('\n'))
        {
            w = MathF.Max(w, font.Measure(line, px));
            lines++;
        }
        return new Vector2(w / Scale, font.LineHeight(px) * lines / Scale);
    }

    /// <summary>
    /// Draws <paramref name="text"/> with its top-left (or top-centre/top-right, by <paramref name="align"/>) at
    /// <paramref name="position"/>; lines split on '\n'. A shadow is the text in black, offset down-right by a
    /// sixteenth of the size (widgets.py's Label).
    /// </summary>
    public void DrawText(string text, Vector2 position, float size, Vector4 color, TextAlign align = TextAlign.Left,
        bool shadow = false, Font font = null)
    {
        font ??= Font.Default;
        if (font == null || string.IsNullOrEmpty(text) || color.W <= 0 || _clip.W <= 0) return;
        int px = Px(size);
        float lineH = font.LineHeight(px);
        var lines = text.Split('\n');
        float block = 0;
        if (align != TextAlign.Left)
            foreach (var line in lines) block = MathF.Max(block, font.Measure(line, px));
        float y = MathF.Round(position.Y * Scale);
        float shadowOffset = shadow ? MathF.Max(1, px / 16) : 0;
        foreach (var line in lines)
        {
            float w = align == TextAlign.Left ? 0 : font.Measure(line, px);
            float x = MathF.Round(position.X * Scale) - align switch { TextAlign.Center => w / 2, TextAlign.Right => w, _ => 0 };
            x = MathF.Round(x);
            if (shadow) AddText(font, px, line, new Vector2(x + shadowOffset, y + shadowOffset), new Vector4(0, 0, 0, color.W));
            AddText(font, px, line, new Vector2(x, y), color);
            y += lineH;
        }
    }

    void AddText(Font font, int px, string line, Vector2 pen, Vector4 color) =>
        _commands.Add(new Command { Kind = Kind.Text, Font = font, Size = px, Text = line, Pen = pen, Color = color, Clip = _clip });

    // ------------------------------------------------------------------ building

    /// <summary>A run of quads sharing a texture (null: the white one) and clip rectangle.</summary>
    internal readonly record struct Batch(Texture2D Texture, bool Glyphs, int First, int Count, (int X, int Y, int W, int H) Clip);

    /// <summary>Expands the frame's commands into GPU quads and batches. Text is laid out last, once every glyph it needs
    /// is in the atlas (adding one can grow the atlas and move the others).</summary>
    internal void Build(List<UIQuad> quads, List<Batch> batches)
    {
        quads.Clear();
        batches.Clear();
        var atlas = GlyphAtlas.Shared;
        int generation;
        do
        {
            generation = atlas.Generation;
            foreach (var c in _commands)
                if (c.Kind == Kind.Text)
                    foreach (var rune in Font.EnumerateRunes(c.Text)) c.Font.GlyphFor(rune, c.Size);
        }
        while (generation != atlas.Generation);
        float inv = 1f / atlas.Size;

        foreach (var c in _commands)
        {
            int first = quads.Count;
            bool glyphs = c.Kind == Kind.Text;
            if (!glyphs) quads.Add(c.Quad);
            else
            {
                float ascent = c.Font.Ascent(c.Size);
                float pen = c.Pen.X;
                int prev = -1;
                foreach (var rune in Font.EnumerateRunes(c.Text))
                {
                    if (prev >= 0) pen += c.Font.Kerning(prev, rune, c.Size);
                    var g = c.Font.GlyphFor(rune, c.Size);
                    if (g.W > 0)
                    {
                        float x0 = MathF.Round(pen) + g.OffsetX, y0 = c.Pen.Y + ascent + g.OffsetY;
                        float x1 = x0 + g.W, y1 = y0 + g.H;
                        float u0 = g.AtlasX * inv, v0 = g.AtlasY * inv, u1 = (g.AtlasX + g.W) * inv, v1 = (g.AtlasY + g.H) * inv;
                        quads.Add(new UIQuad
                        {
                            C01 = new Vector4(x0, y0, x1, y0), C23 = new Vector4(x1, y1, x0, y1),
                            Uv01 = new Vector4(u0, v0, u1, v0), Uv23 = new Vector4(u1, v1, u0, v1), Color = c.Color,
                        });
                    }
                    pen += g.Advance;
                    prev = rune;
                }
            }
            int count = quads.Count - first;
            if (count == 0) continue;
            var tex = glyphs ? null : c.Texture;
            if (batches.Count > 0 && batches[^1] is var last && last.Texture == tex && last.Glyphs == glyphs && last.Clip == c.Clip)
                batches[^1] = last with { Count = last.Count + count };
            else batches.Add(new Batch(tex, glyphs, first, count, c.Clip));
        }
    }
}

using System.Numerics;
using Rat.Graphics;
using Rat.UI;

namespace Rat.Game;

/// <summary>
/// The scope's sight picture (scope_overlay.py): reticle.png fitted to the screen without stretching it, the space
/// either side filled with its own black border, so any aspect ratio reads as one seamless vignette.
/// </summary>
public sealed class ScopeOverlay
{
    public string Path = "textures/ui/reticle.png";
    public Vector4 BorderColor = new(0, 0, 0, 1);

    public void Draw(Canvas canvas)
    {
        var screen = canvas.Size;
        if (Rat.UI.TextureCache.Get(Path) is not { Width: > 0 } tex) return;
        float scale = MathF.Min(screen.X / tex.Width, screen.Y / tex.Height);
        float w = tex.Width * scale, h = tex.Height * scale, x = (screen.X - w) / 2, y = (screen.Y - h) / 2;
        canvas.DrawTexture(tex, new UIRect(x, y, w, h), Vector4.One);
        if (x > 0)
        {
            canvas.DrawRect(new UIRect(0, 0, x, screen.Y), BorderColor);
            canvas.DrawRect(new UIRect(x + w, 0, screen.X - x - w, screen.Y), BorderColor);
        }
        if (y > 0)
        {
            canvas.DrawRect(new UIRect(0, 0, screen.X, y), BorderColor);
            canvas.DrawRect(new UIRect(0, y + h, screen.X, screen.Y - y - h), BorderColor);
        }
    }
}

/// <summary>
/// The crosshair (crosshair.py): a centre dot and four short lines whose gap is the weapon's real spread. A shot
/// <c>spread</c> degrees off the view axis lands tan(spread) / tan(fov / 2) x half the screen height from the centre,
/// so the gap's inner edge is exactly the edge of the bullet cone at any resolution.
/// </summary>
public sealed class Crosshair
{
    public float Length = 9, Thickness = 2, Dot = 2;
    public Vector4 Color = Rgba.Of(255, 255, 255, 235), Outline = Rgba.Of(0, 0, 0, 190);

    public static float Gap(float spreadDegrees, float fovDegrees) =>
        Canvas.ReferenceHeight / 2 * MathF.Tan(spreadDegrees * MathF.PI / 180) / MathF.Tan(fovDegrees * MathF.PI / 360);

    public void Draw(Canvas canvas, float gap)
    {
        var c = canvas.Size / 2;
        float t = Thickness, len = Length, o = 1;
        Span<UIRect> lines =
        [
            new(c.X - t / 2, c.Y - gap - len, t, len), new(c.X - t / 2, c.Y + gap, t, len),
            new(c.X - gap - len, c.Y - t / 2, len, t), new(c.X + gap, c.Y - t / 2, len, t),
        ];
        foreach (var r in lines) canvas.DrawRect(new UIRect(r.X - o, r.Y - o, r.W + 2 * o, r.H + 2 * o), Outline);
        foreach (var r in lines) canvas.DrawRect(r, Color);
        if (Dot > 0)
        {
            canvas.DrawRect(new UIRect(c.X - Dot / 2 - o, c.Y - Dot / 2 - o, Dot + 2 * o, Dot + 2 * o), Outline);
            canvas.DrawRect(new UIRect(c.X - Dot / 2, c.Y - Dot / 2, Dot, Dot), Color);
        }
    }
}

/// <summary>Four diagonal ticks around the centre that pop up on a hit and fade fast (hitmarker.py); red, bigger and
/// longer for a headshot. One quad of a texture made in code.</summary>
public sealed class Hitmarker
{
    public float Duration = 0.28f, Pop = 1.25f, Size = 46;
    double _start = -1;
    bool _headshot;
    static Texture2D _texture;

    public void Trigger(bool headshot, double now) => (_start, _headshot) = (now, headshot);

    public void Draw(Canvas canvas, double now)
    {
        if (_start < 0) return;
        float t = (float)((now - _start) / (Duration * (_headshot ? 1.3f : 1f)));
        if (t >= 1 || t < 0)
        {
            _start = -1;
            return;
        }
        float scale = (1 + (Pop - 1) * (1 - t) * (1 - t)) * (_headshot ? 1.2f : 1f);
        var color = _headshot ? Theme.Headshot : Rgba.White;
        float alpha = MathF.Min(1, (1 - t) * 2);
        float s = Size * scale;
        var c = canvas.Size / 2;
        canvas.DrawTexture(Texture(), new UIRect(c.X - s / 2, c.Y - s / 2, s, s), Rgba.WithAlpha(color, alpha));
    }

    /// <summary>A white X with a gap in the middle, edged in black, anti-aliased by distance.</summary>
    static Texture2D Texture()
    {
        if (_texture != null) return _texture;
        const int n = 128;
        float half = n / 2f, inner = 0.20f * half, outer = 0.92f * half, radius = 0.075f * half;
        var rgba = new byte[n * n * 4];
        for (int py = 0; py < n; py++)
            for (int px = 0; px < n; px++)
            {
                float x = px + 0.5f - half, y = py + 0.5f - half, line = 0, outline = 0;
                foreach (var (sx, sy) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                {
                    var d = new Vector2(sx, sy) / MathF.Sqrt(2);
                    float along = x * d.X + y * d.Y, across = MathF.Abs(-x * d.Y + y * d.X);
                    float past = MathF.Max(MathF.Max(inner - along, along - outer), 0);
                    float dist = MathF.Sqrt(across * across + past * past);
                    line = MathF.Max(line, Math.Clamp(radius + 0.5f - dist, 0, 1));
                    outline = MathF.Max(outline, Math.Clamp(radius + 2.5f - dist, 0, 1));
                }
                int i = (py * n + px) * 4;
                rgba[i] = rgba[i + 1] = rgba[i + 2] = (byte)(line * 255);
                rgba[i + 3] = (byte)(MathF.Max(line, outline * 0.6f) * 255);
            }
        return _texture = Texture2D.FromRgba(n, n, rgba, mipmaps: false, repeat: false);
    }
}

/// <summary>
/// The damage direction indicator (damage_indicator.py): a soft red glow on a ring around the crosshair, pointing at
/// where a hit on us came from in the world. It keeps pointing there as the view turns (only yaw counts), and fades
/// after a moment. Several can be up at once.
/// </summary>
public sealed class DamageIndicator
{
    public float RingRadius = 100, DisplaySeconds = 1.4f, FadeSeconds = 0.5f;
    public Vector2 Size = new(16, 150);
    public Vector4 Color = Rgba.Of(255, 255, 255, 170);
    readonly List<(double Start, Vector2 Dir)> _entries = new();
    static Texture2D _texture;

    /// <summary>A hit from horizontal world direction <paramref name="towardSourceXZ"/> (from us toward the attacker).</summary>
    public void Trigger(Vector2 towardSourceXZ, double now)
    {
        float len = towardSourceXZ.Length();
        if (len < 1e-6f) return;
        _entries.Add((now, towardSourceXZ / len));
    }

    public void Clear() => _entries.Clear();

    public void Draw(Canvas canvas, double now)
    {
        _entries.RemoveAll(e => now - e.Start >= DisplaySeconds + FadeSeconds);
        if (_entries.Count == 0 || canvas.Camera is not { } cam) return;
        var fwd = cam.FlatForward;
        var right = cam.FlatRight;
        var c = canvas.Size / 2;
        foreach (var (start, d) in _entries)
        {
            float bearing = MathF.Atan2(d.X * right.X + d.Y * right.Z, d.X * fwd.X + d.Y * fwd.Z);
            var screenDir = new Vector2(MathF.Sin(bearing), -MathF.Cos(bearing));   // dead ahead points straight up
            double age = now - start;
            float alpha = age > DisplaySeconds ? 1 - (float)((age - DisplaySeconds) / FadeSeconds) : 1;
            canvas.DrawTextureRotated(Texture(), c + screenDir * RingRadius, Size, screenDir, Rgba.WithAlpha(Color, alpha));
        }
    }

    /// <summary>A column of red glow, transparent at both ends and brightest a little in from the tip (y = 0).</summary>
    static Texture2D Texture()
    {
        if (_texture != null) return _texture;
        const int n = 64;
        const float peak = 0.14f, maxAlpha = 150;
        var rgba = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
        {
            float t = y / (n - 1f);
            float g = MathF.Pow(MathF.Min(Math.Clamp(t / peak, 0, 1), Math.Clamp((1 - t) / (1 - peak), 0, 1)), 0.8f);
            for (int x = 0; x < n; x++)
            {
                int i = (y * n + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (230, 25, 25, (byte)(g * maxAlpha));
            }
        }
        return _texture = Texture2D.FromRgba(n, n, rgba, mipmaps: false, repeat: false);
    }
}

/// <summary>Damage numbers (damage_numbers.py): each of our hits pops its damage up where it landed, drifting up and
/// fading; headshots in red. At most <see cref="MaxLive"/> at once (a new hit replaces the oldest).</summary>
public sealed class DamageNumbers
{
    public float Lifetime = 0.8f, Fade = 0.35f, Rise = 45, Jitter = 22, FontSize = 30;
    public int MaxLive = 24;
    readonly List<(Vector3 Position, string Text, double Start, float Jitter, bool Headshot)> _entries = new();

    public int Count => _entries.Count;

    public void Add(Vector3 position, float amount, bool headshot, double now)
    {
        if (_entries.Count >= MaxLive) _entries.RemoveAt(0);
        float r = MathF.Round(amount, 1);
        string text = r == MathF.Round(r) ? r.ToString("0") : r.ToString("0.0");
        _entries.Add((position, text, now, (Random.Shared.NextSingle() * 2 - 1) * Jitter, headshot));
    }

    public void Clear() => _entries.Clear();

    public void Draw(Canvas canvas, double now)
    {
        _entries.RemoveAll(e => now - e.Start >= Lifetime);
        foreach (var (pos, text, start, jitter, headshot) in _entries)
        {
            if (canvas.Project(pos) is not { } p) continue;
            float t = (float)((now - start) / Lifetime);
            float alpha = MathF.Min(1, (float)(Lifetime - (now - start)) / Fade);
            float lineH = canvas.LineHeight(FontSize);
            var at = new Vector2(p.X + jitter, p.Y - Rise * (1 - (1 - t) * (1 - t)) - lineH);   // pivot: bottom centre
            canvas.DrawText(text, at, FontSize, Rgba.WithAlpha(headshot ? Theme.Headshot : Rgba.White, alpha), TextAlign.Center, shadow: true);
        }
    }
}

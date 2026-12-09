using System.Runtime.InteropServices;
using Rat.Core;
using Rat.Graphics;
using Rat.Rhi;
using StbTrueTypeSharp;
using static StbTrueTypeSharp.StbTrueType;

namespace Rat.UI;

/// <summary>
/// A TrueType typeface (StbTrueTypeSharp). Glyphs are rasterised on demand at the exact pixel size asked for and kept
/// in the shared <see cref="GlyphAtlas"/>. Sizes follow pygame's convention (the em height, times
/// <see cref="OsFontScale"/>, which RatWar's layouts were tuned with), so a 24 px label means what it did in Python.
/// </summary>
public sealed unsafe class Font
{
    /// <summary>OS typefaces run bigger than pygame's bundled one at the same size; Python scaled them by this.</summary>
    public const float OsFontScale = 0.8f;

    public string Path { get; }
    internal readonly int Id;
    readonly stbtt_fontinfo _info;
    readonly int _ascent, _descent, _lineGap;
    static int _nextId;

    Font(string path, byte[] data)
    {
        Path = path;
        Id = Interlocked.Increment(ref _nextId);
        // The rasteriser keeps a pointer into the data for the font's whole life: copy it to memory that never moves.
        var native = (byte*)NativeMemory.Alloc((nuint)data.Length);
        data.CopyTo(new Span<byte>(native, data.Length));
        _info = new stbtt_fontinfo();
        if (stbtt_InitFont(_info, native, stbtt_GetFontOffsetForIndex(native, 0)) == 0)
            throw new InvalidDataException($"{path}: not a TrueType font");
        int a, d, g;
        stbtt_GetFontVMetrics(_info, &a, &d, &g);
        (_ascent, _descent, _lineGap) = (a, d, g);
    }

    // ------------------------------------------------------------------ finding fonts

    static readonly Dictionary<string, Font> Loaded = new();
    static Font _default, _title;

    /// <summary>Body text: a bold-ish UI face (theme.py's choice), from the game's assets/fonts or the OS.</summary>
    public static Font Default => _default ??= Find("seguisb.ttf", "segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf", "Arial Bold.ttf");
    /// <summary>Headings: an extra-heavy face.</summary>
    public static Font Title => _title ??= Find("seguibl.ttf", "ariblk.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf", "Arial Black.ttf") ?? Default;

    /// <summary>The first of <paramref name="names"/> found in the game's fonts folder (assets/fonts) or the OS font
    /// folders; null if none is.</summary>
    public static Font Find(params string[] names)
    {
        foreach (var name in names)
        {
            if (Vfs.Exists("fonts/" + name)) return Load("fonts/" + name);
            foreach (var folder in OsFontFolders())
            {
                string path = System.IO.Path.Combine(folder, name);
                if (File.Exists(path)) return Load(path);
            }
        }
        Log.Warn($"[UI] none of the fonts {string.Join(", ", names)} found");
        return null;
    }

    static IEnumerable<string> OsFontFolders()
    {
        yield return System.IO.Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? "C:/Windows", "Fonts");
        yield return "/System/Library/Fonts/Supplemental";
        yield return "/Library/Fonts";
        yield return "/usr/share/fonts/truetype/dejavu";
        yield return "/usr/share/fonts/truetype/msttcorefonts";
    }

    /// <summary>A font file by Vfs path or absolute path (cached).</summary>
    public static Font Load(string path)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(path, out var f)) return f;
            var data = System.IO.Path.IsPathRooted(path) ? File.ReadAllBytes(path) : Vfs.ReadAllBytes(path);
            return Loaded[path] = new Font(path, data);
        }
    }

    // ------------------------------------------------------------------ metrics

    /// <summary>Scale from font units to pixels at size <paramref name="px"/>.</summary>
    float ScaleFor(float px) => stbtt_ScaleForMappingEmToPixels(_info, MathF.Max(1f, px * OsFontScale));

    /// <summary>Baseline-to-baseline distance in pixels.</summary>
    public float LineHeight(float px) => MathF.Ceiling((_ascent - _descent + _lineGap) * ScaleFor(px));

    /// <summary>Distance from the top of a line to its baseline in pixels.</summary>
    public float Ascent(float px) => MathF.Round(_ascent * ScaleFor(px));

    /// <summary>Width in pixels of one line of <paramref name="text"/> at size <paramref name="px"/>.</summary>
    public float Measure(ReadOnlySpan<char> text, float px)
    {
        int size = PixelSize(px);
        float pen = 0;
        int prev = -1;
        foreach (var rune in EnumerateRunes(text))
        {
            if (prev >= 0) pen += Kerning(prev, rune, size);
            pen += GlyphFor(rune, size).Advance;
            prev = rune;
        }
        return MathF.Ceiling(pen);
    }

    internal static int PixelSize(float px) => Math.Max(1, (int)MathF.Round(px));

    internal float Kerning(int a, int b, int size) => stbtt_GetCodepointKernAdvance(_info, a, b) * ScaleFor(size);

    internal static IEnumerable<int> EnumerateRunes(ReadOnlySpan<char> text)
    {
        var list = new List<int>(text.Length);
        foreach (var r in text.EnumerateRunes()) list.Add(r.Value);
        return list;
    }

    // ------------------------------------------------------------------ glyphs

    internal Glyph GlyphFor(int codepoint, int size) => GlyphAtlas.Shared.Get(this, codepoint, size);

    /// <summary>Rasterises one glyph: coverage bytes, size, and its offset from the pen at the baseline.</summary>
    internal (byte[] Coverage, int W, int H, int X, int Y, float Advance) Rasterise(int codepoint, int size)
    {
        float scale = ScaleFor(size);
        int advance, lsb, x0, y0, x1, y1;
        stbtt_GetCodepointHMetrics(_info, codepoint, &advance, &lsb);
        stbtt_GetCodepointBitmapBox(_info, codepoint, scale, scale, &x0, &y0, &x1, &y1);
        int w = Math.Max(0, x1 - x0), h = Math.Max(0, y1 - y0);
        var coverage = new byte[w * h];
        if (w > 0 && h > 0)
            fixed (byte* p = coverage)
                stbtt_MakeCodepointBitmap(_info, p, w, h, w, scale, scale, codepoint);
        return (coverage, w, h, x0, y0, advance * scale);
    }

    public override string ToString() => System.IO.Path.GetFileName(Path);
}

/// <summary>One rasterised glyph in the atlas.</summary>
internal readonly record struct Glyph(int AtlasX, int AtlasY, int W, int H, int OffsetX, int OffsetY, float Advance);

/// <summary>
/// Every glyph drawn so far, packed in shelves into one white RGBA texture whose alpha is the coverage (so text and
/// images share a shader). New glyphs are uploaded as they are added; a full atlas doubles (up to 4096), then
/// starts over.
/// </summary>
internal sealed class GlyphAtlas
{
    public static GlyphAtlas Shared { get; } = new();
    const int Padding = 1, MaxSize = 4096;

    readonly Dictionary<(int Font, int Codepoint, int Size), Glyph> _glyphs = new();
    int _size = 1024, _shelfX, _shelfY, _shelfH;
    Texture2D _texture;
    readonly List<(int X, int Y, int W, int H, byte[] Rgba)> _pendingUploads = new();
    bool _rebuild = true;

    /// <summary>Bumped when the atlas starts over: glyph positions cached by callers are stale.</summary>
    public int Generation { get; private set; }

    public Glyph Get(Font font, int codepoint, int size)
    {
        var key = (font.Id, codepoint, size);
        if (_glyphs.TryGetValue(key, out var g)) return g;
        var (coverage, w, h, ox, oy, advance) = font.Rasterise(codepoint, size);
        if (!Place(w, h, out int x, out int y))
        {
            Grow();
            if (!Place(w, h, out x, out y)) return _glyphs[key] = new Glyph(0, 0, 0, 0, ox, oy, advance);   // a glyph bigger than the atlas
        }
        if (w > 0 && h > 0)
        {
            var rgba = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255;
                rgba[i * 4 + 3] = coverage[i];
            }
            _pendingUploads.Add((x, y, w, h, rgba));
        }
        return _glyphs[key] = new Glyph(x, y, w, h, ox, oy, advance);
    }

    bool Place(int w, int h, out int x, out int y)
    {
        x = y = 0;
        if (w == 0 || h == 0) return true;
        if (_shelfX + w + Padding > _size)
        {
            _shelfY += _shelfH + Padding;
            _shelfX = 0;
            _shelfH = 0;
        }
        if (_shelfY + h + Padding > _size) return false;
        x = _shelfX;
        y = _shelfY;
        _shelfX += w + Padding;
        _shelfH = Math.Max(_shelfH, h);
        return true;
    }

    /// <summary>Out of room: a bigger atlas (or a fresh one at the limit); every glyph is rasterised again on use.</summary>
    void Grow()
    {
        if (_size < MaxSize) _size *= 2;
        else Log.Warn("[UI] glyph atlas full; starting over");
        _glyphs.Clear();
        _pendingUploads.Clear();
        _shelfX = _shelfY = _shelfH = 0;
        _rebuild = true;
        Generation++;
    }

    public int Size => _size;

    /// <summary>The atlas texture with every glyph added so far uploaded (call outside a render pass).</summary>
    public Texture2D Texture()
    {
        if (_rebuild || _texture == null)
        {
            _texture?.Dispose();
            _texture = Texture2D.FromRgba(_size, _size, new byte[_size * _size * 4], mipmaps: false, repeat: false);
            _rebuild = false;
        }
        foreach (var (x, y, w, h, rgba) in _pendingUploads) GpuDevice.Current.UploadTextureRegion(_texture.Gpu, x, y, w, h, rgba);
        _pendingUploads.Clear();
        return _texture;
    }
}

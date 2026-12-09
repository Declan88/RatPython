using System.Diagnostics;
using System.Numerics;
using Rat.Core;
using Rat.Graphics;
using Rat.UI;
using SDL;
using StbImageSharp;

namespace Rat.Framework;

/// <summary>An animated sprite for the loading screen's corner: a sheet of equal frames, read left to right and top
/// to bottom.</summary>
public sealed record LoadingSprite(string Path, int Columns, int Rows, int Frames, float Fps = 18f)
{
    /// <summary>The sprite's height as a fraction of the screen's (its width follows its shape).</summary>
    public float Height { get; init; } = 0.18f;
    /// <summary>Its gap from the left and bottom edges, as a fraction of the screen's height.</summary>
    public float Margin { get; init; } = 0.03f;
}

/// <summary>
/// The screen shown while a level loads (loading_screen.py): centred text, and optionally an animated sprite in the
/// bottom-left corner. Loading is synchronous on the main thread, so the screen draws from inside it: while shown it
/// is the <see cref="LoadingPump"/>'s handler, redrawing at most every <see cref="FrameInterval"/> as the loading code
/// pulses. The animation runs off the clock, so uneven pulses don't change its speed; a long step between pulses
/// just holds the picture.
/// </summary>
public sealed class LoadingScreen : IDisposable
{
    public const float FrameInterval = 1f / 30f, FontSize = 40f;

    readonly GameViewport _viewport;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Action _pump;
    readonly LoadingSprite _sprite;
    Texture2D _sheet;
    Vector4 _crop;          // the sprite's box inside a cell, as fractions of the cell (left, top, right, bottom)
    float _cropAspect = 1;  // that box's width / height
    double _lastDraw = double.NegativeInfinity;

    public string Text;
    /// <summary>Frames drawn so far.</summary>
    public int Frames { get; private set; }

    LoadingScreen(GameViewport viewport, string text, LoadingSprite sprite)
    {
        _viewport = viewport;
        Text = text;
        _sprite = sprite;
        _pump = Pulse;
        if (sprite != null) LoadSheet(sprite);
    }

    /// <summary>Shows a loading screen (drawing its first frame now) until disposed.</summary>
    public static LoadingScreen Show(GameViewport viewport, string text, LoadingSprite sprite = null)
    {
        var screen = new LoadingScreen(viewport, text, sprite);
        LoadingPump.Handler = screen._pump;
        screen.Draw();
        return screen;
    }

    /// <summary>Redraws if a frame is due.</summary>
    public void Pulse()
    {
        if (_clock.Elapsed.TotalSeconds - _lastDraw >= FrameInterval) Draw();
    }

    public void Draw()
    {
        _lastDraw = _clock.Elapsed.TotalSeconds;
        if (_viewport?.Window == null) return;
        _viewport.DrawLoadingFrame(DrawContent);
        Frames++;
    }

    /// <summary>Saves the screen as it is now as a PNG (scripted checks).</summary>
    public void SaveScreenshot(string path)
    {
        var window = _viewport.Window;
        using var tex = Rat.Rhi.GpuTexture.Create("loading screenshot", window.Width, window.Height, window.Gpu.SwapchainFormat,
            SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET);
        _viewport.DrawLoadingFrame(DrawContent, tex);
        Screenshot.Save(path, tex);
    }

    void DrawContent(Canvas canvas)
    {
        var size = canvas.Size;
        canvas.DrawText(Text ?? "", new Vector2(size.X / 2, size.Y / 2 - FontSize * 0.6f), FontSize, Vector4.One, TextAlign.Center);
        if (_sheet == null) return;
        int frame = (int)(_clock.Elapsed.TotalSeconds * _sprite.Fps) % _sprite.Frames;
        int col = frame % _sprite.Columns, row = frame / _sprite.Columns;
        float cellU = 1f / _sprite.Columns, cellV = 1f / _sprite.Rows;
        var uv = new Vector4((col + _crop.X) * cellU, (row + _crop.Y) * cellV, (col + _crop.Z) * cellU, (row + _crop.W) * cellV);
        float h = size.Y * _sprite.Height, w = h * _cropAspect, margin = size.Y * _sprite.Margin;
        canvas.DrawTexture(_sheet, new UIRect(margin, size.Y - margin - h, w, h), Vector4.One, uv);
    }

    /// <summary>Loads the sheet and finds the box inside a cell that the sprite fills in any frame (the frames have
    /// transparent padding; one box for all, so the sprite doesn't shift as it plays).</summary>
    void LoadSheet(LoadingSprite sprite)
    {
        try
        {
            var img = ImageResult.FromMemory(Vfs.ReadAllBytes(sprite.Path), ColorComponents.RedGreenBlueAlpha);
            int cellW = img.Width / sprite.Columns, cellH = img.Height / sprite.Rows;
            int left = cellW, top = cellH, right = 0, bottom = 0;
            for (int f = 0; f < sprite.Frames; f++)
            {
                int x0 = f % sprite.Columns * cellW, y0 = f / sprite.Columns * cellH;
                for (int y = 0; y < cellH; y++)
                    for (int x = 0; x < cellW; x++)
                        if (img.Data[((y0 + y) * img.Width + x0 + x) * 4 + 3] > 8)
                            (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x + 1), Math.Min(top, y), Math.Max(bottom, y + 1));
            }
            if (right <= left || bottom <= top) (left, top, right, bottom) = (0, 0, cellW, cellH);
            _crop = new Vector4(left / (float)cellW, top / (float)cellH, right / (float)cellW, bottom / (float)cellH);
            _cropAspect = (right - left) / (float)(bottom - top);
            _sheet = Texture2D.FromRgba(img.Width, img.Height, img.Data, mipmaps: false, repeat: false);
        }
        catch (Exception e)
        {
            Log.Warn($"loading screen sprite '{sprite.Path}': {e.Message}");   // the text alone still shows
        }
    }

    public void Dispose()
    {
        if (LoadingPump.Handler == _pump) LoadingPump.Handler = null;
        Log.Info($"loading screen: {Frames} frames over {_clock.Elapsed.TotalSeconds:F2}s");
        _sheet?.Dispose();
        _sheet = null;
    }
}

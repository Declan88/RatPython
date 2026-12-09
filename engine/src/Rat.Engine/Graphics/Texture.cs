using Rat.Core;
using Rat.Rhi;
using SDL;
using StbImageSharp;
using static SDL.SDL3;

namespace Rat.Graphics;

/// <summary>A sampled 2D texture and the sampler it is read with. Colour textures are plain RGBA8 (the shaders
/// decode gamma themselves, like the Python renderer), mipmapped and repeating unless told otherwise.</summary>
public sealed unsafe class Texture2D : IDisposable
{
    public GpuTexture Gpu { get; private set; }
    public SDL_GPUSampler* Sampler { get; private set; }
    public int Width => Gpu?.Width ?? 0;
    public int Height => Gpu?.Height ?? 0;
    public string Name { get; set; }
    private bool _owned = true;
    private static int _nextId;
    /// <summary>Stable id for draw sorting.</summary>
    internal readonly int SortId = Interlocked.Increment(ref _nextId);

    private static readonly Dictionary<string, Texture2D> Cache = new(StringComparer.OrdinalIgnoreCase);

    public SDL_GPUTextureSamplerBinding Binding => new() { texture = Gpu.Handle, sampler = Sampler };

    private static SDL_GPUSampler* SamplerFor(bool repeat, bool linear)
    {
        var d = GpuDevice.Current;
        return !linear ? d.PointClamp : repeat ? d.LinearRepeat : d.LinearClamp;
    }

    /// <summary>Wraps a texture something else owns (render targets, defaults).</summary>
    public static Texture2D Wrap(GpuTexture gpu, SDL_GPUSampler* sampler, bool owned = false) =>
        new() { Gpu = gpu, Sampler = sampler, _owned = owned };

    /// <summary>Loads (once) an image file by asset path.</summary>
    public static Texture2D Load(string path, bool mipmaps = true, bool repeat = true)
    {
        if (Cache.TryGetValue(path, out var t) && t.Gpu?.Handle != null) return t;
        var img = ImageResult.FromMemory(Vfs.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha);
        t = FromRgba(img.Width, img.Height, img.Data, mipmaps, repeat);
        t.Name = path;
        Cache[path] = t;
        return t;
    }

    public static Texture2D FromEncoded(byte[] encoded, bool mipmaps = true, bool repeat = true)
    {
        var img = ImageResult.FromMemory(encoded, ColorComponents.RedGreenBlueAlpha);
        return FromRgba(img.Width, img.Height, img.Data, mipmaps, repeat);
    }

    public static Texture2D FromRgba(int w, int h, ReadOnlySpan<byte> rgba, bool mipmaps = true, bool repeat = true, bool linear = true)
    {
        int levels = mipmaps ? GpuTexture.MipCount(w, h) : 1;
        var usage = SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
        if (levels > 1) usage |= SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET;   // mip generation renders into the chain
        var gpu = GpuTexture.Create(null, w, h, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, usage, levels: levels);
        GpuDevice.Current.UploadTexture(gpu, rgba, generateMips: levels > 1);
        return new Texture2D { Gpu = gpu, Sampler = SamplerFor(repeat, linear) };
    }

    /// <summary>Floating-point texture (lightmaps, HDR skies), stored as RGBA16F.</summary>
    public static Texture2D FromFloat(int w, int h, ReadOnlySpan<float> data, int channels, bool mipmaps = false, bool repeat = false)
    {
        int levels = mipmaps ? GpuTexture.MipCount(w, h) : 1;
        var usage = SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
        if (levels > 1) usage |= SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET;
        var gpu = GpuTexture.Create(null, w, h, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT, usage, levels: levels);
        var half = new Half[w * h * 4];
        for (int i = 0, n = w * h; i < n; i++)
        {
            half[i * 4] = (Half)data[i * channels];
            half[i * 4 + 1] = channels > 1 ? (Half)data[i * channels + 1] : Half.Zero;
            half[i * 4 + 2] = channels > 2 ? (Half)data[i * channels + 2] : Half.Zero;
            half[i * 4 + 3] = channels > 3 ? (Half)data[i * channels + 3] : Half.One;
        }
        GpuDevice.Current.UploadTexture(gpu, System.Runtime.InteropServices.MemoryMarshal.AsBytes(half.AsSpan()), generateMips: levels > 1);
        return new Texture2D { Gpu = gpu, Sampler = SamplerFor(repeat, true) };
    }

    public static Texture2D Solid(byte r, byte g, byte b, byte a) => FromRgba(1, 1, [r, g, b, a], false, true, false);

    public void Dispose()
    {
        if (_owned) Gpu?.Dispose();
        Gpu = null;
        if (Name != null) Cache.Remove(Name);
    }
}

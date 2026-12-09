using SDL;
using static SDL.SDL3;

namespace Rat.Rhi;

/// <summary>A GPU texture: 2D, 2D array or render target. Owns its SDL handle unless it wraps the swapchain.</summary>
public sealed unsafe class GpuTexture : IDisposable
{
    public SDL_GPUTexture* Handle { get; private set; }
    public int Width { get; }
    public int Height { get; }
    public int Layers { get; }
    public int Levels { get; }
    public SDL_GPUTextureFormat Format { get; }
    public SDL_GPUSampleCount Samples { get; }
    public SDL_GPUTextureType Type { get; }
    public string Name { get; }
    private readonly bool _owned;

    private GpuTexture(SDL_GPUTexture* handle, int w, int h, int layers, int levels, SDL_GPUTextureFormat format,
        SDL_GPUSampleCount samples, SDL_GPUTextureType type, string name, bool owned)
    {
        Handle = handle;
        Width = w;
        Height = h;
        Layers = layers;
        Levels = levels;
        Format = format;
        Samples = samples;
        Type = type;
        Name = name;
        _owned = owned;
    }

    public static int MipCount(int w, int h) => 1 + (int)MathF.Floor(MathF.Log2(Math.Max(1, Math.Max(w, h))));

    public static GpuTexture Create(string name, int width, int height, SDL_GPUTextureFormat format, SDL_GPUTextureUsageFlags usage,
        int layers = 1, int levels = 1, SDL_GPUSampleCount samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1, bool array = false)
    {
        var dev = GpuDevice.Current;
        var type = array ? SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D_ARRAY : SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D;
        var info = new SDL_GPUTextureCreateInfo
        {
            type = type,
            format = format,
            usage = usage,
            width = (uint)Math.Max(1, width),
            height = (uint)Math.Max(1, height),
            layer_count_or_depth = (uint)Math.Max(1, layers),
            num_levels = (uint)Math.Max(1, levels),
            sample_count = samples,
        };
        var handle = SDL_CreateGPUTexture(dev.Handle, &info);
        if (handle == null) throw new InvalidOperationException($"texture '{name}' {width}x{height} {format}: {SDL_GetError()}");
        if (name != null && dev.Debug) SDL_SetGPUTextureName(dev.Handle, handle, name);
        return new GpuTexture(handle, (int)info.width, (int)info.height, (int)info.layer_count_or_depth, (int)info.num_levels,
            format, samples, type, name, owned: true);
    }

    /// <summary>A texture SDL owns (the swapchain image of this frame).</summary>
    internal static GpuTexture Wrap(SDL_GPUTexture* handle, int w, int h, SDL_GPUTextureFormat format) =>
        new(handle, w, h, 1, 1, format, SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, "swapchain", owned: false);

    public void Dispose()
    {
        if (Handle != null && _owned && GpuDevice.Current != null) SDL_ReleaseGPUTexture(GpuDevice.Current.Handle, Handle);
        Handle = null;
    }
}

/// <summary>A GPU buffer (vertices, indices, storage).</summary>
public sealed unsafe class GpuBuffer : IDisposable
{
    public SDL_GPUBuffer* Handle { get; private set; }
    public int Size { get; }
    public string Name { get; }

    private GpuBuffer(SDL_GPUBuffer* handle, int size, string name)
    {
        Handle = handle;
        Size = size;
        Name = name ?? "unnamed";
    }

    public static GpuBuffer Create(string name, SDL_GPUBufferUsageFlags usage, int size)
    {
        var dev = GpuDevice.Current;
        var info = new SDL_GPUBufferCreateInfo { usage = usage, size = (uint)Math.Max(4, size) };
        var handle = SDL_CreateGPUBuffer(dev.Handle, &info);
        if (handle == null) throw new InvalidOperationException($"buffer '{name}' ({size} bytes): {SDL_GetError()}");
        if (name != null && dev.Debug) SDL_SetGPUBufferName(dev.Handle, handle, name);
        return new GpuBuffer(handle, (int)info.size, name);
    }

    /// <summary>Creates a buffer holding <paramref name="data"/> (uploaded with the next batch).</summary>
    public static GpuBuffer Create<T>(string name, SDL_GPUBufferUsageFlags usage, ReadOnlySpan<T> data) where T : unmanaged
    {
        var b = Create(name, usage, data.Length * sizeof(T));
        GpuDevice.Current.UploadBuffer(b, System.Runtime.InteropServices.MemoryMarshal.AsBytes(data));
        return b;
    }

    public void Dispose()
    {
        if (Handle != null && GpuDevice.Current != null) SDL_ReleaseGPUBuffer(GpuDevice.Current.Handle, Handle);
        Handle = null;
    }
}

/// <summary>A compiled shader stage loaded from engine/content/shaders/bin (see engine/tools/Rat.ShaderCompiler).</summary>
public sealed unsafe class GpuShader
{
    public SDL_GPUShader* Handle { get; internal set; }
    public string Name { get; init; }
    public int Samplers { get; init; }
    public int UniformBuffers { get; init; }
    public int StorageBuffers { get; init; }
    public override string ToString() => Name;
}

/// <summary>Vertex buffer slots a mesh supplies: 0 the interleaved static stream, 1 skinning, 2 morph deltas.</summary>
[Flags]
/// <summary>Vertex buffers a pipeline reads, bound to consecutive slots in this order (<see cref="VertexStreamSlots"/>).
/// DrawId is one uint per instance (0, 1, 2...): a draw's first instance picks its draw-table entry the same way on
/// every backend.</summary>
public enum VertexStreams : byte { None = 0, Static = 1, Skin = 2, Morph = 4, DrawId = 8 }

public static class VertexStreamSlots
{
    /// <summary>The slot <paramref name="stream"/> is bound to in a pipeline reading <paramref name="streams"/>: its
    /// rank among them. Slots stay gap-free (SDL's D3D12 backend reads every slot below the highest bound one).</summary>
    public static uint Slot(this VertexStreams streams, VertexStreams stream) =>
        (uint)System.Numerics.BitOperations.PopCount((uint)(streams & (stream - 1)));
}

public enum BlendMode : byte
{
    Opaque,
    /// <summary>Straight alpha: colour src*a + dst*(1-a), alpha src + dst*(1-a).</summary>
    Alpha,
    /// <summary>src + dst.</summary>
    Add,
    /// <summary>Premultiplied alpha: src + dst*(1-a) (colour already multiplied by its alpha).</summary>
    Premultiplied,
}

public enum CullMode : byte { None, Back, Front }

public enum DepthMode : byte
{
    None,
    /// <summary>Reversed-Z camera depth: GREATER_OR_EQUAL, write.</summary>
    ReversedWrite,
    /// <summary>Reversed-Z camera depth: GREATER_OR_EQUAL, no write (transparent, sky).</summary>
    ReversedTest,
    /// <summary>Forward depth: LESS, write (shadow maps, light views).</summary>
    ForwardWrite,
}

/// <summary>Everything that selects a graphics pipeline. Pipelines are created on first use and cached.</summary>
public readonly record struct PipelineDesc(
    GpuShader Vertex,
    GpuShader Fragment,
    VertexStreams Streams,
    BlendMode Blend,
    DepthMode Depth,
    CullMode Cull,
    SDL_GPUTextureFormat Color0,
    SDL_GPUTextureFormat Color1,
    SDL_GPUTextureFormat DepthFormat,
    SDL_GPUSampleCount Samples,
    SDL_GPUPrimitiveType Topology = SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_TRIANGLELIST,
    /// <summary>Leave the second colour target untouched (draws that don't output to it).</summary>
    bool MaskColor1 = false);

/// <summary>The colour/depth formats and sample count of a render pass: what a pipeline must be built for.</summary>
public readonly record struct TargetLayout(
    SDL_GPUTextureFormat Color0,
    SDL_GPUTextureFormat Color1,
    SDL_GPUTextureFormat Depth,
    SDL_GPUSampleCount Samples)
{
    public PipelineDesc Pipeline(GpuShader vs, GpuShader fs, VertexStreams streams, BlendMode blend, DepthMode depth, CullMode cull) =>
        new(vs, fs, streams, blend, depth, cull, Color0, Color1, Depth, Samples);
}

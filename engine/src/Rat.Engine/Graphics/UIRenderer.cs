using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Rhi;
using Rat.UI;
using SDL;
using static SDL.SDL3;

namespace Rat.Graphics;

/// <summary>
/// Draws a <see cref="Canvas"/> over a finished frame (renderer.py's UIRenderer): one upload of every quad, then one
/// draw per batch (a run sharing a texture and clip rectangle), alpha-blended, no depth.
/// </summary>
public sealed unsafe class UIRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Uniforms
    {
        public Vector4 Screen;
    }

    readonly GpuDevice _gpu;
    readonly GpuShader _vs, _fs;
    readonly List<UIQuad> _quads = new();
    readonly List<Canvas.Batch> _batches = new();
    UIQuad[] _upload = new UIQuad[1024];
    GpuBuffer _buffer;
    Texture2D _white;

    public int DrawCalls { get; private set; }

    public UIRenderer()
    {
        _gpu = GpuDevice.Current ?? throw new InvalidOperationException("create the window (GPU device) first");
        _vs = _gpu.Shader("ui.vert");
        _fs = _gpu.Shader("ui.frag");
    }

    /// <summary>Draws <paramref name="canvas"/> onto <paramref name="target"/> (between the frame's begin and end),
    /// over what's there, or over <paramref name="clear"/> (a frame with no 3D world under it: the loading screen).</summary>
    public void Render(Canvas canvas, GpuTexture target, System.Numerics.Vector4? clear = null)
    {
        DrawCalls = 0;
        if (target == null || _gpu.Cmd == null) return;
        if (!canvas.IsEmpty) canvas.Build(_quads, _batches);
        if (canvas.IsEmpty || _quads.Count == 0)
        {
            if (clear is { } only)
                SDL_EndGPURenderPass(_gpu.BeginPass([GpuDevice.ColorTarget(target, SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, only)], null));
            return;
        }

        _white ??= Texture2D.Solid(255, 255, 255, 255);
        var atlas = GlyphAtlas.Shared.Texture();
        if (_upload.Length < _quads.Count) Array.Resize(ref _upload, Math.Max(_quads.Count, _upload.Length * 2));
        _quads.CopyTo(_upload);
        int bytes = _quads.Count * sizeof(UIQuad);
        if (_buffer == null || _buffer.Size < bytes)
        {
            _buffer?.Dispose();
            _buffer = GpuBuffer.Create("ui quads", SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, _upload.Length * sizeof(UIQuad));
        }
        _gpu.UploadBuffer(_buffer, MemoryMarshal.AsBytes(_upload.AsSpan(0, _quads.Count)), cycle: true);
        _gpu.FlushUploads();

        var color = GpuDevice.ColorTarget(target, clear.HasValue ? SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR : SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD,
            SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, clear ?? default);
        var pass = _gpu.BeginPass([color], null);
        var layout = new TargetLayout(target.Format, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID,
            SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1);
        SDL_BindGPUGraphicsPipeline(pass, _gpu.Pipeline(layout.Pipeline(_vs, _fs, VertexStreams.None, BlendMode.Alpha, DepthMode.None, CullMode.None)));
        var buffer = _buffer.Handle;
        SDL_BindGPUVertexStorageBuffers(pass, 0, &buffer, 1);
        Texture2D bound = null;
        foreach (var b in _batches)
        {
            var tex = b.Glyphs ? atlas : b.Texture ?? _white;
            if (tex.Gpu == null) continue;
            if (tex != bound)
            {
                var binding = tex.Binding;
                SDL_BindGPUFragmentSamplers(pass, 0, &binding, 1);
                bound = tex;
            }
            GpuDevice.SetScissor(pass, b.Clip.X, b.Clip.Y, b.Clip.W, b.Clip.H, target.Width, target.Height);
            _gpu.PushVertex(0, new Uniforms { Screen = new Vector4(target.Width, target.Height, b.First, 0) });
            SDL_DrawGPUPrimitives(pass, (uint)(b.Count * 6), 1, 0, 0);
            DrawCalls++;
        }
        SDL_EndGPURenderPass(pass);
    }

    public void Dispose()
    {
        _buffer?.Dispose();
        _white?.Dispose();
    }
}

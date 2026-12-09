using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Core;
using Rat.Rhi;
using SDL;
using static SDL.SDL3;

namespace Rat.Graphics;

/// <summary>
/// The look of a family of beams: a fragment shader defining <c>Shade()</c> (engine/content/shaders/beam.hlsli) and
/// the ribbon's size. Beams sharing a style are drawn together in one call; keep one instance per look.
/// </summary>
public sealed class BeamStyle
{
    static readonly List<BeamStyle> _all = new();

    /// <summary>Every style made so far (their pipelines are precached with the scene's).</summary>
    public static IReadOnlyList<BeamStyle> All
    {
        get
        {
            lock (_all) return _all.ToArray();
        }
    }

    public BeamStyle()
    {
        lock (_all) _all.Add(this);
    }

    public string Name = "beam";
    /// <summary>The compiled fragment stage, e.g. "beam_solid.frag".</summary>
    public string FragmentShader = "beam_solid.frag";
    /// <summary>Multiplier on <see cref="BeamRenderer.HalfWidth"/>.</summary>
    public float Width = 1f;
    /// <summary>How much thinner the ribbon gets as its fade drops to 0 (0: constant width).</summary>
    public float Shrink;
    public BlendMode Blend = BlendMode.Add;
    /// <summary>The shader's own settings (BeamPixel.Params): beam_solid reads a colour and brightness.</summary>
    public Vector4 Params = Vector4.One;

    public override string ToString() => Name;
}

/// <summary>One beam drawn this frame: a stretch of a path, with what its style's shader reads along it.</summary>
public struct Beam
{
    /// <summary>The drawn stretch: its tail and head ends.</summary>
    public Vector3 Tail, Head;
    /// <summary>The style's along-coordinate (BeamPixel.Uv.x) at the tail and head.</summary>
    public float U0, U1;
    /// <summary>Metres along the whole path at the tail and head (BeamPixel.Metres).</summary>
    public float Metres0, Metres1;
    /// <summary>The whole path's length.</summary>
    public float Total;
    /// <summary>Intensity 0..1 (also thins the ribbon by the style's shrink).</summary>
    public float Fade;
    /// <summary>Random per beam, so noise differs from beam to beam.</summary>
    public float Seed;
}

/// <summary>Something that owns beams (a game's tracers): asked for the ones alive each time a frame is drawn.</summary>
public interface IBeamSource
{
    /// <summary><see cref="BeamRenderer.Submit"/> every beam visible now.</summary>
    void SubmitBeams(BeamRenderer beams);
}

/// <summary>
/// Draws camera-facing ribbons (tracers.py's renderer, made genre-free). Owners of lasting beams register as
/// <see cref="Sources"/> and are asked for them as each frame is drawn (so a paused world, a screenshot or a frame
/// drawn twice shows them too); one-off beams can be <see cref="Submit"/>ted for the next frame directly. Ribbons are a constant thickness on screen,
/// drawn after transparent objects with the depth test on and depth writes off, so walls hide them but they hide
/// nothing. Each style is one draw call over its beams.
/// </summary>
public sealed unsafe class BeamRenderer : IRenderFeature, IDisposable
{
    /// <summary>Ribbon half-width as a fraction of the screen height (times the style's width).</summary>
    public float HalfWidth = 0.0035f;
    /// <summary>Metres in front of the camera a beam is trimmed to (a projected point behind it would flip).</summary>
    public float NearMargin = 0.15f;

    [StructLayout(LayoutKind.Sequential)]
    struct SegmentGpu   // beam.hlsli BeamSegment
    {
        public Vector4 Tail, Head, Params, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct VertexUniforms
    {
        public Matrix4x4 ViewProj;
        public Vector4 Ribbon;
        public int First, Pad0, Pad1, Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FragmentUniforms
    {
        public Vector4 CameraPosTime, StyleParams;
    }

    readonly List<(BeamStyle Style, List<Beam> Beams)> _pending = new();
    readonly List<(BeamStyle Style, int First, int Count)> _batches = new();
    readonly HashSet<BeamStyle> _broken = new();
    SegmentGpu[] _segments = new SegmentGpu[256];
    GpuBuffer _buffer;
    Vector4 _cameraPosTime;

    /// <summary>Asked for their beams as each frame is drawn.</summary>
    public readonly List<IBeamSource> Sources = new();

    /// <summary>Beams submitted since the last frame was drawn.</summary>
    public int PendingCount { get; private set; }

    public RenderStage Stages => _batches.Count > 0 ? RenderStage.AfterTransparent : RenderStage.None;

    /// <summary>Most beams held for one frame: a frame that isn't drawn (a minimised window) doesn't consume them.</summary>
    public const int MaxPending = 1 << 16;

    /// <summary>Draws <paramref name="beam"/> in the next frame (once: submit again each frame it should show).</summary>
    public void Submit(BeamStyle style, in Beam beam)
    {
        if (PendingCount >= MaxPending) return;
        List<Beam> list = null;
        foreach (var (s, l) in _pending)
            if (s == style) { list = l; break; }
        if (list == null) _pending.Add((style, list = new List<Beam>()));
        list.Add(beam);
        PendingCount++;
    }

    /// <summary>Forgets the beams submitted for the next frame.</summary>
    public void Clear()
    {
        foreach (var (_, l) in _pending) l.Clear();
        PendingCount = 0;
    }

    public void Prepare(in RenderPrepareContext ctx)
    {
        _batches.Clear();
        var cam = ctx.Camera;
        _cameraPosTime = new Vector4(cam.Position, ctx.Time);
        foreach (var source in Sources) source.SubmitBeams(this);
        if (PendingCount == 0) return;
        if (_segments.Length < PendingCount) Array.Resize(ref _segments, Math.Max(PendingCount, _segments.Length * 2));
        var eye = cam.Position;
        var forward = Vector3.Normalize(cam.Front);
        int n = 0;
        foreach (var (style, beams) in _pending)
        {
            if (beams.Count == 0 || _broken.Contains(style)) continue;
            int first = n;
            foreach (var beam in beams)
                if (Trim(beam, eye, forward, out var b))
                    _segments[n++] = new SegmentGpu
                    {
                        Tail = new Vector4(b.Tail, b.Metres0),
                        Head = new Vector4(b.Head, b.Metres1),
                        Params = new Vector4(b.U0, b.U1, b.Fade, b.Total),
                        Extra = new Vector4(b.Seed, 0, 0, 0),
                    };
            if (n > first) _batches.Add((style, first, n - first));
        }
        Clear();
        if (n == 0) return;
        int bytes = n * sizeof(SegmentGpu);
        if (_buffer == null || _buffer.Size < bytes)
        {
            _buffer?.Dispose();
            _buffer = GpuBuffer.Create("beams", SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, Math.Max(bytes, _segments.Length * sizeof(SegmentGpu)));
        }
        ctx.Gpu.UploadBuffer(_buffer, MemoryMarshal.AsBytes(_segments.AsSpan(0, n)), cycle: true);
    }

    /// <summary>Cuts away the part of the beam closer than the near margin; false if nothing is left in front.</summary>
    bool Trim(in Beam beam, Vector3 eye, Vector3 forward, out Beam b)
    {
        b = beam;
        float f0 = Vector3.Dot(b.Tail - eye, forward), f1 = Vector3.Dot(b.Head - eye, forward);
        if (f0 <= NearMargin && f1 <= NearMargin) return false;
        // Either end may be behind the camera (a shot fired past you ends behind it).
        if (f0 < NearMargin)
        {
            float k = (NearMargin - f0) / (f1 - f0);
            b.Tail = Vector3.Lerp(b.Tail, b.Head, k);
            b.U0 += (b.U1 - b.U0) * k;
            b.Metres0 += (b.Metres1 - b.Metres0) * k;
        }
        else if (f1 < NearMargin)
        {
            float k = (f0 - NearMargin) / (f0 - f1);
            b.Head = Vector3.Lerp(b.Tail, b.Head, k);
            b.U1 = b.U0 + (b.U1 - b.U0) * k;
            b.Metres1 = b.Metres0 + (b.Metres1 - b.Metres0) * k;
        }
        return true;
    }

    /// <summary>Every known style's pipeline in the scene's passes (not at its first shot).</summary>
    public void Precache(in PipelinePrecacheContext ctx)
    {
        var gpu = ctx.Gpu;
        var vs = gpu.Shader("beam.vert");
        foreach (var style in BeamStyle.All)
        {
            GpuShader fs;
            try
            {
                fs = gpu.Shader(style.FragmentShader);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException)
            {
                continue;   // reported (and skipped for good) at its first draw
            }
            foreach (var layout in ctx.SceneLayouts) gpu.Pipeline(Desc(layout, vs, fs, style));
        }
    }

    static PipelineDesc Desc(TargetLayout layout, GpuShader vs, GpuShader fs, BeamStyle style)
    {
        var desc = layout.Pipeline(vs, fs, VertexStreams.None, style.Blend, DepthMode.ReversedTest, CullMode.None);
        return layout.Color1 != SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID ? desc with { MaskColor1 = true } : desc;
    }

    public int Draw(in SceneHookContext ctx, RenderStage stage)
    {
        if (_batches.Count == 0 || _buffer == null) return 0;
        var gpu = GpuDevice.Current;
        var pass = ctx.RenderPass;
        var vs = gpu.Shader("beam.vert");
        var buffer = _buffer.Handle;
        SDL_BindGPUVertexStorageBuffers(pass, 0, &buffer, 1);
        int draws = 0;
        foreach (var (style, first, count) in _batches)
        {
            GpuShader fs;
            try
            {
                fs = gpu.Shader(style.FragmentShader);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException)
            {
                Log.Error($"[Beams] style '{style.Name}': {e.Message}");
                _broken.Add(style);
                continue;
            }
            SDL_BindGPUGraphicsPipeline(pass, gpu.Pipeline(Desc(ctx.Layout, vs, fs, style)));
            gpu.PushVertex(0, new VertexUniforms
            {
                ViewProj = ctx.ViewProj,
                Ribbon = new Vector4(HalfWidth * 2f, ctx.Camera.Aspect, style.Width, style.Shrink),   // NDC spans 2 over the height
                First = first,
            });
            gpu.PushFragment(0, new FragmentUniforms { CameraPosTime = _cameraPosTime, StyleParams = style.Params });
            SDL_DrawGPUPrimitives(pass, (uint)(count * 6), 1, 0, 0);
            draws++;
        }
        return draws;
    }

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
    }
}

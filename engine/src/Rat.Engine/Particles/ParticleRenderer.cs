using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Core;
using Rat.Graphics;
using Rat.Rhi;
using SDL;
using static SDL.SDL3;

namespace Rat.Particles;

/// <summary>
/// Draws a <see cref="ParticleWorld"/>'s effects (particle_system.py's render half): one draw per (material, overlay)
/// batch from a storage buffer of packed sprites. World effects draw after transparent objects, depth tested without
/// writing, translucent batches sorted far to near; overlay effects (first-person muzzle flashes) draw just before the
/// viewmodels with their projection, ignoring depth, so the gun sits in front. World batches are repacked only when
/// the simulation has stepped; overlay ones every frame (they follow the gun).
/// </summary>
public sealed unsafe class ParticleRenderer : IRenderFeature, IDisposable
{
    /// <summary>Sprites fade once radius/distance passes this, and are gone at twice it.</summary>
    public const float NearFade = 0.35f;
    public const int MaxParticles = 16384;

    [StructLayout(LayoutKind.Sequential)]
    struct ParticleGpu   // particle.hlsl Particle
    {
        public Vector4 CenterRadius, Color, VelTrail, RotCell;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct VertexUniforms
    {
        public Matrix4x4 ViewProj;
        public Vector4 RightFade, Up, CamPos;
        public int First, Pad0, Pad1, Pad2;
    }

    sealed class GpuMaterial
    {
        public Texture2D Texture;
        public int RectOffset;
    }

    readonly record struct Batch(ParticleMaterial Material, bool Additive, int First, int Count);

    sealed class Layer
    {
        public readonly List<Batch> Batches = new();
        public ParticleGpu[] Data = new ParticleGpu[256];
        public GpuBuffer Buffer;
        public int Count;
        public int PackedTick = -1;
        public int PackedEffects;
    }

    /// <summary>The world whose effects are drawn (set by it as play begins).</summary>
    public ParticleWorld Particles;

    readonly Layer _world = new(), _overlay = new();
    readonly List<Vector4> _rects = new();
    readonly Dictionary<ParticleMaterial, GpuMaterial> _gpuMaterials = new();
    readonly Dictionary<byte[], Texture2D> _texturesByPixels = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<(string, bool), List<ParticleEffect>> _grouping = new();
    GpuBuffer _rectBuffer;
    bool _rectsDirty = true;
    Vector3 _right, _up, _camPos, _front;
    (float Key, int Index)[] _sortKeys = [];
    ParticleGpu[] _sortScratch = [];

    public RenderStage Stages =>
        (_world.Batches.Count > 0 ? RenderStage.AfterTransparent : RenderStage.None) |
        (_overlay.Batches.Count > 0 ? RenderStage.BeforeViewmodels : RenderStage.None);

    public void Prepare(in RenderPrepareContext ctx)
    {
        var cam = ctx.Camera;
        _front = Vector3.Normalize(cam.Front);
        _right = Vector3.Normalize(Vector3.Cross(_front, cam.Up));
        _up = Vector3.Cross(_right, _front);
        _camPos = cam.Position;
        var particles = Particles;
        if (particles == null || particles.Effects.Count == 0)
        {
            _world.Batches.Clear();
            _overlay.Batches.Clear();
            return;
        }
        particles.SyncFollowers();
        // World sprites only change when the simulation steps; the far-to-near order can be a step stale, unseen.
        if (_world.PackedTick != particles.SimTick || _world.PackedEffects != particles.Effects.Count)
        {
            Pack(_world, particles, overlay: false);
            _world.PackedTick = particles.SimTick;
            _world.PackedEffects = particles.Effects.Count;
            Upload(ctx.Gpu, _world, "particles");
        }
        Pack(_overlay, particles, overlay: true);
        Upload(ctx.Gpu, _overlay, "overlay particles");
        if (_rectsDirty && _rects.Count > 0)
        {
            int bytes = _rects.Count * sizeof(Vector4);
            if (_rectBuffer == null || _rectBuffer.Size < bytes)
            {
                _rectBuffer?.Dispose();
                _rectBuffer = GpuBuffer.Create("particle rects", SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, Math.Max(bytes, 4096));
            }
            ctx.Gpu.UploadBuffer(_rectBuffer, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_rects)), cycle: true);
            _rectsDirty = false;
        }
    }

    static void Upload(GpuDevice gpu, Layer layer, string name)
    {
        if (layer.Count == 0) return;
        int bytes = layer.Count * sizeof(ParticleGpu);
        if (layer.Buffer == null || layer.Buffer.Size < bytes)
        {
            layer.Buffer?.Dispose();
            layer.Buffer = GpuBuffer.Create(name, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, Math.Max(bytes, layer.Data.Length * sizeof(ParticleGpu)));
        }
        gpu.UploadBuffer(layer.Buffer, MemoryMarshal.AsBytes(layer.Data.AsSpan(0, layer.Count)), cycle: true);
    }

    GpuMaterial Gpu(ParticleMaterial m)
    {
        if (_gpuMaterials.TryGetValue(m, out var g)) return g;
        g = new GpuMaterial { RectOffset = _rects.Count };
        _rects.AddRange(m.Rects);
        _rectsDirty = true;
        if (m.Pixels != null)
        {
            if (!_texturesByPixels.TryGetValue(m.Pixels, out var tex))
            {
                tex = Texture2D.FromRgba(m.Width, m.Height, m.Pixels, mipmaps: true, repeat: false);
                tex.Name = m.Name;
                _texturesByPixels[m.Pixels] = tex;
            }
            g.Texture = tex;
        }
        return _gpuMaterials[m] = g;
    }

    void Pack(Layer layer, ParticleWorld particles, bool overlay)
    {
        layer.Batches.Clear();
        layer.Count = 0;
        foreach (var list in _grouping.Values) list.Clear();
        foreach (var e in particles.Effects)
        {
            if (!e.Visible || e.Options.Overlay != overlay) continue;
            var key = (e.Definition.Material ?? "", overlay);
            if (!_grouping.TryGetValue(key, out var list)) _grouping[key] = list = new();
            list.Add(e);
        }
        var library = particles.Library;
        foreach (var ((name, _), effects) in _grouping)
        {
            if (effects.Count == 0) continue;
            var material = library.Material(name);
            var gpu = Gpu(material);
            if (gpu.Texture == null) continue;
            int first = layer.Count;
            foreach (var e in effects)
            {
                int n = Math.Min(e.Count, MaxParticles - layer.Count);
                if (n <= 0) break;
                if (layer.Data.Length < layer.Count + n) Array.Resize(ref layer.Data, Math.Max(layer.Count + n, layer.Data.Length * 2));
                Write(e, material, gpu.RectOffset, layer.Data.AsSpan(layer.Count, n));
                layer.Count += n;
            }
            int count = layer.Count - first;
            if (count == 0) continue;
            if (!material.Additive && count > 1) SortFarToNear(layer.Data.AsSpan(first, count));
            layer.Batches.Add(new Batch(material, material.Additive, first, count));
        }
    }

    void SortFarToNear(Span<ParticleGpu> batch)
    {
        int n = batch.Length;
        if (_sortKeys.Length < n) _sortKeys = new (float, int)[Math.Max(n, _sortKeys.Length * 2)];
        if (_sortScratch.Length < n) _sortScratch = new ParticleGpu[_sortKeys.Length];
        for (int i = 0; i < n; i++)
        {
            var c = batch[i].CenterRadius;
            _sortKeys[i] = (-Vector3.Dot(new Vector3(c.X, c.Y, c.Z) - _camPos, _front), i);
        }
        var keys = _sortKeys.AsSpan(0, n);
        keys.Sort((a, b) => a.Key.CompareTo(b.Key));
        batch.CopyTo(_sortScratch);
        for (int i = 0; i < n; i++) batch[i] = _sortScratch[keys[i].Index];
    }

    /// <summary>One effect's particles as GPU sprites: trails get their length, sheets their frame.</summary>
    static void Write(ParticleEffect e, ParticleMaterial m, int rectOffset, Span<ParticleGpu> out_)
    {
        var rp = e.RendererParams;
        bool trail = e.Renderer == "render_sprite_trail";
        float minLength = 0, maxLength = 0, lengthFade = 0;
        if (trail)
        {
            minLength = rp.F("min length") * e.Scale;
            maxLength = rp.F("max length", 2000f) * e.Scale;
            lengthFade = rp.F("length fade in time");
        }
        bool sheet = m.Rects.Length > 1;
        float rate = rp.F("animation rate", 0.1f);
        bool fit = rp.B("animation_fit_lifetime");
        const float DegToRad = MathF.PI / 180f;
        for (int i = 0; i < out_.Length; i++)
        {
            var pos = e.Pos[i];
            var vel = e.Vel[i];
            float length = 0;
            if (trail)
            {
                length = Math.Clamp(vel.Length() * e.TrailTime[i], minLength, MathF.Max(minLength, maxLength));
                if (lengthFade > 0) length *= Math.Clamp(e.Age[i] / lengthFade, 0f, 1f);
                length = MathF.Max(length, 1e-4f);
            }
            int cell = 0;
            if (sheet)
            {
                int seq = Math.Clamp((int)e.Sequence[i], 0, m.SequenceStart.Length - 1);
                int frames = m.SequenceCount[seq];
                cell = m.SequenceStart[seq];
                if (frames > 1)
                {
                    float progress = fit ? e.Age[i] / e.Life[i] : e.Age[i] * rate;
                    cell += Math.Min(frames - 1, (int)MathF.Floor(Math.Clamp(progress, 0f, 1f) * frames));
                }
            }
            var c = e.Color[i];
            out_[i] = new ParticleGpu
            {
                CenterRadius = new Vector4(pos, e.Radius[i]),
                Color = new Vector4(c, e.Alpha[i]),
                VelTrail = new Vector4(vel, length),
                RotCell = new Vector4(e.Rotation[i] * DegToRad, rectOffset + cell, 0, 0),
            };
        }
    }

    /// <summary>Every known system's texture uploaded (not at its first spawn: the first blood, the first shot), and
    /// both blends in the scene's passes (depth-tested) and the viewmodel pass (overlay: no depth).</summary>
    public void Precache(in PipelinePrecacheContext ctx)
    {
        if (Particles?.Library is { } library)
            foreach (var m in library.AllMaterials()) Gpu(m);
        var gpu = ctx.Gpu;
        var vs = gpu.Shader("particle.vert");
        var fs = gpu.Shader("particle.frag");
        foreach (var blend in new[] { BlendMode.Add, BlendMode.Premultiplied })
        {
            foreach (var layout in ctx.SceneLayouts) gpu.Pipeline(Desc(layout, vs, fs, blend, DepthMode.ReversedTest));
            gpu.Pipeline(Desc(ctx.ViewmodelLayout, vs, fs, blend, DepthMode.None));
        }
    }

    static PipelineDesc Desc(TargetLayout layout, GpuShader vs, GpuShader fs, BlendMode blend, DepthMode depth)
    {
        var desc = layout.Pipeline(vs, fs, VertexStreams.None, blend, depth, CullMode.None);
        return layout.Color1 != SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID ? desc with { MaskColor1 = true } : desc;
    }

    public int Draw(in SceneHookContext ctx, RenderStage stage)
    {
        bool overlay = stage == RenderStage.BeforeViewmodels;
        var layer = overlay ? _overlay : _world;
        if (layer.Batches.Count == 0 || layer.Buffer == null || _rectBuffer == null) return 0;
        var gpu = GpuDevice.Current;
        var pass = ctx.RenderPass;
        var vs = gpu.Shader("particle.vert");
        var fs = gpu.Shader("particle.frag");
        var buffers = stackalloc SDL_GPUBuffer*[2] { layer.Buffer.Handle, _rectBuffer.Handle };
        SDL_BindGPUVertexStorageBuffers(pass, 0, buffers, 2);
        var depth = overlay ? DepthMode.None : DepthMode.ReversedTest;
        int draws = 0;
        Texture2D bound = null;
        BlendMode? boundBlend = null;
        foreach (var b in layer.Batches)
        {
            var blend = b.Additive ? BlendMode.Add : BlendMode.Premultiplied;
            if (blend != boundBlend)
            {
                SDL_BindGPUGraphicsPipeline(pass, gpu.Pipeline(Desc(ctx.Layout, vs, fs, blend, depth)));
                boundBlend = blend;
            }
            var tex = _gpuMaterials[b.Material].Texture;
            if (tex != bound)
            {
                var binding = tex.Binding;
                SDL_BindGPUFragmentSamplers(pass, 0, &binding, 1);
                bound = tex;
            }
            gpu.PushVertex(0, new VertexUniforms
            {
                ViewProj = ctx.ViewProj,
                RightFade = new Vector4(_right, overlay ? 0f : NearFade),   // (the muzzle flash stays)
                Up = new Vector4(_up, 0),
                CamPos = new Vector4(_camPos, 0),
                First = b.First,
            });
            SDL_DrawGPUPrimitives(pass, (uint)(b.Count * 6), 1, 0, 0);
            draws++;
        }
        return draws;
    }

    public void Dispose()
    {
        _world.Buffer?.Dispose();
        _overlay.Buffer?.Dispose();
        _rectBuffer?.Dispose();
        foreach (var t in _texturesByPixels.Values) t.Dispose();
        _texturesByPixels.Clear();
        _gpuMaterials.Clear();
    }
}

using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Assets;
using Rat.Core;
using Rat.Rhi;
using SDL;
using static SDL.SDL3;

namespace Rat.Graphics;

/// <summary>Array sizes compiled into the shaders (engine/content/shaders).</summary>
public static class ShaderLimits
{
    public const int MaxCascades = 3;
    public const int MaxPointLights = 16;
    public const int MaxBones = 128;
}

public sealed class RenderSettings
{
    public int MsaaSamples = 4;
    public int ShadowResolution = 2048;
    public int StaticShadowResolution = 4096;
    public bool Shadows = true;
    public bool Bloom = true;
    public bool Ssr = true;
    public float ShadowDistance = 100f;
}

/// <summary>What a render feature's draw gets (<see cref="IRenderFeature"/>): the open pass, its target layout and the
/// view.</summary>
public readonly unsafe struct SceneHookContext
{
    public readonly nint Pass;
    public readonly TargetLayout Layout;
    public readonly Camera Camera;
    public readonly Matrix4x4 ViewProj;
    public SDL_GPURenderPass* RenderPass => (SDL_GPURenderPass*)Pass;

    internal SceneHookContext(SDL_GPURenderPass* pass, TargetLayout layout, Camera camera, Matrix4x4 viewProj)
    {
        Pass = (nint)pass;
        Layout = layout;
        Camera = camera;
        ViewProj = viewProj;
    }
}

// ---------------------------------------------------------------------- uniform blocks (must match the HLSL)

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FrameUniforms   // common.hlsli FrameData
{
    public Matrix4x4 ViewProj, View, Proj, Cascade0, Cascade1, Cascade2, StaticShadow;
    public Vector4 CascadeSplits, EyePos, LightDir, LightColor, SkyColor, GroundColor;
    public fixed float EnvSh[36];
    public Vector4 FogColor, FogParams, Misc, Misc2, Misc3;
}

/// <summary>One lit draw's entry in the frame's draw table (lit.hlsl DrawData), selected by its first instance.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DrawData
{
    public Matrix4x4 Model, NormalMatrix;
    public Vector4 DrawParams;    // specular override, dissolve, alpha scale, spawn amount
    public Vector4 SpawnParams;   // base y, height, morph weight
    public Vector4 SpawnColor;
    public int HasLightmap, NumLights, ReceiveMoverShadows, LightmapIncludesSky;
    public fixed uint LightIndex[ShaderLimits.MaxPointLights];
}

[StructLayout(LayoutKind.Sequential)]
internal struct PointLightData
{
    public Vector4 PositionRadius, Color;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DepthDraw
{
    public Matrix4x4 Mvp;
    public Vector4 MorphWeight;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SkyUniforms
{
    public Matrix4x4 InvViewProj;
    public Vector4 Params;   // exposure, is hdr, yaw radians, flat span degrees
    public Vector4 Fog;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GlowVertexUniforms
{
    public Matrix4x4 Mvp, ModelView;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GlowFragmentUniforms
{
    public Vector4 Color, Scale;
}

/// <summary>
/// Forward renderer for a <see cref="RenderWorld"/> on SDL GPU (replaces the drawing half of the Python Scene class).
/// Frame: static sun shadow map (once) → mover shadow cascades (3 layers) → pass A: opaque front to back, sky, and
/// transparent when nothing reflects → pass B (only if a screen-space reflective surface is visible): reflective
/// surfaces over the grabbed scene, then transparent back to front → bloom at half resolution → viewmodels on a
/// cleared depth buffer. The last pass resolves MSAA straight into the output.
///
/// MSAA textures cannot be sampled in SDL GPU, so when SSR or bloom needs scene depth, pass A also writes linear view
/// depth into a second target, resolved into a sampleable texture at the end of the pass.
/// </summary>
public sealed unsafe class Renderer : IDisposable
{
    public readonly RenderSettings Settings = new();
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int DrawCalls { get; private set; }
    /// <summary>Per-frame bind counts (each sampler rebind costs SDL a fresh descriptor set at the next draw).</summary>
    public int SamplerBinds { get; private set; }
    public int PipelineBinds { get; private set; }
    public readonly FrameProfiler Profiler = new();

    /// <summary>When set, finished frames go here instead of the swapchain (offscreen rendering, benchmarks).
    /// Must have the swapchain's format.</summary>
    public GpuTexture Output;

    private readonly GpuDevice _gpu;
    private readonly GpuShader[] _litVs = new GpuShader[4], _depthVs = new GpuShader[4];
    private readonly GpuShader _litFs, _litFsDepthOut, _depthFs, _depthFsAlpha, _skyVs, _skyFs, _skyFsDepthOut,
        _glowVs, _glowFs, _postVs, _blurFs, _addFs;

    // Targets (recreated on resize / settings change).
    private GpuTexture _sceneColor, _sceneDepth, _linearDepthMs, _linearDepth, _grab, _bloomA, _bloomB;
    private SDL_GPUTextureFormat _sceneFormat, _linearFormat;
    private int _samples;
    private GpuTexture _cascades, _staticShadow;
    private Matrix4x4 _staticShadowMvp;
    private bool _hasStaticShadow;
    private readonly Matrix4x4[] _cascadeMvps = new Matrix4x4[ShaderLimits.MaxCascades];
    private readonly float[] _splits = new float[ShaderLimits.MaxCascades];
    private FrameUniforms _frame;
    private int _frameIndex;
    // The frame's draw and light tables (storage buffers, uploaded once before recording).
    private DrawData[] _draws = new DrawData[1024];
    private PointLightData[] _lights = new PointLightData[256];
    private GpuBuffer _drawBuffer, _lightBuffer;
    /// <summary>0, 1, 2... as long as the draw table: the lit shaders' DrawId stream (see VertexStreams.DrawId).</summary>
    private GpuBuffer _drawIds;

    private readonly List<MeshRenderer> _opaque = new(), _transparent = new(), _deferredSsr = new(), _viewmodels = new(),
        _bloomItems = new(), _casters = new();

    // Per-pass bind state (to skip redundant binds).
    private SDL_GPURenderPass* _pass;
    private TargetLayout _layout;
    private SDL_GPUGraphicsPipeline* _boundPipeline;
    private Material _boundMaterial;
    private BonePalette _boundBones;
    private uint _boundBonesSlot;
    private Texture2D _boundLightmap;
    private bool _frameUniformsPushed;
    private bool _grabBound;

    private const SDL_GPUTextureFormat NoFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID;
    private const SDL_GPUSampleCount OneSample = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1;
    private const SDL_GPUTextureFormat BloomFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM;
    private const SDL_GPULoadOp Load = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD, Clear = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR,
        DontCareLoad = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE;
    private const SDL_GPUStoreOp Store = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, DontCare = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE,
        Resolve = SDL_GPUStoreOp.SDL_GPU_STOREOP_RESOLVE, ResolveAndStore = SDL_GPUStoreOp.SDL_GPU_STOREOP_RESOLVE_AND_STORE;
    private static readonly Vector4 ClearColor = new(0.1f, 0.1f, 0.1f, 1f);
    private static readonly Vector4 FarDepth = new(1e6f);

    public Renderer()
    {
        _gpu = GpuDevice.Current ?? throw new InvalidOperationException("create the window (GPU device) first");
        string[] vsSuffix = ["", "_skinned", "_morph", "_skinned_morph"];
        for (int i = 0; i < 4; i++)
        {
            _litVs[i] = _gpu.Shader($"lit{vsSuffix[i]}.vert");
            _depthVs[i] = _gpu.Shader($"depth{vsSuffix[i]}.vert");
        }
        _litFs = _gpu.Shader("lit.frag");
        _litFsDepthOut = _gpu.Shader("lit_depth_out.frag");
        _depthFs = _gpu.Shader("depth.frag");
        _depthFsAlpha = _gpu.Shader("depth_alpha_test.frag");
        _skyVs = _gpu.Shader("sky.vert");
        _skyFs = _gpu.Shader("sky.frag");
        _skyFsDepthOut = _gpu.Shader("sky_depth_out.frag");
        _glowVs = _gpu.Shader("glow.vert");
        _glowFs = _gpu.Shader("glow.frag");
        _postVs = _gpu.Shader("post.vert");
        _blurFs = _gpu.Shader("post_blur.frag");
        _addFs = _gpu.Shader("post_add.frag");
    }

    // ------------------------------------------------------------------ targets

    /// <summary>The linear-depth target's format at <paramref name="samples"/> (none if no float format takes them).</summary>
    private SDL_GPUTextureFormat LinearFormatFor(int samples)
    {
        foreach (var f in new[] { SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32_FLOAT, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16_FLOAT })
            if (_gpu.SupportsSamples(f, samples)) return f;
        return NoFormat;
    }

    private void EnsureTargets(int w, int h, SDL_GPUTextureFormat format)
    {
        int samples = Math.Clamp(Settings.MsaaSamples, 1, _gpu.MaxSamples);
        if (w == Width && h == Height && format == _sceneFormat && samples == _samples && _sceneColor != null) return;
        ReleaseTargets();
        Width = Math.Max(1, w);
        Height = Math.Max(1, h);
        _sceneFormat = format;
        _samples = samples;
        var sc = GpuDevice.SampleCount(samples);
        var color = SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET;
        var colorSampled = SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET | SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
        // Single-sampled scene colour is blitted to the output and copied for SSR, so it must be sampleable.
        _sceneColor = GpuTexture.Create("scene color", Width, Height, format, samples > 1 ? color : colorSampled, samples: sc);
        _sceneDepth = GpuTexture.Create("scene depth", Width, Height, _gpu.DepthFormat, SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET, samples: sc);
        _grab = GpuTexture.Create("ssr grab", Width, Height, format, colorSampled);

        _linearFormat = LinearFormatFor(samples);
        if (_linearFormat == NoFormat) Log.Warn("no MSAA float target for linear depth: SSR and bloom occlusion disabled");
        if (_linearFormat != NoFormat)
        {
            _linearDepth = GpuTexture.Create("linear depth", Width, Height, _linearFormat, colorSampled);
            if (samples > 1) _linearDepthMs = GpuTexture.Create("linear depth ms", Width, Height, _linearFormat, color, samples: sc);
        }
        _bloomA = GpuTexture.Create("bloom a", Width / 2, Height / 2, BloomFormat, colorSampled);
        _bloomB = GpuTexture.Create("bloom b", Width / 2, Height / 2, BloomFormat, colorSampled);
    }

    private void ReleaseTargets()
    {
        foreach (var t in new[] { _sceneColor, _sceneDepth, _linearDepthMs, _linearDepth, _grab, _bloomA, _bloomB }) t?.Dispose();
        _sceneColor = _sceneDepth = _linearDepthMs = _linearDepth = _grab = _bloomA = _bloomB = null;
    }

    // ------------------------------------------------------------------ shadows

    private static Vector3 SunDir(RenderWorld w)
    {
        var d = w.SunDirection;
        return d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.Normalize(new Vector3(0.5f, 1f, 0.8f));
    }

    private (SDL_GPUTextureFormat, int) _fixedPrecachedFor;
    private TargetLayout ShadowLayout => new(NoFormat, NoFormat, _gpu.DepthFormat, OneSample);

    private void RenderStaticShadow(RenderWorld world)
    {
        world.StaticShadowDirty = false;
        var bounds = world.StaticBounds();
        _hasStaticShadow = bounds.IsValid && world.SunIntensity > 0f;
        if (!_hasStaticShadow) return;
        int res = Settings.StaticShadowResolution;
        if (_staticShadow == null || _staticShadow.Width != res)
        {
            _staticShadow?.Dispose();
            _staticShadow = GpuTexture.Create("static shadow", res, res, _gpu.DepthFormat,
                SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET | SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
        }
        var sun = SunDir(world);
        var center = bounds.Center;
        float radius = (bounds.Max - bounds.Min).Length() * 0.5f + 1f;
        var up = MathF.Abs(sun.Y) > 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        var view = Matrix4x4.CreateLookAt(center + sun * radius * 2f, center, up);
        _staticShadowMvp = view * MathUtil.Ortho(-radius, radius, -radius, radius, 0.01f, radius * 4f);

        var depth = GpuDevice.DepthTarget(_staticShadow, Clear, Store, 1f);
        BeginPass([], &depth, ShadowLayout);
        foreach (var item in world.Items)
            if (item.IsStatic && item.CastShadow && item.Material.CastShadow)
                DrawDepth(item, _staticShadowMvp);
        EndPass();
    }

    private void FitCascades(Camera cam, Vector3 sun)
    {
        float near = Math.Max(cam.Near, 0.01f);
        float far = Math.Max(Math.Min(cam.Far, Settings.ShadowDistance), near + 1f);
        const float lambda = 0.75f;
        int n = ShaderLimits.MaxCascades;
        for (int i = 0; i < n; i++)
        {
            float p = (i + 1) / (float)n;
            _splits[i] = lambda * near * MathF.Pow(far / near, p) + (1f - lambda) * (near + (far - near) * p);
        }
        var up = MathF.Abs(Vector3.Dot(sun, Vector3.UnitY)) > 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        var right = cam.Right;
        var camUp = Vector3.Normalize(Vector3.Cross(right, cam.Front));
        float tanHalf = MathF.Tan(MathUtil.Radians(cam.Fov) * 0.5f);
        Span<Vector3> corners = stackalloc Vector3[8];
        float prev = near;
        int res = Settings.ShadowResolution;
        for (int i = 0; i < n; i++)
        {
            float cur = _splits[i];
            int k = 0;
            for (int s = 0; s < 2; s++)
            {
                float d = s == 0 ? prev : cur;
                float h = cam.Orthographic ? cam.OrthoHeight * 0.5f : d * tanHalf, w = h * cam.Aspect;
                var c = cam.Position + cam.Front * d;
                corners[k++] = c - right * w - camUp * h;
                corners[k++] = c + right * w - camUp * h;
                corners[k++] = c + right * w + camUp * h;
                corners[k++] = c - right * w + camUp * h;
            }
            var center = Vector3.Zero;
            foreach (var c in corners) center += c;
            center /= 8f;
            var view = Matrix4x4.CreateLookAt(center + sun * Math.Max(cur * 2f, 50f), center, up);
            var mn = new Vector3(float.MaxValue);
            var mx = new Vector3(float.MinValue);
            foreach (var c in corners)
            {
                var v = Vector3.Transform(c, view);
                mn = Vector3.Min(mn, v);
                mx = Vector3.Max(mx, v);
            }
            float pad = Math.Max(1f, (mx.X - mn.X) * 0.02f);
            // Snap to texels so the cascades don't shimmer as the camera moves.
            float texel = (mx.X - mn.X + 2 * pad) / res;
            mn.X = MathF.Floor((mn.X - pad) / texel) * texel; mx.X = mn.X + texel * res;
            mn.Y = MathF.Floor((mn.Y - pad) / texel) * texel; mx.Y = mn.Y + texel * res;
            _cascadeMvps[i] = view * MathUtil.Ortho(mn.X, mx.X, mn.Y, mx.Y, Math.Max(0.01f, -mx.Z - 50f), -mn.Z + 50f);
            prev = cur;
        }
    }

    /// <summary>Mover shadows. Returns false (and draws nothing) when no mover casts into any cascade.</summary>
    private bool RenderCascades(RenderWorld world, Camera cam)
    {
        if (!Settings.Shadows || world.SunIntensity <= 0f) return false;
        _casters.Clear();
        foreach (var item in world.Items)
            // Movers only: static shadowing comes from the static shadow map (and lightmaps).
            if (!item.IsStatic && item.CastShadow && item.Layer == RenderLayer.World && item.Material.CastShadow)
                _casters.Add(item);
        if (_casters.Count == 0) return false;
        int res = Settings.ShadowResolution;
        if (_cascades == null || _cascades.Width != res)
        {
            _cascades?.Dispose();
            _cascades = GpuTexture.Create("cascades", res, res, _gpu.DepthFormat,
                SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET | SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER, layers: ShaderLimits.MaxCascades, array: true);
        }
        FitCascades(cam, SunDir(world));
        for (int i = 0; i < ShaderLimits.MaxCascades; i++)
        {
            var depth = GpuDevice.DepthTarget(_cascades, Clear, Store, 1f, layer: i);
            BeginPass([], &depth, ShadowLayout);
            var frustum = new Frustum(_cascadeMvps[i]);
            foreach (var item in _casters)
                if (frustum.Intersects(item.WorldBounds)) DrawDepth(item, _cascadeMvps[i]);
            EndPass();
        }
        return true;
    }

    /// <summary>The shadow-depth pipeline for <paramref name="item"/>'s mesh and material.</summary>
    private PipelineDesc DepthPipeline(TargetLayout layout, MeshRenderer item, bool skinned)
    {
        var streams = item.Mesh.StreamsFor(skinned);
        var mat = item.Material;
        bool alphaTest = mat.AlphaMode != AlphaModeKind.Opaque && mat.Albedo != null;
        return layout.Pipeline(_depthVs[VariantIndex(streams)], alphaTest ? _depthFsAlpha : _depthFs, streams, BlendMode.Opaque, DepthMode.ForwardWrite,
            mat.DoubleSided ? CullMode.None : CullMode.Back);
    }

    /// <summary>The lit pipeline for <paramref name="item"/> in a pass of <paramref name="layout"/>.</summary>
    private PipelineDesc LitPipeline(TargetLayout layout, MeshRenderer item, bool skinned, bool depthOut)
    {
        var streams = item.Mesh.StreamsFor(skinned);
        var mat = item.Material;
        bool transparent = mat.Transparent;
        var desc = layout.Pipeline(_litVs[VariantIndex(streams)], depthOut && !transparent ? _litFsDepthOut : _litFs, streams | VertexStreams.DrawId,
            transparent ? BlendMode.Alpha : BlendMode.Opaque, transparent ? DepthMode.ReversedTest : DepthMode.ReversedWrite,
            mat.DoubleSided ? CullMode.None : CullMode.Back);
        // Transparent surfaces in a pass with a linear-depth target must not touch it.
        if (transparent && layout.Color1 != NoFormat) desc = desc with { MaskColor1 = true };
        return desc;
    }

    /// <summary>
    /// PSO precaching (Unreal's): creates now every pipeline the items added to <paramref name="world"/> since the
    /// last call (and its new render features) can be drawn with, hidden ones included, so nothing compiles a
    /// pipeline mid-frame the first time it is seen (a weapon's first draw, the first gibs). The game instance calls
    /// it under the loading screen; each frame catches what was added since. Needs the scene's formats: before the
    /// first frame it waits. Returns how many pipelines were created.
    /// </summary>
    public int PrecachePipelines(RenderWorld world)
    {
        if (world == null) return 0;
        int before = _gpu.PipelineCount;
        // The formats the next frame's targets will have (pipelines depend on formats, not sizes).
        var sceneFormat = Output?.Format ?? _gpu.SwapchainFormat;
        int samples = Math.Clamp(Settings.MsaaSamples, 1, _gpu.MaxSamples);
        var linearFormat = LinearFormatFor(samples);
        var scene = new TargetLayout(sceneFormat, NoFormat, _gpu.DepthFormat, GpuDevice.SampleCount(samples));
        var withLinear = linearFormat != NoFormat ? scene with { Color1 = linearFormat } : scene;
        var bloomLayout = new TargetLayout(BloomFormat, NoFormat, NoFormat, OneSample);

        // The frame's own passes: the sky (with and without linear depth) and bloom's glow, blur and add.
        if ((sceneFormat, samples) != _fixedPrecachedFor)
        {
            _fixedPrecachedFor = (sceneFormat, samples);
            _gpu.Pipeline(scene.Pipeline(_skyVs, _skyFs, VertexStreams.None, BlendMode.Opaque, DepthMode.ReversedTest, CullMode.None));
            if (linearFormat != NoFormat)
                _gpu.Pipeline(withLinear.Pipeline(_skyVs, _skyFsDepthOut, VertexStreams.None, BlendMode.Opaque, DepthMode.ReversedTest, CullMode.None));
            _gpu.Pipeline(bloomLayout.Pipeline(_postVs, _blurFs, VertexStreams.None, BlendMode.Opaque, DepthMode.None, CullMode.None));
            _gpu.Pipeline(new TargetLayout(sceneFormat, NoFormat, NoFormat, GpuDevice.SampleCount(samples))
                .Pipeline(_postVs, _addFs, VertexStreams.None, BlendMode.Add, DepthMode.None, CullMode.None));
        }
        if (world.PendingPrecache.Count > 0)
        {
            foreach (var item in world.PendingPrecache)
            {
                if (item.Mesh == null || item.Material == null) continue;
                // Bones may be attached after the item is added: a skinned mesh is drawn skinned.
                bool skinned = item.Bones != null || item.Mesh.Skinned;
                if (item.Layer == RenderLayer.Viewmodel)
                {
                    _gpu.Pipeline(LitPipeline(scene, item, skinned, depthOut: false));
                    continue;
                }
                if (item.CastShadow && item.Material.CastShadow) _gpu.Pipeline(DepthPipeline(ShadowLayout, item, skinned));
                if (item.Bloom)
                    _gpu.Pipeline(bloomLayout.Pipeline(_glowVs, _glowFs, VertexStreams.Static, BlendMode.Opaque, DepthMode.None,
                        item.Material.DoubleSided ? CullMode.None : CullMode.Back));
                _gpu.Pipeline(LitPipeline(scene, item, skinned, depthOut: false));
                if (linearFormat != NoFormat)
                {
                    _gpu.Pipeline(LitPipeline(withLinear, item, skinned, depthOut: true));
                    _gpu.Pipeline(LitPipeline(withLinear, item, skinned, depthOut: false));
                }
            }
            world.PendingPrecache.Clear();
        }
        if (world.PrecachedFeatures < world.Features.Count)
        {
            var ctx = new PipelinePrecacheContext(_gpu, linearFormat != NoFormat ? [scene, withLinear] : [scene], scene);
            for (int i = world.PrecachedFeatures; i < world.Features.Count; i++) world.Features[i].Precache(ctx);
            world.PrecachedFeatures = world.Features.Count;
        }
        return _gpu.PipelineCount - before;
    }

    private void DrawDepth(MeshRenderer item, in Matrix4x4 viewProj)
    {
        var mesh = item.Mesh;
        var streams = mesh.StreamsFor(item.Bones != null);
        var mat = item.Material;
        bool alphaTest = mat.AlphaMode != AlphaModeKind.Opaque && mat.Albedo != null;
        BindPipeline(DepthPipeline(_layout, item, item.Bones != null));
        _gpu.PushVertex(0, new DepthDraw { Mvp = item.World * viewProj, MorphWeight = new Vector4(item.MorphWeight) });
        if ((streams & VertexStreams.Skin) != 0) BindBones(item.Bones, 0);
        if (alphaTest)
        {
            _gpu.PushFragment(0, new Vector4(mat.AlphaCutoff));
            var b = mat.Albedo.Binding;
            BindSamplers(0, &b, 1);
        }
        mesh.Draw(_pass, streams, owner: item.Name);
        DrawCalls++;
    }

    private static int VariantIndex(VertexStreams s) => ((s & VertexStreams.Skin) != 0 ? 1 : 0) | ((s & VertexStreams.Morph) != 0 ? 2 : 0);

    // ------------------------------------------------------------------ passes and binding

    private void BeginPass(ReadOnlySpan<SDL_GPUColorTargetInfo> colors, SDL_GPUDepthStencilTargetInfo* depth, TargetLayout layout)
    {
        _pass = _gpu.BeginPass(colors, depth);
        _layout = layout;
        _boundPipeline = null;
        _boundMaterial = null;
        _boundBones = null;
        _boundLightmap = null;
        _frameUniformsPushed = false;
    }

    private void EndPass()
    {
        SDL_EndGPURenderPass(_pass);
        _pass = null;
    }

    private void BindPipeline(in PipelineDesc desc)
    {
        var p = _gpu.Pipeline(desc);
        if (p == _boundPipeline) return;
        SDL_BindGPUGraphicsPipeline(_pass, p);
        _boundPipeline = p;
        PipelineBinds++;
    }

    private void BindSamplers(uint first, SDL_GPUTextureSamplerBinding* b, uint count)
    {
        SDL_BindGPUFragmentSamplers(_pass, first, b, count);
        SamplerBinds++;
    }

    /// <summary>Skinning palette: storage slot 0 in the depth shader, 1 in the lit shader (after the draw table).</summary>
    private void BindBones(BonePalette bones, uint slot)
    {
        if (bones == _boundBones && slot == _boundBonesSlot) return;
        var buf = bones.Buffer.Handle;
        SDL_BindGPUVertexStorageBuffers(_pass, slot, &buf, 1);
        _boundBones = bones;
        _boundBonesSlot = slot;
    }

    private void BindDrawTables()
    {
        var vs = _drawBuffer.Handle;
        SDL_BindGPUVertexStorageBuffers(_pass, 0, &vs, 1);
        var fs = stackalloc SDL_GPUBuffer*[2] { _drawBuffer.Handle, _lightBuffer.Handle };
        SDL_BindGPUFragmentStorageBuffers(_pass, 0, fs, 2);
        _boundBones = null;
    }

    /// <summary>Fills the draw table in the order the lit draws will be recorded (each item remembers its entry)
    /// and the light table with every point light, and queues both uploads.</summary>
    private void BuildDrawTables(RenderWorld world)
    {
        int count = _opaque.Count + _deferredSsr.Count + _transparent.Count + _viewmodels.Count;
        if (_draws.Length < count) Array.Resize(ref _draws, Math.Max(count, _draws.Length * 2));
        int n = 0;
        foreach (var list in (ReadOnlySpan<List<MeshRenderer>>)[_opaque, _deferredSsr, _transparent, _viewmodels])
            foreach (var item in list)
            {
                item.DrawIndex = n;
                ref var d = ref _draws[n++];
                d.Model = item.World;
                d.NormalMatrix = item.NormalMatrix;
                var spawn = item.Spawn;
                d.DrawParams = new Vector4(item.SpecularOverride, item.Dissolve, item.AlphaScale, spawn?.Amount ?? 0f);
                d.SpawnParams = new Vector4(spawn?.BaseY ?? 0f, spawn?.Height ?? 0f, item.MorphWeight, 0f);
                d.SpawnColor = new Vector4(spawn?.Color ?? Vector3.Zero, 0f);
                bool lightmapped = item.Lightmap != null && item.Mesh.HasLightmapUv;
                d.HasLightmap = d.ReceiveMoverShadows = lightmapped ? 1 : 0;
                d.LightmapIncludesSky = lightmapped && item.LightmapIncludesSky ? 1 : 0;
                d.NumLights = 0;
                if (!lightmapped)
                {
                    PickLights(world, item);
                    d.NumLights = item.LightCount;
                    for (int i = 0; i < item.LightCount; i++) d.LightIndex[i] = (uint)item.LightIndices[i];
                }
            }

        int lights = Math.Max(1, world.PointLights.Count);
        if (_lights.Length < lights) Array.Resize(ref _lights, Math.Max(lights, _lights.Length * 2));
        for (int i = 0; i < world.PointLights.Count; i++)
        {
            var l = world.PointLights[i];
            _lights[i] = new PointLightData { PositionRadius = new Vector4(l.Position, l.Radius), Color = new Vector4(l.Color * l.Intensity, 0f) };
        }

        EnsureBuffer(ref _drawBuffer, "draw table", _draws.Length * sizeof(DrawData));
        if (_drawIds == null || _drawIds.Size < _draws.Length * sizeof(uint))
        {
            _drawIds?.Dispose();
            _drawIds = GpuBuffer.Create("draw ids", SDL.SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, _draws.Length * sizeof(uint));
            var ids = new uint[_draws.Length];
            for (int i = 0; i < ids.Length; i++) ids[i] = (uint)i;
            _gpu.UploadBuffer(_drawIds, MemoryMarshal.AsBytes(ids.AsSpan()));
        }
        EnsureBuffer(ref _lightBuffer, "light table", _lights.Length * sizeof(PointLightData));
        // Cycling: frames in flight keep reading last frame's tables.
        _gpu.UploadBuffer(_drawBuffer, MemoryMarshal.AsBytes(_draws.AsSpan(0, Math.Max(1, n))), cycle: true);
        _gpu.UploadBuffer(_lightBuffer, MemoryMarshal.AsBytes(_lights.AsSpan(0, lights)), cycle: true);
    }

    private static void EnsureBuffer(ref GpuBuffer buffer, string name, int size)
    {
        if (buffer != null && buffer.Size >= size) return;
        buffer?.Dispose();
        buffer = GpuBuffer.Create(name, SDL.SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, size);
    }

    /// <summary>A non-lit draw overwrote uniform slots and sampler bindings the lit shaders rely on.</summary>
    private void InvalidateLitState()
    {
        _boundMaterial = null;
        _boundLightmap = null;
        _frameUniformsPushed = false;
    }

    // ------------------------------------------------------------------ frame data

    private void FillFrame(RenderWorld world, Camera cam, Matrix4x4 view, Matrix4x4 proj, bool hasCascades, bool grab)
    {
        var f = new FrameUniforms
        {
            ViewProj = view * proj, View = view, Proj = proj,
            Cascade0 = _cascadeMvps[0], Cascade1 = _cascadeMvps[1], Cascade2 = _cascadeMvps[2],
            StaticShadow = _staticShadowMvp,
            CascadeSplits = new Vector4(_splits[0], _splits[1], _splits[2], 0f),
            EyePos = new Vector4(cam.Position, world.Time),
            LightDir = new Vector4(SunDir(world), world.SunIntensity),
            LightColor = new Vector4(world.SunColor, hasCascades ? 1f : 0f),
            SkyColor = new Vector4(world.SkyColor * world.AmbientIntensity, world.UseEnvironmentSh && world.EnvironmentSh != null ? 1f : 0f),
            GroundColor = new Vector4(world.GroundColor * world.AmbientIntensity, MathUtil.Radians(world.SkyYawDegrees)),
            FogColor = world.Fog != null ? new Vector4(world.Fog.Color, 1f) : Vector4.Zero,
            FogParams = world.Fog != null ? new Vector4(world.Fog.Start, world.Fog.End, world.Fog.MaxDensity, 0f) : Vector4.Zero,
            Misc = new Vector4(cam.Near, cam.Far, 1f / Settings.StaticShadowResolution, _hasStaticShadow ? 1f : 0f),
            Misc2 = new Vector4(world.SkyExposure, world.Sky != null ? 1f : 0f, world.SkyIsHdr ? 1f : 0f, grab ? 1f : 0f),
            Misc3 = new Vector4(_frameIndex % 64, 1f / Width, 1f / Height, 1f / Settings.ShadowResolution),
        };
        if (world.EnvironmentSh != null)
            for (int i = 0; i < 9 && i < world.EnvironmentSh.Length; i++)
            {
                var c = world.EnvironmentSh[i] * world.AmbientIntensity;
                f.EnvSh[i * 4] = c.X; f.EnvSh[i * 4 + 1] = c.Y; f.EnvSh[i * 4 + 2] = c.Z;
            }
        _frame = f;
        _grabBound = grab;
        _frameUniformsPushed = false;
    }

    /// <summary>Lit texture slots 7-11: shadows, reflection environment, the SSR grab.</summary>
    private void BindGlobalTextures(RenderWorld world)
    {
        var g = stackalloc SDL_GPUTextureSamplerBinding[5];
        var staticShadow = _hasStaticShadow && _staticShadow != null ? _staticShadow : _gpu.DepthOne;
        g[0] = new SDL_GPUTextureSamplerBinding { texture = staticShadow.Handle, sampler = _gpu.ShadowCompare };
        g[1] = world.Sky != null ? world.Sky.Binding : new SDL_GPUTextureSamplerBinding { texture = _gpu.Black.Handle, sampler = _gpu.LinearRepeat };
        g[2] = new SDL_GPUTextureSamplerBinding { texture = (_grabBound ? _grab : _gpu.Black).Handle, sampler = _gpu.LinearClamp };
        g[3] = new SDL_GPUTextureSamplerBinding { texture = (_grabBound && _linearDepth != null ? _linearDepth : _gpu.Black).Handle, sampler = _gpu.PointClamp };
        g[4] = new SDL_GPUTextureSamplerBinding { texture = (_cascades ?? _gpu.DepthOneArray).Handle, sampler = _gpu.ShadowCompare };
        BindSamplers(7, g, 5);
    }

    /// <summary>Up to MaxPointLights lights whose range touches the item, nearest first; cached until it moves.</summary>
    private static void PickLights(RenderWorld world, MeshRenderer item)
    {
        var b = item.WorldBounds;
        var c = b.Center;
        if (item.LightIndices != null && (item.IsStatic || Vector3.DistanceSquared(c, item.LightPickPosition) < 0.25f)) return;
        item.LightPickPosition = c;
        item.LightIndices ??= new int[ShaderLimits.MaxPointLights];
        Span<(float d, int i)> found = stackalloc (float, int)[Math.Min(world.PointLights.Count, 256)];
        int n = 0;
        for (int i = 0; i < world.PointLights.Count && n < found.Length; i++)
        {
            var l = world.PointLights[i];
            var closest = Vector3.Clamp(l.Position, b.Min, b.Max);
            float d2 = Vector3.DistanceSquared(closest, l.Position);
            if (d2 <= l.Radius * l.Radius) found[n++] = (Vector3.DistanceSquared(c, l.Position), i);
        }
        found[..n].Sort((x, y) => x.d.CompareTo(y.d));
        item.LightCount = Math.Min(n, ShaderLimits.MaxPointLights);
        for (int i = 0; i < item.LightCount; i++) item.LightIndices[i] = found[i].i;
    }

    private void DrawLit(RenderWorld world, MeshRenderer item, bool depthOut)
    {
        var mesh = item.Mesh;
        var mat = item.Material;
        var streams = mesh.StreamsFor(item.Bones != null) | VertexStreams.DrawId;
        bool transparent = mat.Transparent;
        BindPipeline(LitPipeline(_layout, item, item.Bones != null, depthOut));

        if (!_frameUniformsPushed)
        {
            _gpu.PushVertex(0, _frame);
            _gpu.PushFragment(0, _frame);
            _frameUniformsPushed = true;
        }
        if ((streams & VertexStreams.Skin) != 0) BindBones(item.Bones, 1);

        if (mat != _boundMaterial)
        {
            _gpu.PushFragment(1, mat.Uniforms);
            var b = stackalloc SDL_GPUTextureSamplerBinding[5];
            mat.FillBindings(new Span<SDL_GPUTextureSamplerBinding>(b, 5));
            BindSamplers(0, b, 5);
            _boundMaterial = mat;
        }

        if (item.Lightmap != null && mesh.HasLightmapUv)
        {
            if (item.Lightmap != _boundLightmap)
            {
                var lb = stackalloc SDL_GPUTextureSamplerBinding[2];
                lb[0] = item.Lightmap.Binding;
                lb[1] = item.SunLightmap?.Binding ?? new SDL_GPUTextureSamplerBinding { texture = _gpu.Black.Handle, sampler = _gpu.LinearClamp };
                BindSamplers(5, lb, 2);
                _boundLightmap = item.Lightmap;
            }
        }
        else if (_boundLightmap == null)
        {
            // Slots 5-6 still need something valid bound.
            var lb = stackalloc SDL_GPUTextureSamplerBinding[2];
            lb[0] = lb[1] = new SDL_GPUTextureSamplerBinding { texture = _gpu.Black.Handle, sampler = _gpu.LinearClamp };
            BindSamplers(5, lb, 2);
            _boundLightmap = NoLightmap;
        }
        _gpu.BindVertexBuffer(_pass, streams.Slot(VertexStreams.DrawId), _drawIds);   // SDL skips an unchanged binding
        mesh.Draw(_pass, streams, (uint)item.DrawIndex, item.Name);
        DrawCalls++;
    }

    private static readonly Texture2D NoLightmap = Texture2D.Wrap(null, null);

    private void DrawList(RenderWorld world, List<MeshRenderer> items, bool depthOut)
    {
        foreach (var item in items) DrawLit(world, item, depthOut);
    }

    // ------------------------------------------------------------------ frame

    /// <summary>Draws the world from <paramref name="cam"/> into <see cref="Output"/>, or this frame's swapchain image.
    /// Must be called between <see cref="GpuDevice.BeginFrame"/> and <see cref="GpuDevice.EndFrame"/>.</summary>
    public void Render(RenderWorld world, Camera cam)
    {
        var output = Output ?? _gpu.Swapchain;
        if (output == null || _gpu.Cmd == null) return;   // minimised
        EnsureTargets(output.Width, output.Height, output.Format);
        PrecachePipelines(world);   // anything added since the last frame, before it can be drawn
        DrawCalls = 0;
        SamplerBinds = 0;
        PipelineBinds = 0;
        _frameIndex++;
        bool msaa = _samples > 1;

        Profiler.Mark("cull+sort");
        var view = cam.View;
        var proj = cam.Projection;
        var viewProj = view * proj;
        var frustum = new Frustum(viewProj);
        _opaque.Clear(); _transparent.Clear(); _deferredSsr.Clear(); _viewmodels.Clear(); _bloomItems.Clear();
        bool ssrOn = world.Ssr && Settings.Ssr && _linearFormat != NoFormat;
        foreach (var item in world.Items)
        {
            if (!item.Visible) continue;
            if (item.Layer == RenderLayer.Viewmodel) { _viewmodels.Add(item); continue; }
            if (!frustum.Intersects(item.WorldBounds)) continue;
            if (item.Bloom) _bloomItems.Add(item);
            bool ssr = item.Material.SsrReflections && ssrOn;
            if (item.Material.Transparent) _transparent.Add(item);
            else if (ssr) _deferredSsr.Add(item);
            else _opaque.Add(item);
        }
        // Front to back (by distance to the nearest point of each box) so early-Z rejects hidden pixels before the
        // expensive lit shader runs; shader variant first, since switching pipelines costs more than a material.
        // (Sorting by material instead cut sampler rebinds 4x but saved little CPU and lost 25% GPU at 3200x2000.)
        var eyePos = cam.Position;
        foreach (var item in _opaque)
        {
            var b = item.WorldBounds;
            item.SortKey = Vector3.DistanceSquared(Vector3.Clamp(eyePos, b.Min, b.Max), eyePos);
        }
        _opaque.Sort((a, b) =>
        {
            int pa = VariantIndex(a.Mesh.StreamsFor(a.Bones != null)), pb = VariantIndex(b.Mesh.StreamsFor(b.Bones != null));
            return pa != pb ? pa.CompareTo(pb) : a.SortKey.CompareTo(b.SortKey);
        });
        if (_transparent.Count > 1)
            _transparent.Sort((a, b) => Vector3.DistanceSquared(b.WorldBounds.Center, eyePos).CompareTo(Vector3.DistanceSquared(a.WorldBounds.Center, eyePos)));

        // This frame's dynamic data (bone palettes, the draw and light tables) is uploaded ahead of it in the queue.
        Profiler.Mark("uploads");
        foreach (var item in world.Items) item.Bones?.Prepare();
        BuildDrawTables(world);
        foreach (var feature in world.Features)
            feature.Prepare(new RenderPrepareContext(_gpu, cam, viewProj, Width, Height, world.Time));
        _gpu.FlushUploads();

        Profiler.Mark("static shadow");
        if (world.StaticShadowDirty && Settings.Shadows) RenderStaticShadow(world);
        Profiler.Mark("cascades");
        bool hasCascades = RenderCascades(world, cam);

        bool ssrVisible = ssrOn && (_deferredSsr.Count > 0 || _transparent.Exists(t => t.Material.SsrReflections));
        bool bloom = Settings.Bloom && _bloomItems.Count > 0;
        var bloomRect = bloom ? BloomRect(viewProj, _bloomItems.Max(i => i.BloomRadius)) : default;
        if (bloomRect.w == 0) bloom = false;
        bool linear = (ssrVisible || bloom) && _linearFormat != NoFormat;
        bool passB = ssrVisible;
        bool vmPass = _viewmodels.Count > 0 || FeaturesDrawAt(world, RenderStage.BeforeViewmodels);
        // The last pass touching the scene resolves (or, single-sampled, the scene is blitted afterwards).
        bool lastA = !passB && !bloom && !vmPass, lastB = passB && !bloom && !vmPass, lastBloom = bloom && !vmPass;

        var sceneLayout = new TargetLayout(_sceneFormat, NoFormat, _gpu.DepthFormat, GpuDevice.SampleCount(_samples));
        var layoutA = linear ? sceneLayout with { Color1 = _linearFormat } : sceneLayout;

        // ---- pass A: opaque, sky (+ transparent when nothing reflects)
        Profiler.Mark("opaque");
        {
            var colors = stackalloc SDL_GPUColorTargetInfo[2];
            var store = !msaa ? Store : lastA ? Resolve : ssrVisible ? ResolveAndStore : Store;
            colors[0] = GpuDevice.ColorTarget(_sceneColor, Clear, store, ClearColor,
                resolve: msaa && lastA ? output : msaa && ssrVisible ? _grab : null);
            if (linear)
                colors[1] = msaa
                    ? GpuDevice.ColorTarget(_linearDepthMs, Clear, Resolve, FarDepth, resolve: _linearDepth)
                    : GpuDevice.ColorTarget(_linearDepth, Clear, Store, FarDepth);
            var depth = GpuDevice.DepthTarget(_sceneDepth, Clear, passB ? Store : DontCare, 0f);
            BeginPass(new ReadOnlySpan<SDL_GPUColorTargetInfo>(colors, linear ? 2 : 1), &depth, layoutA);
            FillFrame(world, cam, view, proj, hasCascades, grab: false);
            BindGlobalTextures(world);
            BindDrawTables();
            DrawList(world, _opaque, linear);
            Profiler.Mark("sky");
            DrawSky(world, view, cam.PerspectiveProjection, linear);
            if (!passB)
            {
                Profiler.Mark("transparent");
                DrawList(world, _transparent, linear);
                DrawFeatures(world, RenderStage.AfterTransparent, cam, viewProj);
            }
            EndPass();
        }

        // ---- pass B: reflective surfaces over the grabbed scene, then transparent
        if (passB)
        {
            Profiler.Mark("ssr");
            if (!msaa) CopyTexture(_sceneColor, _grab);
            var color = GpuDevice.ColorTarget(_sceneColor, Load, !msaa ? Store : lastB ? Resolve : Store, resolve: msaa && lastB ? output : null);
            var depth = GpuDevice.DepthTarget(_sceneDepth, Load, DontCare, 0f);
            BeginPass([color], &depth, sceneLayout);
            FillFrame(world, cam, view, proj, hasCascades, grab: true);
            BindGlobalTextures(world);
            BindDrawTables();
            DrawList(world, _deferredSsr, false);
            Profiler.Mark("transparent");
            DrawList(world, _transparent, false);
            DrawFeatures(world, RenderStage.AfterTransparent, cam, viewProj);
            EndPass();
        }

        // ---- bloom
        if (bloom)
        {
            Profiler.Mark("bloom");
            RenderBloom(world, view, viewProj, bloomRect, lastBloom ? output : null);
        }

        // ---- viewmodels: a fresh depth buffer so the gun never clips into walls; muzzle flashes go first.
        if (vmPass)
        {
            Profiler.Mark("viewmodels");
            var color = GpuDevice.ColorTarget(_sceneColor, Load, msaa ? Resolve : Store, resolve: msaa ? output : null);
            var depth = GpuDevice.DepthTarget(_sceneDepth, Clear, DontCare, 0f);
            BeginPass([color], &depth, sceneLayout);
            float fov = world.ViewmodelFov ?? cam.Fov;
            var vmProj = MathUtil.Perspective(MathUtil.Radians(fov), cam.Aspect, 0.01f, 50f);
            // No mover shadows on the gun: your own body sits right behind it (the map's static shadows still apply).
            FillFrame(world, cam, view, vmProj, hasCascades: false, grab: false);
            BindGlobalTextures(world);
            BindDrawTables();
            DrawFeatures(world, RenderStage.BeforeViewmodels, cam, view * vmProj);
            DrawList(world, _viewmodels, false);
            EndPass();
        }

        if (!msaa)
        {
            Profiler.Mark("blit");
            Blit(_sceneColor, output);
        }
    }

    private static bool FeaturesDrawAt(RenderWorld world, RenderStage stage)
    {
        foreach (var f in world.Features)
            if ((f.Stages & stage) != 0) return true;
        return false;
    }

    /// <summary>Runs the features drawing at <paramref name="stage"/> in the open pass, then restores the state the lit
    /// draws rely on (features bind their own pipelines, uniforms, storage buffers and samplers).</summary>
    private void DrawFeatures(RenderWorld world, RenderStage stage, Camera cam, Matrix4x4 viewProj)
    {
        bool any = false;
        foreach (var f in world.Features)
        {
            if ((f.Stages & stage) == 0) continue;
            DrawCalls += f.Draw(new SceneHookContext(_pass, _layout, cam, viewProj), stage);
            any = true;
        }
        if (!any) return;
        _boundPipeline = null;
        Mesh.ForgetBoundBuffers();
        InvalidateLitState();
        BindGlobalTextures(world);
        BindDrawTables();
    }

    private void CopyTexture(GpuTexture src, GpuTexture dst)
    {
        var copy = SDL_BeginGPUCopyPass(_gpu.Cmd);
        var s = new SDL_GPUTextureLocation { texture = src.Handle };
        var d = new SDL_GPUTextureLocation { texture = dst.Handle };
        SDL_CopyGPUTextureToTexture(copy, &s, &d, (uint)src.Width, (uint)src.Height, 1, false);
        SDL_EndGPUCopyPass(copy);
    }

    private void Blit(GpuTexture src, GpuTexture dst)
    {
        var info = new SDL_GPUBlitInfo
        {
            source = new SDL_GPUBlitRegion { texture = src.Handle, w = (uint)src.Width, h = (uint)src.Height },
            destination = new SDL_GPUBlitRegion { texture = dst.Handle, w = (uint)dst.Width, h = (uint)dst.Height },
            load_op = DontCareLoad,
            filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST,
        };
        SDL_BlitGPUTexture(_gpu.Cmd, &info);
    }

    private void DrawSky(RenderWorld world, Matrix4x4 view, Matrix4x4 proj, bool depthOut)
    {
        if (world.Sky == null) return;
        // Full-screen triangle at the far plane (depth 0): GREATER_OR_EQUAL passes only where nothing was drawn.
        BindPipeline(_layout.Pipeline(_skyVs, depthOut ? _skyFsDepthOut : _skyFs, VertexStreams.None, BlendMode.Opaque,
            DepthMode.ReversedTest, CullMode.None));
        var skyView = view;
        skyView.Translation = Vector3.Zero;
        Matrix4x4.Invert(skyView * proj, out var inv);
        _gpu.PushFragment(0, new SkyUniforms
        {
            InvViewProj = inv,
            Params = new Vector4(world.SkyExposure, world.SkyIsHdr ? 1f : 0f, MathUtil.Radians(world.SkyYawDegrees), world.SkyFlatSpan ?? 0f),
            Fog = world.Fog != null ? new Vector4(world.Fog.Color, world.Fog.SkyDensity) : Vector4.Zero,
        });
        var b = world.Sky.Binding;
        BindSamplers(0, &b, 1);
        SDL_DrawGPUPrimitives(_pass, 3, 1, 0, 0);
        InvalidateLitState();
        DrawCalls++;
    }

    // ------------------------------------------------------------------ bloom

    /// <summary>Screen rectangle (full-res pixels, top-left origin) the glow can reach: the bloom items' projected
    /// boxes plus the blur reach. The whole screen if a box straddles the camera; w = 0 if off screen.</summary>
    private (int x, int y, int w, int h) BloomRect(Matrix4x4 viewProj, float radius)
    {
        // Blur reach: 2 passes x 4 taps x (radius * 1.5) half-res texels, in full-res pixels, plus slack.
        float margin = 2f * 4f * radius * 1.5f * 2f + 8f;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var item in _bloomItems)
        {
            var b = item.WorldBounds;
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3((i & 1) != 0 ? b.Max.X : b.Min.X, (i & 2) != 0 ? b.Max.Y : b.Min.Y, (i & 4) != 0 ? b.Max.Z : b.Min.Z);
                var clip = Vector4.Transform(new Vector4(c, 1f), viewProj);
                if (clip.W <= 0.01f) return (0, 0, Width, Height);
                float sx = (clip.X / clip.W * 0.5f + 0.5f) * Width, sy = (0.5f - clip.Y / clip.W * 0.5f) * Height;
                x0 = MathF.Min(x0, sx); y0 = MathF.Min(y0, sy); x1 = MathF.Max(x1, sx); y1 = MathF.Max(y1, sy);
            }
        }
        int ix0 = Math.Clamp((int)(x0 - margin), 0, Width), iy0 = Math.Clamp((int)(y0 - margin), 0, Height);
        int ix1 = Math.Clamp((int)(x1 + margin) + 1, 0, Width), iy1 = Math.Clamp((int)(y1 + margin) + 1, 0, Height);
        if (ix1 <= ix0 || iy1 <= iy0) return (0, 0, 0, 0);
        return (ix0, iy0, ix1 - ix0, iy1 - iy0);
    }

    private void RenderBloom(RenderWorld world, Matrix4x4 view, Matrix4x4 viewProj, (int x, int y, int w, int h) rect, GpuTexture resolveTo)
    {
        float radius = _bloomItems.Max(i => i.BloomRadius);
        var half = new SDL_Rect { x = rect.x / 2, y = rect.y / 2, w = (rect.w + 1) / 2 + 1, h = (rect.h + 1) / 2 + 1 };
        var bloomLayout = new TargetLayout(BloomFormat, NoFormat, NoFormat, OneSample);
        var black = new Vector4(0f, 0f, 0f, 1f);

        // Glow layer: hidden parts rejected against the scene's linear depth in the shader.
        BeginPass([GpuDevice.ColorTarget(_bloomA, Clear, Store, black)], null, bloomLayout);
        GpuDevice.SetScissor(_pass, half.x, half.y, half.w, half.h, _bloomA.Width, _bloomA.Height);
        var scene = new SDL_GPUTextureSamplerBinding { texture = (_linearDepth ?? _gpu.Black).Handle, sampler = _gpu.PointClamp };
        var scale = new Vector4(Width / (float)_bloomA.Width, Height / (float)_bloomA.Height, 0f, 0f);
        var tex = stackalloc SDL_GPUTextureSamplerBinding[2];
        foreach (var item in _bloomItems)
        {
            var mat = item.Material;
            BindPipeline(bloomLayout.Pipeline(_glowVs, _glowFs, VertexStreams.Static, BlendMode.Opaque, DepthMode.None,
                mat.DoubleSided ? CullMode.None : CullMode.Back));
            _gpu.PushVertex(0, new GlowVertexUniforms { Mvp = item.World * viewProj, ModelView = item.World * view });
            var c = mat.BaseColor;
            _gpu.PushFragment(0, new GlowFragmentUniforms { Color = new Vector4(c.X, c.Y, c.Z, 1f) * (item.BloomIntensity * world.BloomIntensity), Scale = scale });
            tex[0] = mat.Albedo?.Binding ?? new SDL_GPUTextureSamplerBinding { texture = _gpu.White.Handle, sampler = _gpu.LinearRepeat };
            tex[1] = scene;
            BindSamplers(0, tex, 2);
            item.Mesh.Draw(_pass, VertexStreams.Static, owner: item.Name);
            DrawCalls++;
        }
        EndPass();

        for (int pass = 0; pass < 2; pass++)
        {
            Blur(_bloomA, _bloomB, new Vector2(radius * 1.5f / _bloomA.Width, 0f), half, bloomLayout);
            Blur(_bloomB, _bloomA, new Vector2(0f, radius * 1.5f / _bloomA.Height), half, bloomLayout);
        }

        // Add onto the scene, inside the rectangle the glow can reach.
        bool msaa = _samples > 1;
        var store = resolveTo != null ? (msaa ? Resolve : Store) : Store;
        var color = GpuDevice.ColorTarget(_sceneColor, Load, store, resolve: msaa ? resolveTo : null);
        var addLayout = new TargetLayout(_sceneFormat, NoFormat, NoFormat, GpuDevice.SampleCount(_samples));
        BeginPass([color], null, addLayout);
        GpuDevice.SetScissor(_pass, rect.x, rect.y, rect.w, rect.h, _sceneColor.Width, _sceneColor.Height);
        BindPipeline(addLayout.Pipeline(_postVs, _addFs, VertexStreams.None, BlendMode.Add, DepthMode.None, CullMode.None));
        _gpu.PushFragment(0, new Vector4(1f, 0f, 0f, 0f));
        var src = new SDL_GPUTextureSamplerBinding { texture = _bloomA.Handle, sampler = _gpu.LinearClamp };
        BindSamplers(0, &src, 1);
        SDL_DrawGPUPrimitives(_pass, 3, 1, 0, 0);
        EndPass();
    }

    private void Blur(GpuTexture src, GpuTexture dst, Vector2 step, SDL_Rect scissor, TargetLayout layout)
    {
        BeginPass([GpuDevice.ColorTarget(dst, Clear, Store, new Vector4(0f, 0f, 0f, 1f))], null, layout);
        GpuDevice.SetScissor(_pass, scissor.x, scissor.y, scissor.w, scissor.h, dst.Width, dst.Height);
        BindPipeline(layout.Pipeline(_postVs, _blurFs, VertexStreams.None, BlendMode.Opaque, DepthMode.None, CullMode.None));
        _gpu.PushFragment(0, new Vector4(step, 0f, 0f));
        var b = new SDL_GPUTextureSamplerBinding { texture = src.Handle, sampler = _gpu.LinearClamp };
        BindSamplers(0, &b, 1);
        SDL_DrawGPUPrimitives(_pass, 3, 1, 0, 0);
        EndPass();
    }

    public void Dispose()
    {
        _gpu.WaitIdle();
        ReleaseTargets();
        _cascades?.Dispose();
        _staticShadow?.Dispose();
        _drawBuffer?.Dispose();
        _drawIds?.Dispose();
        _lightBuffer?.Dispose();
    }
}

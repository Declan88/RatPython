using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Assets;
using Rat.Core;
using Rat.Graphics;
using Rat.Rhi;
using SDL;
using static SDL.SDL3;

namespace Rat.Lighting;

/// <summary>One static mesh taking part in a bake.</summary>
public sealed class BakeItem
{
    public Mesh Mesh;
    public Material Material;
    /// <summary>The mesh's triangles in world space (with lightmap UVs on receivers), for the full bake's rays.</summary>
    public MeshData Data;
    public Aabb Bounds;
    /// <summary>Atlas page it is baked into, or -1 to only cast shadows.</summary>
    public int Page = -1;
    public bool CastShadow = true;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct BakeUniforms   // lightmap_bake.hlsl BakeCB
{
    public Matrix4x4 SunViewProj;
    public fixed float FaceViewProj[6 * 16];
    public Vector4 LightColor;
    public Vector4 SunDir;     // xyz, w shadow texel
    public Vector4 PointPos;   // xyz, w radius
    public int Mode, TwoSided, PointShadows, Pad;
}

/// <summary>
/// GPU lightmap bake (lightmap_baker.py's approach): each receiver is rasterised with its lightmap UV as the screen
/// position, so every covered texel runs the fragment shader once with its world position and normal. The sun
/// (through one scene-wide shadow map) is drawn first, then each point light (through its own six-face distance map)
/// is added on top. Result per texel: rgb = all direct light, a = the sun's share (N.L x visibility). A dilation pass
/// then grows every chart into its padding so filtering never reads unbaked black.
///
/// Runs as offscreen GPU frames (one per light, so a big bake never builds one giant command buffer).
/// </summary>
public sealed unsafe class LightmapBaker : IDisposable
{
    private const SDL_GPUTextureFormat LightFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT;
    private const SDL_GPUTextureFormat CoverFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8_UNORM;
    private const SDL_GPUTextureFormat DistanceFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32_FLOAT;
    private const SDL_GPUTextureFormat NoFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID;
    private const SDL_GPUSampleCount OneSample = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1;
    private const SDL_GPULoadOp Load = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD, Clear = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR;
    private const SDL_GPUStoreOp Store = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, DontCare = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE;
    private const SDL_GPUTextureUsageFlags TargetSampled = SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET | SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;

    private readonly GpuDevice _gpu;
    private readonly GpuShader _bakeVs, _bakeFs, _depthVs, _depthFs, _depthFsAlpha, _casterVs, _casterFs, _casterFsAlpha,
        _postVs, _dilateFs, _splitFs;
    private SDL_GPURenderPass* _pass;

    public LightmapBaker()
    {
        _gpu = GpuDevice.Current;
        _bakeVs = _gpu.Shader("lightmap_bake.vert");
        _bakeFs = _gpu.Shader("lightmap_bake.frag");
        _depthVs = _gpu.Shader("depth.vert");
        _depthFs = _gpu.Shader("depth.frag");
        _depthFsAlpha = _gpu.Shader("depth_alpha_test.frag");
        _casterVs = _gpu.Shader("lightmap_caster.vert");
        _casterFs = _gpu.Shader("lightmap_caster.frag");
        _casterFsAlpha = _gpu.Shader("lightmap_caster_alpha_test.frag");
        _postVs = _gpu.Shader("lightmap_post.vert");
        _dilateFs = _gpu.Shader("lightmap_post_dilate.frag");
        _splitFs = _gpu.Shader("lightmap_post_split.frag");
    }

    public sealed class Result
    {
        /// <summary>Per page: baked direct light (R11G11B10F where supported) and the sun's share of it, N.L x
        /// visibility (R8).</summary>
        public Texture2D[] Pages, SunPages;
        public double Seconds;
    }

    /// <summary>A bake in progress (<see cref="Begin"/>): its pages, and the lights still to draw into them. The
    /// editor steps it a light at a time between frames; <see cref="Bake"/> runs it straight through.</summary>
    public sealed class Job : IDisposable
    {
        internal IReadOnlyList<BakeItem> Items;
        internal int[] PageHeights;
        internal LightmapSettings Settings;
        internal GpuTexture[,] Light, Cover;
        internal GpuTexture Distance, DistanceDepth;
        internal List<BakeItem> Receivers, Casters;
        internal Vector3 SunDirection, SunColor;
        internal float SunIntensity;
        internal List<PointLight> Lights;
        internal int Next = -1;   // -1: the sun is next; then each light
        internal int LightsBaked;
        internal Stopwatch Clock = Stopwatch.StartNew();

        /// <summary>Lights to draw (the sun and each point light) and how many are drawn.</summary>
        public int Steps => 1 + Lights.Count;
        public int StepsDone => Next + 1;
        public bool DirectDone => Next >= Lights.Count;

        public void Dispose()
        {
            if (Light != null)
                foreach (var t in Light) t?.Dispose();
            if (Cover != null)
                foreach (var t in Cover) t?.Dispose();
            Distance?.Dispose();
            DistanceDepth?.Dispose();
            Light = Cover = null;
            Distance = DistanceDepth = null;
        }
    }

    /// <summary>Bakes the lot at once: direct light, bounced light and sky (a full bake), dilation.</summary>
    public Result Bake(IReadOnlyList<BakeItem> items, int[] pageHeights, RenderWorld world, LightmapSettings s)
    {
        var job = Begin(items, pageHeights, world, s);
        while (!StepDirect(job)) LoadingPump.Pulse();
        LoadingPump.Pulse();
        if (s.Bounces > 0)
        {
            var pages = DownloadLight(job);
            LightmapGi.Add(items, pages, s.PageSize, pageHeights, world, s);
            UploadLight(job, pages);
        }
        return Finish(job);
    }

    /// <summary>Starts a bake: its pages made and cleared, the lights to draw taken from <paramref name="world"/> as
    /// they are now.</summary>
    public Job Begin(IReadOnlyList<BakeItem> items, int[] pageHeights, RenderWorld world, LightmapSettings s)
    {
        int size = s.PageSize, pageCount = pageHeights.Length;
        var job = new Job
        {
            Items = items, PageHeights = pageHeights, Settings = s,
            Light = new GpuTexture[2, pageCount], Cover = new GpuTexture[2, pageCount],
            Receivers = items.Where(i => i.Page >= 0).ToList(),
            Casters = items.Where(i => i.CastShadow && i.Material.CastShadow && i.Material.AlphaMode != AlphaModeKind.Blend).ToList(),
            SunDirection = world.SunDirection, SunColor = world.SunColor, SunIntensity = world.SunIntensity,
            Lights = world.PointLights.Where(l => l.Intensity > 0f && l.Radius > 0f).ToList(),
        };
        // Light + coverage pages, twice over for ping-pong dilation.
        for (int k = 0; k < 2; k++)
            for (int p = 0; p < pageCount; p++)
            {
                job.Light[k, p] = GpuTexture.Create($"lightmap light {p}", size, pageHeights[p], LightFormat, TargetSampled);
                job.Cover[k, p] = GpuTexture.Create($"lightmap cover {p}", size, pageHeights[p], CoverFormat, TargetSampled);
            }
        int res = s.PointShadowResolution;
        job.Distance = GpuTexture.Create("point distance", res, res, DistanceFormat, TargetSampled, layers: 6, array: true);
        job.DistanceDepth = GpuTexture.Create("point distance depth", res, res, _gpu.DepthFormat, SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET);
        var targets = stackalloc SDL_GPUColorTargetInfo[2];
        _gpu.BeginFrame(present: false);
        for (int p = 0; p < pageCount; p++)
        {
            targets[0] = GpuDevice.ColorTarget(job.Light[0, p], Clear, Store);
            targets[1] = GpuDevice.ColorTarget(job.Cover[0, p], Clear, Store);
            SDL_EndGPURenderPass(_gpu.BeginPass(new ReadOnlySpan<SDL_GPUColorTargetInfo>(targets, 2), null));
        }
        _gpu.EndFrame();
        return job;
    }

    /// <summary>Draws the next light (the sun first, then each point light) into the pages, as one GPU frame. True
    /// once every light is in.</summary>
    public bool StepDirect(Job job)
    {
        if (job.DirectDone) return true;
        var s = job.Settings;
        var bakeLayout = new TargetLayout(LightFormat, CoverFormat, NoFormat, OneSample);
        var u = new BakeUniforms();
        if (job.Next < 0)
        {
            if (job.SunIntensity > 0f)
            {
                _gpu.BeginFrame(present: false);
                var sun = Vector3.Normalize(job.SunDirection.LengthSquared() > 0 ? job.SunDirection : Vector3.UnitY);
                (var sunMap, u.SunViewProj) = RenderSunShadow(job.Casters, sun, s.SunShadowResolution);
                u.Mode = 0;
                u.LightColor = new Vector4(job.SunColor * job.SunIntensity, 0f);
                u.SunDir = new Vector4(sun, 1f / s.SunShadowResolution);
                DrawReceivers(job.Receivers, job.Light, job.Cover, bakeLayout, ref u, sunMap, job.Distance);
                _gpu.EndFrame();
                _gpu.WaitIdle();
                sunMap.Dispose();
            }
            job.Next = 0;
            return job.DirectDone;
        }
        var l = job.Lights[job.Next++];
        var reach = new Aabb(l.Position - new Vector3(l.Radius), l.Position + new Vector3(l.Radius));
        var lit = job.Receivers.Where(r => r.Bounds.Intersects(reach)).ToList();
        if (lit.Count == 0) return job.DirectDone;
        _gpu.BeginFrame(present: false);
        var proj = MathUtil.PerspectiveForward(MathF.PI / 2f, 1f, 0.02f, l.Radius + 1f);
        for (int f = 0; f < 6; f++)
        {
            var (dir, up) = CubeFaces[f];
            var vp = Matrix4x4.CreateLookAt(l.Position, l.Position + dir, up) * proj;
            new Span<float>(&vp, 16).CopyTo(new Span<float>(u.FaceViewProj + f * 16, 16));
        }
        if (l.BakeShadows) RenderDistanceMap(job.Casters, l, reach, ref u, job.Distance, job.DistanceDepth);
        u.Mode = 1;
        u.LightColor = new Vector4(l.Color * l.Intensity, 0f);
        u.PointPos = new Vector4(l.Position, l.Radius);
        u.PointShadows = l.BakeShadows ? 1 : 0;
        DrawReceivers(lit, job.Light, job.Cover, bakeLayout, ref u, null, job.Distance);
        _gpu.EndFrame();
        job.LightsBaked++;
        return job.DirectDone;
    }

    /// <summary>The direct light so far, per page (RGBA half floats), for the bounced light to be added to on the CPU.</summary>
    public Half[][] DownloadLight(Job job)
    {
        var pages = new Half[job.PageHeights.Length][];
        for (int p = 0; p < pages.Length; p++) pages[p] = MemoryMarshal.Cast<byte, Half>(_gpu.Download(job.Light[0, p])).ToArray();
        return pages;
    }

    /// <summary>Puts pages (with bounced light added) back for <see cref="Finish"/>.</summary>
    public void UploadLight(Job job, Half[][] pages)
    {
        for (int p = 0; p < pages.Length; p++) _gpu.UploadTexture(job.Light[0, p], MemoryMarshal.AsBytes(pages[p].AsSpan()));
        _gpu.FlushUploads();
    }

    /// <summary>Grows every chart into its padding (ping-pong dilation), then splits the pages into the compact
    /// runtime pair. The job's working pages go.</summary>
    public Result Finish(Job job)
    {
        var s = job.Settings;
        int size = s.PageSize, pageCount = job.PageHeights.Length;
        var bakeLayout = new TargetLayout(LightFormat, CoverFormat, NoFormat, OneSample);
        var targets = stackalloc SDL_GPUColorTargetInfo[2];
        var bindings = stackalloc SDL_GPUTextureSamplerBinding[2];
        var light = job.Light;
        var cover = job.Cover;
        var colorFormat = _gpu.Supports(SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R11G11B10_UFLOAT, TargetSampled)
            ? SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R11G11B10_UFLOAT : LightFormat;
        var pages = new Texture2D[pageCount];
        var sunPages = new Texture2D[pageCount];
        _gpu.BeginFrame(present: false);
        for (int p = 0; p < pageCount; p++)
        {
            int src = 0;
            for (int it = 0; it < s.DilateIterations; it++, src ^= 1)
            {
                var t = targets;
                t[0] = GpuDevice.ColorTarget(light[src ^ 1, p], SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, Store);
                t[1] = GpuDevice.ColorTarget(cover[src ^ 1, p], SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, Store);
                _pass = _gpu.BeginPass(new ReadOnlySpan<SDL_GPUColorTargetInfo>(t, 2), null);
                SDL_BindGPUGraphicsPipeline(_pass, _gpu.Pipeline(bakeLayout.Pipeline(_postVs, _dilateFs, VertexStreams.None,
                    BlendMode.Opaque, DepthMode.None, CullMode.None)));
                var b = bindings;
                b[0] = new SDL_GPUTextureSamplerBinding { texture = light[src, p].Handle, sampler = _gpu.PointClamp };
                b[1] = new SDL_GPUTextureSamplerBinding { texture = cover[src, p].Handle, sampler = _gpu.PointClamp };
                SDL_BindGPUFragmentSamplers(_pass, 0, b, 2);
                SDL_DrawGPUPrimitives(_pass, 3, 1, 0, 0);
                SDL_EndGPURenderPass(_pass);
            }
            var color = GpuTexture.Create($"lightmap {p}", size, job.PageHeights[p], colorFormat, TargetSampled);
            var sunShare = GpuTexture.Create($"sun lightmap {p}", size, job.PageHeights[p], CoverFormat, TargetSampled);
            var o = targets;
            o[0] = GpuDevice.ColorTarget(color, SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, Store);
            o[1] = GpuDevice.ColorTarget(sunShare, SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, Store);
            _pass = _gpu.BeginPass(new ReadOnlySpan<SDL_GPUColorTargetInfo>(o, 2), null);
            var splitLayout = new TargetLayout(colorFormat, CoverFormat, NoFormat, OneSample);
            SDL_BindGPUGraphicsPipeline(_pass, _gpu.Pipeline(splitLayout.Pipeline(_postVs, _splitFs, VertexStreams.None,
                BlendMode.Opaque, DepthMode.None, CullMode.None)));
            var sb = new SDL_GPUTextureSamplerBinding { texture = light[src, p].Handle, sampler = _gpu.PointClamp };
            SDL_BindGPUFragmentSamplers(_pass, 0, &sb, 1);
            SDL_DrawGPUPrimitives(_pass, 3, 1, 0, 0);
            SDL_EndGPURenderPass(_pass);
            pages[p] = Texture2D.Wrap(color, _gpu.LinearClamp, owned: true);
            sunPages[p] = Texture2D.Wrap(sunShare, _gpu.LinearClamp, owned: true);
        }
        _gpu.EndFrame();
        _gpu.WaitIdle();
        job.Dispose();
        _pass = null;
        Log.Info($"[Lightmap] baked {job.Receivers.Count} pieces, sun + {job.LightsBaked} lights{(s.Bounces > 0 ? $" + sky, {s.Bounces} bounces" : "")} into {pageCount} page(s) in {job.Clock.Elapsed.TotalSeconds:F2}s");
        return new Result { Pages = pages, SunPages = sunPages, Seconds = job.Clock.Elapsed.TotalSeconds };
    }

    private void DrawReceivers(List<BakeItem> list, GpuTexture[,] light, GpuTexture[,] cover, TargetLayout layout,
        ref BakeUniforms u, GpuTexture sunMap, GpuTexture distance)
    {
        var pipeline = _gpu.Pipeline(layout.Pipeline(_bakeVs, _bakeFs, VertexStreams.Static, BlendMode.Add, DepthMode.None, CullMode.None));
        var tex = stackalloc SDL_GPUTextureSamplerBinding[2];
        tex[0] = new SDL_GPUTextureSamplerBinding { texture = (sunMap ?? _gpu.DepthOne).Handle, sampler = _gpu.ShadowCompare };
        tex[1] = new SDL_GPUTextureSamplerBinding { texture = distance.Handle, sampler = _gpu.PointClamp };
        var t = stackalloc SDL_GPUColorTargetInfo[2];
        foreach (var group in list.GroupBy(i => i.Page))
        {
            t[0] = GpuDevice.ColorTarget(light[0, group.Key], Load, Store);
            t[1] = GpuDevice.ColorTarget(cover[0, group.Key], Load, Store);
            _pass = _gpu.BeginPass(new ReadOnlySpan<SDL_GPUColorTargetInfo>(t, 2), null);
            SDL_BindGPUGraphicsPipeline(_pass, pipeline);
            SDL_BindGPUFragmentSamplers(_pass, 0, tex, 2);
            foreach (var item in group)
            {
                u.TwoSided = item.Material.DoubleSided ? 1 : 0;
                _gpu.PushFragment(0, u);
                item.Mesh.Draw(_pass, VertexStreams.Static, owner: "lightmap bake");
            }
            SDL_EndGPURenderPass(_pass);
        }
    }

    private bool AlphaTested(BakeItem c, out SDL_GPUTextureSamplerBinding albedo)
    {
        bool test = c.Material.AlphaMode == AlphaModeKind.Mask && c.Material.Albedo != null;
        albedo = test ? c.Material.Albedo.Binding : default;
        return test;
    }

    private (GpuTexture map, Matrix4x4 viewProj) RenderSunShadow(List<BakeItem> casters, Vector3 sun, int res)
    {
        var bounds = Aabb.Empty;
        foreach (var c in casters) bounds.Include(c.Bounds);
        var center = bounds.Center;
        float radius = (bounds.Max - bounds.Min).Length() * 0.5f + 1f;
        var up = MathF.Abs(sun.Y) > 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        var view = Matrix4x4.CreateLookAt(center + sun * radius * 2f, center, up);
        // Fit the ortho box to the casters as seen from the sun (tighter than the bounding sphere).
        var mn = new Vector3(float.MaxValue);
        var mx = new Vector3(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) != 0 ? bounds.Max.X : bounds.Min.X, (i & 2) != 0 ? bounds.Max.Y : bounds.Min.Y, (i & 4) != 0 ? bounds.Max.Z : bounds.Min.Z);
            var v = Vector3.Transform(corner, view);
            mn = Vector3.Min(mn, v);
            mx = Vector3.Max(mx, v);
        }
        var viewProj = view * MathUtil.Ortho(mn.X - 1, mx.X + 1, mn.Y - 1, mx.Y + 1, -mx.Z - 1, -mn.Z + 1);
        var map = GpuTexture.Create("bake sun shadow", res, res, _gpu.DepthFormat, SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET | SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
        var layout = new TargetLayout(NoFormat, NoFormat, _gpu.DepthFormat, OneSample);
        var depth = GpuDevice.DepthTarget(map, Clear, Store, 1f);
        _pass = _gpu.BeginPass([], &depth);
        foreach (var c in casters)
        {
            bool test = AlphaTested(c, out var albedo);
            SDL_BindGPUGraphicsPipeline(_pass, _gpu.Pipeline(layout.Pipeline(_depthVs, test ? _depthFsAlpha : _depthFs,
                VertexStreams.Static, BlendMode.Opaque, DepthMode.ForwardWrite, CullMode.None)));
            _gpu.PushVertex(0, new DepthDrawData { Mvp = viewProj });
            if (test)
            {
                _gpu.PushFragment(0, new Vector4(c.Material.AlphaCutoff));
                SDL_BindGPUFragmentSamplers(_pass, 0, &albedo, 1);
            }
            c.Mesh.Draw(_pass, VertexStreams.Static, owner: "lightmap bake");
        }
        SDL_EndGPURenderPass(_pass);
        return (map, viewProj);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DepthDrawData
    {
        public Matrix4x4 Mvp;
        public Vector4 MorphWeight;
    }

    private static readonly (Vector3 dir, Vector3 up)[] CubeFaces =
    [
        (Vector3.UnitX, -Vector3.UnitY), (-Vector3.UnitX, -Vector3.UnitY),
        (Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitY, -Vector3.UnitZ),
        (Vector3.UnitZ, -Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitY),
    ];

    /// <summary>Distance from the light to the nearest caster, per face of a six-layer array. Sampled in the bake
    /// through the same face matrices, so no cube-map orientation conventions are involved.</summary>
    private void RenderDistanceMap(List<BakeItem> casters, PointLight l, Aabb reach, ref BakeUniforms u, GpuTexture distance, GpuTexture depthTex)
    {
        var near = casters.Where(c => c.Bounds.Intersects(reach)).ToList();
        var layout = new TargetLayout(DistanceFormat, NoFormat, _gpu.DepthFormat, OneSample);
        for (int f = 0; f < 6; f++)
        {
            var color = GpuDevice.ColorTarget(distance, Clear, Store, new Vector4(1e6f), layer: f);
            var depth = GpuDevice.DepthTarget(depthTex, Clear, DontCare, 1f);
            _pass = _gpu.BeginPass([color], &depth);
            Matrix4x4 vp;
            fixed (float* m = u.FaceViewProj) vp = *(Matrix4x4*)(m + f * 16);
            _gpu.PushVertex(0, vp);
            foreach (var c in near)
            {
                bool test = AlphaTested(c, out var albedo);
                SDL_BindGPUGraphicsPipeline(_pass, _gpu.Pipeline(layout.Pipeline(_casterVs, test ? _casterFsAlpha : _casterFs,
                    VertexStreams.Static, BlendMode.Opaque, DepthMode.ForwardWrite, CullMode.None)));
                _gpu.PushFragment(0, new Vector4(l.Position, c.Material.AlphaCutoff));
                if (test) SDL_BindGPUFragmentSamplers(_pass, 0, &albedo, 1);
                c.Mesh.Draw(_pass, VertexStreams.Static, owner: "lightmap bake");
            }
            SDL_EndGPURenderPass(_pass);
        }
    }

    public void Dispose() { }
}

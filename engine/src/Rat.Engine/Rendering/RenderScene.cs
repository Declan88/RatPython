using Rat.Assets;
using Rat.Core;
using Rat.Graphics;
using Rat.Lighting;
using Rat.Rhi;
using GfxPointLight = Rat.Graphics.PointLight;

namespace Rat.Framework;

/// <summary>
/// What the renderer draws for one world (Unreal's FScene), as a world subsystem. Components register their
/// drawables (<see cref="MeshRenderer"/> proxies) and lights here; environment actors set the sky, fog and sun.
/// Static geometry registered with its CPU mesh data takes part in the lightmap bake (<see cref="BuildLighting"/>).
/// Not created without a GPU (tests, a future dedicated server).
/// </summary>
public partial class RenderScene : WorldSubsystem
{
    /// <summary>The drawables and environment handed to <see cref="Renderer.Render"/>.</summary>
    public RenderWorld Scene { get; } = new();

    internal sealed class StaticEntry
    {
        public MeshData Data;
        public float LightmapScale;
        /// <summary>Its lightmap charts laid out on the texel grid (built geometry).</summary>
        public bool GridAligned;
        /// <summary>Extra renderers when the bake split this piece across atlas pages (owned here).</summary>
        public List<MeshRenderer> Extra;
    }

    readonly Dictionary<MeshRenderer, StaticEntry> _static = new();
    readonly List<PointLightComponent> _lights = new();
    bool _lightsDirty;
    Texture2D[] _lightmaps = [], _sunLightmaps = [];

    /// <summary>Static geometry or baked lights changed since the last bake.</summary>
    public bool LightingDirty { get; private set; }
    public DirectionalLightComponent Sun { get; private set; }

    public override bool ShouldCreateForWorld(World world) => GpuDevice.Current != null;

    public static RenderScene Of(World world) => world?.GetSubsystem<RenderScene>();

    // ---------------------------------------------------------------- features

    /// <summary>This world's render feature of type <typeparamref name="T"/> (beams, particles), created and plugged
    /// into the frame on first use.</summary>
    public T Feature<T>() where T : class, IRenderFeature, new()
    {
        foreach (var f in Scene.Features)
            if (f is T t) return t;
        var created = new T();
        Scene.Features.Add(created);
        return created;
    }

    // ---------------------------------------------------------------- primitives

    public void AddPrimitive(MeshRenderer r)
    {
        Scene.Add(r);
        if (r.IsStatic && r.CastShadow) Scene.InvalidateStaticShadows();
    }

    /// <summary>Adds static geometry that can be lightmapped: <paramref name="data"/> is its world-space mesh
    /// (kept for baking); <paramref name="lightmapScale"/> 0 keeps it lit in real time.</summary>
    public void AddStaticPrimitive(MeshRenderer r, MeshData data, float lightmapScale, bool gridAligned = false)
    {
        r.IsStatic = true;
        AddPrimitive(r);
        _static[r] = new StaticEntry { Data = data, LightmapScale = lightmapScale, GridAligned = gridAligned };
        LightingDirty = true;
        _bakeVersion++;
    }

    public void RemovePrimitive(MeshRenderer r)
    {
        Scene.Remove(r);
        if (_static.Remove(r, out var e))
        {
            RemoveExtras(e);
            LightingDirty = true;
            _bakeVersion++;
        }
        if (r.IsStatic && r.CastShadow) Scene.InvalidateStaticShadows();
    }

    /// <summary>Shows or hides a drawable in the colour passes, with the extra pieces a bake split it into. It still
    /// casts shadows and still takes part in bakes.</summary>
    public void SetVisible(MeshRenderer r, bool visible)
    {
        r.Visible = visible;
        if (_static.TryGetValue(r, out var e) && e.Extra != null)
            foreach (var x in e.Extra) x.Visible = visible;
    }

    void RemoveExtras(StaticEntry e)
    {
        if (e.Extra == null) return;
        foreach (var x in e.Extra)
        {
            Scene.Remove(x);
            x.Mesh.Dispose();
        }
        e.Extra = null;
    }

    // ---------------------------------------------------------------- lights and environment

    internal void AddLight(PointLightComponent light)
    {
        _lights.Add(light);
        LightsChanged(light);
    }

    internal void RemoveLight(PointLightComponent light)
    {
        if (_lights.Remove(light)) LightsChanged(light);
    }

    internal void LightsChanged(PointLightComponent light)
    {
        _lightsDirty = true;
        if (light.Mobility != Mobility.Movable)
        {
            LightingDirty = true;
            _bakeVersion++;
        }
    }

    internal void SetSun(DirectionalLightComponent sun)
    {
        Sun = sun;
        SunChanged();
    }

    internal void ClearSun(DirectionalLightComponent sun)
    {
        if (Sun != sun) return;
        Sun = null;
        SunChanged();
    }

    internal void SunChanged()
    {
        if (Sun != null)
        {
            Scene.SunDirection = -Sun.Forward;
            Scene.SunColor = Sun.LightColor;
            Scene.SunIntensity = Sun.Intensity;
        }
        else Scene.SunIntensity = 0f;
        Scene.InvalidateStaticShadows();
        LightingDirty = true;
        _bakeVersion++;
    }

    /// <summary>Brings per-frame state up to date; call once before rendering this world.</summary>
    public void PrepareFrame()
    {
        if (_lightsDirty) SyncLights();
        var ws = World.WorldSettings;
        if (ws != null)
        {
            Scene.Ssr = ws.ScreenSpaceReflections;
            Scene.BloomIntensity = ws.BloomIntensity;
        }
        Scene.Time = (float)World.TimeSeconds;
    }

    void SyncLights()
    {
        Scene.PointLights.Clear();
        foreach (var l in _lights)
        {
            if (!l.IsVisibleInWorld) continue;
            Scene.PointLights.Add(new GfxPointLight
            {
                Position = l.WorldLocation, Color = l.LightColor, Intensity = l.Intensity, Radius = l.AttenuationRadius,
                BakeShadows = l.CastStaticShadows,
            });
        }
        _lightsDirty = false;
    }

    // ---------------------------------------------------------------- baked lighting

    public override void OnWorldBeginPlay()
    {
        var ws = World.WorldSettings;
        if (LightingDirty && (ws == null || ws.BuildLightingOnLoad)) BuildLighting();
    }

    /// <summary>The last bake was a full one (bounces and sky), not the quick preview.</summary>
    public bool FullLighting { get; private set; }

    /// <summary>How a lighting build ended.</summary>
    public enum LightingOutcome { Running, Built, Cancelled, LevelChanged, Failed }

    /// <summary>
    /// A lighting build: the sun and every static/stationary point light baked into lightmaps for all lightmappable
    /// static geometry. Pieces get an atlas UV channel and read the lightmap instead of looping over point lights.
    /// The editor steps it between frames (<see cref="StepLighting"/>): charts and bounced light on worker threads,
    /// the GPU's share a little at a time, so the view keeps drawing. What was lit before stays lit until it's done;
    /// a change to the static geometry or the baked lights on the way drops it.
    /// </summary>
    public sealed class LightingJob
    {
        /// <summary>What it's doing, for a progress bar.</summary>
        public string Stage { get; internal set; } = "Laying out lightmaps";
        /// <summary>0 to 1.</summary>
        public double Progress { get; internal set; }
        public LightingOutcome Outcome { get; internal set; }
        public string Error { get; internal set; }
        public bool Full => Settings.Bounces > 0;
        public double Seconds => Clock.Elapsed.TotalSeconds;

        internal LightmapSettings Settings;
        internal bool Sync;
        internal int Version;
        internal System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        internal List<(MeshRenderer Renderer, StaticEntry Entry)> Baked;
        internal Task<(List<AtlasEntry> Atlas, int[] Pages)> Charts;
        internal List<AtlasEntry> Atlas;
        internal int[] PageHeights;
        internal List<Mesh> Meshes = new();
        internal List<BakeItem> Items = new();
        internal LightmapBaker Baker;
        internal LightmapBaker.Job Bake;
        internal Half[][] Pages;
        internal LightmapGi.Progress Bounced;
        internal Task Bounce;
        internal CancellationTokenSource Cancel = new();
        internal int Phase;   // 0 charts, 1 meshes, 2 direct light, 3 bounced light, 4 finish
    }

    /// <summary>The lighting build under way, if any.</summary>
    public LightingJob Lighting { get; private set; }

    // Bumped whenever what a bake depends on changes (static pieces, baked lights, the sun): a build started before
    // stops.
    int _bakeVersion;

    /// <summary>Bakes the lighting here and now (game worlds when play begins, the editor's quick preview).</summary>
    public void BuildLighting(LightmapSettings settings = null)
    {
        CancelLighting();
        var job = Start(settings, sync: true);
        while (Lighting == job) StepLighting(double.MaxValue);
        if (job.Outcome == LightingOutcome.Failed) throw new InvalidOperationException(job.Error);
    }

    /// <summary>Starts a lighting build to be stepped between frames (<see cref="StepLighting"/>); one already going stops.</summary>
    public LightingJob StartLighting(LightmapSettings settings = null)
    {
        CancelLighting();
        return Start(settings, sync: false);
    }

    LightingJob Start(LightmapSettings settings, bool sync)
    {
        if (settings == null)
        {
            settings = new LightmapSettings();
            if (World.WorldSettings is { } ws) settings.TexelsPerMeter = ws.LightmapTexelsPerMeter;
        }
        if (_lightsDirty) SyncLights();
        var job = new LightingJob
        {
            Settings = settings, Sync = sync, Version = _bakeVersion,
            Baked = _static.Where(kv => kv.Value.LightmapScale > 0f && kv.Value.Data != null).Select(kv => (kv.Key, kv.Value)).ToList(),
        };
        Lighting = job;
        return job;
    }

    /// <summary>Stops the lighting build under way (what was lit stays lit).</summary>
    public void CancelLighting() => Drop(LightingOutcome.Cancelled);

    /// <summary>Takes the lighting build on for about <paramref name="budgetSeconds"/> (a frame's share). True when it
    /// ended in this call (see its <see cref="LightingJob.Outcome"/>).</summary>
    public bool StepLighting(double budgetSeconds)
    {
        var job = Lighting;
        if (job == null) return false;
        if (job.Version != _bakeVersion)
        {
            Drop(LightingOutcome.LevelChanged);
            return true;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (Lighting == job && clock.Elapsed.TotalSeconds < budgetSeconds)
                if (!Advance(job)) break;   // waiting on a worker thread
        }
        catch (Exception e)
        {
            Log.Error($"[RenderScene] lighting build failed: {e}");
            job.Error = e.Message;
            Drop(LightingOutcome.Failed);
        }
        return Lighting != job;
    }

    /// <summary>One piece of work. False while it waits on a worker thread.</summary>
    bool Advance(LightingJob job)
    {
        var s = job.Settings;
        switch (job.Phase)
        {
            case 0:   // charts, on a worker
            {
                job.Stage = "Laying out lightmaps";
                if (job.Baked.Count == 0)
                {
                    Finish(job, null);
                    return true;
                }
                var datas = job.Baked.Select(b => b.Entry.Data).ToList();
                var scales = job.Baked.Select(b => b.Entry.LightmapScale).ToList();
                var aligned = job.Baked.Select(b => b.Entry.GridAligned).ToList();
                (List<AtlasEntry>, int[]) Lay()
                {
                    var atlas = LightmapAtlas.Build(datas, s, out int[] heights, out _, scales, aligned);
                    return (atlas, heights);
                }
                if (job.Sync) (job.Atlas, job.PageHeights) = LoadingPump.Run(Lay);
                else
                {
                    job.Charts ??= Task.Run(Lay);
                    if (!job.Charts.IsCompleted) return false;
                    (job.Atlas, job.PageHeights) = job.Charts.Result;
                }
                job.Phase = 1;
                job.Progress = 0.05;
                return true;
            }
            case 1:   // the pieces with their atlas UVs, onto the GPU (not shown until the end)
            {
                job.Stage = "Laying out lightmaps";
                if (job.Meshes.Count < job.Atlas.Count)
                {
                    var entry = job.Atlas[job.Meshes.Count];
                    var src = job.Baked[entry.Source].Renderer;
                    var mesh = new Mesh(entry.Mesh);
                    job.Meshes.Add(mesh);
                    job.Items.Add(new BakeItem { Mesh = mesh, Material = src.Material, Data = entry.Mesh, Bounds = entry.Mesh.Bounds(), Page = entry.Page, CastShadow = src.CastShadow });
                    if (job.Sync) LoadingPump.Pulse();
                    job.Progress = 0.05 + 0.05 * job.Meshes.Count / job.Atlas.Count;
                    return true;
                }
                // Static pieces left out of the bake still shadow it.
                foreach (var (r, e) in _static)
                    if (e.LightmapScale <= 0f)
                        job.Items.Add(new BakeItem { Mesh = r.Mesh, Material = r.Material, Data = e.Data, Bounds = r.WorldBounds, Page = -1, CastShadow = r.CastShadow });
                job.Baker = new LightmapBaker();
                job.Bake = job.Baker.Begin(job.Items, job.PageHeights, Scene, s);
                job.Phase = 2;
                return true;
            }
            case 2:   // direct light, a light per GPU frame
            {
                job.Stage = "Direct light";
                bool done = job.Baker.StepDirect(job.Bake);
                if (job.Sync) LoadingPump.Pulse();
                job.Progress = 0.1 + (s.Bounces > 0 ? 0.1 : 0.8) * job.Bake.StepsDone / job.Bake.Steps;
                if (done) job.Phase = s.Bounces > 0 ? 3 : 4;
                return true;
            }
            case 3:   // bounced light and sky, on workers
            {
                job.Stage = "Bounced light and sky";
                if (job.Pages == null)
                {
                    job.Pages = job.Baker.DownloadLight(job.Bake);
                    var prepared = LightmapGi.Prepare(job.Items, Scene);
                    job.Bounced = new LightmapGi.Progress();
                    var pages = job.Pages;
                    var items = job.Items;
                    var heights = job.PageHeights;
                    var progress = job.Bounced;
                    var token = job.Cancel.Token;
                    void Rays() => LightmapGi.Compute(items, pages, s.PageSize, heights, prepared, s, progress, token);
                    if (job.Sync) LoadingPump.Run(() => { Rays(); return 0; });
                    else job.Bounce = Task.Run(Rays);
                }
                job.Progress = 0.2 + 0.75 * job.Bounced.Fraction;
                if (job.Bounce != null)
                {
                    if (!job.Bounce.IsCompleted) return false;
                    job.Bounce.GetAwaiter().GetResult();   // a failure throws here
                }
                job.Baker.UploadLight(job.Bake, job.Pages);
                job.Phase = 4;
                return true;
            }
            default:   // dilation, then shown
            {
                job.Stage = "Finishing";
                var result = job.Baker.Finish(job.Bake);
                job.Bake = null;
                Finish(job, result);
                return true;
            }
        }
    }

    /// <summary>Puts a finished build in: the pieces swap to their atlas meshes (split ones get extra renderers) and
    /// the lightmaps go on.</summary>
    void Finish(LightingJob job, LightmapBaker.Result result)
    {
        ReleaseLightmaps();
        FullLighting = false;
        if (result != null)
        {
            _lightmaps = result.Pages;
            _sunLightmaps = result.SunPages;
            // The first atlas piece of a source replaces its mesh in place; further pieces (split across pages)
            // become extra renderers owned by the scene.
            var replaced = new HashSet<MeshRenderer>();
            for (int i = 0; i < job.Atlas.Count; i++)
            {
                var entry = job.Atlas[i];
                var (src, e) = job.Baked[entry.Source];
                var mesh = job.Meshes[i];
                MeshRenderer target;
                if (replaced.Add(src))
                {
                    src.Mesh.Dispose();
                    src.Mesh = mesh;
                    src.World = src.World;   // bounds follow the new mesh
                    target = src;
                }
                else
                {
                    target = new MeshRenderer
                    {
                        Mesh = mesh, Material = src.Material, Name = src.Name, IsStatic = true, CastShadow = src.CastShadow,
                        Bloom = src.Bloom, BloomIntensity = src.BloomIntensity, BloomRadius = src.BloomRadius, SsrDepth = src.SsrDepth,
                        Owner = src.Owner, Visible = src.Visible,
                    };
                    (e.Extra ??= new()).Add(target);
                    Scene.Add(target);
                }
                target.Lightmap = _lightmaps[entry.Page];
                target.SunLightmap = _sunLightmaps[entry.Page];
                target.LightmapIncludesSky = job.Full;
            }
            job.Meshes.Clear();   // owned by their renderers now
            FullLighting = job.Full;
            // Game worlds never rebake: drop the CPU copies (the editor keeps them for Build Lighting).
            if (!World.IsEditorWorld)
                foreach (var (_, e) in job.Baked) e.Data = null;
            Scene.InvalidateStaticShadows();
        }
        LightingDirty = false;
        job.Outcome = LightingOutcome.Built;
        job.Progress = 1;
        job.Cancel.Dispose();
        Lighting = null;
        Log.Info($"[RenderScene] lighting built in {job.Seconds:F2}s: {job.Baked.Count} pieces, {_lightmaps.Length} page(s), {Scene.PointLights.Count} lights");
    }

    /// <summary>Ends the build under way without putting anything in (workers told to stop; what they hold is theirs).</summary>
    void Drop(LightingOutcome why)
    {
        var job = Lighting;
        if (job == null) return;
        Lighting = null;
        job.Outcome = why;
        job.Cancel.Cancel();
        foreach (var m in job.Meshes) m.Dispose();
        job.Meshes.Clear();
        job.Bake?.Dispose();
        job.Bake = null;
        if (why != LightingOutcome.Failed) Log.Info($"[RenderScene] lighting build stopped ({why}) after {job.Seconds:F2}s");
    }

    void ReleaseLightmaps()
    {
        foreach (var t in _lightmaps) t.Dispose();
        foreach (var t in _sunLightmaps) t.Dispose();
        _lightmaps = _sunLightmaps = [];
        foreach (var (r, e) in _static)
        {
            r.Lightmap = r.SunLightmap = null;
            RemoveExtras(e);
            if (e.Data == null && e.LightmapScale > 0f)
                Log.Warn($"[RenderScene] {r.Name}: no mesh data kept to rebake (game worlds bake once)");
        }
    }

    public override void Deinitialize()
    {
        CancelLighting();
        ReleaseLightmaps();
        _static.Clear();
        _lights.Clear();
        Scene.Items.Clear();
        Scene.PointLights.Clear();
        foreach (var f in Scene.Features) (f as IDisposable)?.Dispose();
        Scene.Features.Clear();
    }
}

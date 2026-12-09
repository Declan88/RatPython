using System.Numerics;
using Rat.Rhi;

namespace Rat.Graphics;

/// <summary>Points in the frame where render features draw.</summary>
[Flags]
public enum RenderStage
{
    None = 0,
    /// <summary>After transparent objects, in the scene's pass: tracers, particles, other additive effects.</summary>
    AfterTransparent = 1,
    /// <summary>Right before the viewmodel layer (its own depth buffer): first-person muzzle flashes.</summary>
    BeforeViewmodels = 2,
}

/// <summary>What a feature gets before any render pass opens: when it uploads this frame's data.</summary>
public readonly struct RenderPrepareContext
{
    public readonly GpuDevice Gpu;
    public readonly Camera Camera;
    public readonly Matrix4x4 ViewProj;
    public readonly int Width, Height;
    /// <summary>World seconds (<see cref="RenderWorld.Time"/>).</summary>
    public readonly float Time;

    internal RenderPrepareContext(GpuDevice gpu, Camera camera, Matrix4x4 viewProj, int width, int height, float time)
    {
        Gpu = gpu;
        Camera = camera;
        ViewProj = viewProj;
        Width = width;
        Height = height;
        Time = time;
    }
}

/// <summary>The target layouts a feature's pipelines can be asked for (see <see cref="IRenderFeature.Precache"/>).</summary>
public readonly struct PipelinePrecacheContext
{
    public readonly GpuDevice Gpu;
    /// <summary>Every layout of the scene's passes (with and without the linear depth target).</summary>
    public readonly IReadOnlyList<TargetLayout> SceneLayouts;
    /// <summary>The viewmodel pass's (<see cref="RenderStage.BeforeViewmodels"/>).</summary>
    public readonly TargetLayout ViewmodelLayout;

    internal PipelinePrecacheContext(GpuDevice gpu, IReadOnlyList<TargetLayout> sceneLayouts, TargetLayout viewmodelLayout)
    {
        Gpu = gpu;
        SceneLayouts = sceneLayouts;
        ViewmodelLayout = viewmodelLayout;
    }
}

/// <summary>
/// A self-contained piece of drawing plugged into the renderer through <see cref="RenderWorld.Features"/> (Unreal's
/// scene view extensions): beams (<see cref="BeamRenderer"/>), and later particles and decals. Each frame the renderer
/// calls <see cref="Prepare"/> once before its passes (uploads are only allowed outside a pass), then
/// <see cref="Draw"/> at each stage in <see cref="Stages"/>.
///
/// Draw may bind its own pipeline, uniforms, storage buffers and samplers from slot 0: the renderer restores its own
/// state afterwards. It must bind no vertex or index buffers (meshes cache theirs per pass); read data from a
/// storage buffer by SV_VertexID instead.
/// </summary>
public interface IRenderFeature
{
    /// <summary>Where this feature draws this frame (read after <see cref="Prepare"/>; None skips it).</summary>
    RenderStage Stages { get; }
    void Prepare(in RenderPrepareContext ctx);
    /// <summary>Records this stage's draws into the open pass; returns how many draw calls it made.</summary>
    int Draw(in SceneHookContext ctx, RenderStage stage);
    /// <summary>Creates now the pipelines <see cref="Draw"/> can bind and any GPU data it would make on first use, so
    /// the first draw doesn't stall mid-frame (called once per world, under its loading screen; outside any pass).</summary>
    void Precache(in PipelinePrecacheContext ctx) { }
}

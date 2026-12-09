using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Graphics;
using Rat.Rhi;
using SDL;
using static SDL.SDL3;

namespace Rat.Editor;

/// <summary>
/// The ground grid in the 3D view (editor_grid.hlsl): a plane under the camera drawn in the scene's pass after
/// transparent things, depth-tested so walls and floors hide it. Its cell is the snapping grid's size; every tenth
/// line is brighter; the X and Z axes are drawn in their colours.
/// </summary>
public sealed unsafe class GridFeature : IRenderFeature
{
    [StructLayout(LayoutKind.Sequential)]
    struct VertUniforms
    {
        public Matrix4x4 ViewProj;
        public Vector4 Plane;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FragUniforms
    {
        public Vector4 Params, Eye, Minor, Major, AxisX, AxisZ;
    }

    public bool Visible = true;
    public float CellSize = 0.5f;
    public float Height;
    Vector3 _eye;
    Matrix4x4 _viewProj;

    public RenderStage Stages => Visible ? RenderStage.AfterTransparent : RenderStage.None;

    public void Prepare(in RenderPrepareContext ctx)
    {
        _eye = ctx.Camera.Position;
        _viewProj = ctx.ViewProj;
    }

    static PipelineDesc Desc(TargetLayout layout, GpuShader vs, GpuShader fs)
    {
        var desc = layout.Pipeline(vs, fs, VertexStreams.None, BlendMode.Alpha, DepthMode.ReversedTest, CullMode.None);
        return layout.Color1 != SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID ? desc with { MaskColor1 = true } : desc;
    }

    public void Precache(in PipelinePrecacheContext ctx)
    {
        var vs = ctx.Gpu.Shader("editor_grid.vert");
        var fs = ctx.Gpu.Shader("editor_grid.frag");
        foreach (var layout in ctx.SceneLayouts) ctx.Gpu.Pipeline(Desc(layout, vs, fs));
    }

    public int Draw(in SceneHookContext ctx, RenderStage stage)
    {
        var gpu = GpuDevice.Current;
        var vs = gpu.Shader("editor_grid.vert");
        var fs = gpu.Shader("editor_grid.frag");
        SDL_BindGPUGraphicsPipeline(ctx.RenderPass, gpu.Pipeline(Desc(ctx.Layout, vs, fs)));
        // The plane follows the camera, snapped to whole major cells so the lines don't swim; big enough to fade out
        // before its edge whatever the height.
        float cell = MathF.Max(0.01f, CellSize), major = cell * 10f;
        float fade = Math.Clamp(MathF.Abs(_eye.Y - Height) * 12f + 60f, 60f, 800f);
        var centre = new Vector2(MathF.Round(_eye.X / major) * major, MathF.Round(_eye.Z / major) * major);
        gpu.PushVertex(0, new VertUniforms { ViewProj = _viewProj, Plane = new Vector4(centre.X, Height, centre.Y, fade) });
        gpu.PushFragment(0, new FragUniforms
        {
            Params = new Vector4(cell, 10f, fade, 1f),
            Eye = new Vector4(_eye, 0),
            Minor = new Vector4(0.62f, 0.64f, 0.68f, 1),
            Major = new Vector4(0.78f, 0.8f, 0.84f, 1),
            AxisX = new Vector4(0.93f, 0.33f, 0.31f, 1),
            AxisZ = new Vector4(0.33f, 0.55f, 0.96f, 1),
        });
        SDL_DrawGPUPrimitives(ctx.RenderPass, 6, 1, 0, 0);
        return 1;
    }
}

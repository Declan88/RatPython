using System.Numerics;
using Rat.Core;
using Rat.Rhi;

namespace Rat.Graphics;

public enum RenderLayer { World, Viewmodel }

/// <summary>Skinning matrices for one character, shared by all of its mesh parts: a storage buffer re-uploaded at
/// most once per frame, when changed.</summary>
public sealed unsafe class BonePalette : IDisposable
{
    public readonly Matrix4x4[] Matrices = new Matrix4x4[ShaderLimits.MaxBones];
    private GpuBuffer _buffer;
    private bool _dirty = true;

    public BonePalette()
    {
        for (int i = 0; i < Matrices.Length; i++) Matrices[i] = Matrix4x4.Identity;
    }

    public void MarkDirty() => _dirty = true;

    /// <summary>Queues the upload if changed (the renderer calls this before recording a frame).</summary>
    internal void Prepare()
    {
        _buffer ??= GpuBuffer.Create("bones", SDL.SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, sizeof(Matrix4x4) * Matrices.Length);
        if (!_dirty) return;
        // Cycling: frames still in flight keep reading the previous contents.
        GpuDevice.Current.UploadBuffer(_buffer, System.Runtime.InteropServices.MemoryMarshal.AsBytes(Matrices.AsSpan()), cycle: true);
        _dirty = false;
    }

    internal GpuBuffer Buffer => _buffer;

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
    }
}

public sealed class SpawnEffect
{
    public float Amount;   // 1 → 0 over the effect
    public float BaseY;
    public float Height = 1.6f;
    public Vector3 Color = new(0.6f, 1.6f, 2.4f);
}

/// <summary>One drawable: a mesh with a material and a transform. Static items never move (their world bounds
/// are computed once); everything else recomputes bounds when <see cref="World"/> changes.</summary>
public sealed class MeshRenderer
{
    public Mesh Mesh;
    public Material Material;
    public string Name = "";
    private Matrix4x4 _world = Matrix4x4.Identity;
    private Aabb _bounds;
    private bool _boundsDirty = true;
    public bool IsStatic;
    public bool Visible = true;             // drawn in colour passes
    public bool CastShadow = true;
    public RenderLayer Layer = RenderLayer.World;
    public BonePalette Bones;               // skinned
    public float MorphWeight;
    public Texture2D Lightmap, SunLightmap;   // baked direct light, and the sun's share of it (Lighting/LightmapBaker)
    /// <summary>The lightmap already holds sky light and bounced light (a full bake): the shader adds no ambient.</summary>
    public bool LightmapIncludesSky;
    public bool Bloom;
    public float BloomIntensity = 1f, BloomRadius = 1f;
    public bool SsrDepth = true;
    public float Dissolve;
    public SpawnEffect Spawn;
    public float AlphaScale = 1f;
    public float SpecularOverride = -1f;
    /// <summary>Extra bounds margin for skinned meshes (animated limbs leave the bind-pose box).</summary>
    public float BoundsPadding;
    public object Owner;
    /// <summary>Point lights picked for this item (refreshed when it moves).</summary>
    internal int[] LightIndices;
    internal int LightCount;
    internal float SortKey;
    /// <summary>Entry in this frame's draw table.</summary>
    internal int DrawIndex;
    private Matrix4x4 _normalMatrix;
    private bool _normalDirty = true;

    /// <summary>Inverse transpose of <see cref="World"/> (normals), cached until it moves.</summary>
    internal Matrix4x4 NormalMatrix
    {
        get
        {
            if (_normalDirty)
            {
                Matrix4x4.Invert(_world, out var inv);
                _normalMatrix = Matrix4x4.Transpose(inv);
                _normalDirty = false;
            }
            return _normalMatrix;
        }
    }
    internal Vector3 LightPickPosition = new(float.NaN);

    public Matrix4x4 World
    {
        get => _world;
        set { _world = value; _boundsDirty = true; _normalDirty = true; }
    }

    public Aabb WorldBounds
    {
        get
        {
            if (_boundsDirty)
            {
                _bounds = Mesh.Bounds.Transformed(_world);
                if (BoundsPadding > 0f) { _bounds.Min -= new Vector3(BoundsPadding); _bounds.Max += new Vector3(BoundsPadding); }
                _boundsDirty = false;
            }
            return _bounds;
        }
    }
}

public struct PointLight
{
    public Vector3 Position;
    public Vector3 Color;
    public float Intensity;
    public float Radius;
    public bool BakeShadows;
}

public sealed class FogSettings
{
    public Vector3 Color;           // display space 0..1
    public float Start, End, MaxDensity = 1f, SkyDensity;
}

/// <summary>Everything a frame draws, plus the environment. The renderer is stateless about content.</summary>
public sealed class RenderWorld
{
    public readonly List<MeshRenderer> Items = new();
    public readonly List<PointLight> PointLights = new();

    public Vector3 SunDirection = new(0.5f, 1f, 0.8f);  // towards the sun (length ignored)
    public Vector3 SunColor = Vector3.One;
    public float SunIntensity = 2f;
    public Vector3 SkyColor = new(0.025f), GroundColor = new(0.025f);
    public Vector3[] EnvironmentSh;     // 9 coefficients (from the sky), used when UseEnvironmentSh
    public bool UseEnvironmentSh;
    public float AmbientIntensity = 1f;
    public FogSettings Fog;
    public Texture2D Sky;               // equirect
    public bool SkyIsHdr;
    public float SkyExposure = 1f;
    public float SkyYawDegrees;
    public float? SkyFlatSpan;
    public bool Ssr;
    public float BloomIntensity = 1f;
    public float Time;
    /// <summary>Extra drawing plugged into the frame (beams, particles): see <see cref="IRenderFeature"/>.</summary>
    public readonly List<IRenderFeature> Features = new();
    public float? ViewmodelFov;

    internal bool StaticShadowDirty = true;

    /// <summary>Items added since the renderer last compiled their pipelines (see <see cref="Renderer.PrecachePipelines"/>).</summary>
    internal readonly HashSet<MeshRenderer> PendingPrecache = new();
    /// <summary>How many of <see cref="Features"/> have had their pipelines compiled.</summary>
    internal int PrecachedFeatures;

    public void Add(MeshRenderer r)
    {
        Items.Add(r);
        PendingPrecache.Add(r);
    }

    public void Remove(MeshRenderer r)
    {
        Items.Remove(r);
        PendingPrecache.Remove(r);
    }

    /// <summary>Call after adding/removing static geometry or moving the sun.</summary>
    public void InvalidateStaticShadows() => StaticShadowDirty = true;

    public Aabb StaticBounds()
    {
        var b = Aabb.Empty;
        foreach (var i in Items)
            if (i.IsStatic) b.Include(i.WorldBounds);
        return b;
    }
}

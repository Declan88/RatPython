using System.Numerics;
using System.Runtime.InteropServices;
using Rat.Assets;
using Rat.Core;
using Rat.Rhi;
using SDL;
using static SDL.SDL3;

namespace Rat.Graphics;

/// <summary>GPU geometry: the interleaved static stream (<see cref="StaticVertex"/>, defaults filled in for missing
/// data) and 32-bit indices, sub-allocated from the shared <see cref="GeometryPool"/>; optional skinning and morph
/// streams in buffers of their own.</summary>
public sealed unsafe class Mesh : IDisposable
{
    public int IndexCount { get; }
    public int VertexCount { get; }
    public Aabb Bounds { get; }
    public bool HasLightmapUv { get; }
    public bool Skinned { get; }
    public bool HasMorph { get; }

    private GeometryPool.Chunk _chunk;
    private int _baseVertex, _firstIndex;
    private GpuBuffer _skin, _morph;

    public Mesh(MeshData data)
    {
        VertexCount = data.VertexCount;
        Bounds = data.Bounds();
        HasLightmapUv = data.Uv1 != null;
        Skinned = data.Joints != null && data.Weights != null;
        HasMorph = data.MorphPositions != null;

        var verts = new StaticVertex[VertexCount];
        for (int i = 0; i < verts.Length; i++)
        {
            ref var v = ref verts[i];
            v.Position = data.Positions[i];
            v.Normal = data.Normals != null ? data.Normals[i] : Vector3.UnitY;
            if (data.Uvs != null) v.Uv = data.Uvs[i];
            if (data.Uv1 != null) v.Uv1 = data.Uv1[i];
            v.Tangent = data.Tangents != null ? data.Tangents[i] : new Vector4(1f, 0f, 0f, 1f);
            v.Color = data.Colors != null ? PackColor(data.Colors[i]) : 0xFFFFFFFFu;
        }
        const SDL_GPUBufferUsageFlags vertex = SDL.SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX;
        // A skinned or morphing mesh gets geometry buffers of its own: the draw's base vertex offsets every vertex
        // stream, and its skin and morph streams start at its first vertex, so it must be drawn from vertex 0.
        (_chunk, _baseVertex, _firstIndex) = GeometryPool.Allocate(verts, data.Indices, dedicated: Skinned || HasMorph);
        if (Skinned)
        {
            var skin = new Vector4[VertexCount * 2];
            for (int i = 0; i < VertexCount; i++)
            {
                skin[i * 2] = data.Joints[i];
                skin[i * 2 + 1] = data.Weights[i];
            }
            _skin = GpuBuffer.Create<Vector4>("mesh skin", vertex, skin);
        }
        if (HasMorph)
        {
            var morph = new Vector3[VertexCount * 2];
            for (int i = 0; i < VertexCount; i++)
            {
                morph[i * 2] = data.MorphPositions[i];
                morph[i * 2 + 1] = data.MorphNormals != null ? data.MorphNormals[i] : Vector3.Zero;
            }
            _morph = GpuBuffer.Create<Vector3>("mesh morph", vertex, morph);
        }
        IndexCount = data.Indices.Length;
    }

    private static uint PackColor(Vector4 c)
    {
        static uint B(float f) => (uint)Math.Clamp((int)MathF.Round(f * 255f), 0, 255);
        return B(c.X) | B(c.Y) << 8 | B(c.Z) << 16 | B(c.W) << 24;
    }

    /// <summary>The streams a draw with this mesh should use (skinning only with a bone palette to drive it).</summary>
    public VertexStreams StreamsFor(bool hasBones) =>
        VertexStreams.Static | (hasBones && Skinned ? VertexStreams.Skin : 0) | (HasMorph ? VertexStreams.Morph : 0);

    // Last buffers bound in the current pass: consecutive pooled meshes share them, so most draws bind nothing.
    // Keyed on the pass serial: SDL reuses one pass pointer for every pass of a command buffer. Held as GpuBuffer
    // objects, so nothing (not even a released buffer's null handle) counts as bound until it has been.
    private static uint _boundPass = uint.MaxValue;
    private static GpuBuffer _boundVertices, _boundIndices;

    /// <summary>Forget what's bound (after something else bound its own vertex or index buffers in the pass).</summary>
    public static void ForgetBoundBuffers() => _boundVertices = _boundIndices = null;

    /// <summary>Binds what the requested streams need (skipping buffers already bound in this pass), then draws.
    /// <paramref name="firstInstance"/> selects the draw's entry in the frame's draw table. A draw whose buffers are
    /// gone or whose vertex slots aren't all filled is logged (with <paramref name="owner"/>) and skipped: on D3D12
    /// it would be an access violation inside SDL.</summary>
    public void Draw(SDL_GPURenderPass* pass, VertexStreams streams, uint firstInstance = 0, string owner = null)
    {
        var gpu = Rhi.GpuDevice.Current;
        if (Rhi.GpuDevice.PassSerial != _boundPass)
        {
            _boundPass = Rhi.GpuDevice.PassSerial;
            _boundVertices = _boundIndices = null;
        }
        string Gone(string what, GpuBuffer b) => b == null ? $"{what} missing" : b.Handle == null ? $"{what} '{b.Name}' released" : null;
        if ((_chunk == null ? "mesh disposed" : Gone("vertices", _chunk.Vertices) ?? Gone("indices", _chunk.Indices)
                ?? ((streams & VertexStreams.Skin) != 0 ? Gone("skin", _skin) : null)
                ?? ((streams & VertexStreams.Morph) != 0 ? Gone("morph", _morph) : null)) is { } gone)
        {
            gpu.ReportDrawProblem($"{owner ?? "?"}: {gone} ({VertexCount} vertices, streams {streams})");
            return;
        }
        if (_chunk.Vertices != _boundVertices)
        {
            gpu.BindVertexBuffer(pass, 0, _chunk.Vertices);
            _boundVertices = _chunk.Vertices;
        }
        if ((streams & VertexStreams.Skin) != 0) gpu.BindVertexBuffer(pass, streams.Slot(VertexStreams.Skin), _skin);
        if ((streams & VertexStreams.Morph) != 0) gpu.BindVertexBuffer(pass, streams.Slot(VertexStreams.Morph), _morph);
        if (_chunk.Indices != _boundIndices)
        {
            var ib = new SDL_GPUBufferBinding { buffer = _chunk.Indices.Handle };
            SDL_BindGPUIndexBuffer(pass, &ib, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_32BIT);
            _boundIndices = _chunk.Indices;
        }
        if (gpu.VertexSlotProblem(System.Numerics.BitOperations.PopCount((uint)streams)) is { } problem)
        {
            gpu.ReportDrawProblem($"{owner ?? "?"}: {problem} ({VertexCount} vertices, streams {streams})");
            return;
        }
        gpu.NoteDraw(owner, streams, IndexCount, _firstIndex, _baseVertex, firstInstance);
        SDL_DrawGPUIndexedPrimitives(pass, (uint)IndexCount, 1, (uint)_firstIndex, _baseVertex, firstInstance);
    }

    public void Dispose()
    {
        if (_chunk != null) GeometryPool.Release(_chunk);
        _chunk = null;
        _skin?.Dispose();
        _morph?.Dispose();
        _skin = _morph = null;
    }
}

/// <summary>
/// Big shared vertex (<see cref="StaticVertex"/>) and index buffers that meshes are carved out of. Draws from one chunk
/// need no buffer rebinding, and SDL tracks a handful of buffers per command buffer instead of two per mesh.
/// Allocation is a bump pointer; a chunk is freed when every mesh in it is gone.
/// </summary>
public static unsafe class GeometryPool
{
    public const int ChunkVertices = 1 << 20;     // 60 MB of vertices
    public const int ChunkIndices = 4 << 20;      // 16 MB of indices

    public sealed class Chunk
    {
        public GpuBuffer Vertices, Indices;
        public int VertexCapacity, IndexCapacity, UsedVertices, UsedIndices, Live;
    }

    private static readonly List<Chunk> Chunks = new();

    /// <summary>Carves space for a mesh out of a shared chunk, or (<paramref name="dedicated"/>) a chunk sized for
    /// it alone, which then always starts at vertex 0.</summary>
    public static (Chunk chunk, int baseVertex, int firstIndex) Allocate(ReadOnlySpan<StaticVertex> vertices, ReadOnlySpan<uint> indices, bool dedicated = false)
    {
        Chunk c = null;
        if (!dedicated)
            foreach (var k in Chunks)
                if (k.UsedVertices + vertices.Length <= k.VertexCapacity && k.UsedIndices + indices.Length <= k.IndexCapacity) { c = k; break; }
        if (c == null)
        {
            int vc = dedicated ? Math.Max(1, vertices.Length) : Math.Max(ChunkVertices, vertices.Length);
            int ic = dedicated ? Math.Max(1, indices.Length) : Math.Max(ChunkIndices, indices.Length);
            c = new Chunk
            {
                Vertices = GpuBuffer.Create("geometry vertices", SDL.SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, vc * sizeof(StaticVertex)),
                Indices = GpuBuffer.Create("geometry indices", SDL.SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_INDEX, ic * sizeof(uint)),
                VertexCapacity = vc,
                IndexCapacity = ic,
            };
            if (!dedicated) Chunks.Add(c);
        }
        int baseVertex = c.UsedVertices, firstIndex = c.UsedIndices;
        var gpu = GpuDevice.Current;
        gpu.UploadBuffer(c.Vertices, MemoryMarshal.AsBytes(vertices), baseVertex * sizeof(StaticVertex));
        gpu.UploadBuffer(c.Indices, MemoryMarshal.AsBytes(indices), firstIndex * sizeof(uint));
        c.UsedVertices += vertices.Length;
        c.UsedIndices += indices.Length;
        c.Live++;
        return (c, baseVertex, firstIndex);
    }

    public static void Release(Chunk c)
    {
        if (--c.Live > 0) return;
        c.Vertices.Dispose();
        c.Indices.Dispose();
        Chunks.Remove(c);
    }
}

/// <summary>The lit shader's MaterialCB (engine/content/shaders/lit.hlsl).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct MaterialUniforms
{
    public Vector4 BaseColor;
    public Vector4 EmissiveColor;
    public Vector4 Params0;       // metallic, roughness, specular strength, base alpha
    public Vector4 Params1;       // alpha cutoff, normal scale, normal uv scale, normal uv2 scale
    public Vector4 NormalPan;     // pan1.xy, pan2.xy
    public Vector4 TintColor;     // rgb, w has tint
    public int HasAlbedo, HasMetallicRoughness, AlphaMode, HasNormal;
    public int ReflectionMode, HasEmissive, SelfIllum, Pad;
}

/// <summary>Everything the lit shaders need to draw a surface. Values default like the Python scene objects.</summary>
public sealed unsafe class Material : IDisposable
{
    public string Name = "";
    public Texture2D Albedo, MetallicRoughness, Normal, Emissive, TintMask;
    public Vector4 BaseColor = Vector4.One;
    public float Metallic = 0.1f, Roughness = 0.5f, SpecularStrength = 1f, BaseAlpha = 1f, NormalScale = 1f;
    public Vector3 EmissiveColor;
    public AlphaModeKind AlphaMode;
    public float AlphaCutoff = 0.5f;
    public bool DoubleSided;
    public bool SelfIllum;
    public bool CastShadow = true;
    public Vector2 NormalPan1, NormalPan2;
    public float NormalUvScale = 1f, NormalUv2Scale = 1f;
    public bool SsrReflections;
    public Vector3? Tint;

    private static int _nextId;
    /// <summary>Stable id for draw sorting.</summary>
    internal readonly int SortId = Interlocked.Increment(ref _nextId);
    private MaterialUniforms _uniforms;
    private bool _dirty = true;

    /// <summary>Call after changing any field (the uniform block is rebuilt on next use).</summary>
    public void MarkDirty() => _dirty = true;

    public ref readonly MaterialUniforms Uniforms
    {
        get
        {
            if (_dirty)
            {
                _uniforms = new MaterialUniforms
                {
                    BaseColor = BaseColor,
                    EmissiveColor = new Vector4(SelfIllum ? Vector3.Zero : EmissiveColor, 0f),
                    Params0 = new Vector4(Metallic, Roughness, SpecularStrength, BaseAlpha),
                    Params1 = new Vector4(AlphaCutoff, NormalScale, NormalUvScale, NormalUv2Scale),
                    NormalPan = new Vector4(NormalPan1, NormalPan2.X, NormalPan2.Y),
                    TintColor = new Vector4(Tint ?? Vector3.One, Tint.HasValue && TintMask != null ? 1f : 0f),
                    HasAlbedo = Albedo != null ? 1 : 0,
                    HasMetallicRoughness = MetallicRoughness != null ? 1 : 0,
                    AlphaMode = (int)AlphaMode,
                    HasNormal = Normal != null ? 1 : 0,
                    ReflectionMode = SsrReflections ? 1 : 0,
                    HasEmissive = Emissive != null && !SelfIllum ? 1 : 0,
                    SelfIllum = SelfIllum ? 1 : 0,
                };
                _dirty = false;
            }
            return ref _uniforms;
        }
    }

    /// <summary>Fills the lit shader's material texture slots 0-4.</summary>
    public void FillBindings(Span<SDL_GPUTextureSamplerBinding> b)
    {
        var d = GpuDevice.Current;
        b[0] = Albedo?.Binding ?? new SDL_GPUTextureSamplerBinding { texture = d.White.Handle, sampler = d.LinearRepeat };
        b[1] = MetallicRoughness?.Binding ?? new SDL_GPUTextureSamplerBinding { texture = d.White.Handle, sampler = d.LinearRepeat };
        b[2] = Normal?.Binding ?? new SDL_GPUTextureSamplerBinding { texture = d.FlatNormal.Handle, sampler = d.LinearRepeat };
        b[3] = Emissive?.Binding ?? new SDL_GPUTextureSamplerBinding { texture = d.White.Handle, sampler = d.LinearRepeat };
        b[4] = TintMask?.Binding ?? new SDL_GPUTextureSamplerBinding { texture = d.Black.Handle, sampler = d.LinearRepeat };
    }

    public bool Transparent => AlphaMode == AlphaModeKind.Blend;

    public Material Clone()
    {
        var m = (Material)MemberwiseClone();
        m._dirty = true;
        System.Runtime.CompilerServices.Unsafe.AsRef(in m.SortId) = Interlocked.Increment(ref _nextId);
        return m;
    }

    public static Material FromData(MaterialData d)
    {
        return new Material
        {
            Name = d.Name,
            BaseColor = d.BaseColor,
            Albedo = TextureCache.Get(d.BaseColorImage),
            MetallicRoughness = TextureCache.Get(d.MetallicRoughnessImage),
            Normal = TextureCache.Get(d.NormalImage),
            Emissive = TextureCache.Get(d.EmissiveImage),
            Metallic = d.Metallic,
            Roughness = d.Roughness,
            NormalScale = d.NormalScale,
            EmissiveColor = d.Emissive,
            AlphaMode = d.AlphaMode,
            AlphaCutoff = d.AlphaCutoff,
            DoubleSided = d.DoubleSided || d.AlphaMode != AlphaModeKind.Opaque,
        };
    }

    public void Dispose() { }
}

/// <summary>Uploads each embedded glTF image once (models sharing a file share textures).</summary>
public static class TextureCache
{
    private static readonly Dictionary<string, Texture2D> Cache = new();
    public static Action Progress;   // loading-screen pump between uploads

    public static Texture2D Get(ImageRef img)
    {
        if (img == null) return null;
        if (Cache.TryGetValue(img.Key, out var t) && t.Gpu != null) return t;
        Progress?.Invoke();
        try
        {
            t = Texture2D.FromEncoded(img.Bytes);
        }
        catch (Exception e)
        {
            Log.Warn($"texture {img.Key}: {e.Message}");
            return null;
        }
        Cache[img.Key] = t;
        return t;
    }

    public static void Clear()
    {
        foreach (var t in Cache.Values) t.Dispose();
        Cache.Clear();
    }
}

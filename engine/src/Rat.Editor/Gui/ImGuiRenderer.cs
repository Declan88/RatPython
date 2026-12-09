using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Rat.Graphics;
using Rat.Rhi;
using SDL;
using static SDL.SDL3;

namespace Rat.Editor.Gui;

/// <summary>
/// Draws Dear ImGui's draw data with the engine's GPU layer (imgui.hlsl): every list's vertices and indices in one
/// upload, then one indexed draw per command with its clip rectangle and texture. Textures are handed to ImGui as
/// ids from <see cref="Register"/>; an opaque one (the 3D viewport's picture) ignores its alpha.
/// </summary>
public sealed unsafe class ImGuiRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct VertUniforms
    {
        public Vector4 Screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FragUniforms
    {
        public Vector4 Mode;
    }

    readonly GpuDevice _gpu;
    readonly GpuShader _vs, _fs;
    readonly Dictionary<nint, (Texture2D texture, bool opaque)> _textures = new();
    nint _nextId = 1;
    GpuBuffer _vertices, _indices;
    byte[] _vertexData = new byte[64 * 1024], _indexData = new byte[16 * 1024];
    Texture2D _font;

    public int DrawCalls { get; private set; }

    public ImGuiRenderer()
    {
        _gpu = GpuDevice.Current ?? throw new InvalidOperationException("create the window (GPU device) first");
        _vs = _gpu.Shader("imgui.vert");
        _fs = _gpu.Shader("imgui.frag");
    }

    /// <summary>An id ImGui can draw <paramref name="texture"/> with (ImGui.Image).</summary>
    public nint Register(Texture2D texture, bool opaque = false)
    {
        var id = _nextId++;
        _textures[id] = (texture, opaque);
        return id;
    }

    /// <summary>Points an id at a different texture (a resized render target).</summary>
    public void Replace(nint id, Texture2D texture, bool opaque = false) => _textures[id] = (texture, opaque);

    public void Unregister(nint id) => _textures.Remove(id);

    /// <summary>Builds the font atlas texture from ImGui's fonts and gives it to them.</summary>
    public void BuildFontAtlas()
    {
        var io = ImGui.GetIO();
        io.Fonts.GetTexDataAsRGBA32(out byte* pixels, out int w, out int h, out int bpp);
        if (_font != null) Unregister(io.Fonts.TexID);
        _font?.Dispose();
        _font = Texture2D.FromRgba(w, h, new ReadOnlySpan<byte>(pixels, w * h * bpp), mipmaps: false, repeat: false);
        io.Fonts.SetTexID(Register(_font));
        io.Fonts.ClearTexData();
    }

    /// <summary>Draws this frame's ImGui output onto <paramref name="target"/>, cleared to <paramref name="clear"/>
    /// first. Call between the GPU frame's begin and end.</summary>
    public void Render(ImDrawDataPtr data, GpuTexture target, Vector4 clear)
    {
        DrawCalls = 0;
        if (target == null || _gpu.Cmd == null) return;
        int vtxBytes = data.TotalVtxCount * sizeof(ImDrawVert), idxBytes = data.TotalIdxCount * sizeof(ushort);
        if (vtxBytes == 0)
        {
            SDL_EndGPURenderPass(_gpu.BeginPass([GpuDevice.ColorTarget(target, SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, clear)], null));
            return;
        }

        // One copy of every list into a single vertex and index array.
        if (_vertexData.Length < vtxBytes) _vertexData = new byte[Math.Max(vtxBytes, _vertexData.Length * 2)];
        if (_indexData.Length < idxBytes) _indexData = new byte[Math.Max(idxBytes + 4, _indexData.Length * 2)];
        int vOff = 0, iOff = 0;
        for (int n = 0; n < data.CmdListsCount; n++)
        {
            var list = data.CmdLists[n];
            int vb = list.VtxBuffer.Size * sizeof(ImDrawVert), ib = list.IdxBuffer.Size * sizeof(ushort);
            new ReadOnlySpan<byte>((void*)list.VtxBuffer.Data, vb).CopyTo(_vertexData.AsSpan(vOff));
            new ReadOnlySpan<byte>((void*)list.IdxBuffer.Data, ib).CopyTo(_indexData.AsSpan(iOff));
            vOff += vb;
            iOff += ib;
        }
        if (_vertices == null || _vertices.Size < vtxBytes)
        {
            _vertices?.Dispose();
            _vertices = GpuBuffer.Create("imgui vertices", SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, _vertexData.Length);
        }
        if (_indices == null || _indices.Size < idxBytes)
        {
            _indices?.Dispose();
            _indices = GpuBuffer.Create("imgui indices", SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_INDEX, _indexData.Length);
        }
        _gpu.UploadBuffer(_vertices, _vertexData.AsSpan(0, vtxBytes), cycle: true);
        _gpu.UploadBuffer(_indices, _indexData.AsSpan(0, Math.Max(4, idxBytes + 3 & ~3)), cycle: true);
        _gpu.FlushUploads();

        var pass = _gpu.BeginPass([GpuDevice.ColorTarget(target, SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, clear)], null);
        var layout = new TargetLayout(target.Format, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID,
            SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1);
        SDL_BindGPUGraphicsPipeline(pass, _gpu.Pipeline(layout.Pipeline(_vs, _fs, VertexStreams.None, BlendMode.Alpha, DepthMode.None, CullMode.None)));
        var storage = _vertices.Handle;
        SDL_BindGPUVertexStorageBuffers(pass, 0, &storage, 1);
        var indexBinding = new SDL_GPUBufferBinding { buffer = _indices.Handle, offset = 0 };
        SDL_BindGPUIndexBuffer(pass, &indexBinding, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_16BIT);

        var origin = data.DisplayPos;
        nint boundTexture = -1;
        int boundMode = -1;
        int vertexBase = 0, indexBase = 0;
        for (int n = 0; n < data.CmdListsCount; n++)
        {
            var list = data.CmdLists[n];
            for (int c = 0; c < list.CmdBuffer.Size; c++)
            {
                var cmd = list.CmdBuffer[c];
                if (cmd.UserCallback != IntPtr.Zero || cmd.ElemCount == 0) continue;
                var clip = cmd.ClipRect;
                int x0 = (int)MathF.Max(0, clip.X - origin.X), y0 = (int)MathF.Max(0, clip.Y - origin.Y);
                int x1 = (int)MathF.Min(target.Width, clip.Z - origin.X), y1 = (int)MathF.Min(target.Height, clip.W - origin.Y);
                if (x1 <= x0 || y1 <= y0) continue;
                if (!_textures.TryGetValue(cmd.TextureId, out var tex) || tex.texture?.Gpu == null) continue;
                if (cmd.TextureId != boundTexture)
                {
                    var binding = tex.texture.Binding;
                    SDL_BindGPUFragmentSamplers(pass, 0, &binding, 1);
                    boundTexture = cmd.TextureId;
                }
                int mode = tex.opaque ? 1 : 0;
                if (mode != boundMode)
                {
                    _gpu.PushFragment(0, new FragUniforms { Mode = new Vector4(mode, 0, 0, 0) });
                    boundMode = mode;
                }
                GpuDevice.SetScissor(pass, x0, y0, x1 - x0, y1 - y0, target.Width, target.Height);
                _gpu.PushVertex(0, new VertUniforms { Screen = new Vector4(target.Width, target.Height, vertexBase + cmd.VtxOffset, 0) });
                SDL_DrawGPUIndexedPrimitives(pass, cmd.ElemCount, 1, (uint)(indexBase + cmd.IdxOffset), 0, 0);
                DrawCalls++;
            }
            vertexBase += list.VtxBuffer.Size;
            indexBase += list.IdxBuffer.Size;
        }
        SDL_EndGPURenderPass(pass);
    }

    public void Dispose()
    {
        _vertices?.Dispose();
        _indices?.Dispose();
        _font?.Dispose();
    }
}

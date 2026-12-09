using System.Runtime.InteropServices;
using System.Text.Json;
using Rat.Core;
using SDL;
using static SDL.SDL3;

namespace Rat.Rhi;

/// <summary>
/// The SDL GPU device (Vulkan, D3D12 or Metal: see <see cref="CreateDevice"/>) bound to the game window, plus what
/// every renderer shares: the frame's
/// command buffer and swapchain image, samplers, default textures, the shader and pipeline caches, and batched
/// uploads/readbacks. One device per process (<see cref="Current"/>).
///
/// Frame: <see cref="BeginFrame"/> (acquire command buffer + swapchain image) → record passes into <see cref="Cmd"/>
/// → <see cref="EndFrame"/> (submit; presents). Uploads go into their own command buffer, submitted before the next
/// frame's so they are visible to it.
/// </summary>
public sealed unsafe class GpuDevice : IDisposable
{
    public static GpuDevice Current { get; private set; }

    public SDL_GPUDevice* Handle { get; private set; }
    /// <summary>SDL's backend name: "vulkan", "direct3d12" or "metal".</summary>
    public string Driver { get; }
    /// <summary>The shader code this backend takes, and the bin/ file extension it is compiled to.</summary>
    public SDL_GPUShaderFormat ShaderFormat { get; }
    public string ShaderExtension { get; }
    public bool Debug { get; }
    public SDL_GPUTextureFormat SwapchainFormat { get; private set; }
    /// <summary>Best depth format for render targets that are also sampled (D32F, else D24).</summary>
    public SDL_GPUTextureFormat DepthFormat { get; }
    public bool VSync { get; private set; }
    public int MaxSamples { get; }

    public SDL_GPUSampler* LinearRepeat { get; private set; }   // materials: trilinear, anisotropic, repeat
    public SDL_GPUSampler* LinearClamp { get; private set; }
    public SDL_GPUSampler* PointClamp { get; private set; }
    public SDL_GPUSampler* ShadowCompare { get; private set; }  // LESS_OR_EQUAL, linear (2x2 PCF per tap)

    public GpuTexture White { get; private set; }
    public GpuTexture Black { get; private set; }
    public GpuTexture FlatNormal { get; private set; }
    /// <summary>1x1 depth texture cleared to 1 (an unshadowed shadow map), and its one-layer array twin.</summary>
    public GpuTexture DepthOne { get; private set; }
    public GpuTexture DepthOneArray { get; private set; }

    /// <summary>Command buffer of the frame being recorded (null outside BeginFrame/EndFrame).</summary>
    public SDL_GPUCommandBuffer* Cmd { get; private set; }
    /// <summary>This frame's swapchain image, or null when the window is minimised / the frame is offscreen.</summary>
    public GpuTexture Swapchain { get; private set; }

    private readonly SDL_Window* _window;
    private readonly Dictionary<string, GpuShader> _shaders = new();
    private readonly Dictionary<PipelineDesc, nint> _pipelines = new();
    /// <summary>Pipelines created so far (each is compiled once, on first use or when precached).</summary>
    public int PipelineCount => _pipelines.Count;
    /// <summary>Log each pipeline created from now on: after a level's precache, one is a mid-game compile (a
    /// stutter) that precaching missed.</summary>
    public bool ReportNewPipelines;

    /// <summary>Backends tried in order when none is asked for: D3D12 first on Windows (every Windows 10/11 machine
    /// has it; Vulkan needs the GPU maker's driver) with Vulkan as the fallback, Metal on macOS. Both Windows backends
    /// draw the same frames equally fast (2026-12-07 bench, PLAN.md Decisions); -vulkan picks Vulkan.</summary>
    public static string[] DefaultDrivers =>
        OperatingSystem.IsMacOS() ? ["metal"] : OperatingSystem.IsWindows() ? ["direct3d12", "vulkan"] : ["vulkan"];

    /// <summary>The backend asked for: the command line's -vulkan / -d3d12 / -metal (Steam launch options can only
    /// pass arguments on Windows), else RAT_GPU=vulkan|d3d12|metal; null for the defaults.</summary>
    public static string RequestedDriver()
    {
        foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
            if (Normalize(arg.TrimStart('-', '/')) is { } name) return name;
        return Normalize(Environment.GetEnvironmentVariable("RAT_GPU"));

        static string Normalize(string s) => s?.Trim().ToLowerInvariant() switch
        {
            "vulkan" or "vk" => "vulkan",
            "d3d12" or "dx12" or "direct3d12" => "direct3d12",
            "metal" => "metal",
            _ => null,
        };
    }

    /// <summary>
    /// Creates the GPU device, before the window: a Vulkan device needs its window made with SDL_WINDOW_VULKAN, and
    /// the others must not load the Vulkan loader. RAT_GPU=vulkan|d3d12|metal asks for one backend (falling back to
    /// the defaults if it can't start; also -vulkan / -d3d12 on the command line: <see cref="RequestedDriver"/>).
    /// Every backend's shaders are in shaders/bin (Rat.ShaderCompiler).
    /// </summary>
    public static SDL_GPUDevice* CreateDevice(bool debug)
    {
        var drivers = new List<string>(DefaultDrivers);
        if (RequestedDriver() is { } wanted)
        {
            drivers.Remove(wanted);
            drivers.Insert(0, wanted);
        }
        var errors = new List<string>();
        foreach (var name in drivers)
        {
            var props = SDL_CreateProperties();
            SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_NAME_STRING, name);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_DEBUGMODE_BOOLEAN, debug);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_SPIRV_BOOLEAN, name == "vulkan");
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_DXIL_BOOLEAN, name == "direct3d12");
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_MSL_BOOLEAN, name == "metal");
            var device = SDL_CreateGPUDeviceWithProperties(props);
            SDL_DestroyProperties(props);
            if (device != null)
            {
                if (errors.Count > 0) Log.Warn($"GPU: using {name} ({string.Join("; ", errors)})");
                return device;
            }
            errors.Add($"{name} failed: {SDL_GetError()}");
        }
        throw new InvalidOperationException("no GPU backend could start: " + string.Join("; ", errors));
    }

    public GpuDevice(SDL_GPUDevice* device, SDL_Window* window, bool debug = false)
    {
        _window = window;
        Debug = debug;
        Handle = device;
        Current = this;
        Driver = SDL_GetGPUDeviceDriver(Handle) ?? "?";
        (ShaderFormat, ShaderExtension) = Driver switch
        {
            "direct3d12" => (SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL, ".dxil"),
            "metal" => (SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL, ".msl"),
            _ => (SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV, ".spv"),
        };
        if (!SDL_ClaimWindowForGPUDevice(Handle, window))
            throw new InvalidOperationException("SDL_ClaimWindowForGPUDevice failed: " + SDL_GetError());
        SwapchainFormat = SDL_GetGPUSwapchainTextureFormat(Handle, window);
        SetVSync(false);
        // Three frames queued, not SDL's two: with two, acquiring the next window image waits on the frame before
        // (on a laptop whose screen hangs off the other GPU, behind the copy across to it), so windows sat waiting
        // with the GPU and CPU mostly idle.
        if (!SDL_SetGPUAllowedFramesInFlight(Handle, 3)) Log.Warn("frames in flight: " + SDL_GetError());

        const SDL_GPUTextureUsageFlags depthSampled = SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET | SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
        DepthFormat = Supports(SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT, depthSampled)
            ? SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT
            : SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D24_UNORM;
        MaxSamples = 1;
        foreach (var (n, sc) in new[] { (2, SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_2), (4, SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_4), (8, SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_8) })
            if (SDL_GPUTextureSupportsSampleCount(Handle, SwapchainFormat, sc) && SDL_GPUTextureSupportsSampleCount(Handle, DepthFormat, sc))
                MaxSamples = n;

        CreateSamplers();
        CreateDefaultTextures();
        Log.Info($"GPU: SDL {Driver}, swapchain {SwapchainFormat}, depth {DepthFormat}, max MSAA {MaxSamples}x");
    }

    public bool Supports(SDL_GPUTextureFormat format, SDL_GPUTextureUsageFlags usage, bool array = false) =>
        SDL_GPUTextureSupportsFormat(Handle, format,
            array ? SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D_ARRAY : SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, usage);

    public bool SupportsSamples(SDL_GPUTextureFormat format, int samples) =>
        samples <= 1 || SDL_GPUTextureSupportsSampleCount(Handle, format, SampleCount(samples));

    public static SDL_GPUSampleCount SampleCount(int n) => n switch
    {
        >= 8 => SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_8,
        >= 4 => SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_4,
        >= 2 => SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_2,
        _ => SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1,
    };

    /// <summary>VSync on: FIFO. Off: IMMEDIATE (tearing, lowest latency), else MAILBOX.</summary>
    public void SetVSync(bool on)
    {
        var mode = SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC;
        if (!on)
        {
            if (SDL_WindowSupportsGPUPresentMode(Handle, _window, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_IMMEDIATE))
                mode = SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_IMMEDIATE;
            else if (SDL_WindowSupportsGPUPresentMode(Handle, _window, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_MAILBOX))
                mode = SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_MAILBOX;
        }
        if (!SDL_SetGPUSwapchainParameters(Handle, _window, SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR, mode))
            Log.Warn("swapchain parameters: " + SDL_GetError());
        SwapchainFormat = SDL_GetGPUSwapchainTextureFormat(Handle, _window);
        VSync = mode == SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC;
    }

    // ------------------------------------------------------------------ frames

    private readonly Queue<nint> _offscreenFences = new();
    private bool _offscreenFrame;

    /// <summary>Starts a frame. With <paramref name="present"/>, waits for and acquires the swapchain image
    /// (<see cref="Swapchain"/> stays null while the window is minimised: skip drawing to it).</summary>
    public void BeginFrame(bool present = true)
    {
        if (Cmd != null) throw new InvalidOperationException("BeginFrame called twice");
        FlushUploads();
        _offscreenFrame = !present;
        if (_offscreenFrame)
        {
            // Nothing throttles offscreen frames (no swapchain to wait on): keep at most two in flight.
            while (_offscreenFences.Count >= 2)
            {
                var f = (SDL_GPUFence*)_offscreenFences.Dequeue();
                SDL_WaitForGPUFences(Handle, true, &f, 1);
                SDL_ReleaseGPUFence(Handle, f);
            }
        }
        Cmd = SDL_AcquireGPUCommandBuffer(Handle);
        if (Cmd == null) throw new InvalidOperationException("SDL_AcquireGPUCommandBuffer: " + SDL_GetError());
        Swapchain = null;
        if (present)
        {
            SDL_GPUTexture* tex;
            uint w, h;
            if (!SDL_WaitAndAcquireGPUSwapchainTexture(Cmd, _window, &tex, &w, &h))
                Log.Warn("acquire swapchain: " + SDL_GetError());
            else if (tex != null)
                Swapchain = GpuTexture.Wrap(tex, (int)w, (int)h, SwapchainFormat);
        }
    }

    /// <summary>Submits the frame (presenting the swapchain image if one was acquired).</summary>
    public void EndFrame()
    {
        if (Cmd == null) return;
        if (_offscreenFrame)
        {
            var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(Cmd);
            if (fence != null) _offscreenFences.Enqueue((nint)fence);
        }
        else SDL_SubmitGPUCommandBuffer(Cmd);
        Cmd = null;
        Swapchain = null;
    }

    public void WaitIdle()
    {
        FlushUploads();
        SDL_WaitForGPUIdle(Handle);
        while (_offscreenFences.Count > 0) SDL_ReleaseGPUFence(Handle, (SDL_GPUFence*)_offscreenFences.Dequeue());
    }

    // ------------------------------------------------------------------ uniforms (into the current command buffer)

    public void PushVertex<T>(uint slot, in T data) where T : unmanaged
    {
        fixed (T* p = &data) SDL_PushGPUVertexUniformData(Cmd, slot, (nint)p, (uint)sizeof(T));
    }

    public void PushFragment<T>(uint slot, in T data) where T : unmanaged
    {
        fixed (T* p = &data) SDL_PushGPUFragmentUniformData(Cmd, slot, (nint)p, (uint)sizeof(T));
    }

    /// <summary>Pushes the first <paramref name="bytes"/> of <paramref name="data"/> (blocks with a variable-length tail).</summary>
    public void PushFragment<T>(uint slot, in T data, int bytes) where T : unmanaged
    {
        fixed (T* p = &data) SDL_PushGPUFragmentUniformData(Cmd, slot, (nint)p, (uint)Math.Min(bytes, sizeof(T)));
    }

    // ------------------------------------------------------------------ render passes

    public static SDL_GPUColorTargetInfo ColorTarget(GpuTexture tex, SDL_GPULoadOp load, SDL_GPUStoreOp store,
        System.Numerics.Vector4 clear = default, GpuTexture resolve = null, int layer = 0)
    {
        return new SDL_GPUColorTargetInfo
        {
            texture = tex.Handle,
            layer_or_depth_plane = (uint)layer,
            clear_color = new SDL_FColor { r = clear.X, g = clear.Y, b = clear.Z, a = clear.W },
            load_op = load,
            store_op = store,
            resolve_texture = resolve != null ? resolve.Handle : null,
        };
    }

    public static SDL_GPUDepthStencilTargetInfo DepthTarget(GpuTexture tex, SDL_GPULoadOp load, SDL_GPUStoreOp store, float clear, int layer = 0)
    {
        return new SDL_GPUDepthStencilTargetInfo
        {
            texture = tex.Handle,
            clear_depth = clear,
            load_op = load,
            store_op = store,
            stencil_load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE,
            stencil_store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE,
            layer = (byte)layer,
        };
    }

    /// <summary>Counts render passes begun. Per-pass binding caches key on this, never on the pass pointer: SDL hands
    /// back the same pointer for every pass of a command buffer, and a new pass starts with nothing bound.</summary>
    public static uint PassSerial { get; private set; }

    public SDL_GPURenderPass* BeginPass(ReadOnlySpan<SDL_GPUColorTargetInfo> colors, SDL_GPUDepthStencilTargetInfo* depth)
    {
        fixed (SDL_GPUColorTargetInfo* c = colors)
        {
            var pass = SDL_BeginGPURenderPass(Cmd, colors.IsEmpty ? null : c, (uint)colors.Length, depth);
            if (pass == null) throw new InvalidOperationException("SDL_BeginGPURenderPass: " + SDL_GetError());
            PassSerial++;
            return pass;
        }
    }

    /// <summary>Sets the pass's scissor, clamped to its <paramref name="targetWidth"/> x <paramref name="targetHeight"/>
    /// target (SDL's debug mode rejects a scissor larger than the target).</summary>
    public static void SetScissor(SDL_GPURenderPass* pass, int x, int y, int w, int h, int targetWidth, int targetHeight)
    {
        int x0 = Math.Clamp(x, 0, targetWidth), y0 = Math.Clamp(y, 0, targetHeight);
        int x1 = Math.Clamp(x + w, x0, targetWidth), y1 = Math.Clamp(y + h, y0, targetHeight);
        var r = new SDL_Rect { x = x0, y = y0, w = x1 - x0, h = y1 - y0 };
        SDL_SetGPUScissor(pass, &r);
    }

    // ------------------------------------------------------------------ vertex buffer slots

    // What each vertex slot holds in the current pass. SDL's D3D12 draw reads every slot below the highest one bound
    // in the pass, unchecked: an empty slot or a released buffer there is an access violation inside the draw (a
    // real session crashed so on 2026-12-07). Draws check first (VertexSlotProblem) and log instead of crashing.
    private readonly GpuBuffer[] _vertexSlots = new GpuBuffer[8];
    private int _vertexSlotCount;
    private uint _vertexSlotsPass = uint.MaxValue;

    private void SyncVertexSlots()
    {
        if (_vertexSlotsPass == PassSerial) return;
        Array.Clear(_vertexSlots);
        _vertexSlotCount = 0;
        _vertexSlotsPass = PassSerial;
    }

    /// <summary>Binds <paramref name="buffer"/> to vertex slot <paramref name="slot"/> of the open pass, and records it.</summary>
    public void BindVertexBuffer(SDL_GPURenderPass* pass, uint slot, GpuBuffer buffer)
    {
        SyncVertexSlots();
        var b = new SDL_GPUBufferBinding { buffer = buffer.Handle };
        SDL_BindGPUVertexBuffers(pass, slot, &b, 1);
        _vertexSlots[slot] = buffer;
        _vertexSlotCount = Math.Max(_vertexSlotCount, (int)slot + 1);
    }

    /// <summary>Null when every vertex slot a draw reading <paramref name="needed"/> slots will touch holds a live
    /// buffer; otherwise what's wrong.</summary>
    public string VertexSlotProblem(int needed)
    {
        SyncVertexSlots();
        int count = Math.Max(_vertexSlotCount, needed);
        for (int i = 0; i < count; i++)
        {
            var b = _vertexSlots[i];
            if (b == null) return $"slot {i} empty (slots 0..{count - 1} read, {needed} needed)";
            if (b.Handle == null) return $"slot {i} holds released buffer '{b.Name}' ({b.Size} bytes)";
        }
        return null;
    }

    // The draw about to be recorded, for the native crash report (Platform.NativeCrashLog): plain stores, no formatting.
    private string _drawOwner;
    private VertexStreams _drawStreams;
    private int _drawIndices, _drawFirstIndex, _drawBaseVertex;
    private uint _drawFirstInstance;

    public void NoteDraw(string owner, VertexStreams streams, int indices, int firstIndex, int baseVertex, uint firstInstance)
    {
        _drawOwner = owner;
        _drawStreams = streams;
        _drawIndices = indices;
        _drawFirstIndex = firstIndex;
        _drawBaseVertex = baseVertex;
        _drawFirstInstance = firstInstance;
    }

    /// <summary>The last indexed draw and what the vertex slots held, for a crash report.</summary>
    public string DescribeLastDraw()
    {
        var s = new System.Text.StringBuilder();
        s.Append($"GPU {Driver}, pass {PassSerial} (slots tracked for pass {_vertexSlotsPass}); last draw '{_drawOwner}' streams {_drawStreams}, ");
        s.Append($"{_drawIndices} indices from {_drawFirstIndex}, base vertex {_drawBaseVertex}, instance {_drawFirstInstance}; slots:");
        for (int i = 0; i < Math.Max(_vertexSlotCount, 1); i++)
        {
            var b = _vertexSlots[i];
            s.Append($" [{i}] ").Append(b == null ? "empty" : $"'{b.Name}' {b.Size} bytes{(b.Handle == null ? " RELEASED" : "")} 0x{(ulong)b.Handle:X}");
        }
        return s.ToString();
    }

    private readonly HashSet<string> _loggedDrawProblems = new();

    /// <summary>Logs a skipped draw (each distinct problem once, at most 50).</summary>
    public void ReportDrawProblem(string problem)
    {
        if (_loggedDrawProblems.Count < 50 && _loggedDrawProblems.Add(problem))
            Log.Error($"GPU ({Driver}): draw skipped, pass {PassSerial}: {problem}");
    }

    // ------------------------------------------------------------------ samplers and defaults

    private void CreateSamplers()
    {
        SDL_GPUSampler* Make(SDL_GPUSamplerCreateInfo info)
        {
            var s = SDL_CreateGPUSampler(Handle, &info);
            if (s == null) throw new InvalidOperationException("SDL_CreateGPUSampler: " + SDL_GetError());
            return s;
        }
        const SDL_GPUSamplerAddressMode repeat = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_REPEAT;
        const SDL_GPUSamplerAddressMode clamp = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE;
        LinearRepeat = Make(new SDL_GPUSamplerCreateInfo
        {
            min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
            mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
            address_mode_u = repeat, address_mode_v = repeat, address_mode_w = repeat,
            enable_anisotropy = true, max_anisotropy = 8f, max_lod = 1000f,
        });
        LinearClamp = Make(new SDL_GPUSamplerCreateInfo
        {
            min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
            mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
            address_mode_u = clamp, address_mode_v = clamp, address_mode_w = clamp, max_lod = 1000f,
        });
        PointClamp = Make(new SDL_GPUSamplerCreateInfo
        {
            min_filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST,
            mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_NEAREST,
            address_mode_u = clamp, address_mode_v = clamp, address_mode_w = clamp,
        });
        ShadowCompare = Make(new SDL_GPUSamplerCreateInfo
        {
            min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
            mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_NEAREST,
            address_mode_u = clamp, address_mode_v = clamp, address_mode_w = clamp,
            enable_compare = true, compare_op = SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS_OR_EQUAL,
        });
    }

    private void CreateDefaultTextures()
    {
        GpuTexture Solid(string name, byte r, byte g, byte b, byte a)
        {
            var t = GpuTexture.Create(name, 1, 1, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            UploadTexture(t, [r, g, b, a]);
            return t;
        }
        White = Solid("white", 255, 255, 255, 255);
        Black = Solid("black", 0, 0, 0, 255);
        FlatNormal = Solid("flat normal", 128, 128, 255, 255);
        const SDL_GPUTextureUsageFlags depthUsage = SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET | SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
        DepthOne = GpuTexture.Create("depth one", 1, 1, DepthFormat, depthUsage);
        DepthOneArray = GpuTexture.Create("depth one array", 1, 1, DepthFormat, depthUsage, array: true);
        var cmd = SDL_AcquireGPUCommandBuffer(Handle);
        foreach (var t in new[] { DepthOne, DepthOneArray })
        {
            var d = DepthTarget(t, SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, 1f);
            SDL_EndGPURenderPass(SDL_BeginGPURenderPass(cmd, null, 0, &d));
        }
        SDL_SubmitGPUCommandBuffer(cmd);
    }

    // ------------------------------------------------------------------ shaders and pipelines

    /// <summary>
    /// Loads (once) a compiled stage by its bin name, e.g. "lit_skinned.vert": shaders/bin/{name}.spv (.dxil, .msl:
    /// <see cref="ShaderExtension"/>) and its resource
    /// counts, shaders/bin/{name}.json, from whichever content root has them (the game's shaders, then the engine's).
    /// </summary>
    public GpuShader Shader(string name)
    {
        if (_shaders.TryGetValue(name, out var s)) return s;
        string meta = $"shaders/bin/{name}.json";
        if (!Vfs.Exists(meta)) throw new KeyNotFoundException($"shader '{name}' is not compiled ({meta} missing: run engine/tools/Rat.ShaderCompiler)");
        int samplers, ubos, storageBuffers;
        using (var doc = JsonDocument.Parse(Vfs.ReadAllBytes(meta)))
        {
            var r = doc.RootElement;
            samplers = r.GetProperty("samplers").GetInt32();
            ubos = r.GetProperty("uniform_buffers").GetInt32();
            storageBuffers = r.GetProperty("storage_buffers").GetInt32();
        }
        var code = Vfs.ReadAllBytes($"shaders/bin/{name}{ShaderExtension}");
        bool vertex = name.EndsWith(".vert", StringComparison.Ordinal);
        var entry = vertex ? "VSMain"u8 : "PSMain"u8;
        SDL_GPUShader* handle;
        fixed (byte* c = code)
        fixed (byte* e = entry)
        {
            var info = new SDL_GPUShaderCreateInfo
            {
                code_size = (nuint)code.Length,
                code = c,
                entrypoint = e,
                format = ShaderFormat,
                stage = vertex ? SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_VERTEX : SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_FRAGMENT,
                num_samplers = (uint)samplers,
                num_uniform_buffers = (uint)ubos,
                num_storage_buffers = (uint)storageBuffers,
            };
            handle = SDL_CreateGPUShader(Handle, &info);
        }
        if (handle == null) throw new InvalidOperationException($"shader '{name}': {SDL_GetError()}");
        s = new GpuShader { Handle = handle, Name = name, Samplers = samplers, UniformBuffers = ubos, StorageBuffers = storageBuffers };
        _shaders[name] = s;
        return s;
    }

    public SDL_GPUGraphicsPipeline* Pipeline(in PipelineDesc d)
    {
        if (_pipelines.TryGetValue(d, out var cached)) return (SDL_GPUGraphicsPipeline*)cached;

        var buffers = stackalloc SDL_GPUVertexBufferDescription[4];
        var attrs = stackalloc SDL_GPUVertexAttribute[11];
        uint nb = 0, na = 0;
        void Attr(uint loc, uint slot, SDL_GPUVertexElementFormat f, uint offset) =>
            attrs[na++] = new SDL_GPUVertexAttribute { location = loc, buffer_slot = slot, format = f, offset = offset };
        const SDL_GPUVertexElementFormat f2 = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2;
        const SDL_GPUVertexElementFormat f3 = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT3;
        const SDL_GPUVertexElementFormat f4 = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT4;
        if ((d.Streams & VertexStreams.Static) != 0)
        {
            buffers[nb++] = new SDL_GPUVertexBufferDescription { slot = 0, pitch = (uint)sizeof(StaticVertex), input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX };
            Attr(0, 0, f3, 0);
            Attr(1, 0, f3, 12);
            Attr(2, 0, f2, 24);
            Attr(3, 0, f2, 32);
            Attr(4, 0, f4, 40);
            Attr(5, 0, SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_UBYTE4_NORM, 56);
        }
        if ((d.Streams & VertexStreams.Skin) != 0)
        {
            uint slot = d.Streams.Slot(VertexStreams.Skin);
            buffers[nb++] = new SDL_GPUVertexBufferDescription { slot = slot, pitch = 32, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX };
            Attr(6, slot, f4, 0);
            Attr(7, slot, f4, 16);
        }
        if ((d.Streams & VertexStreams.Morph) != 0)
        {
            uint slot = d.Streams.Slot(VertexStreams.Morph);
            buffers[nb++] = new SDL_GPUVertexBufferDescription { slot = slot, pitch = 24, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX };
            Attr(8, slot, f3, 0);
            Attr(9, slot, f3, 12);
        }
        if ((d.Streams & VertexStreams.DrawId) != 0)
        {
            uint slot = d.Streams.Slot(VertexStreams.DrawId);
            buffers[nb++] = new SDL_GPUVertexBufferDescription { slot = slot, pitch = 4, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_INSTANCE };
            Attr(10, slot, SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_UINT, 0);
        }

        var colors = stackalloc SDL_GPUColorTargetDescription[2];
        uint nc = 0;
        foreach (var fmt in new[] { d.Color0, d.Color1 })
        {
            if (fmt == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID) continue;
            // Blending applies to the first target; the second (linear depth) is always written as is.
            var blend = nc == 0 ? Blend(d.Blend) : Blend(BlendMode.Opaque);
            if (nc == 1 && d.MaskColor1)
            {
                blend.enable_color_write_mask = true;
                blend.color_write_mask = 0;
            }
            colors[nc] = new SDL_GPUColorTargetDescription { format = fmt, blend_state = blend };
            nc++;
        }

        var info = new SDL_GPUGraphicsPipelineCreateInfo
        {
            vertex_shader = d.Vertex.Handle,
            fragment_shader = d.Fragment.Handle,
            vertex_input_state = new SDL_GPUVertexInputState
            {
                vertex_buffer_descriptions = buffers, num_vertex_buffers = nb, vertex_attributes = attrs, num_vertex_attributes = na,
            },
            primitive_type = d.Topology,
            rasterizer_state = new SDL_GPURasterizerState
            {
                fill_mode = SDL_GPUFillMode.SDL_GPU_FILLMODE_FILL,
                cull_mode = d.Cull switch
                {
                    CullMode.Back => SDL_GPUCullMode.SDL_GPU_CULLMODE_BACK,
                    CullMode.Front => SDL_GPUCullMode.SDL_GPU_CULLMODE_FRONT,
                    _ => SDL_GPUCullMode.SDL_GPU_CULLMODE_NONE,
                },
                front_face = SDL_GPUFrontFace.SDL_GPU_FRONTFACE_COUNTER_CLOCKWISE,
                enable_depth_clip = true,
            },
            multisample_state = new SDL_GPUMultisampleState { sample_count = d.Samples },
            depth_stencil_state = new SDL_GPUDepthStencilState
            {
                enable_depth_test = d.Depth != DepthMode.None,
                enable_depth_write = d.Depth is DepthMode.ReversedWrite or DepthMode.ForwardWrite,
                compare_op = d.Depth == DepthMode.ForwardWrite ? SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS : SDL_GPUCompareOp.SDL_GPU_COMPAREOP_GREATER_OR_EQUAL,
            },
            target_info = new SDL_GPUGraphicsPipelineTargetInfo
            {
                color_target_descriptions = colors,
                num_color_targets = nc,
                depth_stencil_format = d.DepthFormat,
                has_depth_stencil_target = d.DepthFormat != SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID,
            },
        };
        var p = SDL_CreateGPUGraphicsPipeline(Handle, &info);
        if (p == null) throw new InvalidOperationException($"pipeline {d.Vertex}+{d.Fragment}: {SDL_GetError()}");
        _pipelines[d] = (nint)p;
        if (ReportNewPipelines) Log.Info($"pipeline compiled in play (not precached): {d.Vertex?.Name}+{d.Fragment?.Name} {d.Streams} {d.Blend} {d.Depth} {d.Cull} color1 {d.Color1} mask {d.MaskColor1}");
        return p;
    }

    private static SDL_GPUColorTargetBlendState Blend(BlendMode mode) => mode switch
    {
        BlendMode.Alpha => new SDL_GPUColorTargetBlendState
        {
            enable_blend = true,
            src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_SRC_ALPHA,
            dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
            color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
            src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
            alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
        },
        BlendMode.Add => new SDL_GPUColorTargetBlendState
        {
            enable_blend = true,
            src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
            src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
        },
        BlendMode.Premultiplied => new SDL_GPUColorTargetBlendState
        {
            enable_blend = true,
            src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
            color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
            src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
            alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
        },
        _ => default,
    };

    // ------------------------------------------------------------------ uploads

    private const int StagingSize = 32 << 20;
    private SDL_GPUCommandBuffer* _uploadCmd;
    private SDL_GPUCopyPass* _copyPass;
    private SDL_GPUTransferBuffer* _staging;
    private int _stagingOffset;
    private readonly List<nint> _mipQueue = new();
    private long _uploadedBytes;

    private SDL_GPUCopyPass* CopyPass()
    {
        if (_uploadCmd == null)
        {
            _uploadCmd = SDL_AcquireGPUCommandBuffer(Handle);
            if (_uploadCmd == null) throw new InvalidOperationException("SDL_AcquireGPUCommandBuffer: " + SDL_GetError());
        }
        if (_copyPass == null) _copyPass = SDL_BeginGPUCopyPass(_uploadCmd);
        return _copyPass;
    }

    /// <summary>Copies <paramref name="data"/> into transfer memory. Returns the transfer buffer and offset; a
    /// dedicated buffer (released once recorded) for anything bigger than half the staging ring.</summary>
    private (nint buffer, uint offset, bool dedicated) Stage(ReadOnlySpan<byte> data)
    {
        if (data.Length > StagingSize / 2)
        {
            var info = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = (uint)data.Length };
            var tb = SDL_CreateGPUTransferBuffer(Handle, &info);
            if (tb == null) throw new InvalidOperationException("transfer buffer: " + SDL_GetError());
            var dst = (byte*)SDL_MapGPUTransferBuffer(Handle, tb, false);
            data.CopyTo(new Span<byte>(dst, data.Length));
            SDL_UnmapGPUTransferBuffer(Handle, tb);
            return ((nint)tb, 0, true);
        }
        if (_staging == null)
        {
            var info = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = StagingSize };
            _staging = SDL_CreateGPUTransferBuffer(Handle, &info);
            if (_staging == null) throw new InvalidOperationException("staging buffer: " + SDL_GetError());
        }
        int offset = (_stagingOffset + 15) & ~15;
        if (offset + data.Length > StagingSize)
        {
            FlushUploads();
            offset = 0;
        }
        // The first write of a batch cycles: the GPU may still be reading the previous batch's memory.
        var p = (byte*)SDL_MapGPUTransferBuffer(Handle, _staging, offset == 0);
        data.CopyTo(new Span<byte>(p + offset, data.Length));
        SDL_UnmapGPUTransferBuffer(Handle, _staging);
        _stagingOffset = offset + data.Length;
        return ((nint)_staging, (uint)offset, false);
    }

    /// <summary>Queues a buffer write. <paramref name="cycle"/>: the buffer may be in use by frames in flight, so let
    /// SDL swap in fresh memory rather than overwrite what they read.</summary>
    public void UploadBuffer(GpuBuffer buffer, ReadOnlySpan<byte> data, int dstOffset = 0, bool cycle = false)
    {
        if (data.IsEmpty) return;
        var (tbp, offset, dedicated) = Stage(data);
        var tb = (SDL_GPUTransferBuffer*)tbp;
        var src = new SDL_GPUTransferBufferLocation { transfer_buffer = tb, offset = offset };
        var dst = new SDL_GPUBufferRegion { buffer = buffer.Handle, offset = (uint)dstOffset, size = (uint)data.Length };
        SDL_UploadToGPUBuffer(CopyPass(), &src, &dst, cycle);
        if (dedicated) SDL_ReleaseGPUTransferBuffer(Handle, tb);
        _uploadedBytes += data.Length;
    }

    /// <summary>Uploads tightly packed texels into one mip level / layer. With <paramref name="generateMips"/> the rest
    /// of the chain is built from level 0 when the batch is flushed.</summary>
    public void UploadTexture(GpuTexture tex, ReadOnlySpan<byte> data, int level = 0, int layer = 0, bool generateMips = false)
    {
        int w = Math.Max(1, tex.Width >> level), h = Math.Max(1, tex.Height >> level);
        var (tbp, offset, dedicated) = Stage(data);
        var tb = (SDL_GPUTransferBuffer*)tbp;
        var src = new SDL_GPUTextureTransferInfo { transfer_buffer = tb, offset = offset };
        var dst = new SDL_GPUTextureRegion { texture = tex.Handle, mip_level = (uint)level, layer = (uint)layer, w = (uint)w, h = (uint)h, d = 1 };
        SDL_UploadToGPUTexture(CopyPass(), &src, &dst, false);
        if (dedicated) SDL_ReleaseGPUTransferBuffer(Handle, tb);
        if (generateMips && tex.Levels > 1) _mipQueue.Add((nint)tex.Handle);
        _uploadedBytes += data.Length;
    }

    /// <summary>Uploads tightly packed texels into a rectangle of level 0 (glyphs added to an atlas).</summary>
    public void UploadTextureRegion(GpuTexture tex, int x, int y, int w, int h, ReadOnlySpan<byte> data)
    {
        if (w <= 0 || h <= 0) return;
        var (tbp, offset, dedicated) = Stage(data);
        var tb = (SDL_GPUTransferBuffer*)tbp;
        var src = new SDL_GPUTextureTransferInfo { transfer_buffer = tb, offset = offset, pixels_per_row = (uint)w, rows_per_layer = (uint)h };
        var dst = new SDL_GPUTextureRegion { texture = tex.Handle, x = (uint)x, y = (uint)y, w = (uint)w, h = (uint)h, d = 1 };
        SDL_UploadToGPUTexture(CopyPass(), &src, &dst, false);
        if (dedicated) SDL_ReleaseGPUTransferBuffer(Handle, tb);
        _uploadedBytes += data.Length;
    }

    /// <summary>Submits pending uploads (called by BeginFrame; call it during long loads to bound memory).</summary>
    public void FlushUploads()
    {
        if (_uploadCmd == null) return;
        if (_copyPass != null) SDL_EndGPUCopyPass(_copyPass);
        _copyPass = null;
        foreach (var t in _mipQueue) SDL_GenerateMipmapsForGPUTexture(_uploadCmd, (SDL_GPUTexture*)t);
        _mipQueue.Clear();
        SDL_SubmitGPUCommandBuffer(_uploadCmd);
        _uploadCmd = null;
        _stagingOffset = 0;
    }

    // ------------------------------------------------------------------ readback

    /// <summary>Reads one layer of a texture back (blocks until the GPU has finished everything submitted so far).</summary>
    public byte[] Download(GpuTexture tex, int layer = 0)
    {
        if (Cmd != null) throw new InvalidOperationException("Download inside a frame: call it after EndFrame");
        FlushUploads();
        uint size = SDL_CalculateGPUTextureFormatSize(tex.Format, (uint)tex.Width, (uint)tex.Height, 1);
        var info = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD, size = size };
        var tb = SDL_CreateGPUTransferBuffer(Handle, &info);
        var cmd = SDL_AcquireGPUCommandBuffer(Handle);
        var copy = SDL_BeginGPUCopyPass(cmd);
        var src = new SDL_GPUTextureRegion { texture = tex.Handle, layer = (uint)layer, w = (uint)tex.Width, h = (uint)tex.Height, d = 1 };
        var dst = new SDL_GPUTextureTransferInfo { transfer_buffer = tb };
        SDL_DownloadFromGPUTexture(copy, &src, &dst);
        SDL_EndGPUCopyPass(copy);
        var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        SDL_WaitForGPUFences(Handle, true, &fence, 1);
        SDL_ReleaseGPUFence(Handle, fence);
        var result = new byte[size];
        var p = (byte*)SDL_MapGPUTransferBuffer(Handle, tb, false);
        new ReadOnlySpan<byte>(p, (int)size).CopyTo(result);
        SDL_UnmapGPUTransferBuffer(Handle, tb);
        SDL_ReleaseGPUTransferBuffer(Handle, tb);
        return result;
    }

    // ------------------------------------------------------------------

    public void Dispose()
    {
        if (Handle == null) return;
        WaitIdle();
        foreach (var t in new[] { White, Black, FlatNormal, DepthOne, DepthOneArray }) t?.Dispose();
        foreach (var p in _pipelines.Values) SDL_ReleaseGPUGraphicsPipeline(Handle, (SDL_GPUGraphicsPipeline*)p);
        _pipelines.Clear();
        foreach (var s in _shaders.Values) SDL_ReleaseGPUShader(Handle, s.Handle);
        _shaders.Clear();
        foreach (var s in new[] { LinearRepeat, LinearClamp, PointClamp, ShadowCompare }) if (s != null) SDL_ReleaseGPUSampler(Handle, s);
        if (_staging != null) SDL_ReleaseGPUTransferBuffer(Handle, _staging);
        SDL_ReleaseWindowFromGPUDevice(Handle, _window);
        SDL_DestroyGPUDevice(Handle);
        Handle = null;
        if (Current == this) Current = null;
    }
}

/// <summary>Vertex stream 0 (60 bytes): every mesh supplies all of it, with defaults for missing data.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct StaticVertex
{
    public System.Numerics.Vector3 Position;   // location 0
    public System.Numerics.Vector3 Normal;     // 1
    public System.Numerics.Vector2 Uv;         // 2
    public System.Numerics.Vector2 Uv1;        // 3 (lightmap)
    public System.Numerics.Vector4 Tangent;    // 4
    public uint Color;                         // 5, RGBA8 unorm
}

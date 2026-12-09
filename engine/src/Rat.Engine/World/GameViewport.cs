using System.Diagnostics;
using Rat.Core;
using Rat.Graphics;
using Rat.Platform;
using Rat.Rhi;

namespace Rat.Framework;

/// <summary>
/// Connects the engine to the window (Unreal's UGameViewportClient): routes platform input to the first local
/// player, ticks the engine, and draws the game world from that player's camera manager. Also offers the
/// development helpers (offscreen benchmark, screenshots).
/// </summary>
public sealed class GameViewport
{
    public Engine Engine { get; }
    public Window Window { get; }
    public Renderer Renderer { get; }
    /// <summary>Far clip plane of the game camera, in meters.</summary>
    public float FarClip = 400f;
    /// <summary>Sees every event first; return true to swallow it.</summary>
    public Func<InputEvent, bool> EventFilter;

    /// <summary>Escape closes the game. A game with its own pause menu turns this off and binds Escape itself.</summary>
    public bool EscapeQuits = true;

    readonly Camera _camera = new();
    readonly Rat.UI.Canvas _canvas = new();
    UIRenderer _uiRenderer;
    bool _quit;
    bool _screenshotPending;
    string _screenshotPath;

    /// <summary>Where F12 screenshots go (created on first use).</summary>
    public string ScreenshotFolder = Path.Combine(Environment.CurrentDirectory, "screenshots");

    public GameViewport(Engine engine, Window window, Renderer renderer)
    {
        Engine = engine;
        Window = window;
        Renderer = renderer;
        engine.Viewport = this;
        if (engine.GameInstance != null) engine.GameInstance.UI.Window = window;
    }

    public Rat.UI.UIManager UI => Engine.GameInstance?.UI;

    public World World => Engine.GameInstance?.World;
    public LocalPlayer Player => Engine.GameInstance?.LocalPlayers.FirstOrDefault();
    public void RequestQuit() => _quit = true;

    /// <summary>Saves the next drawn frame (as F12 does), to <paramref name="path"/> or else a timestamped file in
    /// <see cref="ScreenshotFolder"/>.</summary>
    public void RequestScreenshot(string path = null)
    {
        _screenshotPending = true;
        _screenshotPath = path;
    }
    public bool QuitRequested => _quit;

    /// <summary>Runs the game until the window closes or <see cref="RequestQuit"/>. <paramref name="maxFrames"/> &gt; 0
    /// stops after that many drawn frames (scripted runs).</summary>
    double _hitchMs;

    /// <summary>Off (0) unless asked for (RAT_HITCH_MS): a frame of work longer than this is logged with where the
    /// time went, the world's steps are timed (<see cref="SlowSteps"/>), and pipelines compiled in play are logged.</summary>
    public double HitchMs
    {
        get => _hitchMs;
        set
        {
            _hitchMs = value;
            SlowSteps.Enabled = value > 0;
            if (GpuDevice.Current is { } gpu) gpu.ReportNewPipelines = false;   // turned on after the next precache
        }
    }

    public void Run(int maxFrames = -1)
    {
        // Captured for mouse look, unless the UI already freed it (the game starting in its main menu).
        if (UI != null) UI.ApplyCursor();
        else Window.RelativeMouse = true;
        int drawn = 0, statFrames = 0;
        double statTime = 0;
        var profiler = Renderer.Profiler;
        var watch = Stopwatch.StartNew();
        double tickMs = 0, uiMs = 0, eventsMs = 0;
        bool timing = _hitchMs > 0;
        while (!_quit)
        {
            profiler.BeginFrame();   // an iteration that doesn't draw (frame limiter) is dropped from the profile
            profiler.Mark("events");
            double t0 = timing ? watch.Elapsed.TotalMilliseconds : 0;
            if (!Window.PollEvents(HandleEvent, out float dt)) break;
            profiler.Mark("tick");
            double t1 = timing ? watch.Elapsed.TotalMilliseconds : 0;
            Engine.Tick(dt);
            Engine.GameInstance?.SyncUINavigation();
            double t2 = timing ? watch.Elapsed.TotalMilliseconds : 0;
            UI?.Tick(dt);
            if (timing)
            {
                // Summed over the iterations since the last drawn frame (the limiter can tick several times per draw).
                double t3 = watch.Elapsed.TotalMilliseconds;
                eventsMs += t1 - t0;
                tickMs += t2 - t1;
                uiMs += t3 - t2;
            }
            statTime += dt;
            if (!Window.PresentDue())
            {
                Window.Idle();
                continue;
            }
            double r0 = timing ? watch.Elapsed.TotalMilliseconds : 0;
            if (RenderTo(null)) Window.Flip();
            Renderer.Profiler.Mark("submit");
            Renderer.Profiler.EndFrame();
            if (timing)
            {
                double renderMs = watch.Elapsed.TotalMilliseconds - r0;
                string slow = SlowSteps.Drain();
                if (eventsMs + tickMs + uiMs + renderMs > _hitchMs && drawn > 10)
                    Log.Info($"hitch: events {eventsMs:F0} ms, tick {tickMs:F0} ms, ui {uiMs:F0} ms, render {renderMs:F0} ms"
                        + (slow.Length > 0 ? $" (slow: {slow})" : ""));
                eventsMs = tickMs = uiMs = 0;
            }
            if (_screenshotPending) TakeScreenshot();
            drawn++;
            statFrames++;
            if (statTime > 2)
            {
                Log.Info($"draws {Renderer.DrawCalls}  fps {statFrames / statTime:F0}  {Window.Width}x{Window.Height} {(Window.Fullscreen ? "fullscreen" : "windowed")}");
                if (Renderer.Profiler.Enabled) Log.Info(Environment.NewLine + Renderer.Profiler.Report());
                statTime = 0;
                statFrames = 0;
            }
            if (maxFrames > 0 && drawn >= maxFrames) break;
        }
    }

    void HandleEvent(InputEvent e)
    {
        if (EventFilter != null && EventFilter(e)) return;
        Engine.GameInstance?.SyncUINavigation();
        if (UI != null && UI.HandleEvent(e)) return;
        if (e.Type == InputEventType.KeyDown && !e.Repeat)
        {
            switch (e.Key)
            {
                case Key.Escape when EscapeQuits: _quit = true; return;
                case Key.F11: Window.ToggleFullscreen(); return;
                case Key.F10: Window.ToggleVSync(); return;
                case Key.F12: _screenshotPending = true; return;
            }
        }
        Player?.Input.HandleEvent(e);
    }

    /// <summary>Compiles the pipelines <paramref name="world"/>'s renderers and effects will draw with (see
    /// <see cref="Renderer.PrecachePipelines"/>), logging how many and how long.</summary>
    public void PrecachePipelines(World world)
    {
        var clock = Stopwatch.StartNew();
        int created = Renderer.PrecachePipelines(Rat.Framework.RenderScene.Of(world)?.Scene);
        if (created > 0) Log.Info($"precached {created} pipelines in {clock.Elapsed.TotalMilliseconds:F0} ms");
        if (GpuDevice.Current is { } gpu) gpu.ReportNewPipelines = _hitchMs > 0;   // only with the hitch log on
    }

    /// <summary>The game camera as the renderer wants it (from the first local player's camera manager).</summary>
    public Camera UpdateCamera(float aspect)
    {
        var pc = Player?.PlayerController;
        if (pc?.PlayerCameraManager is { } pcm)
        {
            var view = pcm.CameraCache;
            _camera.Position = view.Location;
            _camera.Front = view.Forward;
            _camera.Up = view.Up;
            _camera.Fov = view.FieldOfView;
            _camera.Near = view.NearClip;
        }
        _camera.Far = FarClip;
        _camera.Aspect = aspect;
        // The ears go where the eyes are.
        if (Rat.Audio.AudioMixer.Current is { } mixer)
        {
            mixer.SetListener(_camera.Position, _camera.Right);
            mixer.Update();
        }
        return _camera;
    }

    /// <summary>Draws the game world into <paramref name="target"/> (null = the window's swapchain, then call
    /// Window.Flip). Returns false if there is nothing to draw.</summary>
    public bool RenderTo(GpuTexture target)
    {
        var scene = RenderScene.Of(World);
        if (scene == null) return false;
        int w = target?.Width ?? Window.Width, h = target?.Height ?? Window.Height;
        Renderer.Profiler.Mark("camera+scene");
        var cam = UpdateCamera(w / (float)Math.Max(1, h));
        scene.PrepareFrame();
        Renderer.Output = target;
        Renderer.Profiler.Mark("gpu wait");   // acquiring the swapchain image waits for the GPU when it is the bottleneck
        Window.Gpu.BeginFrame(present: target == null);
        Renderer.Render(scene.Scene, cam);
        Renderer.Profiler.Mark("ui");
        DrawUI(target ?? Window.Gpu.Swapchain, w, h, cam);
        if (target != null) Window.Gpu.EndFrame();
        Renderer.Output = null;
        return true;
    }

    /// <summary>The HUD's own drawing and then the widget layer (menus on top, as Unreal draws UMG over the HUD),
    /// over the finished 3D frame.</summary>
    void DrawUI(GpuTexture target, int w, int h, Camera cam)
    {
        if (target == null) return;
        _canvas.Begin(w, h);
        _canvas.Camera = cam;
        if (Player?.PlayerController?.MyHUD is { ShowHUD: true } hud) hud.DrawHUD(_canvas);
        UI?.Draw(_canvas);
        if (_canvas.IsEmpty) return;
        _uiRenderer ??= new UIRenderer();
        _uiRenderer.Render(_canvas, target);
    }

    /// <summary>One frame of a loading screen: keeps the window responding (input is dropped; closing it quits once
    /// the load is done), then draws <paramref name="draw"/> on black and presents it. With
    /// <paramref name="offscreen"/>, draws into that instead (screenshots) and leaves the window alone.</summary>
    public void DrawLoadingFrame(Action<Rat.UI.Canvas> draw, GpuTexture offscreen = null)
    {
        if (offscreen == null && !Window.PollEvents(null, out _)) _quit = true;
        Window.Gpu.BeginFrame(present: offscreen == null);
        if ((offscreen ?? Window.Gpu.Swapchain) is { } target)
        {
            _canvas.Begin(target.Width, target.Height);
            _canvas.Camera = null;
            draw(_canvas);
            _uiRenderer ??= new UIRenderer();
            _uiRenderer.Render(_canvas, target, clear: new System.Numerics.Vector4(0, 0, 0, 1));
        }
        if (offscreen != null) Window.Gpu.EndFrame();
        else Window.Flip();
    }

    /// <summary>Renders one frame offscreen at the window size and saves it as a PNG.</summary>
    public void SaveScreenshot(string path)
    {
        using var tex = GpuTexture.Create("screenshot", Window.Width, Window.Height, Window.Gpu.SwapchainFormat,
            SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET);
        if (RenderTo(tex)) Screenshot.Save(path, tex);
    }

    /// <summary>Saves the current view (world and UI) as a timestamped PNG in <see cref="ScreenshotFolder"/>.</summary>
    void TakeScreenshot()
    {
        _screenshotPending = false;
        try
        {
            var path = _screenshotPath ?? Path.Combine(ScreenshotFolder, $"ratwar_{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}.png");
            _screenshotPath = null;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            SaveScreenshot(path);
            Log.Info($"screenshot saved: {path}");
        }
        catch (Exception ex)
        {
            Log.Warn($"screenshot failed: {ex.Message}");
        }
    }

    /// <summary>
    /// GPU benchmark: renders <paramref name="frames"/> frames at the given size into an offscreen target and never
    /// presents them, so the Optimus copy to the display GPU is out of the picture. Logs the sustained frame time
    /// and the CPU split (recording, submit, waiting for the GPU).
    /// </summary>
    public void Benchmark(int width, int height, int frames)
    {
        using var output = GpuTexture.Create("bench output", width, height, Window.Gpu.SwapchainFormat,
            SDL.SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET);
        var scene = RenderScene.Of(World);
        if (scene == null) return;
        var cam = UpdateCamera(width / (float)height);
        var record = new Stopwatch();
        var submit = new Stopwatch();
        var wait = new Stopwatch();
        void Frame()
        {
            scene.PrepareFrame();
            Renderer.Output = output;
            wait.Start();
            Window.Gpu.BeginFrame(present: false);
            wait.Stop();
            record.Start();
            Renderer.Render(scene.Scene, cam);
            record.Stop();
            submit.Start();
            Window.Gpu.EndFrame();
            submit.Stop();
        }
        for (int i = 0; i < 60; i++) Frame();   // warm up (static shadows, pipelines)
        Window.Gpu.WaitIdle();
        record.Reset();
        submit.Reset();
        wait.Reset();
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++)
        {
            Window.PollEvents(null, out _);
            Engine.Tick(1f / 500f);
            Frame();
        }
        Window.Gpu.WaitIdle();
        Renderer.Output = null;
        double ms = clock.Elapsed.TotalMilliseconds / frames;
        Log.Info($"BENCH {width}x{height} msaa {Renderer.Settings.MsaaSamples}: {ms:F3} ms/frame = {1000 / ms:F0} fps (no present), " +
                 $"draws {Renderer.DrawCalls} samplers {Renderer.SamplerBinds} pipelines {Renderer.PipelineBinds}, " +
                 $"CPU record {record.Elapsed.TotalMilliseconds / frames:F3} ms, submit {submit.Elapsed.TotalMilliseconds / frames:F3} ms, " +
                 $"waiting for the GPU {wait.Elapsed.TotalMilliseconds / frames:F3} ms");
    }
}

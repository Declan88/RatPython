using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using ImGuiNET;
using Rat.Core;
using Rat.Editor.Gui;
using Rat.Framework;
using Rat.Graphics;
using Rat.Lighting;
using Rat.Platform;
using Rat.Rhi;
using SDL;

namespace Rat.Editor;

/// <summary>
/// The level editor's window (approved design): menu bar, toolbar, the Place palette on the left, the 3D viewport in
/// the middle with the content browser under it, the Outliner and Details on the right, and a status bar with hints.
/// Panels dock and can be rearranged; the arrangement is kept between sessions.
/// </summary>
public sealed unsafe class EditorApp : IDisposable
{
    readonly Engine _engine;
    readonly Window _window;
    readonly Renderer _renderer;
    readonly ImGuiLayer _gui;
    readonly EditorContext _ctx = new();
    readonly ViewportPanel _viewport;
    readonly OutlinerPanel _outliner;
    readonly DetailsPanel _details;
    readonly PlacePanel _place;
    readonly ContentPanel _content = new();
    bool _buildLayout;
    bool _quit, _quitAsked;
    Action _afterSavePrompt;
    double _lastEdit = double.MaxValue;
    readonly ConcurrentQueue<Action> _mainThread = new();
    float _fps;
    int _frames;
    double _fpsTime;

    public EditorContext Context => _ctx;
    public ViewportPanel Viewport => _viewport;

    /// <summary>Where the level last opened or saved is remembered, so the editor opens it next time.</summary>
    public static string LastLevelFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RatEditor", "last-level.txt");

    /// <summary>The level last opened or saved, if it's still there.</summary>
    public static string LastLevel()
    {
        try
        {
            var path = File.Exists(LastLevelFile) ? File.ReadAllText(LastLevelFile).Trim() : null;
            return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    void RememberLevel(string path)
    {
        if (!_remember || path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LastLevelFile)!);
            File.WriteAllText(LastLevelFile, Path.GetFullPath(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't remember the level: {e.Message}");
        }
    }

    // Scripted runs (keepLayout false) leave what the user last had open alone.
    readonly bool _remember;

    public EditorApp(Engine engine, Window window, Renderer renderer, bool keepLayout = true)
    {
        _engine = engine;
        _remember = keepLayout;
        _window = window;
        _renderer = renderer;
        string layout = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RatEditor", "layout.ini");
        _buildLayout = !keepLayout || !File.Exists(layout);
        _gui = new ImGuiLayer(window, keepLayout ? layout : null);
        _viewport = new ViewportPanel(_ctx, window, renderer, _gui);
        _outliner = new OutlinerPanel(_ctx, _viewport);
        _details = new DetailsPanel(_ctx);
        _place = new PlacePanel(_ctx, _viewport);
        _ctx.Undo.Changed += () => _lastEdit = _window.Now;
        // Going in or out of a building rebuilds it (cut away, then whole): bake once that settles.
        _ctx.Interior.Changed += () => _lastEdit = _window.Now;
        window.SetFrameRate(0);   // match the monitor: no need to spin the laptop's GPU at 500 fps
    }

    // ---------------------------------------------------------------- levels

    /// <summary>A new level: a sun, a sky and a 20 m floor.</summary>
    public void NewLevel()
    {
        const string template = """
            { "format": 1, "actors": [
              { "class": "DirectionalLight", "name": "Sun", "components": { "Light": { "RelativeLocation": [-2, 6, -4], "RelativeRotation": [-40, 30, 0] } } },
              { "class": "SkyLight", "name": "Sky", "components": { "Light": { "RelativeLocation": [2, 6, -4] } } },
              { "class": "FloorSlabActor", "name": "Floor", "props": { "Outline": [
                { "Position": [-10, -10] }, { "Position": [10, -10] }, { "Position": [10, 10] }, { "Position": [-10, 10] } ] } } ] }
            """;
        SetWorld(World.CreateFromLevel(template, WorldType.Editor, _engine.GameInstance, "Untitled"), null);
        _ctx.Notify("New level");
    }

    public bool OpenLevel(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var world = World.CreateFromLevel(File.ReadAllText(full), WorldType.Editor, _engine.GameInstance, Path.GetFileNameWithoutExtension(full), full);
            SetWorld(world, full);
            _ctx.Notify($"Opened {Path.GetFileName(full)} ({world.Actors.Count(a => !a.IsTransient)} actors, {clock.Elapsed.TotalSeconds:0.0} s)");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _ctx.Notify($"Couldn't open {path}: {e.Message}");
            return false;
        }
    }

    void SetWorld(World world, string path)
    {
        _ctx.SetWorld(world, path);
        RememberLevel(path);
        _lastEdit = double.MaxValue;
        RenderScene.Of(world)?.BuildLighting();
        _viewport.PrecacheFor(world);
        // Start looking at the level from its player start, or from above the middle of it.
        var start = world.Actors.FirstOrDefault(a => a is PlayerStart);
        if (start != null) _viewport.Camera.LookAt(start.ActorLocation + new Vector3(0, 3, 6), start.ActorLocation - new Vector3(0, 0, 10));
        else _viewport.Camera.LookAt(new Vector3(0, 10, 20), Vector3.Zero);
        UpdateTitle();
    }

    public bool Save(string path = null)
    {
        path ??= _ctx.LevelPath;
        if (path == null)
        {
            SaveAs();
            return false;
        }
        try
        {
            LevelSerializer.SaveToFile(_ctx.World.PersistentLevel, path);
            _ctx.LevelPath = path;
            RememberLevel(path);
            _ctx.Undo.MarkSaved();
            _ctx.Notify($"Saved {Path.GetFileName(path)}");
            UpdateTitle();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx.Notify($"Couldn't save: {e.Message}");
            return false;
        }
    }

    void UpdateTitle() => _window.SetTitle($"{_ctx.LevelName}{(_ctx.Undo.Dirty ? "*" : "")} - Rat Editor");

    // ---------------------------------------------------------------- file dialogs (SDL's, answered on another
    // thread: the result is queued for the main loop)

    static readonly ConcurrentDictionary<nint, Action<string>> PendingDialogs = new();
    static long _nextDialog;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static void DialogDone(nint userdata, byte** files, int filter)
    {
        if (!PendingDialogs.TryRemove(userdata, out var done)) return;
        string path = files != null && files[0] != null ? Marshal.PtrToStringUTF8((nint)files[0]) : null;
        done(path);
    }

    void ShowDialog(bool save, Action<string> done)
    {
        var id = (nint)Interlocked.Increment(ref _nextDialog);
        PendingDialogs[id] = path => { if (path != null) _mainThread.Enqueue(() => done(path)); };
        var name = Marshal.StringToCoTaskMemUTF8("Rat levels");
        var pattern = Marshal.StringToCoTaskMemUTF8("ratlevel");
        var filter = new SDL_DialogFileFilter { name = (byte*)name, pattern = (byte*)pattern };
        string folder = _ctx.LevelPath != null ? Path.GetDirectoryName(_ctx.LevelPath) : Path.Combine(Vfs.GameRoot, "levels");
        if (save) SDL3.SDL_ShowSaveFileDialog(&DialogDone, id, (SDL_Window*)_window.Handle, &filter, 1, folder);
        else SDL3.SDL_ShowOpenFileDialog(&DialogDone, id, (SDL_Window*)_window.Handle, &filter, 1, folder, false);
        // SDL copies the filters before returning.
        Marshal.FreeCoTaskMem(name);
        Marshal.FreeCoTaskMem(pattern);
    }

    void OpenDialog() => AskToSave(() => ShowDialog(false, path => OpenLevel(path)));

    void SaveAs() => ShowDialog(true, path => Save(Path.HasExtension(path) ? path : path + ".ratlevel"));

    /// <summary>Runs <paramref name="then"/> once unsaved changes are saved or let go (asks first if there are any).</summary>
    void AskToSave(Action then)
    {
        if (!_ctx.Undo.Dirty || _ctx.World.Actors.Count == 0) { then(); return; }
        _afterSavePrompt = then;
    }

    // ---------------------------------------------------------------- editing commands

    public void DeleteSelected()
    {
        var doomed = _ctx.Selection.Actors.Where(a => a is not WorldSettings).ToList();
        if (doomed.Count == 0) return;
        _ctx.Undo.Record(doomed.Count == 1 ? $"Delete {doomed[0].Name}" : $"Delete {doomed.Count} actors", doomed, () =>
        {
            foreach (var a in doomed) _ctx.World.DestroyActor(a);
            _ctx.Selection.Clear();
        });
    }

    /// <summary>Copies the selection in place (new ids and names) and selects the copies.</summary>
    public void DuplicateSelected()
    {
        var source = _ctx.Selection.Actors.Where(a => a is not WorldSettings).ToList();
        if (source.Count == 0) return;
        var json = source.Select(a =>
        {
            var node = JsonNode.Parse(LevelSerializer.ActorToJson(a))!.AsObject();
            node.Remove("id");
            return node.ToJsonString();
        }).ToList();
        _ctx.Undo.Begin(source.Count == 1 ? $"Duplicate {source[0].Name}" : $"Duplicate {source.Count} actors");
        try
        {
            var copies = LevelSerializer.SpawnFromJson(_ctx.World, json);
            foreach (var c in copies) _ctx.Undo.Created(c);
            _ctx.Selection.SetMany(copies);
        }
        finally
        {
            _ctx.Undo.End();
        }
    }

    /// <summary>Bakes the lighting. <paramref name="full"/>: the proper build (light bounced between surfaces, the
    /// sky shadowed by roofs and walls), from the Bake button and Ctrl+B, which runs alongside the editor (a bar in the
    /// status line) while the view keeps going; otherwise the quick preview the editor makes by itself after edits
    /// (direct light only, the sky added evenly), done on the spot.</summary>
    public void BakeLighting(bool full = true)
    {
        if (RenderScene.Of(_ctx.World) is not { } scene) return;
        if (full)
        {
            scene.StartLighting(LightmapSettings.Full(_ctx.World.WorldSettings?.LightmapTexelsPerMeter ?? 8f));
            _lastEdit = double.MaxValue;
            return;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        scene.BuildLighting();
        _ctx.Notify($"Preview lighting in {clock.Elapsed.TotalSeconds:0.00} s");
        _lastEdit = double.MaxValue;
    }

    /// <summary>A frame's share of the lighting build under way: enough to keep it moving, little enough that the
    /// view stays smooth.</summary>
    const double BuildBudget = 0.008;

    void StepLighting()
    {
        if (RenderScene.Of(_ctx.World) is not { Lighting: { } job } scene) return;
        if (!scene.StepLighting(BuildBudget)) return;
        switch (job.Outcome)
        {
            case RenderScene.LightingOutcome.Built:
                _ctx.Notify($"Lighting built in {job.Seconds:0.0} s (bounced light and sky)");
                break;
            case RenderScene.LightingOutcome.LevelChanged:
                _ctx.Notify("Lighting build stopped: the level changed while it ran. Ctrl+B to build again.");
                _lastEdit = _window.Now;   // the preview catches up
                break;
            case RenderScene.LightingOutcome.Failed:
                _ctx.Notify($"Lighting build failed: {job.Error}");
                break;
        }
    }

    void CancelLighting()
    {
        if (RenderScene.Of(_ctx.World) is not { Lighting: not null } scene) return;
        scene.CancelLighting();
        _ctx.Notify("Lighting build cancelled");
        if (scene.LightingDirty) _lastEdit = _window.Now;
    }

    // ---------------------------------------------------------------- loop

    /// <summary>Runs until the window closes. <paramref name="frames"/> &gt; 0 stops after that many (scripted runs);
    /// <paramref name="screenshot"/> saves the last one.</summary>
    /// <summary>RAT_EDITOR_PROFILE=1: every 2 s the log gets the frame rate and the average CPU time of each part of
    /// a frame (and the renderer's own breakdown), with no frame cap; =capped keeps the usual cap (to see the pacing).
    /// Off by default.</summary>
    static readonly string ProfileMode = Environment.GetEnvironmentVariable("RAT_EDITOR_PROFILE");
    static readonly bool Profiling = ProfileMode is "1" or "capped";
    readonly FrameProfiler _profile = new() { Enabled = Profiling };

    public void Run(int frames = -1, string screenshot = null)
    {
        int drawn = 0;
        double last = _window.Now, report = last;
        if (Profiling)
        {
            if (ProfileMode == "1") _window.SetFrameRate(-1);
            _renderer.Profiler.Enabled = true;
        }
        while (!_quit)
        {
            if (!_window.PollEvents(HandleEvent, out _))
            {
                if (_ctx.Undo.Dirty && !_quitAsked) AskToSave(() => _quit = true);
                else _quit = true;
                _quitAsked = true;
            }
            while (_mainThread.TryDequeue(out var action)) action();
            if (!_window.PresentDue())
            {
                _window.Idle();
                continue;
            }
            double now = _window.Now;
            float dt = (float)(now - last);
            last = now;
            _profile.BeginFrame();
            _profile.Mark("bake");
            StepLighting();
            AutoBake(now);
            _script?.Feed(drawn, this);
            _profile.Mark("ui");
            _gui.NewFrame(dt);
            DrawUI();
            ImGui.Render();
            bool shot = screenshot != null && frames > 0 && drawn == frames - 1;
            if (shot) SaveScreenshot(screenshot);
            else
            {
                _profile.Mark("acquire");
                _window.Gpu.BeginFrame(present: true);
                _profile.Mark("scene");
                _viewport.RenderView();
                _profile.Mark("ui draw");
                _gui.Renderer.Render(ImGui.GetDrawData(), _window.Gpu.Swapchain, EditorTheme.Base);
                _profile.Mark("submit");
                _window.Flip();
            }
            _profile.EndFrame();
            CountFps(dt);
            if (Profiling && now - report > 2.0)
            {
                report = now;
                Log.Info($"[Editor] {_fps:0} fps, {_window.Width}x{_window.Height}, viewport {_viewport.ViewSize.X:0}x{_viewport.ViewSize.Y:0}"
                    + $"{Environment.NewLine}{_profile.Report()}{Environment.NewLine}  renderer:{Environment.NewLine}{_renderer.Profiler.Report()}");
            }
            if (++drawn >= frames && frames > 0) break;
        }
    }

    ScriptedInput _script;

    /// <summary>Mouse and keys played into the UI for scripted checks (RAT_EDITOR_SCRIPT), separated by ';':
    /// <c>x,z</c> clicks that point of the plan inside a building, <c>x,z&gt;x,z</c> drags between two, <c>hover:x,z</c>
    /// moves the mouse there, <c>key:Escape</c>
    /// presses a key, <c>tool:wall</c> picks an inside tool, <c>storey:1</c> goes to a storey, <c>wait</c> does nothing for a step, <c>bake</c> builds the lighting (later steps
    /// wait for it), <c>bakebg</c> starts building it and goes on, <c>preview</c> makes the quick preview.</summary>
    public void PlayScript(string script) => _script = new ScriptedInput(script);

    sealed class ScriptedInput(string script)
    {
        readonly string[] _steps = script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        const int StepFrames = 6;
        int Start = 15;
        bool _awaitBuild;

        static Vector2 Point(string s)
        {
            var v = s.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return new Vector2(v[0], v[1]);
        }

        public void Feed(int frame, EditorApp app)
        {
            if (frame < Start) return;
            if (_awaitBuild)
            {
                if (RenderScene.Of(app._ctx.World)?.Lighting != null)
                {
                    Start++;   // hold every later step back a frame
                    return;
                }
                _awaitBuild = false;
            }
            int step = (frame - Start) / StepFrames, sub = (frame - Start) % StepFrames;
            if (step >= _steps.Length) return;
            var io = ImGui.GetIO();
            string s = _steps[step];
            if (s.StartsWith("key:"))
            {
                if (sub < 2 && Enum.TryParse<ImGuiKey>(s[4..], true, out var key)) io.AddKeyEvent(key, sub == 0);
                return;
            }
            if (s.StartsWith("storey:"))
            {
                if (sub == 0 && int.TryParse(s[7..], out int storey)) app._ctx.Interior.SetStorey(storey);
                return;
            }
            if (s.StartsWith("tool:"))
            {
                if (sub == 0 && Enum.TryParse<InteriorTool>(s[5..], true, out var tool)) app._ctx.Interior.Tool = tool;
                return;
            }
            if (s == "wait") return;
            if (s is "bake" or "bakebg" or "preview")
            {
                if (sub == 0)
                {
                    app.BakeLighting(full: s != "preview");
                    _awaitBuild = s == "bake";
                }
                return;
            }
            if (s.StartsWith("cam:"))
            {
                // cam:x,y,z,yaw,pitch (a look from anywhere, also inside a building).
                var v = s[4..].Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var view = app._viewport.Camera.View;
                view.Position = new Vector3(v[0], v[1], v[2]);
                view.Yaw = v[3];
                view.Pitch = v[4];
                view.UpdateVectors();
                return;
            }
            if (s.StartsWith("hover:"))
            {
                if (sub == 0 && app._viewport.PlanToScreen(Point(s[6..])) is { } h) io.AddMousePosEvent(h.X, h.Y);
                return;
            }
            var parts = s.Split('>');
            Vector2? a, b;
            if (s.StartsWith("tile:"))
            {
                // A Build tile dragged to a point of the view given as fractions of its size: "tile:Wall>0.5,0.6".
                a = app._place.TileCentre(parts[0][5..]);
                b = app._viewport.FractionToScreen(Point(parts[1]));
            }
            else
            {
                a = app._viewport.PlanToScreen(Point(parts[0]));
                b = parts.Length > 1 ? app._viewport.PlanToScreen(Point(parts[1])) : a;
            }
            if (a is not { } pa || b is not { } pb) return;
            switch (sub)
            {
                case 0: io.AddMousePosEvent(pa.X, pa.Y); break;
                case 1: io.AddMouseButtonEvent(0, true); break;
                case 2: io.AddMousePosEvent((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2); break;
                case 3: io.AddMousePosEvent(pb.X, pb.Y); break;
                case 4: io.AddMouseButtonEvent(0, false); break;
            }
        }
    }

    void SaveScreenshot(string path)
    {
        using var tex = GpuTexture.Create("editor shot", _window.Width, _window.Height, _window.Gpu.SwapchainFormat,
            SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET);
        _window.Gpu.BeginFrame(present: false);
        _viewport.RenderView();
        _gui.Renderer.Render(ImGui.GetDrawData(), tex, EditorTheme.Base);
        _window.Gpu.EndFrame();
        Screenshot.Save(path, tex);
        Log.Info($"[Editor] screenshot {path}");
    }

    void CountFps(float dt)
    {
        _frames++;
        _fpsTime += dt;
        if (_fpsTime < 0.5) return;
        _fps = (float)(_frames / _fpsTime);
        _frames = 0;
        _fpsTime = 0;
    }

    /// <summary>Rebuilds the lightmaps a moment after edits stop (never mid-drag).</summary>
    void AutoBake(double now)
    {
        if (!_ctx.Settings.AutoBake || _ctx.Undo.IsOpen || now - _lastEdit < 1.0) return;
        if (RenderScene.Of(_ctx.World) is { Lighting: not null }) return;   // the build under way does better
        if (RenderScene.Of(_ctx.World) is { LightingDirty: true }) BakeLighting(full: false);
        _lastEdit = double.MaxValue;
    }

    void HandleEvent(InputEvent e)
    {
        if (e.Type == InputEventType.MouseMove && _window.RelativeMouse) _viewport.MouseDelta += new Vector2(e.DX, e.DY);
        _gui.HandleEvent(e);
    }

    // ---------------------------------------------------------------- UI

    void DrawUI()
    {
        MenuBar();
        var vp = ImGui.GetMainViewport();
        float toolbarH = MathF.Round(ImGui.GetFontSize() * 2.6f), statusH = MathF.Round(ImGui.GetFrameHeight() * 1.05f);
        Toolbar(vp.WorkPos, new Vector2(vp.WorkSize.X, toolbarH));
        StatusBar(new Vector2(vp.WorkPos.X, vp.WorkPos.Y + vp.WorkSize.Y - statusH), new Vector2(vp.WorkSize.X, statusH));

        var hostPos = vp.WorkPos + new Vector2(0, toolbarH);
        var hostSize = new Vector2(vp.WorkSize.X, vp.WorkSize.Y - toolbarH - statusH);
        ImGui.SetNextWindowPos(hostPos);
        ImGui.SetNextWindowSize(hostSize);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(4, 4) * _gui.Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.Begin("##dockhost", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBringToFrontOnFocus |
            ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBackground);
        ImGui.PopStyleVar(2);
        uint dock = ImGui.GetID("EditorDock");
        if (_buildLayout)
        {
            BuildLayout(dock, hostSize);
            _buildLayout = false;
        }
        ImGui.DockSpace(dock, Vector2.Zero, ImGuiDockNodeFlags.None);
        ImGui.End();

        _viewport.Draw(ImGui.GetIO().DeltaTime);
        _outliner.Draw();
        _details.Draw();
        _place.Draw();
        _content.Draw();
        Shortcuts();
        RoomDeleteMenu();
        SavePrompt();
        UpdateTitle();
    }

    static class Dock
    {
        [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl)] public static extern uint igDockBuilderAddNode(uint id, ImGuiDockNodeFlags flags);
        [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl)] public static extern void igDockBuilderRemoveNode(uint id);
        [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl)] public static extern void igDockBuilderSetNodeSize(uint id, Vector2 size);
        [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl)] public static extern uint igDockBuilderSplitNode(uint id, ImGuiDir dir, float ratio, uint* atDir, uint* opposite);
        [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl)] public static extern void igDockBuilderDockWindow(byte* name, uint id);
        [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl)] public static extern void igDockBuilderFinish(uint id);

        public static void Window(string name, uint id)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(name + "\0");
            fixed (byte* p = bytes) igDockBuilderDockWindow(p, id);
        }
    }

    /// <summary>The first-run arrangement: Place left, Outliner over Details right, Content under the viewport.</summary>
    static void BuildLayout(uint dock, Vector2 size)
    {
        const ImGuiDockNodeFlags DockSpaceNode = (ImGuiDockNodeFlags)(1 << 10);
        Dock.igDockBuilderRemoveNode(dock);
        Dock.igDockBuilderAddNode(dock, DockSpaceNode);
        Dock.igDockBuilderSetNodeSize(dock, size);
        uint left, rest, right, centre, outliner, details, bottom, view;
        Dock.igDockBuilderSplitNode(dock, ImGuiDir.Left, 0.2f, &left, &rest);
        Dock.igDockBuilderSplitNode(rest, ImGuiDir.Right, 0.25f, &right, &centre);
        Dock.igDockBuilderSplitNode(right, ImGuiDir.Up, 0.4f, &outliner, &details);
        Dock.igDockBuilderSplitNode(centre, ImGuiDir.Down, 0.24f, &bottom, &view);
        Dock.Window("Place", left);
        Dock.Window("Outliner", outliner);
        Dock.Window("Details", details);
        Dock.Window("Content", bottom);
        Dock.Window("Viewport", view);
        Dock.igDockBuilderFinish(dock);
    }

    void MenuBar()
    {
        if (!ImGui.BeginMainMenuBar()) return;
        if (ImGui.BeginMenu("File"))
        {
            if (ImGui.MenuItem("New level", "Ctrl+N")) AskToSave(NewLevel);
            if (ImGui.MenuItem("Open...", "Ctrl+O")) OpenDialog();
            if (ImGui.MenuItem("Save", "Ctrl+S")) Save();
            if (ImGui.MenuItem("Save as...", "Ctrl+Shift+S")) SaveAs();
            ImGui.Separator();
            if (ImGui.MenuItem("Quit")) AskToSave(() => _quit = true);
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("Edit"))
        {
            if (ImGui.MenuItem(_ctx.Undo.UndoName is { } u ? $"Undo {u}" : "Undo", "Ctrl+Z", false, _ctx.Undo.CanUndo)) _ctx.Undo.Undo();
            if (ImGui.MenuItem(_ctx.Undo.RedoName is { } r ? $"Redo {r}" : "Redo", "Ctrl+Y", false, _ctx.Undo.CanRedo)) _ctx.Undo.Redo();
            ImGui.Separator();
            if (ImGui.MenuItem("Duplicate", "Ctrl+D", false, _ctx.Selection.Count > 0)) DuplicateSelected();
            if (ImGui.MenuItem("Delete", "Delete", false, _ctx.Selection.Count > 0)) DeleteSelected();
            if (ImGui.MenuItem("Select all", "Ctrl+A")) SelectAll();
            if (ImGui.MenuItem("Snap to grid", "Shift+G", false, _ctx.Selection.Count > 0 || _ctx.Interior.Selection.Count > 0)) SnapSelectionToGrid();
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("View"))
        {
            var s = _ctx.Settings;
            ImGui.MenuItem("Grid", "G", ref s.ShowGrid);
            ImGui.MenuItem("Icons", null, ref s.ShowIcons);
            if (ImGui.MenuItem("Frame selection", "F", false, _ctx.Selection.Count > 0)) _viewport.FrameSelection();
            ImGui.Separator();
            if (ImGui.MenuItem("Reset layout")) _buildLayout = true;
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("Build"))
        {
            var building = _ctx.Selection.Primary as Rat.Building.BuildingActor;
            if (_ctx.Interior.Active)
            {
                if (ImGui.MenuItem("Leave the building", "Esc")) _ctx.Interior.Leave();
            }
            else if (ImGui.MenuItem("Go inside the building", "Enter", false, building != null)) _ctx.Interior.Enter(building);
            ImGui.Separator();
            if (ImGui.MenuItem("Build lighting", "Ctrl+B")) BakeLighting();
            if (ImGui.MenuItem("Preview lighting")) BakeLighting(full: false);
            ImGui.MenuItem("Bake automatically after edits", null, ref _ctx.Settings.AutoBake);
            ImGui.EndMenu();
        }
        ImGui.EndMainMenuBar();
    }

    void SelectAll() => _ctx.Selection.SetMany(_ctx.World.Actors.Where(a => !a.IsTransient && a is not WorldSettings).ToList());

    void Toolbar(Vector2 pos, Vector2 size)
    {
        ImGui.SetNextWindowPos(pos);
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, (size.Y - MathF.Round(ImGui.GetFontSize() * 1.75f)) / 2));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(4, 0) * _gui.Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorTheme.Base);
        ImGui.Begin("##toolbar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav);
        // A lit top edge and a shadow below the bar: it sits above the panels.
        var dl = ImGui.GetWindowDrawList();
        dl.AddLine(pos + new Vector2(0, size.Y - 1), pos + size - new Vector2(0, 1), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.7f)));
        var s = _ctx.Settings;

        if (Widgets.ToolButton("new", Icon.New, "New level (Ctrl+N)")) AskToSave(NewLevel);
        ImGui.SameLine();
        if (Widgets.ToolButton("open", Icon.Open, "Open a level (Ctrl+O)")) OpenDialog();
        ImGui.SameLine();
        if (Widgets.ToolButton("save", Icon.Save, "Save (Ctrl+S)", false, _ctx.Undo.Dirty || _ctx.LevelPath == null)) Save();
        ImGui.SameLine();
        Widgets.Divider();
        ImGui.SameLine();
        if (Widgets.ToolButton("undo", Icon.Undo, _ctx.Undo.UndoName is { } un ? $"Undo {un} (Ctrl+Z)" : "Undo (Ctrl+Z)", false, _ctx.Undo.CanUndo)) _ctx.Undo.Undo();
        ImGui.SameLine();
        if (Widgets.ToolButton("redo", Icon.Redo, _ctx.Undo.RedoName is { } rn ? $"Redo {rn} (Ctrl+Y)" : "Redo (Ctrl+Y)", false, _ctx.Undo.CanRedo)) _ctx.Undo.Redo();
        ImGui.SameLine();
        Widgets.Divider();
        ImGui.SameLine();
        if (Widgets.ToolButton("select", Icon.Select, "Select (Q)", s.Tool == TransformTool.Select)) s.Tool = TransformTool.Select;
        ImGui.SameLine();
        if (Widgets.ToolButton("move", Icon.Move, "Move (W)", s.Tool == TransformTool.Move)) s.Tool = TransformTool.Move;
        ImGui.SameLine();
        if (Widgets.ToolButton("rotate", Icon.Rotate, "Rotate (E)", s.Tool == TransformTool.Rotate)) s.Tool = TransformTool.Rotate;
        ImGui.SameLine();
        if (Widgets.ToolButton("scale", Icon.Scale, "Scale (R)", s.Tool == TransformTool.Scale)) s.Tool = TransformTool.Scale;
        ImGui.SameLine();
        if (Widgets.ToolButton("space", s.LocalSpace ? Icon.Local : Icon.World, s.LocalSpace ? "Local axes (click for world)" : "World axes (click for local)")) s.LocalSpace = !s.LocalSpace;
        ImGui.SameLine();
        Widgets.Divider();
        ImGui.SameLine();
        if (Widgets.ToolButton("gridsnap", Icon.Grid, "Snap to the grid", s.GridSnap)) s.GridSnap = !s.GridSnap;
        ImGui.SameLine();
        StepCombo("##grid", EditorSettings.GridSizes, ref s.GridSize, v => v < 1 ? $"{v * 100:0} cm" : $"{v:0.#} m");
        ImGui.SameLine();
        if (Widgets.ToolButton("anglesnap", Icon.Angle, "Snap rotation", s.AngleSnap)) s.AngleSnap = !s.AngleSnap;
        ImGui.SameLine();
        StepCombo("##angle", EditorSettings.AngleSteps, ref s.AngleStep, v => $"{v:0}°");
        ImGui.SameLine();
        Widgets.Divider();
        ImGui.SameLine();
        if (Widgets.TextButton("Build lighting", Icon.Bake, false, "Bake the light properly: bounced between surfaces, the sky shadowed by roofs and walls (Ctrl+B). Edits get a quick preview by themselves.")) BakeLighting();
        ImGui.SameLine();
        // Play In Editor arrives with the content browser (step 4): shown so the bar has its final shape.
        ImGui.SetCursorPosX(ImGui.GetWindowWidth() - ImGui.CalcTextSize("Play").X - ImGui.GetFontSize() * 3.2f);
        ImGui.BeginDisabled();
        Widgets.TextButton("Play", Icon.Play, false, null, accent: true);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Play In Editor: coming with the next step");
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
    }

    void StepCombo(string id, float[] steps, ref float value, Func<float, string> text)
    {
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 4.6f);
        var pad = ImGui.GetStyle().FramePadding;
        float h = MathF.Round(ImGui.GetFontSize() * 1.75f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(pad.X, (h - ImGui.GetFontSize()) / 2));
        if (ImGui.BeginCombo(id, text(value)))
        {
            foreach (var v in steps)
                if (ImGui.Selectable(text(v), v == value)) value = v;
            ImGui.EndCombo();
        }
        ImGui.PopStyleVar();
    }

    void StatusBar(Vector2 pos, Vector2 size)
    {
        ImGui.SetNextWindowPos(pos);
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10 * _gui.Scale, (size.Y - ImGui.GetFontSize()) / 2));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorTheme.Base);
        ImGui.Begin("##status", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav);
        ImGui.GetWindowDrawList().AddLine(pos, pos + new Vector2(size.X, 0), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.05f)));
        ImGui.PushFont(_gui.Small);
        string hint = _viewport.Flying ? "WASD move  ·  Q/E down/up  ·  wheel: speed  ·  Shift: faster"
            : _viewport.InteriorHint ?? "Double-click a building to go inside  ·  Right-drag: look and fly  ·  Middle-drag: pan  ·  Wheel: zoom  ·  Alt+drag: orbit  ·  F: frame  ·  Q/W/E/R: select/move/rotate/scale";
        bool recent = Environment.TickCount64 / 1000.0 - _ctx.StatusTime < 6 && _ctx.Status.Length > 0;
        var scene = RenderScene.Of(_ctx.World);
        string right = $"{_ctx.World.Actors.Count(a => !a.IsTransient)} actors  ·  {(scene?.Lighting != null ? "building lighting" : scene?.LightingDirty == true ? "lighting needs a bake" : scene?.FullLighting == true ? "lighting built" : "preview lighting")}  ·  {_fps:0} fps";
        float rightX = ImGui.GetWindowWidth() - ImGui.CalcTextSize(right).X - 10 * _gui.Scale;
        var job = scene?.Lighting;
        string progress = job != null ? $"{job.Stage}  {job.Progress * 100:0}%" : null;
        // The left text stops short of whatever is on the right.
        float leftEnd = pos.X + (job != null ? BuildProgressX(progress, rightX) : rightX) - 16 * _gui.Scale;
        ImGui.PushClipRect(pos, new Vector2(leftEnd, pos.Y + size.Y), true);
        ImGui.TextColored(recent ? EditorTheme.Amber : EditorTheme.TextDim, Literal(recent ? _ctx.Status : hint));
        ImGui.PopClipRect();
        if (job != null) BuildProgress(progress, rightX);
        ImGui.SameLine(rightX);
        ImGui.TextColored(scene?.LightingDirty == true && scene.Lighting == null ? EditorTheme.Amber : EditorTheme.TextDim, right);
        ImGui.PopFont();
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }

    /// <summary>The lighting build's bar in the status line, ending just left of <paramref name="endX"/>: the stage,
    /// how far along, and a way to stop it.</summary>
    void BuildProgress(string label, float endX)
    {
        var job = RenderScene.Of(_ctx.World).Lighting;
        float s = _gui.Scale, h = ImGui.GetFontSize();
        float barW = 220 * s, gap = 14 * s;
        float labelW = ImGui.CalcTextSize(label).X;
        float x = BuildProgressX(label, endX);
        ImGui.SameLine(x);
        ImGui.TextColored(EditorTheme.Text, Literal(label));
        ImGui.SameLine(x + labelW + 8 * s);
        var min = ImGui.GetCursorScreenPos() + new Vector2(0, h * 0.3f);
        var max = min + new Vector2(barW, h * 0.45f);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.08f)), 3 * s);
        float fill = (float)Math.Clamp(job.Progress, 0, 1);
        if (fill > 0) dl.AddRectFilled(min, new Vector2(min.X + barW * fill, max.Y), ImGui.GetColorU32(EditorTheme.Amber), 3 * s);
        ImGui.Dummy(new Vector2(barW, h));
        ImGui.SameLine(x + labelW + 8 * s + barW + gap);
        float cancelW = ImGui.CalcTextSize("Cancel").X;
        ImGui.PushStyleColor(ImGuiCol.Text, ImGui.IsMouseHoveringRect(ImGui.GetCursorScreenPos(), ImGui.GetCursorScreenPos() + new Vector2(cancelW, h)) ? EditorTheme.Text : EditorTheme.TextDim);
        if (ImGui.Selectable("Cancel", false, ImGuiSelectableFlags.None, new Vector2(cancelW, h))) CancelLighting();
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stop building the lighting (what's lit now stays). Ctrl+B starts again.");
    }

    /// <summary>Where the build's bar (its label first) starts, ending at <paramref name="endX"/>.</summary>
    float BuildProgressX(string label, float endX)
    {
        float s = _gui.Scale;
        return endX - 14 * s - ImGui.CalcTextSize("Cancel").X - 14 * s - 220 * s - 8 * s - ImGui.CalcTextSize(label).X;
    }

    /// <summary>Text shown as is (ImGui reads '%' as a format).</summary>
    static string Literal(string text) => text.Replace("%", "%%");

    void Shortcuts()
    {
        var io = ImGui.GetIO();
        if (ImGuiLayer.WantsText || _viewport.Flying || _ctx.Interior.RoomsToDelete != null) return;
        bool Pressed(ImGuiKey k) => ImGui.IsKeyPressed(k, false);
        if (io.KeyCtrl)
        {
            if (Pressed(ImGuiKey.Z)) { if (io.KeyShift) _ctx.Undo.Redo(); else _ctx.Undo.Undo(); }
            if (Pressed(ImGuiKey.Y)) _ctx.Undo.Redo();
            if (Pressed(ImGuiKey.S)) { if (io.KeyShift) SaveAs(); else Save(); }
            if (Pressed(ImGuiKey.O)) OpenDialog();
            if (Pressed(ImGuiKey.N)) AskToSave(NewLevel);
            if (Pressed(ImGuiKey.D) && !_ctx.Interior.Active) DuplicateSelected();
            if (Pressed(ImGuiKey.A) && !_ctx.Interior.Active) SelectAll();
            if (Pressed(ImGuiKey.B)) BakeLighting();
            return;
        }
        if (Pressed(ImGuiKey.Delete))
        {
            // Inside a building, Delete removes the selected wall, door or hole, never the building.
            if (_ctx.Interior.Active) _ctx.Interior.DeleteSelected();
            else DeleteSelected();
        }
        if (Pressed(ImGuiKey.Enter) && !_ctx.Interior.Active && _ctx.Selection.Primary is Rat.Building.BuildingActor b) _ctx.Interior.Enter(b);
        if (Pressed(ImGuiKey.G) && io.KeyShift) SnapSelectionToGrid();
        else if (Pressed(ImGuiKey.G) && !io.KeyAlt) _ctx.Settings.ShowGrid = !_ctx.Settings.ShowGrid;
    }

    /// <summary>Puts whatever is picked on the grid (Shift+G): inside a building, its picked walls, corners, rooms,
    /// doors and the rest (<see cref="InteriorEditor.SnapSelectionToGrid"/>); otherwise the picked actors' positions.
    /// At the grid's size even with grid snapping off: asking for it is the point.</summary>
    public void SnapSelectionToGrid()
    {
        if (_ctx.Interior.Active)
        {
            _ctx.Interior.SnapSelectionToGrid();
            return;
        }
        var actors = _ctx.Selection.Actors.Where(x => x is not WorldSettings).ToList();
        if (actors.Count == 0)
        {
            _ctx.Notify("Pick something to put on the grid");
            return;
        }
        float g = MathF.Max(1e-3f, _ctx.Settings.GridSize);
        static float On(float v, float g) => MathF.Round(v / g) * g;
        _ctx.Undo.Begin(actors.Count == 1 ? $"Snap {actors[0].Name} to grid" : $"Snap {actors.Count} actors to grid");
        try
        {
            foreach (var actor in actors)
            {
                var t = actor.ActorTransform;
                var at = new Vector3(On(t.Location.X, g), On(t.Location.Y, g), On(t.Location.Z, g));
                if (at == t.Location) continue;
                _ctx.Undo.Modify(actor);
                actor.ActorTransform = new Transform(at, t.Rotation, t.Scale);
                if (actor is Rat.Building.BuilderActor builder) builder.RerunConstruction();
            }
        }
        finally
        {
            _ctx.Undo.End();
        }
        _ctx.Notify($"On the {g:0.##} m grid");
    }

    /// <summary>Delete on rooms inside a building asks how, at the mouse: made empty space (the walls stay), merged into
    /// a room next door (the walls between go), or removed from the building where it can go round them.</summary>
    void RoomDeleteMenu()
    {
        var inside = _ctx.Interior;
        const string id = "Delete room";
        if (inside.RoomsToDelete is not { } points || !inside.Active)
        {
            inside.CancelRoomDelete();
            return;
        }
        if (!ImGui.IsPopupOpen(id)) ImGui.OpenPopup(id);
        if (!ImGui.BeginPopup(id))
        {
            inside.CancelRoomDelete();   // clicked away
            return;
        }
        var b = inside.Building;
        var rooms = points.Select(p => b.RoomAt(inside.Storey, p)).Where(r => r != null).Distinct().ToList();
        bool one = rooms.Count == 1;
        Action chosen = null;
        ImGui.TextColored(EditorTheme.TextDim, one ? rooms[0].Name : $"{rooms.Count} rooms");
        ImGui.Separator();
        if (inside.AllEmpty(points))
        {
            if (ImGui.MenuItem(one ? "Make it a room again" : "Make them rooms again")) chosen = () => inside.EmptyRooms(points, false);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Floor, ceiling, lights and roof built for it again");
        }
        else
        {
            if (ImGui.MenuItem(one ? "Make it empty space" : "Make them empty space")) chosen = () => inside.EmptyRooms(points);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The walls stay; nothing else is built for it: no floor (on the ground floor), no lights,\nand the roof open over it (on the top storey). Empty in its details brings it back.");
        }
        if (one)
        {
            foreach (var (room, length, _) in inside.MergeTargets(points[0]))
            {
                var into = InteriorEditor.LabelPoint(room.Area);
                if (ImGui.MenuItem($"Merge into {room.Name}", $"{length:0.#} m of wall")) chosen = () => inside.MergeRoom(points[0], into);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"The walls between them go: one room, {room.Name}");
            }
        }
        string why = one ? inside.WhyNotRemove(points[0]) : points.All(p => inside.WhyNotRemove(p) != null) ? "None of them can be: make them empty space instead" : null;
        if (ImGui.MenuItem(one ? "Remove it from the building" : "Remove them from the building", null, false, why == null))
            chosen = () => { foreach (var p in points) if (b.RoomAt(inside.Storey, p) != null) inside.RemoveRoom(p); };
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(why ?? "Its walls and what's in it go; the building's outline goes round where it was");
        if (chosen != null || ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            ImGui.CloseCurrentPopup();
            inside.CancelRoomDelete();
        }
        ImGui.EndPopup();
        chosen?.Invoke();
    }

    void SavePrompt()
    {
        if (_afterSavePrompt != null && !ImGui.IsPopupOpen("Unsaved changes")) ImGui.OpenPopup("Unsaved changes");
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f));
        if (!ImGui.BeginPopupModal("Unsaved changes", ImGuiWindowFlags.AlwaysAutoResize)) return;
        ImGui.Text($"Save the changes to {_ctx.LevelName} first?");
        ImGui.Spacing();
        void Finish(bool run)
        {
            var then = _afterSavePrompt;
            _afterSavePrompt = null;
            _quitAsked = false;
            ImGui.CloseCurrentPopup();
            if (run) then?.Invoke();
        }
        if (Widgets.TextButton("Save")) { if (Save()) Finish(true); else Finish(false); }
        ImGui.SameLine();
        if (Widgets.TextButton("Don't save")) Finish(true);
        ImGui.SameLine();
        if (Widgets.TextButton("Cancel")) Finish(false);
        ImGui.EndPopup();
    }

    public void Dispose()
    {
        _viewport.Dispose();
        _gui.Dispose();
    }
}

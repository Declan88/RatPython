using System.Diagnostics;
using System.Runtime.InteropServices;
using Rat.Core;
using Rat.Rhi;
using SDL;
using StbImageSharp;
using static SDL.SDL3;

namespace Rat.Platform;

public enum InputEventType
{
    KeyDown, KeyUp, Text, MouseMove, MouseDown, MouseUp, MouseWheel,
    GamepadAdded, GamepadRemoved, GamepadButtonDown, GamepadButtonUp, GamepadAxis,
    Resized, FocusLost, FocusGained, DisplayChanged,
}

/// <summary>One input/window event, already translated off SDL's types.</summary>
public struct InputEvent
{
    public InputEventType Type;
    public Key Key;
    public bool Repeat;
    public KeyMods Mods;
    public float X, Y, DX, DY;      // mouse position (window pixels) and relative motion
    public int Button;              // mouse: 1 left, 2 middle, 3 right (pygame numbering); gamepad: GamepadButton
    public float WheelX, WheelY;
    public string Text;
    public uint GamepadId;
    public int Axis;
    public float AxisValue;
    public int Width, Height;       // Resized
}

[Flags]
public enum KeyMods { None = 0, Shift = 1, Ctrl = 2, Alt = 4, Gui = 8 }

/// <summary>
/// The SDL3 window and its GPU device (SDL GPU on Vulkan), event pump and frame pacing - port of Modules/Window/window.py.
///
/// Frame pacing is the Python game's: the game loop (input, physics, logic) runs FPS_HEADROOM above the chosen
/// display rate, while frames are only drawn and shown at the display rate (<see cref="PresentDue"/>), so what
/// is shown is always fresh. Waits sleep most of the way and spin the last moment.
/// </summary>
public sealed unsafe class Window : IDisposable
{
    public const int FpsHeadroom = 60;

    private readonly SDL_Window* _window;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTime;
    private double _fpsTimer;
    private int _presents;
    private int _loops;
    private double? _nextFrame, _nextPresent;
    private bool _relativeMouse;

    public GpuDevice Gpu { get; }
    public string Title { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool Fullscreen { get; private set; }
    public int VSync => Gpu.VSync ? 1 : 0;
    public float RefreshRate { get; private set; } = 60f;
    /// <summary>Loop rate cap (null = uncapped).</summary>
    public float? MaxFps { get; set; }
    /// <summary>Rate frames are drawn and shown at (null = every loop).</summary>
    public float? DisplayFps { get; set; }
    public string Renderer { get; }
    public bool HasFocus { get; private set; } = true;

    public readonly bool[] KeysDown = new bool[(int)Key.Count];
    public float MouseX, MouseY;
    public uint MouseButtons;   // bit n = pygame button n held

    public Window(int width, int height, string title, bool fullscreen = true, bool resizable = true, string icon = null)
    {
        Title = title;
        // SDL's own messages (GPU backend errors, debug-mode validation) go to log.txt with ours, not to a console a
        // release build doesn't have.
        SDL_SetLogOutputFunction(&SdlLog, IntPtr.Zero);
        SDL_SetLogPriority((int)SDL_LogCategory.SDL_LOG_CATEGORY_GPU, SDL_LogPriority.SDL_LOG_PRIORITY_WARN);
        SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");
        SDL_SetHint(SDL_HINT_MOUSE_RELATIVE_MODE_CENTER, "1");
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_GAMEPAD | SDL_InitFlags.SDL_INIT_AUDIO))
            throw new InvalidOperationException("SDL_Init failed: " + SDL_GetError());

        // The GPU backend first: only a Vulkan device wants a Vulkan window.
        bool debug = Environment.GetEnvironmentVariable("RAT_GPU_DEBUG") != null;
        var device = GpuDevice.CreateDevice(debug);
        var flags = SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY;
        if (SDL_GetGPUDeviceDriver(device) == "vulkan") flags |= SDL_WindowFlags.SDL_WINDOW_VULKAN;
        if (resizable) flags |= SDL_WindowFlags.SDL_WINDOW_RESIZABLE;
        _window = SDL_CreateWindow(title, width, height, flags);
        if (_window == null) throw new InvalidOperationException("SDL_CreateWindow failed: " + SDL_GetError());
        if (fullscreen) SetFullscreen(true);

        // SDL picks the dedicated GPU on hybrid laptops (Vulkan: discrete devices first; D3D12: the high-performance
        // adapter).
        Gpu = new GpuDevice(device, _window, debug);
        Renderer = Gpu.Driver;
        NativeCrashLog.Context = () => GpuDevice.Current?.DescribeLastDraw();
        NativeCrashLog.Install();
        UpdateSize();
        RefreshRate = QueryRefreshRate();
        _lastTime = Now;
    }

    private static readonly Dictionary<string, int> SdlLogCounts = [];

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void SdlLog(IntPtr userdata, int category, SDL_LogPriority priority, byte* message)
    {
        var text = "[SDL] " + System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)message);
        // Some backends warn on every texture upload: keep the first few of each message.
        lock (SdlLogCounts)
        {
            int seen = SdlLogCounts.GetValueOrDefault(text) + 1;
            SdlLogCounts[text] = seen;
            if (seen > 3) return;
            if (seen == 3) text += " (repeats not logged)";
        }
        if (priority >= SDL_LogPriority.SDL_LOG_PRIORITY_ERROR) Log.Error(text);
        else if (priority >= SDL_LogPriority.SDL_LOG_PRIORITY_WARN) Log.Warn(text);
        else Log.Info(text);
    }

    public double Now => _clock.Elapsed.TotalSeconds;
    public nint Handle => (nint)_window;

    private void SetIcon(string path)
    {
        try
        {
            if (!Vfs.Exists(path)) return;
            var img = ImageResult.FromMemory(Vfs.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha);
            fixed (byte* p = img.Data)
            {
                var surface = SDL_CreateSurfaceFrom(img.Width, img.Height, SDL_PixelFormat.SDL_PIXELFORMAT_ABGR8888, (nint)p, img.Width * 4);
                if (surface != null)
                {
                    SDL_SetWindowIcon(_window, surface);
                    SDL_DestroySurface(surface);
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn("window icon: " + e.Message);
        }
    }

    private void UpdateSize()
    {
        int w, h;
        SDL_GetWindowSizeInPixels(_window, &w, &h);
        Width = Math.Max(1, w);
        Height = Math.Max(1, h);
    }

    private float QueryRefreshRate()
    {
        var display = SDL_GetDisplayForWindow(_window);
        var mode = SDL_GetCurrentDisplayMode(display);
        return mode != null && mode->refresh_rate > 0 ? mode->refresh_rate : 60f;
    }

    public void SetTitle(string title)
    {
        Title = title;
        SDL_SetWindowTitle(_window, title);
    }

    public void ToggleFullscreen() => SetFullscreen(!Fullscreen);

    /// <summary>Fullscreen is exclusive, at the display's own (desktop) mode: the driver can then flip frames straight
    /// to the screen instead of going through the desktop compositor.</summary>
    public void SetFullscreen(bool on)
    {
        Fullscreen = on;
        if (on)
        {
            var mode = SDL_GetDesktopDisplayMode(SDL_GetDisplayForWindow(_window));
            if (mode != null) SDL_SetWindowFullscreenMode(_window, mode);
        }
        SDL_SetWindowFullscreen(_window, on);
        SDL_SyncWindow(_window);
        UpdateSize();
        RefreshRate = QueryRefreshRate();
    }

    public void ToggleVSync() => Gpu.SetVSync(!Gpu.VSync);

    /// <summary>Captured mouse (FPS look): hidden, relative motion, confined to the window.</summary>
    public bool RelativeMouse
    {
        get => _relativeMouse;
        set
        {
            if (_relativeMouse == value) return;
            _relativeMouse = value;
            SDL_SetWindowRelativeMouseMode(_window, value);
        }
    }

    public void SetCursorVisible(bool visible)
    {
        if (visible) SDL_ShowCursor();
        else SDL_HideCursor();
    }

    public void WarpMouse(float x, float y) => SDL_WarpMouseInWindow(_window, x, y);

    public void StartTextInput() => SDL_StartTextInput(_window);
    public void StopTextInput() => SDL_StopTextInput(_window);

    public static string Clipboard
    {
        get => SDL_GetClipboardText() ?? "";
        set => SDL_SetClipboardText(value ?? "");
    }

    /// <summary>Call after any deliberate blocking stretch (a load): keeps it out of the next dt and drops the
    /// clicks made meanwhile.</summary>
    public void ResetFrameTimer()
    {
        _lastTime = Now;
        SDL_FlushEvents(SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN, SDL_EventType.SDL_EVENT_MOUSE_WHEEL);
    }

    /// <summary>Pumps SDL events into <paramref name="sink"/>. Returns false when the window was asked to close.
    /// <paramref name="dt"/> is the time since the last call.</summary>
    public bool PollEvents(Action<InputEvent> sink, out float dt)
    {
        double now = Now;
        dt = (float)(now - _lastTime);
        _lastTime = now;
        _loops++;
        bool running = true;
        SDL_Event e;
        while (SDL_PollEvent(&e))
        {
            var ev = new InputEvent();
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_QUIT:
                case SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED:
                    // Cmd+Q from a crouching (Cmd) player aiming (Q) on a Mac is not a real quit.
                    if (OperatingSystem.IsMacOS() && (SDL_GetModState() & SDL_Keymod.SDL_KMOD_GUI) != 0) continue;
                    running = false;
                    continue;
                case SDL_EventType.SDL_EVENT_KEY_DOWN:
                case SDL_EventType.SDL_EVENT_KEY_UP:
                {
                    bool down = e.key.down;
                    int sc = (int)e.key.scancode;
                    ev.Type = down ? InputEventType.KeyDown : InputEventType.KeyUp;
                    ev.Key = sc is > 0 and < (int)Key.Count ? (Key)sc : Key.Unknown;
                    ev.Repeat = e.key.repeat;
                    ev.Mods = TranslateMods(e.key.mod);
                    if (ev.Key != Key.Unknown) KeysDown[(int)ev.Key] = down;
                    break;
                }
                case SDL_EventType.SDL_EVENT_TEXT_INPUT:
                    ev.Type = InputEventType.Text;
                    ev.Text = Marshal.PtrToStringUTF8((nint)e.text.text) ?? "";
                    break;
                case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                    ev.Type = InputEventType.MouseMove;
                    ev.X = MouseX = e.motion.x * PixelScale;
                    ev.Y = MouseY = e.motion.y * PixelScale;
                    ev.DX = e.motion.xrel;
                    ev.DY = e.motion.yrel;
                    break;
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                {
                    bool down = e.button.down;
                    ev.Type = down ? InputEventType.MouseDown : InputEventType.MouseUp;
                    ev.Button = e.button.button; // SDL: 1 left, 2 middle, 3 right - same as pygame
                    ev.X = MouseX = e.button.x * PixelScale;
                    ev.Y = MouseY = e.button.y * PixelScale;
                    if (down) MouseButtons |= 1u << ev.Button;
                    else MouseButtons &= ~(1u << ev.Button);
                    break;
                }
                case SDL_EventType.SDL_EVENT_MOUSE_WHEEL:
                    ev.Type = InputEventType.MouseWheel;
                    ev.WheelX = e.wheel.x;
                    ev.WheelY = e.wheel.direction == SDL_MouseWheelDirection.SDL_MOUSEWHEEL_FLIPPED ? -e.wheel.y : e.wheel.y;
                    ev.X = MouseX;
                    ev.Y = MouseY;
                    break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_ADDED:
                    ev.Type = InputEventType.GamepadAdded;
                    ev.GamepadId = (uint)e.gdevice.which;
                    break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED:
                    ev.Type = InputEventType.GamepadRemoved;
                    ev.GamepadId = (uint)e.gdevice.which;
                    break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_UP:
                    ev.Type = e.gbutton.down ? InputEventType.GamepadButtonDown : InputEventType.GamepadButtonUp;
                    ev.GamepadId = (uint)e.gbutton.which;
                    ev.Button = e.gbutton.button;
                    break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_AXIS_MOTION:
                    ev.Type = InputEventType.GamepadAxis;
                    ev.GamepadId = (uint)e.gaxis.which;
                    ev.Axis = e.gaxis.axis;
                    ev.AxisValue = e.gaxis.value / 32767f;
                    break;
                case SDL_EventType.SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED:
                case SDL_EventType.SDL_EVENT_WINDOW_RESIZED:
                    UpdateSize();
                    ev.Type = InputEventType.Resized;
                    ev.Width = Width;
                    ev.Height = Height;
                    break;
                case SDL_EventType.SDL_EVENT_WINDOW_DISPLAY_CHANGED:
                    RefreshRate = QueryRefreshRate();
                    ev.Type = InputEventType.DisplayChanged;
                    break;
                case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_LOST:
                    HasFocus = false;
                    Array.Clear(KeysDown);
                    MouseButtons = 0;
                    ev.Type = InputEventType.FocusLost;
                    break;
                case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_GAINED:
                    HasFocus = true;
                    ev.Type = InputEventType.FocusGained;
                    break;
                default:
                    continue;
            }
            sink?.Invoke(ev);
        }

        _fpsTimer += dt;
        if (_fpsTimer >= 0.5)
        {
            double shown = _presents / _fpsTimer;
            double loop = _loops / _fpsTimer;
            _fpsTimer = 0;
            _presents = 0;
            _loops = 0;
            string vs = VSync != 0 ? "vsync on" : DisplayFps.HasValue ? $"limit {DisplayFps:0}" : "uncapped";
            SDL_SetWindowTitle(_window, $"{Title} - {shown:0} FPS (loop {loop:0}) - {vs}");
        }
        return running;
    }

    /// <summary>Window pixels per SDL mouse coordinate (hi-DPI: SDL reports mouse in window points).</summary>
    public float PixelScale
    {
        get
        {
            int w, h;
            SDL_GetWindowSize(_window, &w, &h);
            return w > 0 ? Width / (float)w : 1f;
        }
    }

    private static KeyMods TranslateMods(SDL_Keymod m)
    {
        var r = KeyMods.None;
        if ((m & SDL_Keymod.SDL_KMOD_SHIFT) != 0) r |= KeyMods.Shift;
        if ((m & SDL_Keymod.SDL_KMOD_CTRL) != 0) r |= KeyMods.Ctrl;
        if ((m & SDL_Keymod.SDL_KMOD_ALT) != 0) r |= KeyMods.Alt;
        if ((m & SDL_Keymod.SDL_KMOD_GUI) != 0) r |= KeyMods.Gui;
        return r;
    }

    public KeyMods Mods => TranslateMods(SDL_GetModState());

    /// <summary>Whether to draw and show a frame this loop (see the class summary). When false, skip drawing and
    /// call <see cref="Idle"/> instead of <see cref="Flip"/>.</summary>
    public bool PresentDue()
    {
        if (!DisplayFps.HasValue || VSync != 0)
        {
            _nextPresent = null;
            return true;
        }
        double now = Now;
        if (_nextPresent == null) return true;
        double loop = MaxFps.HasValue ? 1.0 / MaxFps.Value : 0.0;
        if (_nextPresent.Value - now > loop) return false;
        WaitUntil(_nextPresent.Value);
        return true;
    }

    /// <summary>Submits the frame (presenting it) and paces the loop.</summary>
    public void Flip()
    {
        Gpu.EndFrame();
        _presents++;
        if (DisplayFps.HasValue && VSync == 0)
        {
            double period = 1.0 / DisplayFps.Value;
            double now = Now;
            bool late = _nextPresent == null || now - _nextPresent.Value > period;
            _nextPresent = (late ? now : _nextPresent.Value) + period;
        }
        LimitFrameRate();
    }

    public void Idle() => LimitFrameRate();

    private void LimitFrameRate()
    {
        if (!MaxFps.HasValue || VSync != 0)
        {
            _nextFrame = null;
            return;
        }
        double period = 1.0 / MaxFps.Value;
        double now = Now;
        if (_nextFrame.HasValue && _nextFrame.Value > now)
        {
            WaitUntil(_nextFrame.Value);
            now = Now;
        }
        bool late = _nextFrame == null || now - _nextFrame.Value > period;
        _nextFrame = (late ? now : _nextFrame.Value) + period;
    }

    private void WaitUntil(double deadline)
    {
        double remaining = deadline - Now;
        if (remaining > 0.0015) Thread.Sleep(TimeSpan.FromSeconds(remaining - 0.001));
        while (Now < deadline) Thread.SpinWait(32);
    }

    /// <summary>Display rate for a frame-rate setting: the value itself, the refresh rate for 0, null (uncapped)
    /// for negative.</summary>
    public static float? DisplayRate(int setting, float refresh) => setting < 0 ? null : setting == 0 ? refresh : setting;

    /// <summary>Applies a player's frame-rate setting: the rate frames are shown at (0 = the monitor's refresh rate,
    /// below zero = uncapped), with the game loop running <see cref="FpsHeadroom"/> above it.</summary>
    public void SetFrameRate(int setting)
    {
        DisplayFps = DisplayRate(setting, RefreshRate);
        MaxFps = FrameRateLimit(setting, RefreshRate);
    }

    public static float? FrameRateLimit(int setting, float refresh)
    {
        var shown = DisplayRate(setting, refresh);
        return shown.HasValue ? shown.Value + FpsHeadroom : null;
    }

    public void Dispose()
    {
        Gpu.Dispose();
        SDL_DestroyWindow(_window);
        SDL_Quit();
    }
}

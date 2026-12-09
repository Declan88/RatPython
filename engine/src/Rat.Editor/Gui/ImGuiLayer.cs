using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using ImGuiNET;
using Rat.Core;
using Rat.Platform;

namespace Rat.Editor.Gui;

/// <summary>
/// Dear ImGui hooked to the engine's window: one context, fonts sized for the display's scale, the window's input
/// events fed to it, the clipboard, and the layout saved between sessions. <see cref="Renderer"/> draws its output.
/// </summary>
public sealed unsafe class ImGuiLayer : IDisposable
{
    readonly Window _window;
    nint _iniPath;

    public ImGuiRenderer Renderer { get; }
    /// <summary>UI scale: the display's (200% on a hi-DPI laptop).</summary>
    public float Scale { get; }
    public ImFontPtr Regular { get; private set; }
    public ImFontPtr Bold { get; private set; }
    public ImFontPtr Small { get; private set; }

    public ImGuiLayer(Window window, string layoutFile)
    {
        _window = window;
        ImGui.CreateContext();
        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.DockingEnable | ImGuiConfigFlags.NavEnableKeyboard;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        io.ConfigWindowsMoveFromTitleBarOnly = true;
        if (layoutFile != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(layoutFile)!);
            _iniPath = Marshal.StringToCoTaskMemUTF8(layoutFile);
            io.NativePtr->IniFilename = (byte*)_iniPath;
        }
        else io.NativePtr->IniFilename = null;

        var platform = ImGui.GetPlatformIO();
        platform.Platform_GetClipboardTextFn = (nint)(delegate* unmanaged[Cdecl]<nint, byte*>)&GetClipboard;
        platform.Platform_SetClipboardTextFn = (nint)(delegate* unmanaged[Cdecl]<nint, byte*, void>)&SetClipboard;

        Scale = Math.Clamp(SDL.SDL3.SDL_GetWindowDisplayScale((SDL.SDL_Window*)window.Handle), 1f, 4f);
        Renderer = new ImGuiRenderer();
        LoadFonts();
        EditorTheme.Apply(Scale);
        window.StartTextInput();
    }

    void LoadFonts()
    {
        var io = ImGui.GetIO();
        string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string Find(params string[] names) => names.Select(n => Path.Combine(fonts, n)).FirstOrDefault(File.Exists);
        string regular = Find("segoeui.ttf", "arial.ttf"), bold = Find("seguisb.ttf", "segoeuib.ttf", "arialbd.ttf");
        ImFontPtr Add(string path, float size) => path != null ? io.Fonts.AddFontFromFileTTF(path, MathF.Round(size * Scale)) : io.Fonts.AddFontDefault();
        Regular = Add(regular, 15f);
        Bold = Add(bold ?? regular, 15f);
        Small = Add(regular, 12.5f);
        Renderer.BuildFontAtlas();
    }

    /// <summary>Starts a UI frame for the window's current size.</summary>
    public void NewFrame(float dt)
    {
        var io = ImGui.GetIO();
        io.DisplaySize = new Vector2(_window.Width, _window.Height);
        io.DisplayFramebufferScale = Vector2.One;
        io.DeltaTime = MathF.Max(dt, 1e-4f);
        ImGui.NewFrame();
    }

    /// <summary>Whether ImGui wants the mouse or keyboard this frame (outside the 3D viewport).</summary>
    public static bool WantsMouse => ImGui.GetIO().WantCaptureMouse;
    public static bool WantsKeyboard => ImGui.GetIO().WantCaptureKeyboard;
    public static bool WantsText => ImGui.GetIO().WantTextInput;

    /// <summary>Feeds one window event to ImGui.</summary>
    public void HandleEvent(in InputEvent e)
    {
        var io = ImGui.GetIO();
        switch (e.Type)
        {
            case InputEventType.MouseMove:
                if (!_window.RelativeMouse) io.AddMousePosEvent(e.X, e.Y);
                break;
            case InputEventType.MouseDown:
            case InputEventType.MouseUp:
                int button = e.Button switch { 1 => 0, 3 => 1, 2 => 2, 4 => 3, 5 => 4, _ => -1 };
                if (button >= 0) io.AddMouseButtonEvent(button, e.Type == InputEventType.MouseDown);
                break;
            case InputEventType.MouseWheel:
                io.AddMouseWheelEvent(e.WheelX, e.WheelY);
                break;
            case InputEventType.KeyDown:
            case InputEventType.KeyUp:
                bool down = e.Type == InputEventType.KeyDown;
                io.AddKeyEvent(ImGuiKey.ModCtrl, (e.Mods & KeyMods.Ctrl) != 0);
                io.AddKeyEvent(ImGuiKey.ModShift, (e.Mods & KeyMods.Shift) != 0);
                io.AddKeyEvent(ImGuiKey.ModAlt, (e.Mods & KeyMods.Alt) != 0);
                io.AddKeyEvent(ImGuiKey.ModSuper, (e.Mods & KeyMods.Gui) != 0);
                var key = Map(e.Key);
                if (key != ImGuiKey.None) io.AddKeyEvent(key, down);
                break;
            case InputEventType.Text:
                if (!string.IsNullOrEmpty(e.Text)) io.AddInputCharactersUTF8(e.Text);
                break;
            case InputEventType.FocusGained:
            case InputEventType.FocusLost:
                io.AddFocusEvent(e.Type == InputEventType.FocusGained);
                break;
        }
    }

    static ImGuiKey Map(Key k)
    {
        if (k >= Key.A && k <= Key.Z) return ImGuiKey.A + (k - Key.A);
        if (k >= Key.D1 && k <= Key.D9) return ImGuiKey._1 + (k - Key.D1);
        if (k >= Key.F1 && k <= Key.F12) return ImGuiKey.F1 + (k - Key.F1);
        if (k >= Key.Kp1 && k <= Key.Kp9) return ImGuiKey.Keypad1 + (k - Key.Kp1);
        return k switch
        {
            Key.D0 => ImGuiKey._0, Key.Kp0 => ImGuiKey.Keypad0,
            Key.Return => ImGuiKey.Enter, Key.Escape => ImGuiKey.Escape, Key.Backspace => ImGuiKey.Backspace,
            Key.Tab => ImGuiKey.Tab, Key.Space => ImGuiKey.Space, Key.Minus => ImGuiKey.Minus, Key.Equals => ImGuiKey.Equal,
            Key.LeftBracket => ImGuiKey.LeftBracket, Key.RightBracket => ImGuiKey.RightBracket, Key.Backslash => ImGuiKey.Backslash,
            Key.Semicolon => ImGuiKey.Semicolon, Key.Apostrophe => ImGuiKey.Apostrophe, Key.Grave => ImGuiKey.GraveAccent,
            Key.Comma => ImGuiKey.Comma, Key.Period => ImGuiKey.Period, Key.Slash => ImGuiKey.Slash, Key.CapsLock => ImGuiKey.CapsLock,
            Key.Insert => ImGuiKey.Insert, Key.Home => ImGuiKey.Home, Key.PageUp => ImGuiKey.PageUp, Key.Delete => ImGuiKey.Delete,
            Key.End => ImGuiKey.End, Key.PageDown => ImGuiKey.PageDown, Key.Right => ImGuiKey.RightArrow, Key.Left => ImGuiKey.LeftArrow,
            Key.Down => ImGuiKey.DownArrow, Key.Up => ImGuiKey.UpArrow, Key.KpEnter => ImGuiKey.KeypadEnter,
            Key.KpPeriod => ImGuiKey.KeypadDecimal, Key.KpPlus => ImGuiKey.KeypadAdd, Key.KpMinus => ImGuiKey.KeypadSubtract,
            Key.KpMultiply => ImGuiKey.KeypadMultiply, Key.KpDivide => ImGuiKey.KeypadDivide,
            Key.LCtrl => ImGuiKey.LeftCtrl, Key.RCtrl => ImGuiKey.RightCtrl, Key.LShift => ImGuiKey.LeftShift,
            Key.RShift => ImGuiKey.RightShift, Key.LAlt => ImGuiKey.LeftAlt, Key.RAlt => ImGuiKey.RightAlt,
            Key.LGui => ImGuiKey.LeftSuper, Key.RGui => ImGuiKey.RightSuper,
            _ => ImGuiKey.None,
        };
    }

    // ---------------------------------------------------------------- clipboard (ImGui keeps the returned pointer
    // until the next call, so the last text lives here)

    static nint _clipboard;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte* GetClipboard(nint context)
    {
        if (_clipboard != 0) Marshal.FreeCoTaskMem(_clipboard);
        _clipboard = Marshal.StringToCoTaskMemUTF8(Window.Clipboard ?? "");
        return (byte*)_clipboard;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SetClipboard(nint context, byte* text)
    {
        try
        {
            Window.Clipboard = Marshal.PtrToStringUTF8((nint)text) ?? "";
        }
        catch (Exception e)
        {
            Log.Warn($"[Editor] clipboard: {e.Message}");
        }
    }

    public void Dispose()
    {
        _window.StopTextInput();
        if (_iniPath != 0) ImGui.SaveIniSettingsToDisk(Marshal.PtrToStringUTF8(_iniPath));
        Renderer.Dispose();
        ImGui.DestroyContext();
        if (_iniPath != 0) Marshal.FreeCoTaskMem(_iniPath);
    }

    /// <summary>ImGui's 32-bit colour from 0..1 components.</summary>
    public static uint Col(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);
    public static uint Col(float r, float g, float b, float a = 1f) => ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, a));
    public static string Utf8(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);
}

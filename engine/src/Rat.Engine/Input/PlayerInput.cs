using Rat.Platform;

namespace Rat.Framework;

/// <summary>
/// One physical input, parsed from its name: a keyboard key ("W", "LShift"), a mouse button ("MouseLeft",
/// "MouseRight", "MouseMiddle"), a mouse axis ("MouseX", "MouseY", "MouseWheel"), or a gamepad button or axis
/// ("Gamepad_A", "Gamepad_LeftX"). Names are what settings files store, so bindings stay rebindable.
/// </summary>
public readonly record struct InputKey(InputKey.Kind Type, int Code)
{
    public enum Kind : byte { None, Keyboard, MouseButton, MouseAxis, GamepadButton, GamepadAxis }

    public const int MouseX = 0, MouseY = 1, MouseWheel = 2, MouseWheelUp = 3, MouseWheelDown = 4;

    public static InputKey Parse(string name)
    {
        if (string.IsNullOrEmpty(name)) return default;
        switch (name)
        {
            case "MouseLeft": return new(Kind.MouseButton, 1);
            case "MouseMiddle": return new(Kind.MouseButton, 2);
            case "MouseRight": return new(Kind.MouseButton, 3);
            case "MouseX": return new(Kind.MouseAxis, MouseX);
            case "MouseY": return new(Kind.MouseAxis, MouseY);
            case "MouseWheel": return new(Kind.MouseAxis, MouseWheel);
            case "MouseWheelUp": return new(Kind.MouseAxis, MouseWheelUp);
            case "MouseWheelDown": return new(Kind.MouseAxis, MouseWheelDown);
        }
        if (name.StartsWith("Gamepad_", StringComparison.Ordinal))
        {
            var rest = name.AsSpan(8);
            if (Enum.TryParse<GamepadButton>(rest, out var b)) return new(Kind.GamepadButton, (int)b);
            if (Enum.TryParse<GamepadAxis>(rest, out var a)) return new(Kind.GamepadAxis, (int)a);
        }
        else if (Enum.TryParse<Key>(name, out var k) && k is > Key.Unknown and < Key.Count) return new(Kind.Keyboard, (int)k);
        Rat.Core.Log.Warn($"unknown input key '{name}'");
        return default;
    }

    public override string ToString() => Type switch
    {
        Kind.Keyboard => ((Key)Code).ToString(),
        Kind.MouseButton => Code switch { 1 => "MouseLeft", 2 => "MouseMiddle", 3 => "MouseRight", _ => $"Mouse{Code}" },
        Kind.MouseAxis => Code switch
        {
            MouseX => "MouseX", MouseY => "MouseY", MouseWheelUp => "MouseWheelUp", MouseWheelDown => "MouseWheelDown", _ => "MouseWheel",
        },
        Kind.GamepadButton => "Gamepad_" + (GamepadButton)Code,
        Kind.GamepadAxis => "Gamepad_" + (GamepadAxis)Code,
        _ => "None",
    };
}

/// <summary>A key feeding a named axis: held keys give their scale, mouse axes give motion this frame × scale.</summary>
public sealed record InputAxisMapping(string Axis, InputKey Key, float Scale = 1f);

/// <summary>A key triggering a named action (pressed / released).</summary>
public sealed record InputActionMapping(string Action, InputKey Key);

public enum InputEventKind { Pressed, Released }

/// <summary>
/// Named axis and action bindings of one object (Unreal's UInputComponent). Pawns fill theirs in
/// <see cref="Pawn.SetupPlayerInputComponent"/>; the PlayerController evaluates them every frame.
/// </summary>
public sealed class InputComponent
{
    internal readonly List<(string Axis, Action<float> Handler)> Axes = new();
    internal readonly List<(string Action, InputEventKind Kind, Action Handler)> Actions = new();

    public void BindAxis(string axis, Action<float> handler) => Axes.Add((axis, handler));
    public void BindAction(string action, InputEventKind kind, Action handler) => Actions.Add((action, kind, handler));

    public void Clear()
    {
        Axes.Clear();
        Actions.Clear();
    }
}

/// <summary>
/// A local player's raw input state and key mappings (Unreal's UPlayerInput). Platform events go in through
/// <see cref="HandleEvent"/>; the PlayerController asks for axis values and the actions that fired this frame.
/// Games add their mappings (and later load rebinds from settings); engine pawns add defaults for their own axes.
/// </summary>
public sealed class PlayerInput
{
    public readonly List<InputAxisMapping> AxisMappings = new();
    public readonly List<InputActionMapping> ActionMappings = new();
    /// <summary>Stick values inside this are treated as zero.</summary>
    public float GamepadDeadZone = 0.15f;
    /// <summary>How far a gamepad axis (a trigger) must go to count as pressed for an action mapping.</summary>
    public float AxisPressThreshold = 0.35f;

    readonly bool[] _keys = new bool[(int)Key.Count];
    readonly bool[] _mouseButtons = new bool[8];
    readonly bool[] _padButtons = new bool[(int)GamepadButton.Count];
    readonly float[] _padAxes = new float[(int)GamepadAxis.Count];
    readonly bool[] _padAxisDown = new bool[(int)GamepadAxis.Count];
    readonly float[] _mouseAxes = new float[3];
    readonly List<(InputKey Key, bool Down)> _keyEvents = new();

    public void AddAxisMapping(string axis, string key, float scale = 1f) => AxisMappings.Add(new(axis, InputKey.Parse(key), scale));
    public void AddActionMapping(string action, string key) => ActionMappings.Add(new(action, InputKey.Parse(key)));
    public bool HasAxis(string axis) => AxisMappings.Exists(m => m.Axis == axis);
    public bool HasAction(string action) => ActionMappings.Exists(m => m.Action == action);

    /// <summary>Feeds one platform event. Returns true if it was input this class tracks.</summary>
    public bool HandleEvent(in InputEvent e)
    {
        switch (e.Type)
        {
            case InputEventType.KeyDown:
            case InputEventType.KeyUp:
                if (e.Key == Key.Unknown || e.Repeat) return e.Repeat;
                SetButton(_keys, (int)e.Key, e.Type == InputEventType.KeyDown, new InputKey(InputKey.Kind.Keyboard, (int)e.Key));
                return true;
            case InputEventType.MouseDown:
            case InputEventType.MouseUp:
                if ((uint)e.Button >= _mouseButtons.Length) return false;
                SetButton(_mouseButtons, e.Button, e.Type == InputEventType.MouseDown, new InputKey(InputKey.Kind.MouseButton, e.Button));
                return true;
            case InputEventType.MouseMove:
                _mouseAxes[InputKey.MouseX] += e.DX;
                _mouseAxes[InputKey.MouseY] += e.DY;
                return true;
            case InputEventType.MouseWheel:
                _mouseAxes[InputKey.MouseWheel] += e.WheelY;
                // Each notch is a press and release of MouseWheelUp/Down, for actions (weapon switching).
                if (e.WheelY != 0)
                {
                    var notch = new InputKey(InputKey.Kind.MouseAxis, e.WheelY > 0 ? InputKey.MouseWheelUp : InputKey.MouseWheelDown);
                    for (int i = 0, n = Math.Max(1, (int)MathF.Round(MathF.Abs(e.WheelY))); i < n; i++)
                    {
                        _keyEvents.Add((notch, true));
                        _keyEvents.Add((notch, false));
                    }
                }
                return true;
            case InputEventType.GamepadButtonDown:
            case InputEventType.GamepadButtonUp:
                if ((uint)e.Button >= _padButtons.Length) return false;
                SetButton(_padButtons, e.Button, e.Type == InputEventType.GamepadButtonDown, new InputKey(InputKey.Kind.GamepadButton, e.Button));
                return true;
            case InputEventType.GamepadAxis:
                if ((uint)e.Axis >= _padAxes.Length) return false;
                _padAxes[e.Axis] = e.AxisValue;
                // Pushed past the threshold, an axis also works as a button (triggers firing).
                SetButton(_padAxisDown, e.Axis, e.AxisValue >= AxisPressThreshold, new InputKey(InputKey.Kind.GamepadAxis, e.Axis));
                return true;
            case InputEventType.FocusLost:
                ReleaseAll();
                return false;
        }
        return false;
    }

    void SetButton(bool[] state, int code, bool down, InputKey key)
    {
        if (state[code] == down) return;
        state[code] = down;
        _keyEvents.Add((key, down));
    }

    /// <summary>Lets go of everything (focus lost, menus opening).</summary>
    public void ReleaseAll()
    {
        for (int i = 0; i < _keys.Length; i++) if (_keys[i]) SetButton(_keys, i, false, new(InputKey.Kind.Keyboard, i));
        for (int i = 0; i < _mouseButtons.Length; i++) if (_mouseButtons[i]) SetButton(_mouseButtons, i, false, new(InputKey.Kind.MouseButton, i));
        for (int i = 0; i < _padButtons.Length; i++) if (_padButtons[i]) SetButton(_padButtons, i, false, new(InputKey.Kind.GamepadButton, i));
        for (int i = 0; i < _padAxisDown.Length; i++) if (_padAxisDown[i]) SetButton(_padAxisDown, i, false, new(InputKey.Kind.GamepadAxis, i));
        Array.Clear(_padAxes);
        Array.Clear(_mouseAxes);
    }

    public bool IsDown(InputKey key) => key.Type switch
    {
        InputKey.Kind.Keyboard => _keys[key.Code],
        InputKey.Kind.MouseButton => _mouseButtons[key.Code],
        InputKey.Kind.GamepadButton => _padButtons[key.Code],
        InputKey.Kind.GamepadAxis => _padAxisDown[key.Code],
        _ => false,
    };

    /// <summary>One key's or axis's value now: 0/1 for buttons, the axis (dead zone applied) for sticks and triggers,
    /// this frame's motion for the mouse.</summary>
    public float GetValue(InputKey key)
    {
        switch (key.Type)
        {
            case InputKey.Kind.MouseAxis: return key.Code < _mouseAxes.Length ? _mouseAxes[key.Code] : 0f;
            case InputKey.Kind.GamepadAxis:
                float v = _padAxes[key.Code];
                return MathF.Abs(v) < GamepadDeadZone ? 0f : v;
            default: return IsDown(key) ? 1f : 0f;
        }
    }

    /// <summary>Sum of every mapping of <paramref name="axis"/>.</summary>
    public float GetAxis(string axis)
    {
        float sum = 0f;
        foreach (var m in AxisMappings)
            if (m.Axis == axis) sum += GetValue(m.Key) * m.Scale;
        return sum;
    }

    /// <summary>Runs the bindings of <paramref name="stack"/> (highest priority last) for this frame's input, then
    /// clears the per-frame state (mouse motion, key events).</summary>
    public void ProcessInputStack(IReadOnlyList<InputComponent> stack)
    {
        // By index: a handler can add events (a menu opening lets go of every held key), handled in this same pass.
        for (int e = 0; e < _keyEvents.Count; e++)
        {
            var (key, down) = _keyEvents[e];
            var kind = down ? InputEventKind.Pressed : InputEventKind.Released;
            foreach (var m in ActionMappings)
            {
                if (m.Key != key) continue;
                for (int i = stack.Count - 1; i >= 0; i--)
                    foreach (var b in stack[i].Actions)
                        if (b.Kind == kind && b.Action == m.Action) b.Handler();
            }
        }
        for (int i = stack.Count - 1; i >= 0; i--)
            foreach (var (axis, handler) in stack[i].Axes)
                handler(GetAxis(axis));
        _keyEvents.Clear();
        Array.Clear(_mouseAxes);
    }
}

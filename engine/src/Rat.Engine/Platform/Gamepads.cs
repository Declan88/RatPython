using Rat.Core;
using SDL;
using static SDL.SDL3;

namespace Rat.Platform;

/// <summary>Open game controllers, their live state and rumble. Fed by <see cref="Window.PollEvents"/>.</summary>
public sealed unsafe class Gamepads : IDisposable
{
    public sealed class Pad
    {
        internal SDL_Gamepad* Handle;
        public uint Id;
        public string Name;
        public readonly bool[] Buttons = new bool[(int)GamepadButton.Count];
        public readonly float[] Axes = new float[(int)GamepadAxis.Count];
    }

    private readonly List<Pad> _pads = new();
    public IReadOnlyList<Pad> Pads => _pads;
    public Action<Pad> OnConnected;
    public Action<Pad> OnDisconnected;

    /// <summary>The most recently connected pad (the one the game reads), or null.</summary>
    public Pad Active => _pads.Count > 0 ? _pads[^1] : null;

    /// <summary>Routes a window event. Returns true if it was a gamepad event.</summary>
    public bool Handle(InputEvent e)
    {
        switch (e.Type)
        {
            case InputEventType.GamepadAdded:
            {
                if (_pads.Exists(p => p.Id == e.GamepadId)) return true;
                var h = SDL_OpenGamepad((SDL_JoystickID)e.GamepadId);
                if (h == null) return true;
                var pad = new Pad { Handle = h, Id = e.GamepadId, Name = SDL_GetGamepadName(h) ?? "Controller" };
                _pads.Add(pad);
                Log.Info($"Controller connected: {pad.Name}");
                OnConnected?.Invoke(pad);
                return true;
            }
            case InputEventType.GamepadRemoved:
            {
                int i = _pads.FindIndex(p => p.Id == e.GamepadId);
                if (i < 0) return true;
                var pad = _pads[i];
                _pads.RemoveAt(i);
                SDL_CloseGamepad(pad.Handle);
                Log.Info($"Controller disconnected: {pad.Name}");
                OnDisconnected?.Invoke(pad);
                return true;
            }
            case InputEventType.GamepadButtonDown:
            case InputEventType.GamepadButtonUp:
            {
                var pad = Find(e.GamepadId);
                if (pad != null && e.Button < pad.Buttons.Length) pad.Buttons[e.Button] = e.Type == InputEventType.GamepadButtonDown;
                return true;
            }
            case InputEventType.GamepadAxis:
            {
                var pad = Find(e.GamepadId);
                if (pad != null && e.Axis < pad.Axes.Length) pad.Axes[e.Axis] = Math.Clamp(e.AxisValue, -1f, 1f);
                return true;
            }
        }
        return false;
    }

    private Pad Find(uint id)
    {
        foreach (var p in _pads)
            if (p.Id == id) return p;
        return null;
    }

    public void Rumble(Pad pad, float low, float high, float seconds)
    {
        if (pad == null) return;
        SDL_RumbleGamepad(pad.Handle, (ushort)(Math.Clamp(low, 0f, 1f) * 65535), (ushort)(Math.Clamp(high, 0f, 1f) * 65535),
            (uint)Math.Max(0, seconds * 1000));
    }

    public void Dispose()
    {
        foreach (var p in _pads) SDL_CloseGamepad(p.Handle);
        _pads.Clear();
    }
}

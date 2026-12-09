using System.Numerics;
using Rat.Platform;

namespace Rat.UI;

/// <summary>
/// Controller navigation for the pointer-driven widgets (gamepad_nav.py), owned by the <see cref="UIManager"/>: the
/// D-pad or left stick moves the UI's pointer onto the best control in that direction, so hover, press and click
/// work exactly as with the mouse. A presses and releases where the pointer is; B goes back
/// (<see cref="UIManager.Back"/>); the right stick scrolls. On a hovered slider left/right step its value, in an open
/// dropdown up/down move between its options, and on a colour wheel the left stick moves the marker. A held
/// direction repeats after <see cref="RepeatDelay"/>.
///
/// Python moved the real (hidden) mouse cursor; here the pointer is the manager's own, and the OS cursor is
/// just hidden while the controller is in use.
/// </summary>
public sealed class GamepadNavigator
{
    public const float StickThreshold = 0.5f, Deadzone = 0.15f, RepeatDelay = 0.35f, RepeatInterval = 0.09f;
    public const float ScrollInterval = 0.12f, ScrollStep = 40f, WheelSpeed = 0.9f, SliderStep = 0.05f;
    /// <summary>A control this much off to the side counts as this much further away (prefer straight ahead).</summary>
    const float AcrossWeight = 2.5f;

    public enum Direction { Up, Down, Left, Right }

    readonly UIManager _ui;
    readonly bool[] _dpad = new bool[4], _tapped = new bool[4];
    readonly float[] _repeatIn = new float[4];
    readonly bool[] _held = new bool[4];
    Vector2 _left, _right;
    float _scrollWait;

    internal GamepadNavigator(UIManager ui) => _ui = ui;

    static int Dir(GamepadButton b) => b switch
    {
        GamepadButton.DpadUp => 0, GamepadButton.DpadDown => 1, GamepadButton.DpadLeft => 2, GamepadButton.DpadRight => 3,
        _ => -1,
    };

    /// <summary>Takes a controller event while navigation is on. Returns whether it was used (A, B and the D-pad are
    /// the menus'; the sticks are only watched, so the game's copy of them never goes stale).</summary>
    internal bool Handle(in InputEvent e)
    {
        switch (e.Type)
        {
            case InputEventType.GamepadButtonDown or InputEventType.GamepadButtonUp:
            {
                bool down = e.Type == InputEventType.GamepadButtonDown;
                var button = (GamepadButton)e.Button;
                if (Dir(button) is var d and >= 0)
                {
                    _dpad[d] = down;
                    if (down) _tapped[d] = true;
                    return true;
                }
                if (button == GamepadButton.A)
                {
                    if (down) _ui.NavPress();
                    else _ui.NavRelease();
                    return true;
                }
                if (button == GamepadButton.B)
                {
                    if (down) _ui.Back();
                    return true;
                }
                return false;
            }
            case InputEventType.GamepadAxis:
                switch ((GamepadAxis)e.Axis)
                {
                    case GamepadAxis.LeftX: _left.X = e.AxisValue; break;
                    case GamepadAxis.LeftY: _left.Y = e.AxisValue; break;
                    case GamepadAxis.RightX: _right.X = e.AxisValue; break;
                    case GamepadAxis.RightY: _right.Y = e.AxisValue; break;
                }
                return false;
        }
        return false;
    }

    /// <summary>Lets go of everything (navigation switched off: a menu closed).</summary>
    internal void Reset()
    {
        Array.Clear(_dpad);
        Array.Clear(_tapped);
        Array.Clear(_held);
        _scrollWait = 0;
    }

    internal void Tick(float dt)
    {
        var wheel = _ui.Hovered as ColorWheel;
        // The left stick as a direction (not on a colour wheel: there it moves the marker).
        int stickDir = -1;
        if (wheel == null && MathF.Max(MathF.Abs(_left.X), MathF.Abs(_left.Y)) >= StickThreshold)
            stickDir = MathF.Abs(_left.X) > MathF.Abs(_left.Y) ? (_left.X > 0 ? 3 : 2) : (_left.Y > 0 ? 1 : 0);
        for (int d = 0; d < 4; d++)
        {
            bool held = _dpad[d] || d == stickDir;
            bool fire = false;
            if (_tapped[d] || (held && !_held[d]))
            {
                fire = true;
                _repeatIn[d] = RepeatDelay;
            }
            else if (held && (_repeatIn[d] -= dt) <= 0)
            {
                fire = true;
                _repeatIn[d] = RepeatInterval;
            }
            _held[d] = held;
            _tapped[d] = false;
            if (fire) Navigate((Direction)d);
        }
        if (wheel != null && _left.LengthSquared() > Deadzone * Deadzone) DriveWheel(wheel, _left, dt);
        _scrollWait -= dt;
        if (MathF.Abs(_right.Y) > StickThreshold && _scrollWait <= 0)
        {
            _ui.ScrollAtPointer(_right.Y > 0 ? ScrollStep : -ScrollStep);
            _scrollWait = ScrollInterval;
        }
    }

    // ------------------------------------------------------------------ moving between controls

    /// <summary>Moves the pointer to the best control in <paramref name="direction"/> (or steps the hovered slider,
    /// or moves through an open dropdown's options). Returns whether the pointer moved.</summary>
    public bool Navigate(Direction direction)
    {
        _ui.MarkGamepad();
        if (_ui.Popup is Dropdown { IsOpen: true } dropdown) return NavigateDropdown(dropdown, direction);
        var current = _ui.Hovered;
        if (current != null && !IsCandidate(current, out _)) current = null;   // hidden or covered since
        if (current is Slider slider && direction is Direction.Left or Direction.Right)
        {
            float step = MathF.Max(slider.Step, SliderStep * (slider.Max - slider.Min));
            slider.SetValue(slider.Value + (direction == Direction.Right ? step : -step));
            return false;
        }
        // From the middle of the control we're on, not wherever on it the pointer is.
        var from = current?.Rect.Center ?? _ui.Pointer;
        Widget best = null;
        float bestScore = float.MaxValue;
        Vector2 bestAt = default;
        foreach (var (w, at) in Candidates())
        {
            if (w == current || Score(at - from, direction) is not { } score || score >= bestScore) continue;
            (best, bestScore, bestAt) = (w, score, at);
        }
        if (best == null && current == null) return SelectNearest();   // nothing selected yet and nothing that way
        if (best == null) return false;
        _ui.NavHover(best, Reveal(best, bestAt));
        return true;
    }

    /// <summary>Selects the control nearest the pointer (the first press with nothing selected).</summary>
    public bool SelectNearest()
    {
        var from = _ui.Pointer;
        Widget best = null;
        float bestScore = float.MaxValue;
        Vector2 bestAt = default;
        foreach (var (w, at) in Candidates())
        {
            float score = MathF.Abs(at.X - from.X) + MathF.Abs(at.Y - from.Y);
            if (score < bestScore) (best, bestScore, bestAt) = (w, score, at);
        }
        if (best == null) return false;
        _ui.NavHover(best, Reveal(best, bestAt));
        return true;
    }

    /// <summary>How good a control at <paramref name="offset"/> is for <paramref name="direction"/>: lower is
    /// better; null if it's the wrong way.</summary>
    static float? Score(Vector2 offset, Direction direction)
    {
        var (along, across) = direction switch
        {
            Direction.Up => (-offset.Y, offset.X),
            Direction.Down => (offset.Y, offset.X),
            Direction.Left => (-offset.X, offset.Y),
            _ => (offset.X, offset.Y),
        };
        return along <= 1f ? null : along + AcrossWeight * MathF.Abs(across);
    }

    /// <summary>Up/down between an open dropdown's options (left/right do nothing).</summary>
    bool NavigateDropdown(Dropdown dropdown, Direction direction)
    {
        if (direction is not (Direction.Up or Direction.Down)) return false;
        float y = _ui.Pointer.Y;
        Vector2? target = null;
        foreach (var row in dropdown.RowCentres())
        {
            if (direction == Direction.Down && row.Y > y + 1f)
            {
                target = row;
                break;
            }
            if (direction == Direction.Up && row.Y < y - 1f) target = row;
        }
        if (target is not { } at) return false;
        _ui.NavHover(dropdown, at);
        return true;
    }

    /// <summary>Every control the pointer could go to: visible, navigable, and hittable at its own centre (so a
    /// covered one is skipped), or scrolled out of an uncovered scroll box (it is scrolled into view when chosen).
    /// Inside an open popup, only it.</summary>
    IEnumerable<(Widget, Vector2)> Candidates()
    {
        var found = new List<(Widget, Vector2)>();
        void Walk(Widget w)
        {
            if (!w.Visible) return;
            foreach (var c in w.Children) Walk(c);
            if (IsCandidate(w, out var at)) found.Add((w, at));
        }
        Walk(_ui.Root);
        return found;
    }

    bool IsCandidate(Widget w, out Vector2 at)
    {
        at = w.Rect.Center;
        if (!w.Navigable || w.Rect.W <= 0 || w.Rect.H <= 0 || !ShownInTree(w)) return false;
        if (_ui.Pick(at) == w) return true;
        // Scrolled out of view: fine if its box isn't covered where the control would come into it.
        if (Box(w) is not { } box) return false;
        var inside = new Vector2(at.X, Math.Clamp(at.Y, box.Rect.Y + 1, box.Rect.Bottom - 1));
        return !box.Rect.Contains(at) && IsWithin(_ui.Pick(inside), box);
    }

    static bool ShownInTree(Widget w)
    {
        for (; w != null; w = w.Parent)
            if (!w.Visible) return false;
        return true;
    }

    static ScrollBox Box(Widget w)
    {
        for (var p = w.Parent; p != null; p = p.Parent)
            if (p is ScrollBox box) return box;
        return null;
    }

    static bool IsWithin(Widget w, Widget ancestor)
    {
        for (; w != null; w = w.Parent)
            if (w == ancestor) return true;
        return false;
    }

    /// <summary>Scrolls <paramref name="w"/>'s box (if any) so it is in view; returns where its centre is then.</summary>
    static Vector2 Reveal(Widget w, Vector2 at)
    {
        if (Box(w) is not { } box) return at;
        float moved = box.ScrollIntoView(w.Rect);
        return at with { Y = at.Y - moved };
    }

    // ------------------------------------------------------------------ the colour wheel

    /// <summary>Moves the wheel's marker by the stick (<see cref="WheelSpeed"/> radii a second at full tilt), and the
    /// pointer with it so A lands on the same colour.</summary>
    void DriveWheel(ColorWheel wheel, Vector2 stick, float dt)
    {
        _ui.MarkGamepad();
        var r = wheel.Rect;
        float radius = MathF.Min(r.W, r.H) / 2;
        if (radius <= 0) return;
        float angle = wheel.Hue * MathF.Tau;
        var marker = new Vector2(MathF.Cos(angle), -MathF.Sin(angle)) * wheel.Saturation * radius + stick * WheelSpeed * radius * dt;
        if (marker.Length() > radius) marker = Vector2.Normalize(marker) * radius;
        wheel.OnDrag(r.Center + marker);
        _ui.NavHover(wheel, r.Center + marker * 0.99f);   // just inside, so the pointer stays over the wheel
    }
}

using System.Numerics;
using Rat.Platform;

namespace Rat.UI;

/// <summary>
/// The retained widget layer (manager.py): owns the root widget, lays it out over the screen each frame, draws it
/// onto a <see cref="Canvas"/>, and routes the mouse and keyboard to widgets.
///
/// The game normally captures the mouse for camera look. Interactive widgets only make sense with a free cursor:
/// <see cref="CursorFree"/> shows and releases it, and while it is free <see cref="HandleEvent"/> swallows mouse
/// events so the camera does not spin under a menu. A left press on an interactive widget captures the mouse for it
/// (OnPress, OnDrag for every motion even off its edge, OnRelease with whether it ended over it). A focused widget
/// (a text input) gets every key and text event, Escape included.
///
/// A controller drives the same pointer through the <see cref="Navigator"/> while <see cref="NavigationEnabled"/>
/// (a menu has the input): the OS cursor hides and a frame marks the selected control until the mouse moves.
/// </summary>
public sealed class UIManager
{
    public readonly Widget Root = new() { Name = "root", SizeFraction = Vector2.One };
    /// <summary>The window whose cursor this drives (null in tests: no cursor changes).</summary>
    public Window Window;
    /// <summary>Pixels per logical unit, from the last <see cref="Draw"/>.</summary>
    public float Scale { get; private set; } = 1f;
    public bool CursorFree { get; private set; }
    /// <summary>Hidden even while free: a controller is driving the menus (the hovered control shows the focus).</summary>
    public bool CursorHidden { get; private set; }
    /// <summary>The widget with keyboard focus (a text input), if any.</summary>
    public Widget Focus { get; private set; }
    /// <summary>An open popup (a dropdown's list): picked before everything else, closed by a press elsewhere.</summary>
    public Widget Popup;
    /// <summary>Controller navigation (A, B, the D-pad and sticks), on while <see cref="NavigationEnabled"/>.</summary>
    public GamepadNavigator Navigator { get; }
    /// <summary>The colour of the frame around the control a controller has selected.</summary>
    public Vector4 NavFrameColor = Rgba.Of(90, 160, 255);

    bool _navigation;
    /// <summary>Menus have the input (the viewport sets this from the player controller's UI-only input): the
    /// controller navigates them. Off: its buttons are left to the game.</summary>
    public bool NavigationEnabled
    {
        get => _navigation;
        set
        {
            if (value == _navigation) return;
            _navigation = value;
            if (!value) Navigator.Reset();
        }
    }

    /// <summary>Raised when the cursor is freed or captured again (the game turns mouse look off and on).</summary>
    public event Action<bool> CursorFreeChanged;

    Widget _hover, _pressed;

    /// <summary>A mouse button is down on a widget (mid-click): not the moment to rebuild what's under it.</summary>
    public bool IsPressing => _pressed != null;
    /// <summary>The control under the pointer (the mouse's, or the one a controller moved to).</summary>
    public Widget Hovered => _hover;
    /// <summary>Where the pointer is, in logical units.</summary>
    public Vector2 Pointer => _mouse;
    Vector2 _mouse;
    /// <summary>Where freeing the cursor warped the mouse (window pixels): that motion isn't the player's.</summary>
    Vector2? _warpedTo;
    /// <summary>Reasons the cursor is free (a menu, the chat box, the scoreboard): it stays free while any is.</summary>
    readonly HashSet<object> _cursorRequests = new();

    public UIManager()
    {
        Root.Manager = this;
        Navigator = new GamepadNavigator(this);
    }

    /// <summary>The cursor stays free while at least one owner asks for it (the pause menu and the chat box can both
    /// be open; closing one must not capture the mouse under the other).</summary>
    public void RequestCursor(object owner, bool free)
    {
        if (free) _cursorRequests.Add(owner);
        else _cursorRequests.Remove(owner);
        SetCursorFree(_cursorRequests.Count > 0);
    }

    void SetCursorFree(bool free)
    {
        if (free == CursorFree) return;
        CursorFree = free;
        if (Window != null)
        {
            Window.RelativeMouse = !free;
            Window.SetCursorVisible(free && !CursorHidden);
            if (free)
            {
                Window.WarpMouse(Window.Width / 2f / Window.PixelScale, Window.Height / 2f / Window.PixelScale);
                _warpedTo = new Vector2(Window.Width / 2f, Window.Height / 2f);
            }
        }
        if (!free)
        {
            SetHover(null);
            SetFocus(null);
            ClosePopup();
            if (_pressed != null) _pressed.Pressed = false;
            _pressed = null;
        }
        CursorFreeChanged?.Invoke(free);
    }

    /// <summary>Puts the window's mouse in this manager's state: captured for look, or free and shown (hidden while
    /// a controller drives the menus).</summary>
    public void ApplyCursor()
    {
        if (Window == null) return;
        Window.RelativeMouse = !CursorFree;
        Window.SetCursorVisible(CursorFree && !CursorHidden);
    }

    public void SetCursorHidden(bool hidden)
    {
        if (hidden == CursorHidden) return;
        CursorHidden = hidden;
        Window?.SetCursorVisible(CursorFree && !hidden);
    }

    /// <summary>Gives keyboard focus to <paramref name="widget"/> (null: none). Text input is on while something
    /// has focus.</summary>
    public void SetFocus(Widget widget)
    {
        if (widget == Focus) return;
        if (Focus != null)
        {
            Focus.Focused = false;
            Focus.OnBlur();
        }
        Focus = widget;
        if (widget != null)
        {
            widget.Focused = true;
            widget.OnFocus();
            Window?.StartTextInput();
        }
        else Window?.StopTextInput();
    }

    public void ClosePopup()
    {
        var p = Popup;
        Popup = null;
        p?.OnPopupClosed();
    }

    // ------------------------------------------------------------------ frame

    /// <summary>Advances widget animations (fades, timers) by <paramref name="dt"/> seconds.</summary>
    public void Tick(float dt)
    {
        if (_navigation && CursorFree) Navigator.Tick(dt);
        Root.TickTree(dt);
    }

    /// <summary>Lays the tree out over the canvas and draws it; popups and other deferred draws go on top.</summary>
    public void Draw(Canvas canvas)
    {
        Scale = canvas.Scale;
        if (!Root.Visible) return;
        var size = canvas.Size;
        Root.Arrange(canvas, new UIRect(0, 0, size.X, size.Y));
        Root.Draw(canvas);
        canvas.DrawDeferred();
        // The controller's selection (an open list shows its own highlighted row).
        if (CursorFree && CursorHidden && _hover != null && Popup == null && _hover.Visible)
        {
            var r = _hover.Rect;
            canvas.DrawFrame(new UIRect(r.X - 4, r.Y - 4, r.W + 8, r.H + 8), 3, NavFrameColor);
        }
    }

    // ------------------------------------------------------------------ input

    Vector2 Logical(float x, float y) => new(x / Scale, y / Scale);

    /// <summary>The interactive widget under <paramref name="p"/> (logical units); an open popup floats above all.</summary>
    public Widget Pick(Vector2 p)
    {
        if (Popup != null && Popup.PopupContains(p)) return Popup;
        return Root.Pick(p);
    }

    void SetHover(Widget target)
    {
        if (target == _hover) return;
        if (_hover != null) _hover.Hovered = false;
        _hover = target;
        if (target != null) target.Hovered = true;
    }

    // ------------------------------------------------------------------ the pointer (mouse or controller)

    void PointerDown(Vector2 p)
    {
        _mouse = p;
        var target = Pick(p);
        if (Popup != null && target != Popup) ClosePopup();
        if (target != Focus) SetFocus(null);
        if (target != null)
        {
            target.Pressed = true;
            _pressed = target;
            target.OnPress(p);
        }
    }

    Widget PointerUp(Vector2 p)
    {
        _mouse = p;
        var pressed = _pressed;
        _pressed = null;
        var hit = Pick(p);
        if (pressed != null)
        {
            pressed.Pressed = false;
            pressed.OnRelease(p, hit == pressed);
        }
        SetHover(hit);
        return pressed;
    }

    /// <summary>The controller is in use: the OS cursor hides (the selection frame shows instead).</summary>
    internal void MarkGamepad() => SetCursorHidden(true);

    /// <summary>The controller moved the pointer onto <paramref name="w"/> at <paramref name="p"/>.</summary>
    internal void NavHover(Widget w, Vector2 p)
    {
        MarkGamepad();
        _mouse = p;
        SetHover(w);
        w.OnHover(p);
        if (Focus != null && Focus != w) SetFocus(null);   // moving off a text input leaves it
    }

    /// <summary>A went down: a press where the pointer is (nothing selected yet: select the nearest control).</summary>
    internal void NavPress()
    {
        MarkGamepad();
        if (_hover == null)
        {
            Navigator.SelectNearest();
            return;
        }
        if (_hover != Popup && !_hover.Rect.Contains(_mouse)) _mouse = _hover.Rect.Center;   // it moved since
        PointerDown(_mouse);
    }

    /// <summary>A came up: the click. A dropdown keeps the selection on its box (not on what was under its list).</summary>
    internal void NavRelease()
    {
        if (_pressed == null) return;
        switch (PointerUp(_mouse))
        {
            case Dropdown { IsOpen: false } closed:
                NavHover(closed, closed.Rect.Center);
                break;
            case Dropdown { IsOpen: true } open when open.RowCentres().ToList() is { Count: > 0 } rows:
                // Just opened: highlight the option next to the box (the list may open above or below it).
                var box = open.Rect.Center;
                NavHover(open, rows.MinBy(r => MathF.Abs(r.Y - box.Y)));
                break;
        }
    }

    /// <summary>Backs out one step (a controller's B): closes an open list, else the top-most widget that handles
    /// it (<see cref="Widget.OnBack"/>: a card, a menu), else leaves a text input. Returns whether anything did.</summary>
    public bool Back()
    {
        if (Popup != null)
        {
            ClosePopup();
            return true;
        }
        if (Root.HandleBack()) return true;
        if (Focus == null) return false;
        SetFocus(null);
        return true;
    }

    /// <summary>Scrolls whatever scrolls under the pointer (the controller's right stick).</summary>
    internal void ScrollAtPointer(float dy) => Root.PickScroll(_mouse)?.ScrollBy(dy);

    /// <summary>Returns true if the event was used by the UI (the game then ignores it).</summary>
    public bool HandleEvent(in InputEvent e)
    {
        if (e.Type is InputEventType.GamepadButtonDown
            || (e.Type == InputEventType.GamepadAxis && MathF.Abs(e.AxisValue) > GamepadNavigator.StickThreshold))
            MarkGamepad();
        if (e.Type is InputEventType.GamepadButtonDown or InputEventType.GamepadButtonUp or InputEventType.GamepadAxis)
            return _navigation && CursorFree && Navigator.Handle(e);
        if (Focus != null && e.Type is InputEventType.KeyDown or InputEventType.KeyUp or InputEventType.Text)
        {
            if (e.Type != InputEventType.KeyUp) Focus.OnKey(e);
            return true;
        }
        if (!CursorFree) return false;
        switch (e.Type)
        {
            case InputEventType.MouseMove:
            {
                if (_warpedTo is { } warp && Vector2.Distance(warp, new Vector2(e.X, e.Y)) < 2) _warpedTo = null;
                else SetCursorHidden(false);   // the mouse is in use again
                _mouse = Logical(e.X, e.Y);
                if (_pressed != null) _pressed.OnDrag(_mouse);
                else
                {
                    var hover = Pick(_mouse);
                    SetHover(hover);
                    hover?.OnHover(_mouse);
                }
                return true;
            }
            case InputEventType.MouseDown:
                SetCursorHidden(false);
                if (e.Button == 1) PointerDown(Logical(e.X, e.Y));
                else _mouse = Logical(e.X, e.Y);
                return true;
            case InputEventType.MouseUp:
                if (e.Button == 1) PointerUp(Logical(e.X, e.Y));
                else _mouse = Logical(e.X, e.Y);
                return true;
            case InputEventType.MouseWheel:
                Root.PickScroll(_mouse)?.ScrollBy(-e.WheelY * 40f);
                return true;
        }
        return false;
    }
}

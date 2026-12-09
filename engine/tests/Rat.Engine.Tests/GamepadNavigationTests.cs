using System.Numerics;
using Rat.Platform;
using Rat.UI;
using Xunit;

namespace Rat.Engine.Tests;

/// <summary>Controller navigation of the widgets: the D-pad moves between controls by direction, A clicks, B backs
/// out, held directions repeat, sliders step, dropdowns and scrolled lists work, and nothing happens with it off.</summary>
[Collection("UI")]   // the glyph cache is shared and, like the game's UI, single-threaded
public class GamepadNavigationTests
{
    sealed class Backable : Panel
    {
        public int Backs;
        public override bool OnBack()
        {
            Backs++;
            return true;
        }
    }

    sealed class Rig
    {
        public readonly UIManager UI = new() { NavigationEnabled = true };
        public readonly Canvas Canvas = new();

        public Rig()
        {
            UI.RequestCursor("test", true);
            Canvas.Begin(1920, 1080);
        }

        /// <summary>Lay out only, no drawing (a colour wheel's disc is a GPU texture).</summary>
        public bool ArrangeOnly;

        public void Layout()
        {
            if (ArrangeOnly) UI.Root.Arrange(Canvas, new UIRect(0, 0, 1920, 1080));
            else UI.Draw(Canvas);
        }

        public void Button(GamepadButton b, bool down) => UI.HandleEvent(new InputEvent
        {
            Type = down ? InputEventType.GamepadButtonDown : InputEventType.GamepadButtonUp, Button = (int)b,
        });

        /// <summary>A press and release, then a frame (directions act on the tick).</summary>
        public void Tap(GamepadButton b)
        {
            Button(b, true);
            Button(b, false);
            Frame();
        }

        public void Frame(float dt = 1f / 60f)
        {
            UI.Tick(dt);
            Layout();
        }
    }

    /// <summary>Three buttons in a column and one to the right of the middle one.</summary>
    static (Rig, Button top, Button middle, Button bottom, Button side, List<string> clicks) Column()
    {
        var rig = new Rig();
        var clicks = new List<string>();
        Button At(string name, float x, float y) =>
            rig.UI.Root.Add(new Button(name, () => clicks.Add(name)) { Offset = new Vector2(x, y), Size = new Vector2(200, 60) });
        var top = At("top", 100, 100);
        var middle = At("middle", 100, 200);
        var bottom = At("bottom", 100, 300);
        var side = At("side", 500, 210);
        rig.Layout();
        return (rig, top, middle, bottom, side, clicks);
    }

    [Fact]
    public void TheDpadMovesByDirectionAndAClicks()
    {
        var (rig, top, middle, bottom, side, clicks) = Column();
        rig.Tap(GamepadButton.DpadDown);   // nothing selected: the nearest to the pointer (0, 0)
        Assert.Same(top, rig.UI.Hovered);
        Assert.True(rig.UI.CursorHidden);
        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(middle, rig.UI.Hovered);
        rig.Tap(GamepadButton.DpadRight);
        Assert.Same(side, rig.UI.Hovered);
        rig.Tap(GamepadButton.DpadRight);   // nothing further right: stays
        Assert.Same(side, rig.UI.Hovered);
        rig.Tap(GamepadButton.DpadLeft);
        Assert.Same(middle, rig.UI.Hovered);
        rig.Tap(GamepadButton.DpadDown);
        rig.Tap(GamepadButton.A);
        Assert.Equal(["bottom"], clicks);
        Assert.Same(bottom, rig.UI.Hovered);

        // The mouse takes over again.
        rig.UI.HandleEvent(new InputEvent { Type = InputEventType.MouseMove, X = 5, Y = 5, DX = 3 });
        Assert.False(rig.UI.CursorHidden);
    }

    [Fact]
    public void HeldDirectionsRepeatAndTheStickNavigates()
    {
        var rig = new Rig();
        var buttons = Enumerable.Range(0, 8).Select(i => rig.UI.Root.Add(new Button($"{i}") { Offset = new Vector2(100, 80 * i), Size = new Vector2(200, 60) })).ToList();
        rig.Layout();
        rig.Tap(GamepadButton.A);   // A with nothing selected: selects the nearest, no click
        Assert.Same(buttons[0], rig.UI.Hovered);
        rig.Button(GamepadButton.DpadDown, true);
        rig.Frame();
        Assert.Same(buttons[1], rig.UI.Hovered);
        rig.Frame(GamepadNavigator.RepeatDelay - 0.05f);
        Assert.Same(buttons[1], rig.UI.Hovered);   // not yet
        rig.Frame(0.06f);
        Assert.Same(buttons[2], rig.UI.Hovered);
        rig.Frame(GamepadNavigator.RepeatInterval + 0.001f);
        Assert.Same(buttons[3], rig.UI.Hovered);
        rig.Button(GamepadButton.DpadDown, false);
        rig.Frame(1f);
        Assert.Same(buttons[3], rig.UI.Hovered);

        rig.UI.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.LeftY, AxisValue = -0.9f });
        rig.Frame();
        Assert.Same(buttons[2], rig.UI.Hovered);
        rig.UI.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.LeftY, AxisValue = 0 });
        rig.Frame(1f);
        Assert.Same(buttons[2], rig.UI.Hovered);
    }

    [Fact]
    public void CoveredControlsAreSkippedAndSlidersStep()
    {
        var rig = new Rig();
        var a = rig.UI.Root.Add(new Button("a") { Offset = new Vector2(100, 100), Size = new Vector2(200, 60) });
        var covered = rig.UI.Root.Add(new Button("covered") { Offset = new Vector2(100, 300), Size = new Vector2(200, 60) });
        rig.UI.Root.Add(new Button("cover") { Offset = new Vector2(50, 280), Size = new Vector2(300, 100) });
        var slider = rig.UI.Root.Add(new Slider(0.5f) { Offset = new Vector2(100, 500), Size = new Vector2(200, 30) });
        rig.Layout();
        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(a, rig.UI.Hovered);
        rig.Tap(GamepadButton.DpadDown);
        Assert.Equal("cover", ((Button)rig.UI.Hovered).Label.Text);
        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(slider, rig.UI.Hovered);
        rig.Tap(GamepadButton.DpadRight);
        Assert.Equal(0.55f, slider.Value, 4);
        rig.Tap(GamepadButton.DpadLeft);
        rig.Tap(GamepadButton.DpadLeft);
        Assert.Equal(0.45f, slider.Value, 4);
        Assert.Same(slider, rig.UI.Hovered);
        Assert.NotSame(covered, rig.UI.Hovered);
    }

    [Fact]
    public void DropdownsOpenMoveThroughOptionsAndKeepTheSelectionOnTheBox()
    {
        var rig = new Rig();
        var dropdown = rig.UI.Root.Add(new Dropdown(["one", "two", "three"]) { Offset = new Vector2(100, 100), Size = new Vector2(240, 40) });
        rig.UI.Root.Add(new Button("under") { Offset = new Vector2(100, 150), Size = new Vector2(240, 40) });
        rig.Layout();
        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(dropdown, rig.UI.Hovered);
        rig.Tap(GamepadButton.A);
        Assert.True(dropdown.IsOpen);   // "two" (next to the box) highlighted
        rig.Tap(GamepadButton.DpadDown);   // "three"
        rig.Tap(GamepadButton.DpadDown);   // no further
        rig.Tap(GamepadButton.A);
        Assert.False(dropdown.IsOpen);
        Assert.Equal("three", dropdown.Value);
        Assert.Same(dropdown, rig.UI.Hovered);

        // B closes an open list without choosing.
        rig.Tap(GamepadButton.A);
        rig.Tap(GamepadButton.DpadDown);
        rig.Tap(GamepadButton.B);
        Assert.False(dropdown.IsOpen);
        Assert.Equal("three", dropdown.Value);
    }

    [Fact]
    public void ListsScrollTheirRowsIntoViewAndTheRightStickScrolls()
    {
        var rig = new Rig();
        var list = rig.UI.Root.Add(new ScrollBox { Offset = new Vector2(100, 100), Size = new Vector2(300, 200), Spacing = 0, Padding = 0 });
        var rows = Enumerable.Range(0, 10).Select(i => list.Add(new Button($"row {i}") { Size = new Vector2(280, 50) })).ToList();
        rig.Layout();
        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(rows[0], rig.UI.Hovered);
        for (int i = 0; i < 5; i++) rig.Tap(GamepadButton.DpadDown);
        Assert.Same(rows[5], rig.UI.Hovered);
        Assert.Equal(100f, list.Scroll, 1);   // row 5 (250..300) just in the 200-high view
        rig.Tap(GamepadButton.A);
        Assert.Same(rows[5], rig.UI.Hovered);

        rig.UI.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.RightY, AxisValue = 1 });
        rig.Frame();
        Assert.Equal(100f + GamepadNavigator.ScrollStep, list.Scroll, 1);
        rig.Frame(GamepadNavigator.ScrollInterval / 2);
        Assert.Equal(100f + GamepadNavigator.ScrollStep, list.Scroll, 1);   // not again yet
    }

    [Fact]
    public void BackGoesToTheTopMostHandlerAndAnOffNavigatorLeavesButtonsToTheGame()
    {
        var (rig, top, _, _, _, clicks) = Column();
        var under = rig.UI.Root.Add(new Backable());
        var over = rig.UI.Root.Add(new Backable());
        rig.Tap(GamepadButton.B);
        Assert.Equal((0, 1), (under.Backs, over.Backs));
        over.Visible = false;
        rig.Tap(GamepadButton.B);
        Assert.Equal((1, 1), (under.Backs, over.Backs));

        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(top, rig.UI.Hovered);
        rig.UI.NavigationEnabled = false;
        Assert.False(rig.UI.HandleEvent(new InputEvent { Type = InputEventType.GamepadButtonDown, Button = (int)GamepadButton.A }));
        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(top, rig.UI.Hovered);
        Assert.Empty(clicks);
    }

    [Fact]
    public void TheLeftStickMovesAColourWheelsMarker()
    {
        var rig = new Rig { ArrangeOnly = true };
        var wheel = rig.UI.Root.Add(new ColorWheel { Offset = new Vector2(100, 100), Size = new Vector2(200, 200) });
        rig.Layout();
        rig.Tap(GamepadButton.DpadDown);
        Assert.Same(wheel, rig.UI.Hovered);
        rig.UI.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.LeftX, AxisValue = 1 });
        for (int i = 0; i < 30; i++) rig.Frame();
        Assert.Equal(0f, wheel.Hue, 2);   // pushed right: red
        Assert.Equal(GamepadNavigator.WheelSpeed * 0.5f, wheel.Saturation, 1);
        Assert.Same(wheel, rig.UI.Hovered);   // the stick isn't navigating away
        rig.UI.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.LeftX, AxisValue = 0 });
        rig.UI.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.LeftY, AxisValue = -1 });
        for (int i = 0; i < 120; i++) rig.Frame();
        Assert.Equal(1f, wheel.Saturation, 2);   // clamped at the rim
        Assert.True(wheel.Hue is > 0.1f and < 0.25f);   // swung round toward the top (a quarter turn is 0.25)
    }
}

using System.Numerics;
using Rat.Platform;
using Rat.UI;
using Xunit;

namespace Rat.Engine.Tests;

/// <summary>The widget layer without a GPU: layout, mouse routing, and the controls' behaviour.</summary>
[Collection("UI")]   // the glyph cache is shared and, like the game's UI, single-threaded
public class UITests
{
    /// <summary>A 1920x1080 canvas (scale 1: logical units are pixels) and a manager with a free cursor.</summary>
    static (UIManager ui, Canvas canvas) Setup()
    {
        var ui = new UIManager();
        ui.RequestCursor("test", true);
        var canvas = new Canvas();
        canvas.Begin(1920, 1080);
        return (ui, canvas);
    }

    static void Click(UIManager ui, Vector2 p)
    {
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseMove, X = p.X, Y = p.Y });
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = 1, X = p.X, Y = p.Y });
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseUp, Button = 1, X = p.X, Y = p.Y });
    }

    [Fact]
    public void AnchorsPivotsAndOffsetsPlaceWidgets()
    {
        var (ui, canvas) = Setup();
        var corner = ui.Root.Add(new Widget { Anchor = Anchor.BottomRight, Offset = new Vector2(-24, -24), Size = new Vector2(100, 50) });
        var centred = ui.Root.Add(new Widget { Anchor = Anchor.Center, Size = new Vector2(200, 100) });
        var half = ui.Root.Add(new Widget { SizeFraction = new Vector2(0.5f, 1) });
        ui.Draw(canvas);
        Assert.Equal(new UIRect(1920 - 24 - 100, 1080 - 24 - 50, 100, 50), corner.Rect);
        Assert.Equal(new UIRect(860, 490, 200, 100), centred.Rect);
        Assert.Equal(960, half.Rect.W);
    }

    [Fact]
    public void StackedPanelFitsItsChildren()
    {
        var (ui, canvas) = Setup();
        var panel = ui.Root.Add(new Panel { Layout = StackLayout.Vertical, Spacing = 10, Padding = 5, FitContent = true });
        var a = panel.Add(new Widget { Size = new Vector2(100, 20) });
        var b = panel.Add(new Widget { Size = new Vector2(60, 30) });
        var hidden = panel.Add(new Widget { Size = new Vector2(500, 500), Visible = false });
        ui.Draw(canvas);
        Assert.Equal(new UIRect(0, 0, 110, 70), panel.Rect);
        Assert.Equal(new UIRect(5, 5, 100, 20), a.Rect);
        Assert.Equal(new UIRect(5, 35, 60, 30), b.Rect);
    }

    [Fact]
    public void ButtonClicksOnlyWhenReleasedOverIt()
    {
        var (ui, canvas) = Setup();
        int clicks = 0;
        var button = ui.Root.Add(new Button("OK", () => clicks++) { Anchor = Anchor.Center });
        ui.Draw(canvas);
        Click(ui, button.Rect.Center);
        Assert.Equal(1, clicks);
        // Pressed on it, dragged off, released elsewhere: no click.
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = 1, X = button.Rect.Center.X, Y = button.Rect.Center.Y });
        Assert.True(button.Pressed);
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseUp, Button = 1, X = 5, Y = 5 });
        Assert.Equal(1, clicks);
        Assert.False(button.Pressed);
    }

    [Fact]
    public void CapturedMouseGoesToTheGame()
    {
        var (ui, canvas) = Setup();
        int clicks = 0;
        var button = ui.Root.Add(new Button("OK", () => clicks++) { Anchor = Anchor.Center });
        ui.Draw(canvas);
        ui.RequestCursor("test", false);
        Assert.False(ui.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = 1, X = button.Rect.Center.X, Y = button.Rect.Center.Y }));
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void CursorStaysFreeWhileAnyOwnerWantsIt()
    {
        var ui = new UIManager();
        ui.RequestCursor("pause", true);
        ui.RequestCursor("chat", true);
        ui.RequestCursor("pause", false);
        Assert.True(ui.CursorFree);
        ui.RequestCursor("chat", false);
        Assert.False(ui.CursorFree);
    }

    [Fact]
    public void SliderFollowsADragAndSnapsToItsStep()
    {
        var (ui, canvas) = Setup();
        float? changed = null;
        var slider = ui.Root.Add(new Slider(0, 0, 100, step: 10, onChange: v => changed = v) { Size = new Vector2(214, 28) });
        ui.Draw(canvas);
        // The track runs from x = 7 to 207 (the knob's half width in from each end).
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = 1, X = 7 + 200 * 0.43f, Y = 14 });
        Assert.Equal(40, slider.Value);
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseMove, X = 5000, Y = 400 });   // way off its edge
        Assert.Equal(100, slider.Value);
        Assert.Equal(100, changed);
    }

    [Fact]
    public void TextInputTypesEditsAndSubmits()
    {
        var (ui, canvas) = Setup();
        string submitted = null;
        var input = ui.Root.Add(new TextInput { MaxLength = 8, OnSubmit = t => submitted = t });
        ui.Draw(canvas);
        Click(ui, input.Rect.Center);
        Assert.Same(input, ui.Focus);
        ui.HandleEvent(new InputEvent { Type = InputEventType.Text, Text = "hello world" });
        Assert.Equal("hello wo", input.Text);   // cut at MaxLength
        ui.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = Key.Backspace });
        ui.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = Key.Home });
        ui.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = Key.Right, Mods = KeyMods.Shift });
        ui.HandleEvent(new InputEvent { Type = InputEventType.Text, Text = "J" });
        Assert.Equal("Jello w", input.Text);
        ui.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = Key.Return });
        Assert.Equal("Jello w", submitted);
        // Keys go to the focused input, not the game, even with the cursor captured; Escape gives focus up.
        Assert.True(ui.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = Key.Escape }));
        Assert.Null(ui.Focus);
        Assert.False(ui.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = Key.W }));
    }

    [Fact]
    public void DropdownOpensPicksAndClosesOnAPressElsewhere()
    {
        var (ui, canvas) = Setup();
        string picked = null;
        var dd = ui.Root.Add(new Dropdown(["Boardwalk", "Sewer", "Docks"], 0, (_, o) => picked = o) { Offset = new Vector2(100, 100) });
        ui.Draw(canvas);
        Click(ui, dd.Rect.Center);
        Assert.True(dd.IsOpen);
        Assert.Same(dd, ui.Popup);
        // The list shows the other options below the box: Sewer, then Docks.
        Click(ui, dd.Rect.Center + new Vector2(0, dd.Rect.H * 2));
        Assert.Equal("Docks", picked);
        Assert.Equal(2, dd.Selected);
        Assert.False(dd.IsOpen);
        Click(ui, dd.Rect.Center);
        Click(ui, new Vector2(1500, 900));
        Assert.False(dd.IsOpen);
        Assert.Null(ui.Popup);
    }

    [Fact]
    public void ScrollBoxScrollsWithinItsContent()
    {
        var (ui, canvas) = Setup();
        var box = ui.Root.Add(new ScrollBox { Size = new Vector2(300, 200), Padding = 0, Spacing = 0 });
        for (int i = 0; i < 10; i++) box.Add(new Widget { Size = new Vector2(100, 50) });
        ui.Draw(canvas);
        Assert.Equal(500, box.ContentHeight);
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseMove, X = 50, Y = 50 });
        ui.HandleEvent(new InputEvent { Type = InputEventType.MouseWheel, WheelY = -100 });
        ui.Draw(canvas);
        Assert.Equal(300, box.Scroll);   // clamped to content - view
        Assert.Equal(-300, box.Children[0].Rect.Y);
    }

    [Fact]
    public void TextMeasuresWiderForLongerStrings()
    {
        var canvas = new Canvas();
        canvas.Begin(1920, 1080);
        if (Font.Default == null) return;   // no UI font on this machine
        var a = canvas.MeasureText("Rat", 24);
        var b = canvas.MeasureText("Rat War", 24);
        Assert.True(b.X > a.X && a.X > 0);
        Assert.Equal(a.Y, b.Y);
        Assert.Equal(2 * a.Y, canvas.MeasureText("Rat\nWar", 24).Y, 0.01);
    }
}

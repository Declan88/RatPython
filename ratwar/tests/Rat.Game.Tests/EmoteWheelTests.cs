using System.Numerics;
using Rat.Game;
using Rat.Platform;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Game.Tests;

/// <summary>The emote wheel: hold B, point, let go to play the emote from behind; pages; what closes it.</summary>
[Collection("Engine")]
public class EmoteWheelTests(ITestOutputHelper log)
{
    [Fact]
    public void SlotsAreClockwiseFromTheTopAndPagesTurn()
    {
        var wheel = new EmoteWheel();
        var names = Enumerable.Range(1, 7).Select(i => $"e{i}").ToArray();
        wheel.SetEmotes(names);
        Assert.Equal(2, wheel.PageCount);
        Assert.Equal(["e1", "e2", "e3", "e4", "e5"], wheel.Slots);
        wheel.Open();
        wheel.Point(new Vector2(0, -100));   // straight up
        Assert.Equal("e1", wheel.Selected);
        wheel.Point(new Vector2(100, -30));  // right, a little up: the second of five (72 degrees)
        Assert.Equal("e2", wheel.Selected);
        wheel.Point(new Vector2(-100, -30));
        Assert.Equal("e5", wheel.Selected);
        wheel.Point(new Vector2(10, 10));    // the middle picks nothing
        Assert.Null(wheel.Selected);

        wheel.ScrollBy(40);
        Assert.Equal(["e6", "e7"], wheel.Slots);
        wheel.Point(new Vector2(0, 100));    // two slots: down is the second
        Assert.Equal("e7", wheel.Selected);
        wheel.ScrollBy(40);
        Assert.Equal(0, wheel.Page);         // wraps
    }

    [Fact]
    public void HoldingBOpensItAndLettingGoPlaysTheEmoteFromBehind()
    {
        using var m = Match.Start();
        var hud = (RatHUD)m.Local.MyHUD;
        var rat = m.LocalRat;
        var wheel = hud.EmoteWheel;
        m.Run(0.5f);
        log.WriteLine(string.Join(", ", rat.PlayerModel.Emotes));

        m.Key(Key.B);
        m.Run(0.3f);
        Assert.True(wheel.IsOpen);
        Assert.True(m.Instance.UI.CursorFree);
        Assert.False(m.Local.UIOnlyInput);   // B stays held

        // The rat holds still while it's open: no walking, no turning.
        var yaw = m.Local.ControlRotation.Yaw;
        m.Key(Key.W);
        m.Local.PlayerInput.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.RightX, AxisValue = 1f });
        m.Run(0.3f);
        Assert.True(rat.CharacterMovement.Velocity.LengthSquared() < 0.01f);
        Assert.Equal(yaw, m.Local.ControlRotation.Yaw, 3);
        // ... and the stick, pushed right, points at the slot on the right.
        Assert.Equal(wheel.Slots[1], wheel.Selected);
        m.Local.PlayerInput.HandleEvent(new InputEvent { Type = InputEventType.GamepadAxis, Axis = (int)GamepadAxis.RightX, AxisValue = 0f });
        m.Key(Key.W, down: false);
        var picked = wheel.Selected;

        m.Key(Key.B, down: false);
        m.Run(Match.Dt);
        Assert.True(wheel.IsClosing);
        Assert.False(m.Instance.UI.CursorFree);
        Assert.True(rat.PlayerModel.IsEmoting);
        Assert.Equal(picked, rat.PlayerModel.Emote);
        Assert.True(rat.ThirdPerson);
        m.Run(EmoteWheel.AnimSeconds + 0.1f);
        Assert.False(wheel.Visible);

        // Walking off ends it, and the view goes back to the eyes.
        m.Key(Key.W);
        m.Run(0.3f);
        Assert.False(rat.PlayerModel.IsEmoting);
        Assert.False(rat.ThirdPerson);
        Assert.True(rat.CharacterMovement.Velocity.LengthSquared() > 0.1f);
        m.Key(Key.W, down: false);
    }

    [Fact]
    public void LettingGoInTheMiddleOrOnTheMovePlaysNothing()
    {
        using var m = Match.Start();
        var hud = (RatHUD)m.Local.MyHUD;
        var rat = m.LocalRat;
        m.Run(0.5f);
        hud.OpenEmoteWheel();
        hud.ReleaseEmoteWheel();   // nothing pointed at
        Assert.False(rat.PlayerModel.IsEmoting);
        m.Run(0.5f);

        m.Key(Key.W);
        m.Run(0.5f);
        hud.OpenEmoteWheel();
        hud.EmoteWheel.Point(new Vector2(0, -100));
        hud.ReleaseEmoteWheel();   // still sliding to a stop: no emote
        Assert.False(rat.PlayerModel.IsEmoting);
        m.Key(Key.W, down: false);
    }

    [Fact]
    public void PausingChattingAndDyingPutItAway()
    {
        using var m = Match.Start();
        var hud = (RatHUD)m.Local.MyHUD;
        m.Run(0.5f);
        hud.OpenEmoteWheel();
        hud.SetPaused(true);
        Assert.False(hud.EmoteWheel.Visible);
        Assert.False(m.Local.IgnoreMoveInput);
        hud.SetPaused(false);

        hud.OpenEmoteWheel();
        hud.OpenChat();
        Assert.False(hud.EmoteWheel.Visible);
        Assert.True(hud.Chat.IsOpen);
        hud.Chat.Close();

        hud.OpenEmoteWheel();
        ChatCommands.Run(m.Local, "/kill");
        m.Run(Match.Dt);
        Assert.False(hud.EmoteWheel.Visible);
        Assert.False(m.Instance.UI.CursorFree);
        hud.OpenEmoteWheel();   // not while dead
        Assert.False(hud.EmoteWheel.Visible);
    }
}

using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>The HUD follows the match: hits, kills, death, the pause menu; and the settings file.</summary>
[Collection("Engine")]
public class HudTests
{
    [Fact]
    public void LocalPlayerGetsTheRatHudInTheUILayer()
    {
        using var m = Match.Start();
        var hud = Assert.IsType<RatHUD>(m.Local.MyHUD);
        Assert.Contains(m.Instance.UI.Root.Children, w => w.Name == "hud");
        hud.Destroy();
        m.Run(Match.Dt);
        Assert.DoesNotContain(m.Instance.UI.Root.Children, w => w.Name == "hud");
    }

    [Fact]
    public void HitsShowDamageNumbersAndKillsReachTheFeed()
    {
        using var m = Match.Start(new Vector3(0, 0.9f, 0), new Vector3(0, 0.9f, -5));
        var hud = (RatHUD)m.Local.MyHUD;
        var bob = m.AddPlayer("Bob");
        m.Run(1f);
        m.LocalRat.ActorLocation = new Vector3(0, RatCharacter.Height / 2, 0);
        bob.Pawn.ActorLocation = new Vector3(0, RatCharacter.Height / 2, -5);
        var usp = m.LocalRat.Weapon;
        usp.Random = new Random(1);
        m.LocalRat.GetActorEyesViewPoint(out var eye, out _);
        int shots = 0;
        while (bob.Pawn is RatCharacter { IsDead: false } && shots++ < 30)
        {
            if (usp.Ammo == 0) m.Run(3f);
            usp.Fire(eye, Vector3.Normalize(new Vector3(0, 0.7f, -5) - eye));
            m.Run(0.3f);
        }
        Assert.True(hud.DamageNumbers.Count > 0);
        Assert.Equal(1, hud.KillFeed.Count);
        m.Run(KillFeed.DisplaySeconds + KillFeed.FadeSeconds + 0.1f);
        Assert.Equal(0, hud.KillFeed.Count);
    }

    [Fact]
    public void AControllerDrivesThePauseMenuWithoutItsButtonsReachingTheGame()
    {
        using var m = Match.Start();
        var hud = (RatHUD)m.Local.MyHUD;
        var ui = m.Instance.UI;
        m.Tap(Rat.Platform.GamepadButton.Start);
        Assert.True(hud.IsPaused);
        Assert.True(ui.NavigationEnabled);
        m.Tap(Rat.Platform.GamepadButton.DpadDown);   // nothing selected: the nearest button
        Assert.Equal("RESUME", (ui.Hovered as Rat.UI.Button)?.Label.Text);
        m.Tap(Rat.Platform.GamepadButton.DpadDown);
        Assert.Equal("SETTINGS", (ui.Hovered as Rat.UI.Button)?.Label.Text);
        m.Tap(Rat.Platform.GamepadButton.A);
        Assert.True(hud.PauseMenu.SettingsOpen);
        m.Tap(Rat.Platform.GamepadButton.B);   // closes the card...
        Assert.False(hud.PauseMenu.SettingsOpen);
        Assert.True(hud.IsPaused);
        m.Tap(Rat.Platform.GamepadButton.B);   // ...then resumes
        Assert.False(hud.IsPaused);
        Assert.False(ui.NavigationEnabled);
        Assert.False(hud.EmoteWheel.Visible);   // the menu's D-pad presses never reached the game

        // In play the D-pad is the game's again (down: the emote wheel).
        m.Pad(Rat.Platform.GamepadButton.DpadDown);
        m.Run(Match.Dt);
        Assert.True(hud.EmoteWheel.Visible);
    }

    [Fact]
    public void PauseGivesTheMouseAndKeysToTheMenu()
    {
        using var m = Match.Start();
        var hud = (RatHUD)m.Local.MyHUD;
        var input = m.Local.PlayerInput;
        input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.KeyDown, Key = Rat.Platform.Key.W });
        m.Run(0.2f);
        Assert.True(m.LocalRat.CharacterMovement.Velocity.LengthSquared() > 0.1f);

        input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.KeyDown, Key = Rat.Platform.Key.Escape });
        m.Run(Match.Dt);
        Assert.True(hud.IsPaused);
        Assert.True(m.Local.UIOnlyInput);
        Assert.True(m.Instance.UI.CursorFree);
        // W was let go of when the menu opened, and pressing it again doesn't reach the rat.
        input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.KeyUp, Key = Rat.Platform.Key.Escape });
        input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.KeyDown, Key = Rat.Platform.Key.W });
        m.Run(1f);
        Assert.True(m.LocalRat.CharacterMovement.Velocity.LengthSquared() < 0.01f);

        input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.KeyDown, Key = Rat.Platform.Key.Escape });
        m.Run(Match.Dt);
        Assert.False(hud.IsPaused);
        Assert.False(m.Local.UIOnlyInput);
        Assert.False(m.Instance.UI.CursorFree);
    }

    [Fact]
    public void CrosshairGapIsTheSpreadConeOnScreen()
    {
        Assert.Equal(0, Crosshair.Gap(0, 45), 3);
        Assert.Equal(540, Crosshair.Gap(22.5f, 45), 2);   // half the fov: the top edge of a 1080-high screen
    }

    [Fact]
    public void SettingsKeepThePythonFileNames()
    {
        string saved = RatSettings.FilePath;
        RatSettings.FilePath = Path.Combine(Path.GetTempPath(), $"rat_settings_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(RatSettings.FilePath, """{"ssr": false, "fps_limit": 144, "damage_numbers": false, "unknown": 1}""");
            var s = RatSettings.Load();
            Assert.False(s.Ssr);
            Assert.Equal(144, s.FpsLimit);
            Assert.False(s.DamageNumbers);
            Assert.True(s.Bloom);   // missing: the default
            s.ControllerSensitivity = 1.5f;
            s.Save();
            string json = File.ReadAllText(RatSettings.FilePath);
            Assert.Contains("\"controller_sensitivity\": 1.5", json);
            Assert.Equal(1.5f, RatSettings.Load().ControllerSensitivity);
        }
        finally
        {
            File.Delete(RatSettings.FilePath);
            RatSettings.FilePath = saved;
        }
    }
}

using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Rat.Online;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>The main menu level: offline it offers singleplayer only; the wardrobe dresses the preview rat and is
/// saved; hosting and joining (a pretend online service) go through the lobby room into a match; leaving comes back.</summary>
[Collection("Engine")]
public class MainMenuTests
{
    sealed class Menu : IDisposable
    {
        public RatGameInstance Game;
        public FakeOnlineSession Online;
        public const float Dt = 1f / 60f;

        public static Menu Open(bool online = true)
        {
            RatSettings.Reset();
            File.Delete(RatSettings.FilePath);
            var m = new Menu { Online = new FakeOnlineSession { Online = online } };
            m.Game = new RatGameInstance { Online = m.Online };
            Engine.Init(m.Game);
            m.Game.OpenLevel(RatGameInstance.MenuLevel);
            m.Run(Dt);
            return m;
        }

        public World World => Game.World;
        public MainMenuHUD Hud => (MainMenuHUD)Game.LocalPlayers[0].PlayerController.MyHUD;
        public MainMenu Main => Hud.Menu;
        public LobbyRoom Lobby => Hud.Lobby;

        public void Run(float seconds)
        {
            for (int i = 0, n = Math.Max(1, (int)MathF.Round(seconds / Dt)); i < n; i++)
            {
                Engine.Instance.Tick(Dt);
                Game.SyncUINavigation();
                Game.UI.Tick(Dt);
            }
        }

        public void Dispose() => Engine.Instance?.Shutdown();
    }

    [Fact]
    public void OfflineItIsSingleplayerOnlyAndLooksThroughTheStage()
    {
        using var m = Menu.Open(online: false);
        Assert.IsType<MainMenuGameMode>(m.World.AuthGameMode);
        var pc = m.Game.LocalPlayers[0].PlayerController;
        Assert.Null(pc.Pawn);
        Assert.IsType<MenuStage>(pc.ViewTarget);
        Assert.True(pc.UIOnlyInput);
        Assert.True(m.Game.UI.CursorFree);
        Assert.False(m.Main.MultiplayerShown);
        m.Main.Host();
        Assert.StartsWith("Online play is off", m.Main.Status);

        // Reconnect brings HOST and JOIN.
        m.Main.Reconnect();
        Assert.True(m.Main.MultiplayerShown);
    }

    [Fact]
    public void TheWardrobeDressesThePreviewAndIsSaved()
    {
        using var m = Menu.Open();
        var stage = MenuStage.Find(m.World);
        var hats = stage.Preview.Hats;
        Assert.Equal(8, hats.Count);
        Assert.Equal("Bbqhat", MainMenu.HatDisplayName("bbqhat"));
        m.Main.PickHat(3);
        m.Main.PickColor(0.08f, 0.7f, 0.6f);
        m.Run(Menu.Dt);
        Assert.Equal(hats[2], RatSettings.Current.Hat);
        var fur = Assert.NotNull(RatSettings.Current.Fur);
        Assert.Equal(0.6f, MathF.Max(fur.X, MathF.Max(fur.Y, fur.Z)), 3);
        Assert.Equal(fur, stage.Preview.Tint);
        var (h, s, v) = MainMenu.RgbToHsv(fur);
        Assert.Equal(0.08f, h, 3);
        Assert.Equal(0.7f, s, 3);
        Assert.Equal(0.6f, v, 3);

        // Saved, and worn in a match.
        RatSettings.Reset();
        Assert.Equal(hats[2], RatSettings.Current.Hat);
        m.Main.ResetColor();
        Assert.Null(RatSettings.Current.Fur);
        m.Main.OpenColorCard(true);
        m.Main.OpenSettingsCard(true);
        Assert.False(m.Main.ColorCardOpen);   // one card at a time
        Assert.True(m.Main.SettingsCardOpen);
    }

    /// <summary>Where a pending travel goes and with which rules (the match levels need a GPU to load, so tests
    /// stop at the request).</summary>
    static void AssertTravelsTo(Menu m, string level, Type mode)
    {
        Assert.Equal(level, m.Game.TravelDestination);
        Assert.Equal(mode, m.Game.GameModeOverride.Class?.ClrType);
    }

    [Fact]
    public void SingleplayerStartsTheMainMapAndDisconnectComesBack()
    {
        using var m = Menu.Open(online: false);
        m.Main.StartSingleplayer();
        AssertTravelsTo(m, "levels/mainmap.ratlevel", typeof(DeathmatchGameMode));

        m.Game.Disconnect();
        m.Run(Menu.Dt);
        Assert.IsType<MainMenuGameMode>(m.World.AuthGameMode);
        Assert.Contains(m.Game.UI.Root.Children, w => w.Name == "main_menu");
        Assert.True(m.Game.UI.CursorFree);
    }

    [Fact]
    public void HostingWaitsForAPlayerThenStartsTheLobbysMatch()
    {
        using var m = Menu.Open();
        Assert.True(m.Main.MultiplayerShown);
        m.Main.Host();
        Assert.Equal("Creating lobby...", m.Main.Status);
        m.Run(Menu.Dt * 2);
        Assert.False(m.Main.Visible);
        Assert.True(m.Lobby.Visible);
        Assert.True(m.Lobby.HostControls);
        Assert.Equal("cheese_war", m.Online.CurrentLobby.Mode);
        Assert.Equal(["You (you)"], m.Lobby.PlayerRows);
        Assert.StartsWith("Waiting for players", m.Lobby.StartHint);
        m.Lobby.PressStart();
        Assert.False(m.Online.GameStarted);

        m.Run(m.Online.JoinDelay + LobbyRoom.PollSeconds + 0.1f);
        Assert.Equal(["You (you)", "Rat Friend"], m.Lobby.PlayerRows);
        Assert.Equal("", m.Lobby.StartHint);

        m.Lobby.PickMode("deathmatch");
        m.Run(Menu.Dt);
        Assert.Equal("deathmatch", m.Online.CurrentLobby.Mode);
        Assert.Equal(["Boardwalk"], m.Lobby.MapChoices);
        m.Lobby.PressStart();
        Assert.True(m.Online.GameStarted);
        m.Run(Menu.Dt);   // (the room sees it start on its next update)
        AssertTravelsTo(m, "levels/mainmap.ratlevel", typeof(DeathmatchGameMode));
    }

    [Fact]
    public void JoiningListsSearchesAsksForThePasswordAndWaitsForTheHost()
    {
        using var m = Menu.Open();
        m.Main.ToggleJoin();
        Assert.True(m.Main.JoinOpen);
        Assert.Equal("Searching...", m.Main.ListStatus);
        m.Run(Menu.Dt);
        Assert.Equal(["Full House", "Old Timers  (v0.1.2)", "Rat King Lobby", "Sewer Rats"], m.Main.Rows);
        Assert.Equal("4 lobbies", m.Main.ListStatus);
        m.Main.Search("rat");
        Assert.Equal(["Rat King Lobby", "Sewer Rats"], m.Main.Rows);
        m.Main.Search("nothing");
        Assert.Equal("No lobbies match your search", m.Main.ListStatus);
        m.Main.Search("");
        Assert.True(m.Game.UI.Back());   // a controller's B closes the list...
        Assert.False(m.Main.JoinOpen);
        Assert.False(m.Game.UI.Back());   // ...and then there's nothing to back out of
        m.Main.ToggleJoin();
        m.Run(Menu.Dt);

        m.Main.Select("Old Timers");
        Assert.Contains("version 0.1.2", m.Main.Status);
        m.Main.Select("Full House");
        Assert.Equal("That lobby is full", m.Main.Status);
        m.Main.Select("Sewer Rats");
        Assert.True(m.Main.PasswordAsked);
        m.Main.EnterPassword("gouda");
        Assert.Equal("Wrong password", m.Main.Status);
        m.Main.EnterPassword("cheese");
        Assert.False(m.Main.PasswordAsked);
        m.Run(Menu.Dt * 2);
        Assert.True(m.Lobby.Visible);
        Assert.False(m.Lobby.HostControls);
        Assert.False(m.Lobby.StartShown);
        Assert.Contains("Sewer Rats", m.Lobby.ReadOnlySummary);
        Assert.Contains("Mode: Deathmatch", m.Lobby.ReadOnlySummary);
        Assert.Contains("Rat Friend (host)", m.Lobby.PlayerRows);

        // Leaving goes back to the menu; joining again and the host starting takes everyone in.
        m.Lobby.PressLeave();
        Assert.True(m.Main.Visible);
        Assert.False(m.Online.InLobby);
        m.Main.ToggleJoin();
        m.Run(Menu.Dt);
        m.Main.Select("Rat King Lobby");
        m.Run(Menu.Dt * 2);
        m.Online.StartGame();   // the host presses START
        m.Run(Menu.Dt);   // (seen within a frame; the frame after would load the map)
        AssertTravelsTo(m, "levels/mainmap.ratlevel", typeof(CheeseWarGameMode));
    }
}

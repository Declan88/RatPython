using Rat.Online;
using Xunit;

namespace Rat.Engine.Tests;

/// <summary>The lobby keys the Steam session writes and reads (the Python game's, kept the same).</summary>
public class LobbyDataTests
{
    [Fact]
    public void PasswordHashesMatchThePythonGame()
    {
        // hashlib.sha256(("a1b2c3d4e5f60718" + "cheese").encode("utf-8")).hexdigest()
        Assert.Equal("84f3ed31420b2037eb59fcc271ecda336df145e6468ac3cd292534cfe41aed5e", LobbyData.HashPassword("a1b2c3d4e5f60718", "cheese"));
    }

    [Fact]
    public void ANewLobbyReadsBackAsItWasMade()
    {
        var data = LobbyData.ForNewLobby(new LobbySettings("Sewer Rats", "mainmap", "cheese_war", 8, "cheese"), "Rat King", "0.2.0");
        Assert.Equal("Rat King", data[LobbyData.IdentityKey]);
        Assert.Equal("0", data[LobbyData.StartedKey]);
        Assert.Equal(16, data[LobbyData.SaltKey].Length);
        string Get(string key) => data.GetValueOrDefault(key);

        var info = LobbyData.Read(42, Get, players: 3, version: "0.2.0");
        Assert.Equal(new LobbyInfo(42, "Sewer Rats", "mainmap", "cheese_war", 3, 8, true, "0.2.0", Compatible: true), info);
        Assert.True(LobbyData.CheckPassword(Get, "cheese"));
        Assert.False(LobbyData.CheckPassword(Get, "brie"));
        Assert.False(LobbyData.Read(42, Get, 3, "0.2.1").Compatible);
    }

    [Fact]
    public void AnOpenLobbyNeedsNoPasswordAndOldOnesReadSafely()
    {
        var open = LobbyData.ForNewLobby(new LobbySettings("Open", "mainmap", "deathmatch", 10), "Rat King", "0.2.0");
        Assert.False(open.ContainsKey(LobbyData.HashKey));
        Assert.True(LobbyData.CheckPassword(k => open.GetValueOrDefault(k), "anything"));

        // A lobby with hardly any keys (an older build's): defaults, and not ours to join.
        var bare = LobbyData.Read(7, _ => "", 1, "0.2.0");
        Assert.Equal(("Unnamed lobby", "deathmatch", 0, false), (bare.Name, bare.Mode, bare.MaxPlayers, bare.Compatible));
        Assert.Equal("that lobby is on an older version than yours (0.2.0)", LobbyData.VersionMismatch("", "0.2.0"));
        Assert.Equal("that lobby is on version 0.1.2, you're on 0.2.0", LobbyData.VersionMismatch("0.1.2", "0.2.0"));
        Assert.Null(LobbyData.VersionMismatch("0.2.0", "0.2.0"));
    }
}

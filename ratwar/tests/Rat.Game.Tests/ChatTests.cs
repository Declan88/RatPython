using Rat.Framework;
using Rat.Game;
using Rat.Platform;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>The chat box: Enter opens it over the game, lines go to everyone through the game state, "/" opens
/// command mode with suggestions and Tab completion, Up/Down recall, and the log fades.</summary>
[Collection("Engine")]
public class ChatTests
{
    static (RatHUD Hud, ChatBox Chat) Hud(Match m)
    {
        var hud = (RatHUD)m.Local.MyHUD;
        return (hud, hud.Chat);
    }

    /// <summary>Presses and lets go of <paramref name="key"/>, then runs a frame.</summary>
    static void Tap(Match m, Key key)
    {
        m.Key(key);
        m.Run(Match.Dt);
        m.Key(key, down: false);
        m.Run(Match.Dt);
    }

    [Fact]
    public void EnterOpensTheChatAndWhatsSaidReachesEveryone()
    {
        using var m = Match.Start();
        var (_, chat) = Hud(m);
        var heard = new List<ChatLine>();
        m.State.ChatReceived += heard.Add;
        m.Run(0.2f);

        Tap(m, Key.Return);
        Assert.True(chat.IsOpen);
        Assert.True(m.Local.UIOnlyInput);
        Assert.True(m.Instance.UI.CursorFree);

        // Typing goes to the box, not the rat: W is a letter now.
        m.Key(Key.W);
        m.Text("w");
        m.Run(0.3f);
        m.Key(Key.W, down: false);
        Assert.True(m.LocalRat.CharacterMovement.Velocity.LengthSquared() < 0.01f);
        m.Text("ell met");
        Assert.Equal("well met", chat.Text);

        Tap(m, Key.Return);
        Assert.False(chat.IsOpen);
        Assert.False(m.Local.UIOnlyInput);
        Assert.False(m.Instance.UI.CursorFree);
        var line = Assert.Single(heard);
        Assert.Equal("well met", line.Text);
        Assert.Same(m.Local.PlayerState, line.From);
        Assert.Equal($"{line.Sender}: well met", Assert.Single(chat.Lines));

        // Others' lines show too; everything fades after a while.
        var bob = m.AddPlayer("Bob");
        ((RatPlayerController)bob).Say("  hi  ");
        Assert.Equal("Bob: hi", chat.Lines[^1]);
        ((RatPlayerController)bob).Say("   ");   // nothing to say
        Assert.Equal(2, chat.Lines.Count);
        m.Run(ChatBox.DisplaySeconds + ChatBox.FadeSeconds + 0.1f);
        Assert.Empty(chat.Lines);

        // Movement is back.
        m.Key(Key.W);
        m.Run(0.3f);
        Assert.True(m.LocalRat.CharacterMovement.Velocity.LengthSquared() > 0.1f);
    }

    [Fact]
    public void EscapeClosesItAndPausingWins()
    {
        using var m = Match.Start();
        var (hud, chat) = Hud(m);
        var heard = new List<ChatLine>();
        m.State.ChatReceived += heard.Add;
        Tap(m, Key.Return);
        m.Text("never mind");
        Tap(m, Key.Escape);
        Assert.False(chat.IsOpen);
        Assert.False(hud.IsPaused);   // the Escape only closed the chat
        Assert.False(m.Local.UIOnlyInput);
        Assert.Empty(heard);

        Tap(m, Key.Return);
        hud.SetPaused(true);
        m.Run(Match.Dt);
        Assert.False(chat.IsOpen);
        Assert.True(m.Local.UIOnlyInput);
        hud.OpenChat();
        Assert.False(chat.IsOpen);   // not over the pause menu
        hud.SetPaused(false);
        Assert.False(m.Local.UIOnlyInput);
    }

    [Fact]
    public void SlashOpensCommandsWithSuggestionsAndTabCompletes()
    {
        using var m = Match.Start();
        var (_, chat) = Hud(m);
        var heard = new List<ChatLine>();
        m.State.ChatReceived += heard.Add;
        m.Run(0.2f);

        m.Key(Key.Slash);
        m.Run(Match.Dt);
        m.Text("/");   // the key's own text arriving after the box opened is not typed twice
        m.Run(Match.Dt);
        Assert.Equal("/", chat.Text);
        Assert.Contains("/adddummy", chat.Suggestions);
        Assert.Contains("/kill [player]", chat.Suggestions);
        m.Key(Key.Slash, down: false);

        // Tab cycles every command, wrapping.
        Tap(m, Key.Tab);
        Assert.Equal("/adddummy ", chat.Text);
        Tap(m, Key.Tab);
        Assert.Equal("/give ", chat.Text);

        // An edit starts over: "/k" has one match, which completes, then Tab moves on to its argument.
        m.Key(Key.Backspace);
        m.Key(Key.Backspace);
        m.Key(Key.Backspace);
        m.Key(Key.Backspace);
        m.Key(Key.Backspace);
        m.Text("k");
        m.Run(Match.Dt);
        Assert.Equal("/k", chat.Text);
        Assert.Equal(["/kill [player]", ChatCommands.Find("kill").Help], chat.Suggestions);
        Tap(m, Key.Tab);
        Assert.Equal("/kill ", chat.Text);
        Assert.Contains(m.Local.PlayerState.PlayerName, chat.Suggestions);
        Tap(m, Key.Tab);
        Assert.Equal($"/kill {m.Local.PlayerState.PlayerName}", chat.Text);

        // Enter runs it: the reply shows in the log, nothing is said to anyone.
        Tap(m, Key.Return);
        Assert.True(m.LocalRat.IsDead);
        Assert.Equal("You died.", Assert.Single(chat.Lines));
        Assert.Empty(heard);

        chat.Open("/");
        chat.Type("nope");
        chat.Submit();
        Assert.StartsWith("Unknown command: /nope", chat.Lines[^1]);
    }

    [Fact]
    public void UpAndDownRecallWhatWasSent()
    {
        using var m = Match.Start();
        var (_, chat) = Hud(m);
        foreach (var said in new[] { "one", "two", "two", "three" })
        {
            chat.Open();
            chat.Type(said);
            chat.Submit();
        }
        Tap(m, Key.Return);
        m.Text("draft");
        Tap(m, Key.Up);
        Assert.Equal("three", chat.Text);
        Tap(m, Key.Up);
        Assert.Equal("two", chat.Text);   // the repeat is remembered once
        Tap(m, Key.Up);
        Assert.Equal("one", chat.Text);
        Tap(m, Key.Up);
        Assert.Equal("one", chat.Text);   // the oldest stays
        Tap(m, Key.Down);
        Tap(m, Key.Down);
        Assert.Equal("three", chat.Text);
        Tap(m, Key.Down);
        Assert.Equal("draft", chat.Text);
        Assert.Equal(ChatBox.LogLines >= 4 ? 4 : ChatBox.LogLines, chat.Lines.Count);
    }
}

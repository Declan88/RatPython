namespace Rat.Online;

/// <summary>A lobby as a search lists it (or the one we're in).</summary>
public sealed record LobbyInfo(ulong Id, string Name, string Map, string Mode, int Players, int MaxPlayers, bool HasPassword,
    string Version, bool Compatible = true)
{
    public bool IsFull => MaxPlayers > 0 && Players >= MaxPlayers;
}

/// <summary>Someone in the lobby: their id and display name (null while it's still loading).</summary>
public sealed record LobbyMember(ulong Id, string Name);

/// <summary>What a new lobby starts with.</summary>
public sealed record LobbySettings(string Name, string Map, string Mode, int MaxPlayers, string Password = "");

/// <summary>
/// The platform's online services, as the menus need them (Unreal's online subsystem: identity plus the session
/// interface, cut down). Who we are (name, avatar), and lobbies: host one, search for and join others, the members
/// and settings of ours, and the host's "start" that sends everyone into the match. This base is the offline
/// stand-in: nothing is <see cref="Available"/> and every request fails with <see cref="InitError"/>, so a menu
/// built on it offers singleplayer only. A platform (Steam) subclasses it. Results arrive through callbacks during
/// <see cref="Tick"/> (main thread).
/// </summary>
public class OnlineSession
{
    /// <summary>Lobby key names (<see cref="SetLobbySetting"/>).</summary>
    public const string NameKey = "lobby_name", MapKey = "map", ModeKey = "mode";

    /// <summary>The services are up (logged in), so hosting and joining can work.</summary>
    public virtual bool Available => false;
    /// <summary>Why they aren't (shown under the menu's warning), or null.</summary>
    public virtual string InitError => null;
    /// <summary>Tries to bring the services up again (the menu's Reconnect). True if they now are.</summary>
    public virtual bool Reconnect() => Available;

    public virtual ulong LocalId => 0;
    public virtual string LocalName => null;
    /// <summary>A member's avatar as 64x64 RGBA, or null (none, or not loaded yet).</summary>
    public virtual byte[] AvatarRgba(ulong id) => null;
    /// <summary>A lobby member's display name, or null while unknown.</summary>
    public virtual string NameOf(ulong id) => id == LocalId ? LocalName : null;

    // ------------------------------------------------------------------ lobbies

    protected string Unavailable => InitError ?? "online play isn't available";

    public virtual void HostLobby(LobbySettings settings, Action<bool, string> done) => done(false, Unavailable);
    public virtual void FindLobbies(Action<IReadOnlyList<LobbyInfo>, string> done) => done([], Unavailable);
    public virtual bool CheckPassword(LobbyInfo lobby, string password) => false;
    public virtual void JoinLobby(LobbyInfo lobby, Action<bool, string> done) => done(false, Unavailable);
    public virtual void LeaveLobby() { }

    /// <summary>The lobby we're in, as it is now (the host's live edits included), or null.</summary>
    public virtual LobbyInfo CurrentLobby => null;
    public virtual bool InLobby => CurrentLobby != null;
    public virtual bool IsHost => false;
    public virtual ulong HostId => 0;
    /// <summary>The lobby's members, in join order.</summary>
    public virtual IReadOnlyList<LobbyMember> Members => [];
    /// <summary>The host changes a lobby setting (<see cref="NameKey"/>, <see cref="MapKey"/>, <see cref="ModeKey"/>).</summary>
    public virtual void SetLobbySetting(string key, string value) { }

    /// <summary>How many must be in the lobby before the host can start.</summary>
    public virtual int MinPlayersToStart => 2;
    public bool CanStartGame => IsHost && Members.Count >= MinPlayersToStart;
    /// <summary>The host starts the match for everyone in the lobby. False if it can't yet.</summary>
    public virtual bool StartGame() => false;
    /// <summary>The host has started the match (seen by everyone, the host included).</summary>
    public virtual bool GameStarted => false;
    public virtual void ClearGameStarted() { }

    /// <summary>Runs the platform's callbacks.</summary>
    public virtual void Tick(float deltaSeconds) { }

    /// <summary>How the lobby's players reach each other once the game starts (null: no online play; the match is
    /// played offline). The game instance owns it from then on.</summary>
    public virtual Rat.Net.INetTransport CreateTransport() => null;

    /// <summary>The game is closing: leave any lobby and log out.</summary>
    public virtual void Shutdown() { }
}

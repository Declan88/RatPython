using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Rat.Online;

/// <summary>
/// What a lobby says about itself, as key/value strings any platform's lobbies can carry (network_manager.py's lobby
/// data, kept the same): its name, map and mode, size, version, and a salted password hash. Steam has no lobby
/// passwords, so the host publishes the hash and joiners check against it before joining: enough to keep casual
/// joiners out, not a lock.
/// </summary>
public static class LobbyData
{
    public const string IdentityKey = "GameIdentity", MaxPlayersKey = "max_players", HasPasswordKey = "has_password",
        SaltKey = "pw_salt", HashKey = "pw_hash", VersionKey = "version", HostKey = "host", StartedKey = "game_started";

    /// <summary>sha256(salt + password) in lowercase hex (Python's hash_password).</summary>
    public static string HashPassword(string salt, string password) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes((salt ?? "") + (password ?? ""))));

    public static bool CheckPassword(Func<string, string> get, string password) =>
        get(HasPasswordKey) != "1" || HashPassword(get(SaltKey), password) == get(HashKey);

    /// <summary>The keys a new lobby is created with (a fresh salt when it has a password).</summary>
    public static Dictionary<string, string> ForNewLobby(LobbySettings settings, string identity, string version)
    {
        var data = new Dictionary<string, string>
        {
            [IdentityKey] = identity,
            [OnlineSession.NameKey] = settings.Name,
            [OnlineSession.MapKey] = settings.Map,
            [OnlineSession.ModeKey] = settings.Mode,
            [MaxPlayersKey] = settings.MaxPlayers.ToString(CultureInfo.InvariantCulture),
            [HasPasswordKey] = string.IsNullOrEmpty(settings.Password) ? "0" : "1",
            [VersionKey] = version,
            [StartedKey] = "0",
        };
        if (!string.IsNullOrEmpty(settings.Password))
        {
            var salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
            data[SaltKey] = salt;
            data[HashKey] = HashPassword(salt, settings.Password);
        }
        return data;
    }

    /// <summary>A lobby as the list shows it, from its keys; <paramref name="version"/> is ours (only lobbies on it
    /// can be joined).</summary>
    public static LobbyInfo Read(ulong id, Func<string, string> get, int players, string version)
    {
        string lobbyVersion = get(VersionKey) ?? "";
        int.TryParse(get(MaxPlayersKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxPlayers);
        return new LobbyInfo(id, get(OnlineSession.NameKey) is { Length: > 0 } name ? name : "Unnamed lobby", get(OnlineSession.MapKey) ?? "",
            get(OnlineSession.ModeKey) is { Length: > 0 } mode ? mode : "deathmatch", players, maxPlayers, get(HasPasswordKey) == "1",
            lobbyVersion, Compatible: lobbyVersion == version);
    }

    /// <summary>Why a lobby on <paramref name="lobbyVersion"/> can't be joined from <paramref name="version"/>, or
    /// null if it can.</summary>
    public static string VersionMismatch(string lobbyVersion, string version) =>
        lobbyVersion == version ? null
        : string.IsNullOrEmpty(lobbyVersion) ? $"that lobby is on an older version than yours ({version})"
        : $"that lobby is on version {lobbyVersion}, you're on {version}";
}

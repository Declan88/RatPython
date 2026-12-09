using System.Runtime.InteropServices;
using Rat.Core;
using Rat.Net;
using Steamworks;

namespace Rat.Online;

/// <summary>Which Steam app and game this is: the app id to start as (unless Steam launched us as another, such as
/// a playtest app), the tag its lobbies are found by, the version only lobbies on which can be joined, and the
/// account that may start a lobby alone (for testing).</summary>
public sealed record SteamOptions(uint AppId, string GameIdentity, string Version, ulong AdminId = 0);

/// <summary>
/// The online session on Steam (network_manager.py): logs in through the running Steam client, hosts public lobbies
/// tagged with the game's identity and settings, lists and joins them (refusing other versions), keeps the member
/// list and owner, and starts the match with a lobby flag every member watches. Once started, players talk over a
/// <see cref="SteamTransport"/> that only listens to the lobby's members. Lobby reads go through the Steam client,
/// so they're cached and refreshed when Steam says the lobby changed (and every second regardless).
/// </summary>
public sealed class SteamOnlineSession : OnlineSession
{
    /// <summary>Steam's callbacks are pumped at most this often (each pump talks to the Steam client).</summary>
    const float CallbackInterval = 1f / 60f;
    const float RefreshInterval = 1f;

    readonly SteamOptions _options;
    bool _up;
    string _initError;
    float _sinceCallbacks, _sinceRefresh;

    CallResult<LobbyCreated_t> _created;
    CallResult<LobbyMatchList_t> _listed;
    CallResult<LobbyEnter_t> _entered;
    Callback<LobbyDataUpdate_t> _dataChanged;
    Callback<LobbyChatUpdate_t> _membersChanged;
    Callback<PersonaStateChange_t> _personaChanged;

    CSteamID _lobby = CSteamID.Nil;
    LobbyInfo _current;
    ulong _owner;
    bool _started, _dirty;
    readonly List<LobbyMember> _members = new();
    readonly Dictionary<ulong, byte[]> _avatars = new();

    public SteamOnlineSession(SteamOptions options)
    {
        _options = options;
        Start();
    }

    /// <summary>
    /// Steamworks.NET reads each callback with Marshal.PtrToStructure(pointer, Type); a NativeAOT build only has the
    /// marshalling data for structs it sees used through Marshal's generic methods, so every callback and call result
    /// the engine listens for is named here (without this, a published build fails to read them: "missing structure
    /// marshalling data"). Add a struct here when adding a Callback or CallResult.
    /// </summary>
    static int KeepCallbackMarshalling() =>
        Marshal.SizeOf<LobbyCreated_t>() + Marshal.SizeOf<LobbyEnter_t>() + Marshal.SizeOf<LobbyMatchList_t>()
        + Marshal.SizeOf<LobbyChatUpdate_t>() + Marshal.SizeOf<LobbyDataUpdate_t>() + Marshal.SizeOf<PersonaStateChange_t>()
        + Marshal.SizeOf<SteamNetworkingMessagesSessionFailed_t>() + Marshal.SizeOf<SteamNetworkingMessagesSessionRequest_t>();

    bool Start()
    {
        if (_up) return true;
        // Steamworks.NET is built per platform (struct packing differs); the wrong build misreads every callback.
        if (!Packsize.Test())
        {
            _initError = "this build has the wrong Steamworks.NET for this platform";
            Log.Error($"steam: {_initError}");
            return false;
        }
        try
        {
            // Steam starts us as the app in SteamAppId (set when Steam itself launched the game, e.g. the playtest
            // app); a dev run says which app it is here (or with steam_appid.txt beside the exe).
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SteamAppId")))
                Environment.SetEnvironmentVariable("SteamAppId", _options.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var result = SteamAPI.InitEx(out var message);
            if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
            {
                _initError = result == ESteamAPIInitResult.k_ESteamAPIInitResult_NoSteamClient ? "Steam is not running"
                    : string.IsNullOrEmpty(message) ? result.ToString() : message;
                Log.Warn($"steam: not available ({_initError})");
                return false;
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _initError = "Steam's library is missing";
            Log.Warn($"steam: {e.Message}");
            return false;
        }
        KeepCallbackMarshalling();
        _up = true;
        _initError = null;
        SteamNetworkingUtils.InitRelayNetworkAccess();   // relays ready before anyone is messaged
        _created = CallResult<LobbyCreated_t>.Create();
        _listed = CallResult<LobbyMatchList_t>.Create();
        _entered = CallResult<LobbyEnter_t>.Create();
        _dataChanged = Callback<LobbyDataUpdate_t>.Create(_ => _dirty = true);
        _membersChanged = Callback<LobbyChatUpdate_t>.Create(_ => _dirty = true);
        _personaChanged = Callback<PersonaStateChange_t>.Create(c =>
        {
            _avatars.Remove(c.m_ulSteamID);
            _dirty = true;
        });
        Log.Info($"steam: logged in as {LocalName} ({LocalId}), app {SteamUtils.GetAppID()}");
        return true;
    }

    public override bool Available => _up;
    public override string InitError => _initError;
    public override bool Reconnect() => Start();

    public override ulong LocalId => _up ? SteamUser.GetSteamID().m_SteamID : 0;
    public override string LocalName => _up ? SteamFriends.GetPersonaName() : null;

    public override string NameOf(ulong id)
    {
        if (!_up) return null;
        if (id == LocalId) return LocalName;
        var steamId = new CSteamID(id);
        if (SteamFriends.RequestUserInformation(steamId, bRequireNameOnly: true)) return null;   // on its way
        var name = SteamFriends.GetFriendPersonaName(steamId);
        return string.IsNullOrEmpty(name) || name == "[unknown]" ? null : name;
    }

    /// <summary>The 64x64 avatar (Steam's medium size), once Steam has it.</summary>
    public override byte[] AvatarRgba(ulong id)
    {
        if (!_up) return null;
        if (_avatars.TryGetValue(id, out var cached)) return cached;
        int image = SteamFriends.GetMediumFriendAvatar(new CSteamID(id));
        if (image <= 0 || !SteamUtils.GetImageSize(image, out uint w, out uint h) || w != 64 || h != 64) return null;   // -1: loading
        var rgba = new byte[64 * 64 * 4];
        if (!SteamUtils.GetImageRGBA(image, rgba, rgba.Length)) return null;
        return _avatars[id] = rgba;
    }

    // ------------------------------------------------------------------ lobbies

    string Get(CSteamID lobby, string key) => SteamMatchmaking.GetLobbyData(lobby, key);

    LobbyInfo Read(CSteamID lobby) =>
        LobbyData.Read(lobby.m_SteamID, key => Get(lobby, key), SteamMatchmaking.GetNumLobbyMembers(lobby), _options.Version);

    public override void HostLobby(LobbySettings settings, Action<bool, string> done)
    {
        if (!_up)
        {
            base.HostLobby(settings, done);
            return;
        }
        LeaveLobby();
        var call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePublic, Math.Max(1, settings.MaxPlayers));
        _created.Set(call, (result, ioFailure) =>
        {
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                done(false, ioFailure ? "Steam didn't answer" : $"Steam said {result.m_eResult}");
                return;
            }
            _lobby = new CSteamID(result.m_ulSteamIDLobby);
            foreach (var (key, value) in LobbyData.ForNewLobby(settings, _options.GameIdentity, _options.Version))
                SteamMatchmaking.SetLobbyData(_lobby, key, value);
            SteamMatchmaking.SetLobbyData(_lobby, LobbyData.HostKey, LocalId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Refresh();
            Log.Info($"steam: hosting lobby {_lobby.m_SteamID} \"{settings.Name}\"");
            done(true, null);
        });
    }

    public override void FindLobbies(Action<IReadOnlyList<LobbyInfo>, string> done)
    {
        if (!_up)
        {
            base.FindLobbies(done);
            return;
        }
        // Only our game's lobbies (GameIdentity), from anywhere in the world.
        SteamMatchmaking.AddRequestLobbyListStringFilter(LobbyData.IdentityKey, _options.GameIdentity, ELobbyComparison.k_ELobbyComparisonEqual);
        SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
        _listed.Set(SteamMatchmaking.RequestLobbyList(), (result, ioFailure) =>
        {
            if (ioFailure)
            {
                done([], "Steam didn't answer");
                return;
            }
            var lobbies = new List<LobbyInfo>();
            for (int i = 0; i < result.m_nLobbiesMatching; i++) lobbies.Add(Read(SteamMatchmaking.GetLobbyByIndex(i)));
            done(lobbies, null);
        });
    }

    public override bool CheckPassword(LobbyInfo lobby, string password)
    {
        if (!_up) return false;
        var id = new CSteamID(lobby.Id);
        return LobbyData.CheckPassword(key => Get(id, key), password);
    }

    public override void JoinLobby(LobbyInfo lobby, Action<bool, string> done)
    {
        if (!_up)
        {
            base.JoinLobby(lobby, done);
            return;
        }
        LeaveLobby();
        _entered.Set(SteamMatchmaking.JoinLobby(new CSteamID(lobby.Id)), (result, ioFailure) =>
        {
            var response = (EChatRoomEnterResponse)result.m_EChatRoomEnterResponse;
            if (ioFailure || response != EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                done(false, ioFailure ? "Steam didn't answer" : response switch
                {
                    EChatRoomEnterResponse.k_EChatRoomEnterResponseFull => "the lobby is full",
                    EChatRoomEnterResponse.k_EChatRoomEnterResponseDoesntExist => "the lobby no longer exists",
                    EChatRoomEnterResponse.k_EChatRoomEnterResponseBanned => "you can't join that lobby",
                    _ => $"couldn't join ({response})",
                });
                return;
            }
            var id = new CSteamID(result.m_ulSteamIDLobby);
            // Players on different versions can't play together: out again at once (the list greys them out; this
            // covers any other way in, like a friend's invite).
            if (LobbyData.VersionMismatch(Get(id, LobbyData.VersionKey), _options.Version) is { } mismatch)
            {
                SteamMatchmaking.LeaveLobby(id);
                done(false, mismatch);
                return;
            }
            _lobby = id;
            Refresh();
            Log.Info($"steam: joined lobby {_lobby.m_SteamID}");
            done(true, null);
        });
    }

    public override void LeaveLobby()
    {
        if (_up && _lobby.IsValid()) SteamMatchmaking.LeaveLobby(_lobby);
        _lobby = CSteamID.Nil;
        _current = null;
        _owner = 0;
        _started = false;
        _members.Clear();
    }

    public override LobbyInfo CurrentLobby => _current;
    public override bool IsHost => _current != null && _owner == LocalId;
    public override ulong HostId => _owner;
    public override IReadOnlyList<LobbyMember> Members => _members;

    /// <summary>Steam may let the lobby's owner write (only the owner's writes reach anyone).</summary>
    public override void SetLobbySetting(string key, string value)
    {
        if (!IsHost) return;
        SteamMatchmaking.SetLobbyData(_lobby, key, value ?? "");
        Refresh();
    }

    /// <summary>Two players, or the admin alone (to test).</summary>
    public override int MinPlayersToStart => _options.AdminId != 0 && LocalId == _options.AdminId ? 1 : 2;

    public override bool StartGame()
    {
        Refresh();
        if (!CanStartGame) return false;
        SteamMatchmaking.SetLobbyData(_lobby, LobbyData.StartedKey, "1");
        _started = true;
        return true;
    }

    public override bool GameStarted => _started;

    public override void ClearGameStarted()
    {
        if (!IsHost) return;   // a member's copy isn't theirs to reset
        SteamMatchmaking.SetLobbyData(_lobby, LobbyData.StartedKey, "0");
        _started = false;
    }

    /// <summary>Only the lobby's members are heard (and only while we're in one).</summary>
    public override INetTransport CreateTransport() =>
        _up && _lobby.IsValid() ? new SteamTransport(LocalId, IsMember) : null;

    bool IsMember(ulong id)
    {
        if (!_lobby.IsValid()) return false;
        foreach (var m in _members)
            if (m.Id == id) return true;
        // Someone who joined since the last refresh: ask Steam (the host hears a newcomer before the callback).
        for (int i = 0, n = SteamMatchmaking.GetNumLobbyMembers(_lobby); i < n; i++)
            if (SteamMatchmaking.GetLobbyMemberByIndex(_lobby, i).m_SteamID == id) return true;
        return false;
    }

    /// <summary>Re-reads our lobby: its settings, owner, members and the start flag.</summary>
    void Refresh()
    {
        _dirty = false;
        _sinceRefresh = 0;
        if (!_lobby.IsValid())
        {
            _current = null;
            return;
        }
        _current = Read(_lobby);
        _owner = SteamMatchmaking.GetLobbyOwner(_lobby).m_SteamID;
        _started = Get(_lobby, LobbyData.StartedKey) == "1";
        _members.Clear();
        for (int i = 0, n = SteamMatchmaking.GetNumLobbyMembers(_lobby); i < n; i++)
        {
            ulong id = SteamMatchmaking.GetLobbyMemberByIndex(_lobby, i).m_SteamID;
            _members.Add(new LobbyMember(id, NameOf(id)));
        }
        // The owner says so under "host" (Steam hands ownership on when an owner leaves).
        if (_owner == LocalId && Get(_lobby, LobbyData.HostKey) != LocalId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            SteamMatchmaking.SetLobbyData(_lobby, LobbyData.HostKey, LocalId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public override void Tick(float deltaSeconds)
    {
        if (!_up) return;
        _sinceCallbacks += deltaSeconds;
        _sinceRefresh += deltaSeconds;
        if (_sinceCallbacks >= CallbackInterval)
        {
            _sinceCallbacks = 0;
            SteamAPI.RunCallbacks();
        }
        if (_lobby.IsValid() && (_dirty || _sinceRefresh >= RefreshInterval)) Refresh();
    }

    public override void Shutdown()
    {
        if (!_up) return;
        LeaveLobby();
        foreach (var c in new IDisposable[] { _created, _listed, _entered, _dataChanged, _membersChanged, _personaChanged }) c?.Dispose();
        SteamAPI.Shutdown();
        _up = false;
    }
}

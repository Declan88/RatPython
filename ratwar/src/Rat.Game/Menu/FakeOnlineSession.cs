using Rat.Online;

namespace Rat.Game;

/// <summary>
/// A pretend online service for trying the menus without Steam (RAT_FAKE_ONLINE=1) and for tests: you're "You"
/// (id 1); a search finds <see cref="Listed"/>; a hosted lobby gets a second player <see cref="JoinDelay"/> seconds
/// later; joining puts you in a lobby whose host starts the match when <see cref="StartGame"/> is called (as if they
/// pressed START). Everything answers on the next <see cref="Tick"/>, as a real service's callbacks would.
/// </summary>
public sealed class FakeOnlineSession : OnlineSession
{
    public const ulong You = 1, Friend = 2;

    public float JoinDelay = 2f;
    public bool Online = true;
    public string Password = "cheese";
    public List<LobbyInfo> Listed =
    [
        new(100, "Rat King Lobby", "mainmap", "cheese_war", 3, 10, false, RatGameInstance.Version),
        new(101, "Sewer Rats", "mainmap", "deathmatch", 2, 10, true, RatGameInstance.Version),
        new(102, "Full House", "mainmap", "deathmatch", 10, 10, false, RatGameInstance.Version),
        new(103, "Old Timers", "mainmap", "deathmatch", 1, 10, false, "0.1.2", Compatible: false),
    ];

    readonly List<Action> _pending = new();
    readonly List<LobbyMember> _members = new();
    LobbyInfo _lobby;
    bool _host, _started;
    float _friendIn = -1;

    public override bool Available => Online;
    public override string InitError => Online ? null : "Steam is not running";
    public override bool Reconnect() => Online = true;
    public override ulong LocalId => You;
    public override string LocalName => "You";
    public override string NameOf(ulong id) => id == You ? "You" : id == Friend ? "Rat Friend" : $"Rat {id}";

    public override void HostLobby(LobbySettings settings, Action<bool, string> done)
    {
        if (!Online)
        {
            base.HostLobby(settings, done);
            return;
        }
        _pending.Add(() =>
        {
            _lobby = new LobbyInfo(200, settings.Name, settings.Map, settings.Mode, 1, settings.MaxPlayers, settings.Password.Length > 0, RatGameInstance.Version);
            (_host, _started) = (true, false);
            _members.Clear();
            _members.Add(new LobbyMember(You, "You"));
            _friendIn = JoinDelay;
            done(true, null);
        });
    }

    public override void FindLobbies(Action<IReadOnlyList<LobbyInfo>, string> done) =>
        _pending.Add(() => done(Online ? Listed.ToList() : [], Online ? null : InitError));

    public override bool CheckPassword(LobbyInfo lobby, string password) => !lobby.HasPassword || password == Password;

    public override void JoinLobby(LobbyInfo lobby, Action<bool, string> done) => _pending.Add(() =>
    {
        if (lobby.IsFull)
        {
            done(false, "the lobby is full");
            return;
        }
        _lobby = lobby with { Players = lobby.Players + 1 };
        (_host, _started) = (false, false);
        _members.Clear();
        _members.Add(new LobbyMember(Friend, "Rat Friend"));
        for (int i = 2; i < lobby.Players; i++) _members.Add(new LobbyMember(10 + (ulong)i, null));
        _members.Add(new LobbyMember(You, "You"));
        done(true, null);
    });

    public override void LeaveLobby()
    {
        _lobby = null;
        _members.Clear();
        (_host, _started, _friendIn) = (false, false, -1);
    }

    public override LobbyInfo CurrentLobby => _lobby;
    public override bool IsHost => _host;
    public override ulong HostId => _lobby == null ? 0 : _host ? You : Friend;
    public override IReadOnlyList<LobbyMember> Members => _members;

    public override void SetLobbySetting(string key, string value)
    {
        if (_lobby == null || !_host) return;
        _lobby = key switch
        {
            NameKey => _lobby with { Name = value },
            MapKey => _lobby with { Map = value },
            ModeKey => _lobby with { Mode = value },
            _ => _lobby,
        };
    }

    /// <summary>As host: starts if enough have joined. As a guest: the host starts it.</summary>
    public override bool StartGame()
    {
        if (_lobby == null || (_host && !CanStartGame)) return false;
        _started = true;
        return true;
    }

    public override bool GameStarted => _started;
    public override void ClearGameStarted() => _started = false;

    public override void Tick(float deltaSeconds)
    {
        var due = _pending.ToList();
        _pending.Clear();
        foreach (var answer in due) answer();
        if (_friendIn > 0 && (_friendIn -= deltaSeconds) <= 0 && _lobby != null)
        {
            _members.Add(new LobbyMember(Friend, "Rat Friend"));
            _lobby = _lobby with { Players = _members.Count };
        }
    }
}

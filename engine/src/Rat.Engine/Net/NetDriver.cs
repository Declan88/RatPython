using Rat.Core;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Net;

/// <summary>What the driver's messages are (the first byte of each).</summary>
enum NetMsg : byte
{
    // client -> server
    Join = 1,
    Leave = 2,
    ServerRpc = 3,
    ClientMove = 4,
    Pong = 5,
    // server -> client
    Welcome = 20,
    Refused = 21,
    Open = 22,
    State = 23,
    Close = 24,
    ClientRpc = 25,
    Move = 26,
    Ping = 27,
    Goodbye = 28,
}

/// <summary>An actor component whose owner's movement travels on its own unreliable stream rather than as
/// replicated properties (Unreal's replicated movement): the machine that drives it sends <see cref="WriteMove"/>
/// at the update rate, everyone else receives it and smooths it out.</summary>
public interface IReplicatedMovement
{
    /// <summary>This machine drives the movement (it sends; others only receive).</summary>
    bool SendsMovement { get; }
    void WriteMove(NetWriter w);
    /// <summary>A move arrived (at <paramref name="time"/>, the world's real time).</summary>
    void ReadMove(NetReader r, double time);
}

/// <summary>A client as the server sees it (Unreal's UNetConnection): who it is, its player controller once logged
/// in, its ping, and what it has been sent.</summary>
public sealed class NetConnection
{
    public ulong PeerId { get; }
    public string PlayerName { get; internal set; } = "";
    public IReadOnlyDictionary<string, string> Options { get; internal set; } = new Dictionary<string, string>();
    public PlayerController PlayerController { get; internal set; }
    public int PingMs { get; internal set; }

    internal double LastHeard, NextPing;
    /// <summary>Guids of the actors this connection has.</summary>
    internal readonly HashSet<uint> Open = new();
    internal readonly NetWriter Reliable = new(1024), Unreliable = new(512);

    internal NetConnection(ulong peer) => PeerId = peer;
    public override string ToString() => $"{PlayerName} ({PeerId})";
}

/// <summary>
/// One world's replication (Unreal's UNetDriver), on top of an <see cref="INetTransport"/>. Listen-server model:
/// the host's world has authority and every client keeps a copy of it.
///
/// - Actors with <see cref="Actor.Replicates"/> get a guid on the server and are opened on each client that should
///   have them (everyone, or only the owner for <see cref="Actor.OnlyRelevantToOwner"/>): spawned there as a
///   simulated proxy (an autonomous proxy for the client's own controller, pawn and what they own). Actors loaded
///   with the level are matched by name instead of spawned.
/// - <see cref="UpdateRate"/> times a second the server diffs every actor's [Replicated] properties and its custom
///   state (<see cref="Actor.NetSerializeState"/>, compared as bytes) and sends what changed, reliably. A client
///   applies them and calls <see cref="Actor.OnRep"/> for each changed property.
/// - <see cref="Rpc"/>s run where their kind says (see <see cref="Route"/>).
/// - Movement (<see cref="IReplicatedMovement"/>) goes unreliably from whoever drives it: a client's own pawn to the
///   server, which applies it and passes it on; the server's own pawns to everyone.
/// - A client joins by sending its version and name until welcomed; the server logs it in through the GameMode.
///   Silence for <see cref="Timeout"/> seconds ends a connection either way.
///
/// Messages travel in batches, one per connection per frame and delivery: [type][length][payload]... Received
/// at the start of the world's tick, sent at its end.
/// </summary>
public sealed class NetDriver : INetObjectMap
{
    public const float HeartbeatInterval = 0.25f, JoinRetryInterval = 1f, PingInterval = 1f;
    /// <summary>Unreliable batches are cut at about this many bytes (one packet's worth).</summary>
    const int UnreliableBudget = 1100;
    /// <summary>How long a client keeps retrying custom state that named actors it didn't have yet.</summary>
    const double PendingStateSeconds = 2.0;

    /// <summary>Property and movement updates a second.</summary>
    public float UpdateRate = 30f;
    /// <summary>Seconds of silence before a connection counts as lost.</summary>
    public float Timeout = 10f;

    public World World { get; }
    public INetTransport Transport { get; }
    public bool IsServer { get; }
    /// <summary>Players on another version are refused (the game's messages may differ).</summary>
    public string Version { get; }
    /// <summary>Client: the host's peer id.</summary>
    public ulong HostId { get; }
    /// <summary>Client: the host has let us in.</summary>
    public bool IsConnected => IsServer || _welcomed;
    /// <summary>Server: who may join (Steam: lobby members only). Null: anyone who knows the address.</summary>
    public Func<ulong, bool> AcceptPeer;

    /// <summary>Client: the game ended for us (refused, the host left, the connection was lost), with why.</summary>
    public event Action<string> Disconnected;
    /// <summary>Server: a client logged in / left.</summary>
    public event Action<NetConnection> ClientJoined, ClientLeft;

    sealed class Entry
    {
        public Actor Actor;
        public uint Guid;
        public RatProperty[] Props;
        public byte[][] PropBytes;
        public byte[] Custom;
        public readonly List<int> Dirty = new();
        public bool CustomDirty;
        public IReplicatedMovement Movement;
        public bool MovementLooked;
        public byte[] LastMove;
        public double LastMoveSent = double.NegativeInfinity;
    }

    readonly Dictionary<uint, Entry> _entries = new();
    readonly List<Entry> _order = new();   // guid order (the server opens and updates in it)
    readonly Dictionary<ulong, NetConnection> _connections = new();
    readonly List<NetPacket> _packets = new();
    readonly NetWriter _scratch = new(256), _payload = new(256);
    /// <summary>Server: actors that were there before play (the level's, and what it generated): both ends have
    /// them, so a client finds its own by name instead of spawning another.</summary>
    readonly HashSet<Actor> _startup = new();
    uint _nextGuid = 1;
    double _nextUpdate;
    bool _shutDown;

    // client
    readonly NetConnection _server;
    readonly string _playerName;
    readonly Dictionary<string, string> _options;
    bool _welcomed;
    double _nextJoin;
    readonly HashSet<Actor> _unfinished = new();
    readonly List<(Actor Actor, byte[] State, double Since)> _pendingState = new();

    static readonly Dictionary<RatClass, RatProperty[]> ReplicatedProps = new();

    NetDriver(World world, INetTransport transport, bool server, string version, ulong host, string name, Dictionary<string, string> options)
    {
        World = world;
        Transport = transport;
        IsServer = server;
        Version = version ?? "";
        HostId = host;
        _playerName = name ?? "";
        _options = options ?? new();
        _scratch.Map = _payload.Map = this;
        if (!server)
        {
            _server = new NetConnection(host);
            _server.Reliable.Map = _server.Unreliable.Map = this;
        }
        world.NetDriver = this;
        world.ActorSpawned += OnActorSpawned;
        world.ActorDestroyed += OnActorDestroyed;
    }

    /// <summary>Hosts <paramref name="world"/> (call before it begins play).</summary>
    public static NetDriver Listen(World world, INetTransport transport, string version)
    {
        world.NetMode = NetMode.ListenServer;
        var driver = new NetDriver(world, transport, true, version, 0, null, null);
        foreach (var actor in world.Actors.ToArray())
        {
            driver._startup.Add(actor);
            driver.GuidOf(actor);   // in level order
        }
        Log.Info($"net: hosting as {transport.LocalId}");
        return driver;
    }

    /// <summary>Joins the game <paramref name="host"/> is running in <paramref name="world"/> (the same level,
    /// loaded here; call before it begins play). The level's replicated actors become the host's.</summary>
    public static NetDriver Connect(World world, INetTransport transport, ulong host, string version, string playerName,
        Dictionary<string, string> options = null)
    {
        world.NetMode = NetMode.Client;
        var driver = new NetDriver(world, transport, false, version, host, playerName, options);
        foreach (var actor in world.Actors)
            if (actor.Replicates)
            {
                actor.Role = NetRole.SimulatedProxy;
                actor.RemoteRole = NetRole.Authority;
            }
        Log.Info($"net: joining {host} as {transport.LocalId}");
        return driver;
    }

    public IReadOnlyCollection<NetConnection> Connections => _connections.Values;
    /// <summary>Client: the connection to the host.</summary>
    public NetConnection ServerConnection => _server;
    double Now => World.RealTimeSeconds;

    // ------------------------------------------------------------------ guids

    public uint GuidOf(Actor actor)
    {
        if (actor == null) return 0;
        if (actor.NetGuid != 0 || !IsServer) return actor.NetGuid;
        if (!actor.Replicates || actor.IsPendingKill || actor.World != World) return 0;
        var entry = AddEntry(actor, _nextGuid++);
        _order.Add(entry);
        return entry.Guid;
    }

    public Actor Resolve(uint guid) => _entries.TryGetValue(guid, out var e) ? e.Actor : null;

    Entry AddEntry(Actor actor, uint guid)
    {
        actor.NetGuid = guid;
        var props = PropsOf(actor.Class);
        var entry = new Entry { Actor = actor, Guid = guid, Props = props, PropBytes = new byte[props.Length][] };
        _entries[guid] = entry;
        return entry;
    }

    static RatProperty[] PropsOf(RatClass cls)
    {
        lock (ReplicatedProps)
        {
            if (!ReplicatedProps.TryGetValue(cls, out var props))
                ReplicatedProps[cls] = props = cls.Properties.Where(p => p.IsReplicated).ToArray();
            return props;
        }
    }

    void OnActorSpawned(Actor actor)
    {
        if (IsServer) GuidOf(actor);
    }

    void OnActorDestroyed(Actor actor)
    {
        if (actor.NetGuid == 0 || !_entries.TryGetValue(actor.NetGuid, out var entry) || entry.Actor != actor) return;
        _entries.Remove(entry.Guid);
        _order.Remove(entry);
        _unfinished.Remove(actor);
        _startup.Remove(actor);
        if (!IsServer) return;
        foreach (var conn in _connections.Values)
            if (conn.Open.Remove(entry.Guid))
            {
                _payload.Clear();
                _payload.WriteVarUInt(entry.Guid);
                Append(conn, NetMsg.Close, NetDelivery.Reliable);
            }
    }

    // ------------------------------------------------------------------ ownership

    static bool IsRelevant(Actor actor, NetConnection conn) =>
        actor.IsActorInitialized && (!actor.OnlyRelevantToOwner || actor.NetConnection == conn);

    // ------------------------------------------------------------------ RPCs

    /// <summary>
    /// Runs or sends a call. Server calls run on the server: a client sends them for actors it owns (others are
    /// dropped). Client calls run on the owning client: sent there by the server, run here when the actor is ours.
    /// Multicasts run on the server and go to every client that has the actor (a client running one just runs it).
    /// </summary>
    internal void Route(Rpc rpc, Actor target, Action local, Action<NetWriter> writeArgs)
    {
        switch (rpc.Kind)
        {
            case RpcKind.Server:
                if (IsServer) local();
                else if (target.Role == NetRole.AutonomousProxy && target.NetGuid != 0) SendRpc(_server, NetMsg.ServerRpc, rpc, target, writeArgs);
                else Log.Warn($"net: {rpc} called on {target} which this client doesn't own");
                return;
            case RpcKind.Client:
                if (IsServer && target.NetConnection is { } owner) SendRpc(owner, NetMsg.ClientRpc, rpc, target, writeArgs);
                else local();
                return;
            case RpcKind.Multicast:
                local();
                if (!IsServer) return;
                var skip = rpc.SkipOwner ? target.NetConnection : null;
                foreach (var conn in _connections.Values)
                    if (conn != skip && conn.PlayerController != null) SendRpc(conn, NetMsg.ClientRpc, rpc, target, writeArgs);
                return;
        }
    }

    void SendRpc(NetConnection conn, NetMsg type, Rpc rpc, Actor target, Action<NetWriter> writeArgs)
    {
        if (IsServer && !EnsureOpen(conn, target)) return;
        _payload.Clear();
        _payload.WriteVarUInt(GuidOf(target));
        _payload.WriteUInt32(rpc.Id);
        writeArgs?.Invoke(_payload);
        Append(conn, type, rpc.Reliable ? NetDelivery.Reliable : NetDelivery.Unreliable);
    }

    /// <summary>Makes sure <paramref name="conn"/> has <paramref name="actor"/> before something is sent to it (an
    /// RPC on an actor spawned this frame). False if it shouldn't have it.</summary>
    bool EnsureOpen(NetConnection conn, Actor actor)
    {
        uint guid = GuidOf(actor);
        if (guid == 0 || actor.IsPendingKill || !IsRelevant(actor, conn)) return false;
        if (conn.Open.Contains(guid)) return true;
        var entry = _entries[guid];
        WriteOpen(conn, entry);
        WriteState(conn, entry, full: true);
        return true;
    }

    // ------------------------------------------------------------------ batching

    /// <summary>Adds the message in <see cref="_payload"/> to the connection's batch.</summary>
    void Append(NetConnection conn, NetMsg type, NetDelivery delivery)
    {
        var batch = delivery == NetDelivery.Reliable ? conn.Reliable : conn.Unreliable;
        if (delivery == NetDelivery.Unreliable && batch.Length > 0 && batch.Length + _payload.Length + 6 > UnreliableBudget)
            Flush(conn, NetDelivery.Unreliable);
        batch.WriteByte((byte)type);
        batch.WriteBytes(_payload.Span);
    }

    void Flush(NetConnection conn, NetDelivery delivery)
    {
        var batch = delivery == NetDelivery.Reliable ? conn.Reliable : conn.Unreliable;
        if (batch.Length == 0) return;
        Transport.Send(conn.PeerId, batch.Span, delivery);
        batch.Clear();
    }

    void FlushAll()
    {
        if (IsServer)
            foreach (var conn in _connections.Values)
            {
                Flush(conn, NetDelivery.Reliable);
                Flush(conn, NetDelivery.Unreliable);
            }
        else
        {
            Flush(_server, NetDelivery.Reliable);
            Flush(_server, NetDelivery.Unreliable);
        }
    }

    // ------------------------------------------------------------------ receiving

    /// <summary>Handles everything that arrived (the world calls this at the start of its tick).</summary>
    internal void TickReceive()
    {
        if (_shutDown) return;
        _packets.Clear();
        Transport.Receive(_packets);
        foreach (var packet in _packets)
        {
            NetConnection conn;
            if (IsServer) _connections.TryGetValue(packet.From, out conn);
            else if (packet.From == HostId) conn = _server;
            else continue;   // only the host talks to a client
            if (conn != null) conn.LastHeard = Now;
            var reader = new NetReader(packet.Data) { Map = this };
            try
            {
                while (!reader.AtEnd && !_shutDown)
                {
                    var type = (NetMsg)reader.ReadByte();
                    var message = reader.Slice(reader.ReadCount());
                    if (IsServer) ServerHandle(packet.From, conn, type, message);
                    else ClientHandle(type, message);
                    conn = IsServer ? _connections.GetValueOrDefault(packet.From) : _server;   // a join makes one
                }
            }
            catch (NetFormatException e)
            {
                Log.Warn($"net: bad message from {packet.From}: {e.Message}");
            }
        }
    }

    void ServerHandle(ulong from, NetConnection conn, NetMsg type, NetReader r)
    {
        if (conn == null)
        {
            if (type == NetMsg.Join) HandleJoin(from, r);
            return;   // nothing else from a stranger
        }
        switch (type)
        {
            case NetMsg.Join:
                SendWelcome(conn);   // our welcome was slow: they asked again
                break;
            case NetMsg.Leave:
                Drop(conn, "left");
                break;
            case NetMsg.ServerRpc:
            {
                var target = Resolve((uint)r.ReadVarUInt());
                uint id = r.ReadUInt32();
                if (target == null || target.NetConnection != conn) return;   // only on actors it owns
                if (Rpc.Find(id, target) is { Kind: RpcKind.Server } rpc) rpc.Receive(target, r);
                break;
            }
            case NetMsg.ClientMove:
            {
                uint guid = (uint)r.ReadVarUInt();
                if (!_entries.TryGetValue(guid, out var entry) || entry.Actor.NetConnection != conn) return;
                var bytes = r.ReadRaw(r.Remaining).ToArray();
                MovementOf(entry)?.ReadMove(new NetReader(bytes) { Map = this }, Now);
                // Passed on to everyone else who has it.
                foreach (var other in _connections.Values)
                {
                    if (other == conn || !other.Open.Contains(guid)) continue;
                    _payload.Clear();
                    _payload.WriteVarUInt(guid);
                    _payload.WriteRaw(bytes);
                    Append(other, NetMsg.Move, NetDelivery.Unreliable);
                }
                break;
            }
            case NetMsg.Pong:
            {
                double sent = r.ReadDouble();
                conn.PingMs = (int)Math.Round(Math.Max(0, Now - sent) * 1000);
                if (conn.PlayerController?.PlayerState is { } ps) ps.PingMs = conn.PingMs;
                break;
            }
        }
    }

    void HandleJoin(ulong from, NetReader r)
    {
        string version = r.ReadString();
        string name = r.ReadString();
        var options = new Dictionary<string, string>();
        for (int i = 0, n = r.ReadCount(); i < n; i++) options[r.ReadString()] = r.ReadString();
        if (AcceptPeer != null && !AcceptPeer(from)) return;   // not in our lobby: not worth an answer
        if (version != Version)
        {
            _payload.Clear();
            _payload.WriteString($"the host is on version {Version}, you're on {version}");
            var refused = new NetConnection(from);
            refused.Reliable.WriteByte((byte)NetMsg.Refused);
            refused.Reliable.WriteBytes(_payload.Span);
            Transport.Send(from, refused.Reliable.Span, NetDelivery.Reliable);
            return;
        }
        var conn = new NetConnection(from) { PlayerName = name, Options = options, LastHeard = Now, NextPing = Now };
        conn.Reliable.Map = conn.Unreliable.Map = this;
        _connections[from] = conn;
        SendWelcome(conn);
        // Everything there is first, so the login's own messages (the HUD, the pawn) find what they refer to.
        ReplicateTo(conn, diffOnly: false);
        var mode = World.AuthGameMode;
        var pc = mode?.LoginRemote(conn, name, options);
        if (pc == null)
        {
            _payload.Clear();
            _payload.WriteString("the game wouldn't let you in");
            Append(conn, NetMsg.Refused, NetDelivery.Reliable);
            Flush(conn, NetDelivery.Reliable);
            _connections.Remove(from);
            return;
        }
        conn.PlayerController = pc;
        pc.Connection = conn;
        mode.PostLogin(pc);
        Log.Info($"net: {conn} joined");
        ClientJoined?.Invoke(conn);
    }

    void SendWelcome(NetConnection conn)
    {
        _payload.Clear();
        _payload.WriteString(World.Name ?? "");
        Append(conn, NetMsg.Welcome, NetDelivery.Reliable);
    }

    /// <summary>Server: forgets a client (they left, or went silent), logging their player out.</summary>
    void Drop(NetConnection conn, string why)
    {
        if (!_connections.Remove(conn.PeerId)) return;
        Log.Info($"net: {conn} {why}");
        if (conn.PlayerController is { IsPendingKill: false } pc) World.AuthGameMode?.Logout(pc);
        Transport.Disconnect(conn.PeerId);
        ClientLeft?.Invoke(conn);
    }

    void ClientHandle(NetMsg type, NetReader r)
    {
        switch (type)
        {
            case NetMsg.Welcome:
            {
                string map = r.ReadString();
                if (!string.Equals(map, World.Name, StringComparison.OrdinalIgnoreCase))
                {
                    Lost($"the host is playing {map}, not {World.Name}");
                    return;
                }
                if (!_welcomed) Log.Info($"net: joined {HostId}'s game");
                _welcomed = true;
                break;
            }
            case NetMsg.Refused:
                Lost(r.ReadString());
                break;
            case NetMsg.Goodbye:
                Lost("the host left the game");
                break;
            case NetMsg.Open:
                HandleOpen(r);
                RetryPendingState();
                break;
            case NetMsg.State:
                HandleState(r);
                break;
            case NetMsg.Close:
            {
                var actor = Resolve((uint)r.ReadVarUInt());
                if (actor == null) return;
                OnActorDestroyed(actor);   // forget it first: its destruction here mustn't look like ours
                actor.Destroy();
                break;
            }
            case NetMsg.ClientRpc:
            {
                var target = Resolve((uint)r.ReadVarUInt());
                uint id = r.ReadUInt32();
                if (target == null || target.IsPendingKill) return;
                Rpc.Find(id, target)?.Receive(target, r);
                break;
            }
            case NetMsg.Move:
            {
                if (_entries.TryGetValue((uint)r.ReadVarUInt(), out var entry)) MovementOf(entry)?.ReadMove(r, Now);
                break;
            }
            case NetMsg.Ping:
            {
                double t = r.ReadDouble();
                _payload.Clear();
                _payload.WriteDouble(t);
                Append(_server, NetMsg.Pong, NetDelivery.Reliable);
                break;
            }
        }
    }

    [Flags]
    enum OpenFlags : byte { Static = 1, Owned = 2 }

    void HandleOpen(NetReader r)
    {
        uint guid = (uint)r.ReadVarUInt();
        var flags = (OpenFlags)r.ReadByte();
        Actor actor;
        if ((flags & OpenFlags.Static) != 0)
        {
            string name = r.ReadString();
            actor = World.FindActorByName(name);
            if (actor == null)
            {
                Log.Warn($"net: the host has '{name}' in the level and we don't");
                return;
            }
        }
        else
        {
            string className = r.ReadString(), name = r.ReadString();
            var location = r.ReadVector3();
            var rotation = r.ReadQuaternion();
            var cls = RatClasses.Find(className);
            if (cls == null || !cls.IsChildOf(Actor.StaticClass) || cls.IsAbstract)
            {
                Log.Warn($"net: the host spawned a {className}, which we don't have");
                return;
            }
            actor = World.SpawnActor(cls, new Transform(location, rotation), new SpawnParameters { Name = name, Transient = true, Deferred = true });
            if (actor == null) return;
            _unfinished.Add(actor);
        }
        actor.Role = (flags & OpenFlags.Owned) != 0 ? NetRole.AutonomousProxy : NetRole.SimulatedProxy;
        actor.RemoteRole = NetRole.Authority;
        if (_entries.TryGetValue(guid, out var old) && old.Actor != actor) _entries.Remove(guid);
        AddEntry(actor, guid);
        if (actor is PlayerController pc && actor.Role == NetRole.AutonomousProxy && World.GameInstance?.LocalPlayers.FirstOrDefault() is { } player)
        {
            pc.Player = player;   // ours: our local player plays through it
            player.PlayerController = pc;
        }
    }

    void HandleState(NetReader r)
    {
        uint guid = (uint)r.ReadVarUInt();
        if (!_entries.TryGetValue(guid, out var entry)) return;   // one we couldn't open
        var actor = entry.Actor;
        int count = r.ReadCount();
        List<string> changed = null;
        for (int i = 0; i < count; i++)
        {
            int index = (int)r.ReadVarUInt();
            if (index >= entry.Props.Length) throw new NetFormatException($"{actor.Class.Name} has no replicated property {index}");
            entry.Props[index].NetRead(r, actor);
            (changed ??= new()).Add(entry.Props[index].Name);
        }
        if (r.ReadBool())
        {
            var custom = r.ReadBytes();
            ApplyCustomState(actor, custom, Now);
        }
        if (_unfinished.Remove(actor))
        {
            World.FinishSpawning(actor);   // begins play with the host's values in place
            if (actor is PlayerController pc && pc.IsLocalController) pc.SpawnPlayerCameraManager();
            return;
        }
        if (changed != null)
            foreach (var name in changed)
                actor.OnRep(name);
    }

    void ApplyCustomState(Actor actor, byte[] state, double since)
    {
        var reader = new NetReader(state) { Map = this };
        actor.NetReceiveState(reader);
        _pendingState.RemoveAll(p => p.Actor == actor);
        if (reader.Unresolved) _pendingState.Add((actor, state, since));
    }

    /// <summary>A new actor arrived: state that named it before it existed can be applied now.</summary>
    void RetryPendingState()
    {
        if (_pendingState.Count == 0) return;
        foreach (var (actor, state, since) in _pendingState.ToArray())
        {
            if (actor.IsPendingKill || Now - since > PendingStateSeconds)
            {
                _pendingState.RemoveAll(p => p.Actor == actor);
                continue;
            }
            ApplyCustomState(actor, state, since);
        }
    }

    IReplicatedMovement MovementOf(Entry entry)
    {
        if (!entry.MovementLooked)
        {
            entry.MovementLooked = true;
            entry.Movement = entry.Actor.GetComponent<IReplicatedMovement>();
        }
        return entry.Movement;
    }

    // ------------------------------------------------------------------ sending

    /// <summary>Sends this frame's replication, movement and batches (the world calls this at the end of its tick).</summary>
    internal void TickSend()
    {
        if (_shutDown) return;
        double now = Now;
        if (IsServer)
        {
            foreach (var conn in _connections.Values.ToArray())
            {
                if (now - conn.LastHeard > Timeout)
                {
                    Drop(conn, "timed out");
                    continue;
                }
                if (now >= conn.NextPing)
                {
                    conn.NextPing = now + PingInterval;
                    _payload.Clear();
                    _payload.WriteDouble(now);
                    Append(conn, NetMsg.Ping, NetDelivery.Reliable);
                }
            }
        }
        else
        {
            if (!_welcomed && now >= _nextJoin)
            {
                _nextJoin = now + JoinRetryInterval;
                SendJoin();
                _server.LastHeard = _server.LastHeard == 0 ? now : _server.LastHeard;
            }
            if (now - _server.LastHeard > Timeout)
            {
                Lost(_welcomed ? "lost connection to the host" : "the host didn't answer");
                return;
            }
        }
        if (now >= _nextUpdate)
        {
            _nextUpdate = Math.Max(_nextUpdate + 1.0 / UpdateRate, now);
            if (IsServer)
            {
                Diff();
                foreach (var conn in _connections.Values)
                    if (conn.PlayerController != null) ReplicateTo(conn, diffOnly: true);
            }
            SendMovement(now);
        }
        FlushAll();
    }

    void SendJoin()
    {
        _payload.Clear();
        _payload.WriteString(Version);
        _payload.WriteString(_playerName);
        _payload.WriteVarUInt((ulong)_options.Count);
        foreach (var (k, v) in _options)
        {
            _payload.WriteString(k);
            _payload.WriteString(v);
        }
        Append(_server, NetMsg.Join, NetDelivery.Reliable);
    }

    /// <summary>Server: what changed on every actor since the last update (each property and the custom state
    /// written and compared as bytes).</summary>
    void Diff()
    {
        foreach (var e in _order)
        {
            e.Dirty.Clear();
            e.CustomDirty = false;
            var actor = e.Actor;
            if (actor.IsPendingKill || !actor.IsActorInitialized) continue;
            // (The first look counts as a change: a connection that got the actor early, for an RPC, may have older
            // values than these.)
            for (int i = 0; i < e.Props.Length; i++)
            {
                _scratch.Clear();
                e.Props[i].NetWrite(_scratch, actor);
                if (e.PropBytes[i] != null && _scratch.Span.SequenceEqual(e.PropBytes[i])) continue;
                e.PropBytes[i] = _scratch.ToArray();
                e.Dirty.Add(i);
            }
            _scratch.Clear();
            actor.NetSerializeState(_scratch);
            if (e.Custom == null || !_scratch.Span.SequenceEqual(e.Custom))
            {
                e.CustomDirty = true;
                e.Custom = _scratch.ToArray();
            }
        }
    }

    /// <summary>Server: opens what <paramref name="conn"/> should have and doesn't (with everything about it), closes
    /// what it shouldn't any more, and sends the changes since the last update. All opens of a batch come before
    /// any state, so state that refers to another actor finds it.</summary>
    void ReplicateTo(NetConnection conn, bool diffOnly)
    {
        List<Entry> opened = null;
        foreach (var e in _order)
        {
            var actor = e.Actor;
            if (actor.IsPendingKill) continue;
            bool relevant = IsRelevant(actor, conn), open = conn.Open.Contains(e.Guid);
            if (relevant && !open)
            {
                WriteOpen(conn, e);
                (opened ??= new()).Add(e);
            }
            else if (!relevant && open)
            {
                conn.Open.Remove(e.Guid);
                _payload.Clear();
                _payload.WriteVarUInt(e.Guid);
                Append(conn, NetMsg.Close, NetDelivery.Reliable);
            }
        }
        if (opened != null)
            foreach (var e in opened) WriteState(conn, e, full: true);
        if (!diffOnly) return;
        foreach (var e in _order)
            if ((e.Dirty.Count > 0 || e.CustomDirty) && conn.Open.Contains(e.Guid) && (opened == null || !opened.Contains(e)))
                WriteState(conn, e, full: false);
    }

    void WriteOpen(NetConnection conn, Entry e)
    {
        var actor = e.Actor;
        conn.Open.Add(e.Guid);
        _payload.Clear();
        _payload.WriteVarUInt(e.Guid);
        var flags = actor.NetConnection == conn ? OpenFlags.Owned : 0;
        if (_startup.Contains(actor)) flags |= OpenFlags.Static;
        _payload.WriteByte((byte)flags);
        if ((flags & OpenFlags.Static) != 0) _payload.WriteString(actor.Name);
        else
        {
            _payload.WriteString(actor.Class.Name);
            _payload.WriteString(actor.Name);
            _payload.WriteVector3(actor.ActorLocation);
            _payload.WriteQuaternion(actor.ActorRotation);
        }
        Append(conn, NetMsg.Open, NetDelivery.Reliable);
    }

    /// <summary>The actor's properties (all of them, as they are now, or the ones <see cref="Diff"/> found changed)
    /// and its custom state.</summary>
    void WriteState(NetConnection conn, Entry e, bool full)
    {
        var actor = e.Actor;
        _payload.Clear();
        _payload.WriteVarUInt(e.Guid);
        if (full)
        {
            _payload.WriteVarUInt((ulong)e.Props.Length);
            for (int i = 0; i < e.Props.Length; i++)
            {
                _payload.WriteVarUInt((ulong)i);
                e.Props[i].NetWrite(_payload, actor);
            }
            _payload.WriteBool(true);
            _scratch.Clear();
            actor.NetSerializeState(_scratch);
            _payload.WriteBytes(_scratch.Span);
        }
        else
        {
            _payload.WriteVarUInt((ulong)e.Dirty.Count);
            foreach (int i in e.Dirty)
            {
                _payload.WriteVarUInt((ulong)i);
                _payload.WriteRaw(e.PropBytes[i]);
            }
            _payload.WriteBool(e.CustomDirty);
            if (e.CustomDirty) _payload.WriteBytes(e.Custom);
        }
        Append(conn, NetMsg.State, NetDelivery.Reliable);
    }

    /// <summary>Movement this machine drives: whenever it changed, and at least every <see cref="HeartbeatInterval"/>
    /// (a still player still reads as there, and a lost packet is made good).</summary>
    void SendMovement(double now)
    {
        foreach (var e in _entries.Values)
        {
            var actor = e.Actor;
            if (actor.IsPendingKill || !actor.HasBegunPlay || MovementOf(e) is not { SendsMovement: true } movement) continue;
            _scratch.Clear();
            movement.WriteMove(_scratch);
            if (e.LastMove != null && _scratch.Span.SequenceEqual(e.LastMove) && now - e.LastMoveSent < HeartbeatInterval) continue;
            e.LastMove = _scratch.ToArray();
            e.LastMoveSent = now;
            if (!IsServer)
            {
                if (!_welcomed) continue;
                _payload.Clear();
                _payload.WriteVarUInt(e.Guid);
                _payload.WriteRaw(e.LastMove);
                Append(_server, NetMsg.ClientMove, NetDelivery.Unreliable);
                continue;
            }
            foreach (var conn in _connections.Values)
            {
                if (!conn.Open.Contains(e.Guid)) continue;
                _payload.Clear();
                _payload.WriteVarUInt(e.Guid);
                _payload.WriteRaw(e.LastMove);
                Append(conn, NetMsg.Move, NetDelivery.Unreliable);
            }
        }
    }

    // ------------------------------------------------------------------ ending

    void Lost(string reason)
    {
        if (_shutDown) return;
        Log.Info($"net: disconnected: {reason}");
        Shutdown(sendGoodbye: false);
        Disconnected?.Invoke(reason);
    }

    /// <summary>Ends the game for this machine: a client says it's leaving, a host that it's closing. Called when
    /// the world is torn down.</summary>
    public void Shutdown(bool sendGoodbye = true)
    {
        if (_shutDown) return;
        if (sendGoodbye)
        {
            _payload.Clear();
            if (IsServer)
                foreach (var conn in _connections.Values) Append(conn, NetMsg.Goodbye, NetDelivery.Reliable);
            else Append(_server, NetMsg.Leave, NetDelivery.Reliable);
            FlushAll();
        }
        _shutDown = true;
        World.ActorSpawned -= OnActorSpawned;
        World.ActorDestroyed -= OnActorDestroyed;
        if (IsServer)
            foreach (var conn in _connections.Values) Transport.Disconnect(conn.PeerId);
        else Transport.Disconnect(HostId);
    }

    public bool IsShutDown => _shutDown;
}

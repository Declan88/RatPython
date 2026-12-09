using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Rat.Core;

namespace Rat.Net;

/// <summary>
/// A development transport over TCP: two copies of the game on one machine (or a LAN) play each other without Steam
/// (RAT_NET=host / RAT_NET=join). Everything is delivered reliably and in order (TCP), unreliable messages included,
/// which is fine on a local network. The host is peer <see cref="HostId"/>; a joiner picks a random id and says it
/// first. Sockets are read on background threads into a queue the game thread drains in <see cref="Receive"/>.
/// </summary>
public sealed class LanTransport : INetTransport
{
    public const int DefaultPort = 27015;
    public const ulong HostId = 1;
    const int MaxFrame = 1 << 24;

    sealed class Peer
    {
        public ulong Id;
        public TcpClient Client;
        public NetworkStream Stream;
        public readonly object WriteLock = new();
        public volatile bool Dead;
    }

    readonly ConcurrentQueue<NetPacket> _inbox = new();
    readonly ConcurrentDictionary<ulong, Peer> _peers = new();
    TcpListener _listener;
    volatile bool _disposed;

    public ulong LocalId { get; }
    /// <summary>The port a host listens on (useful with port 0: any free one).</summary>
    public int Port { get; private set; }

    LanTransport(ulong localId) => LocalId = localId;

    /// <summary>Listens for joiners on <paramref name="port"/> (loopback only unless <paramref name="address"/> says
    /// otherwise).</summary>
    public static LanTransport Host(int port = DefaultPort, IPAddress address = null)
    {
        var t = new LanTransport(HostId);
        t._listener = new TcpListener(address ?? IPAddress.Loopback, port);
        t._listener.Start();
        t.Port = ((IPEndPoint)t._listener.LocalEndpoint).Port;
        new Thread(t.AcceptLoop) { IsBackground = true, Name = "LanTransport accept" }.Start();
        Log.Info($"lan: hosting on port {t.Port}");
        return t;
    }

    /// <summary>Connects to a host (blocking, up to a few seconds). Throws if nobody answers.</summary>
    public static LanTransport Join(string host, int port = DefaultPort)
    {
        ulong id;
        do id = (ulong)Random.Shared.NextInt64(2, long.MaxValue); while (id == HostId);
        var t = new LanTransport(id);
        var client = new TcpClient { NoDelay = true };
        if (!client.ConnectAsync(host, port).Wait(TimeSpan.FromSeconds(5)))
        {
            client.Dispose();
            throw new IOException($"no game is hosting on {host}:{port}");
        }
        var peer = new Peer { Id = HostId, Client = client, Stream = client.GetStream() };
        Span<byte> hello = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(hello, id);
        peer.Stream.Write(hello);
        t._peers[HostId] = peer;
        new Thread(() => t.ReadLoop(peer)) { IsBackground = true, Name = "LanTransport read" }.Start();
        Log.Info($"lan: joined {host}:{port} as {id}");
        return t;
    }

    void AcceptLoop()
    {
        while (!_disposed)
        {
            TcpClient client;
            try { client = _listener.AcceptTcpClient(); }
            catch (Exception) { return; }   // stopped
            client.NoDelay = true;
            new Thread(() =>
            {
                try
                {
                    var stream = client.GetStream();
                    Span<byte> hello = stackalloc byte[8];
                    stream.ReadExactly(hello);
                    var peer = new Peer { Id = BinaryPrimitives.ReadUInt64LittleEndian(hello), Client = client, Stream = stream };
                    if (_peers.TryRemove(peer.Id, out var old)) Close(old);
                    _peers[peer.Id] = peer;
                    ReadLoop(peer);
                }
                catch (Exception)
                {
                    client.Dispose();
                }
            }) { IsBackground = true, Name = "LanTransport read" }.Start();
        }
    }

    void ReadLoop(Peer peer)
    {
        var header = new byte[4];
        try
        {
            while (!_disposed && !peer.Dead)
            {
                peer.Stream.ReadExactly(header);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length < 0 || length > MaxFrame) throw new IOException("bad frame");
                var data = new byte[length];
                peer.Stream.ReadExactly(data);
                _inbox.Enqueue(new NetPacket(peer.Id, data));
            }
        }
        catch (Exception)
        {
            // closed or broken: the net driver notices the silence (or the goodbye that came first)
        }
        peer.Dead = true;
    }

    public bool Send(ulong to, ReadOnlySpan<byte> data, NetDelivery delivery)
    {
        if (_disposed || data.Length > MaxFrame || !_peers.TryGetValue(to, out var peer) || peer.Dead) return false;
        var frame = new byte[4 + data.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, data.Length);
        data.CopyTo(frame.AsSpan(4));
        try
        {
            lock (peer.WriteLock) peer.Stream.Write(frame);
            return true;
        }
        catch (Exception)
        {
            peer.Dead = true;
            return false;
        }
    }

    public void Receive(List<NetPacket> into)
    {
        while (_inbox.TryDequeue(out var packet)) into.Add(packet);
    }

    public void Disconnect(ulong peer)
    {
        if (_peers.TryRemove(peer, out var p)) Close(p);
    }

    static void Close(Peer p)
    {
        p.Dead = true;
        try { p.Client.Dispose(); } catch (Exception) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _listener?.Stop(); } catch (Exception) { }
        foreach (var p in _peers.Values) Close(p);
        _peers.Clear();
    }
}

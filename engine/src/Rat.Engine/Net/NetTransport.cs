namespace Rat.Net;

/// <summary>How a message travels: unreliable (may be lost, for state that is resent anyway, like movement) or
/// reliable (arrives, in order with the other reliable messages to the same peer).</summary>
public enum NetDelivery : byte { Unreliable, Reliable }

/// <summary>One message that arrived, and who from.</summary>
public readonly record struct NetPacket(ulong From, byte[] Data);

/// <summary>
/// Moves messages between machines for a <see cref="NetDriver"/> (Unreal's net driver socket layer): Steam's
/// networking messages in the game, <see cref="LanTransport"/> on one machine or a LAN for development, and
/// <see cref="LoopbackTransport"/> in tests. Peers are addressed by id (a Steam id, or one the transport makes up).
/// Everything runs on the game thread: <see cref="Receive"/> hands over what arrived since the last call.
/// </summary>
public interface INetTransport : IDisposable
{
    /// <summary>This machine's id.</summary>
    ulong LocalId { get; }
    /// <summary>Queues a message to <paramref name="to"/>. False if it can't be sent (no such peer, too large).</summary>
    bool Send(ulong to, ReadOnlySpan<byte> data, NetDelivery delivery);
    /// <summary>Adds every message that arrived since the last call to <paramref name="into"/>.</summary>
    void Receive(List<NetPacket> into);
    /// <summary>Done talking to <paramref name="peer"/> (they left, or were dropped).</summary>
    void Disconnect(ulong peer);
}

/// <summary>Connects <see cref="LoopbackTransport"/>s in one process: what one sends, the other receives on its next
/// <see cref="INetTransport.Receive"/>. Unreliable messages can be dropped at <see cref="UnreliableLoss"/> to see how
/// the game copes.</summary>
public sealed class LoopbackNetwork
{
    readonly Dictionary<ulong, LoopbackTransport> _endpoints = new();
    readonly Random _random = new(1);

    /// <summary>Share of unreliable messages lost on the way (0..1).</summary>
    public float UnreliableLoss;
    /// <summary>Messages delivered so far, by delivery.</summary>
    public int ReliableSent, UnreliableSent;
    public long BytesSent;

    public LoopbackTransport Join(ulong id)
    {
        var t = new LoopbackTransport(this, id);
        _endpoints[id] = t;
        return t;
    }

    internal void Leave(LoopbackTransport t)
    {
        if (_endpoints.TryGetValue(t.LocalId, out var had) && had == t) _endpoints.Remove(t.LocalId);
    }

    internal bool Deliver(ulong from, ulong to, ReadOnlySpan<byte> data, NetDelivery delivery)
    {
        if (!_endpoints.TryGetValue(to, out var target)) return false;
        BytesSent += data.Length;
        if (delivery == NetDelivery.Reliable) ReliableSent++;
        else
        {
            UnreliableSent++;
            if (UnreliableLoss > 0 && _random.NextSingle() < UnreliableLoss) return true;
        }
        target.Inbox.Enqueue(new NetPacket(from, data.ToArray()));
        return true;
    }
}

/// <summary>One end of a <see cref="LoopbackNetwork"/>.</summary>
public sealed class LoopbackTransport : INetTransport
{
    readonly LoopbackNetwork _network;
    internal readonly Queue<NetPacket> Inbox = new();

    internal LoopbackTransport(LoopbackNetwork network, ulong id)
    {
        _network = network;
        LocalId = id;
    }

    public ulong LocalId { get; }
    public bool Send(ulong to, ReadOnlySpan<byte> data, NetDelivery delivery) => _network.Deliver(LocalId, to, data, delivery);

    public void Receive(List<NetPacket> into)
    {
        while (Inbox.Count > 0) into.Add(Inbox.Dequeue());
    }

    public void Disconnect(ulong peer) { }
    public void Dispose() => _network.Leave(this);
}

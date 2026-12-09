using System.Runtime.InteropServices;
using Steamworks;

namespace Rat.Net;

/// <summary>
/// Online play's transport: Steam's networking messages (ISteamNetworkingMessages), addressed by Steam id and carried
/// over Steam's relays, so nobody opens a port. Sessions are only accepted from (and messages only taken from)
/// players <c>allowPeer</c> says are ours: the lobby's members. Reliable messages restart a broken session on their
/// own; unreliable ones go out at once (no Nagle delay). Made by the online session once Steam is up.
/// </summary>
public sealed unsafe class SteamTransport : INetTransport
{
    const int Channel = 0;
    const int MaxMessagesPerRead = 256;
    const int ReliableFlags = Constants.k_nSteamNetworkingSend_Reliable | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;
    const int UnreliableFlags = Constants.k_nSteamNetworkingSend_Unreliable | Constants.k_nSteamNetworkingSend_NoNagle;

    readonly Func<ulong, bool> _allowPeer;
    readonly IntPtr[] _messages = new IntPtr[MaxMessagesPerRead];
    readonly HashSet<ulong> _peers = new();
    Callback<SteamNetworkingMessagesSessionRequest_t> _sessionRequest;
    Callback<SteamNetworkingMessagesSessionFailed_t> _sessionFailed;
    bool _disposed;

    public ulong LocalId { get; }

    /// <param name="allowPeer">Whether a Steam id may talk to us (a member of our lobby).</param>
    public SteamTransport(ulong localId, Func<ulong, bool> allowPeer)
    {
        LocalId = localId;
        _allowPeer = allowPeer ?? (_ => true);
        _sessionRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequest);
        _sessionFailed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(OnSessionFailed);
    }

    void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t request)
    {
        var identity = request.m_identityRemote;
        ulong id = identity.GetSteamID64();
        if (_disposed || !_allowPeer(id)) return;   // not one of ours: leave it unanswered
        SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
        _peers.Add(id);
    }

    void OnSessionFailed(SteamNetworkingMessagesSessionFailed_t failed)
    {
        // Reliable sends restart the session themselves; the net driver's timeout decides when a peer is gone.
        Rat.Core.Log.Warn($"steam: session with {failed.m_info.m_identityRemote.GetSteamID64()} failed ({failed.m_info.m_eEndReason})");
    }

    public bool Send(ulong to, ReadOnlySpan<byte> data, NetDelivery delivery)
    {
        if (_disposed || to == LocalId) return false;
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID64(to);
        _peers.Add(to);
        EResult result;
        fixed (byte* bytes = data)
            result = SteamNetworkingMessages.SendMessageToUser(ref identity, (IntPtr)bytes, (uint)data.Length,
                delivery == NetDelivery.Reliable ? ReliableFlags : UnreliableFlags, Channel);
        return result == EResult.k_EResultOK;
    }

    public void Receive(List<NetPacket> into)
    {
        if (_disposed) return;
        int count;
        do
        {
            count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, _messages, MaxMessagesPerRead);
            for (int i = 0; i < count; i++)
            {
                var message = Marshal.PtrToStructure<SteamNetworkingMessage_t>(_messages[i]);
                ulong from = message.m_identityPeer.GetSteamID64();
                if (_allowPeer(from) && message.m_cbSize > 0)
                {
                    var data = new byte[message.m_cbSize];
                    Marshal.Copy(message.m_pData, data, 0, message.m_cbSize);
                    into.Add(new NetPacket(from, data));
                }
                SteamNetworkingMessage_t.Release(_messages[i]);
            }
        } while (count == MaxMessagesPerRead);
    }

    public void Disconnect(ulong peer)
    {
        if (_disposed || !_peers.Remove(peer)) return;
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID64(peer);
        SteamNetworkingMessages.CloseSessionWithUser(ref identity);
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var peer in _peers.ToArray()) Disconnect(peer);
        _disposed = true;
        _sessionRequest?.Dispose();
        _sessionFailed?.Dispose();
        _sessionRequest = null;
        _sessionFailed = null;
    }
}

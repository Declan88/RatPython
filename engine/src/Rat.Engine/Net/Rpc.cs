using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using Rat.Framework;

namespace Rat.Net;

/// <summary>Where a remote call runs (Unreal's Server / Client / NetMulticast functions).</summary>
public enum RpcKind : byte
{
    /// <summary>On the server. A client may only call it on actors it owns (its controller, pawn, weapons).</summary>
    Server,
    /// <summary>On the client that owns the actor (here when that's us, or offline).</summary>
    Client,
    /// <summary>On the server and every client that has the actor.</summary>
    Multicast,
}

/// <summary>
/// A remote procedure call an actor class declares once, as a static field, and calls like a method:
/// <code>static readonly Rpc&lt;RatPlayerController, string&gt; SayRpc = new(nameof(ServerSay), RpcKind.Server, (pc, text) => pc.ServerSay(text));
/// ...
/// SayRpc.Call(this, text);</code>
/// Offline the implementation just runs. With a <see cref="NetDriver"/> it runs where <see cref="Kind"/> says, its
/// arguments sent in binary (numbers, strings, vectors, actors as guids). Both ends know a call by a hash of its
/// class and name, so the same build agrees on them without a registration order.
/// </summary>
public abstract class Rpc
{
    static readonly Dictionary<uint, Rpc> ById = new();

    public string Name { get; }
    public uint Id { get; }
    public RpcKind Kind { get; }
    /// <summary>False: sent unreliably (may be lost; for frequent cosmetic calls).</summary>
    public bool Reliable { get; init; } = true;
    /// <summary>A multicast isn't sent to the actor's owner (who did it already, like an emote it started).</summary>
    public bool SkipOwner { get; init; }

    protected Rpc(Type owner, string name, RpcKind kind)
    {
        Name = $"{owner.Name}.{name}";
        Kind = kind;
        Id = Hash(Name);
        lock (ById)
        {
            if (ById.TryGetValue(Id, out var other) && other.Name != Name)
                throw new InvalidOperationException($"RPC id clash: {Name} and {other.Name}");
            ById[Id] = this;
        }
    }

    static uint Hash(string s)
    {
        uint h = 2166136261;
        foreach (char c in s)
        {
            h ^= c;
            h *= 16777619;
        }
        return h;
    }

    /// <summary>The call with <paramref name="id"/>, made for <paramref name="target"/>'s class or a base.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2059", Justification = "an actor's own type and bases: the RPC fields that need their static constructor are used by the class's code, so trimming keeps it")]
    internal static Rpc Find(uint id, Actor target)
    {
        lock (ById)
            if (ById.TryGetValue(id, out var rpc)) return rpc;
        // A class's calls are static fields: they exist once its static constructor has run, which an instance
        // alone doesn't guarantee.
        for (var t = target?.GetType(); t != null && t != typeof(object); t = t.BaseType)
            RuntimeHelpers.RunClassConstructor(t.TypeHandle);
        lock (ById)
            return ById.GetValueOrDefault(id);
    }

    /// <summary>Runs <paramref name="local"/> here or sends the call, as <see cref="Kind"/> and the net mode say.</summary>
    protected void Dispatch(Actor target, Action local, Action<NetWriter> writeArgs)
    {
        if (target == null || target.IsPendingKill) return;
        var driver = target.World?.NetDriver;
        if (driver == null) local();
        else driver.Route(this, target, local, writeArgs);
    }

    internal abstract void Receive(Actor target, NetReader args);
    public override string ToString() => Name;
}

public sealed class Rpc<TActor> : Rpc where TActor : Actor
{
    readonly Action<TActor> _impl;
    public Rpc(string name, RpcKind kind, Action<TActor> impl) : base(typeof(TActor), name, kind) => _impl = impl;
    public void Call(TActor target) => Dispatch(target, () => _impl(target), null);
    internal override void Receive(Actor target, NetReader r)
    {
        if (target is TActor t) _impl(t);
    }
}

public sealed class Rpc<TActor, T1> : Rpc where TActor : Actor
{
    readonly Action<TActor, T1> _impl;
    public Rpc(string name, RpcKind kind, Action<TActor, T1> impl) : base(typeof(TActor), name, kind) => _impl = impl;
    public void Call(TActor target, T1 a) => Dispatch(target, () => _impl(target, a), w => NetArg<T1>.Write(w, a));
    internal override void Receive(Actor target, NetReader r)
    {
        var a = NetArg<T1>.Read(r);
        if (target is TActor t) _impl(t, a);
    }
}

public sealed class Rpc<TActor, T1, T2> : Rpc where TActor : Actor
{
    readonly Action<TActor, T1, T2> _impl;
    public Rpc(string name, RpcKind kind, Action<TActor, T1, T2> impl) : base(typeof(TActor), name, kind) => _impl = impl;
    public void Call(TActor target, T1 a, T2 b) => Dispatch(target, () => _impl(target, a, b), w =>
    {
        NetArg<T1>.Write(w, a);
        NetArg<T2>.Write(w, b);
    });
    internal override void Receive(Actor target, NetReader r)
    {
        var a = NetArg<T1>.Read(r);
        var b = NetArg<T2>.Read(r);
        if (target is TActor t) _impl(t, a, b);
    }
}

public sealed class Rpc<TActor, T1, T2, T3> : Rpc where TActor : Actor
{
    readonly Action<TActor, T1, T2, T3> _impl;
    public Rpc(string name, RpcKind kind, Action<TActor, T1, T2, T3> impl) : base(typeof(TActor), name, kind) => _impl = impl;
    public void Call(TActor target, T1 a, T2 b, T3 c) => Dispatch(target, () => _impl(target, a, b, c), w =>
    {
        NetArg<T1>.Write(w, a);
        NetArg<T2>.Write(w, b);
        NetArg<T3>.Write(w, c);
    });
    internal override void Receive(Actor target, NetReader r)
    {
        var a = NetArg<T1>.Read(r);
        var b = NetArg<T2>.Read(r);
        var c = NetArg<T3>.Read(r);
        if (target is TActor t) _impl(t, a, b, c);
    }
}

public sealed class Rpc<TActor, T1, T2, T3, T4> : Rpc where TActor : Actor
{
    readonly Action<TActor, T1, T2, T3, T4> _impl;
    public Rpc(string name, RpcKind kind, Action<TActor, T1, T2, T3, T4> impl) : base(typeof(TActor), name, kind) => _impl = impl;
    public void Call(TActor target, T1 a, T2 b, T3 c, T4 d) => Dispatch(target, () => _impl(target, a, b, c, d), w =>
    {
        NetArg<T1>.Write(w, a);
        NetArg<T2>.Write(w, b);
        NetArg<T3>.Write(w, c);
        NetArg<T4>.Write(w, d);
    });
    internal override void Receive(Actor target, NetReader r)
    {
        var a = NetArg<T1>.Read(r);
        var b = NetArg<T2>.Read(r);
        var c = NetArg<T3>.Read(r);
        var d = NetArg<T4>.Read(r);
        if (target is TActor t) _impl(t, a, b, c, d);
    }
}

/// <summary>A value that writes itself for an RPC (a struct of several fields sent as one argument).</summary>
public interface INetSerializable
{
    void NetWrite(NetWriter w);
    void NetRead(NetReader r);
}

/// <summary>How an RPC argument of type <typeparamref name="T"/> travels: numbers, bool, strings, vectors and
/// quaternions, byte arrays, enums, actors (as guids) and <see cref="INetSerializable"/> structs.</summary>
public static class NetArg<T>
{
    public static Action<NetWriter, T> Write { get; private set; }
    public static Func<NetReader, T> Read { get; private set; }

    static NetArg()
    {
        var t = typeof(T);
        if (t == typeof(bool)) Set<bool>((w, v) => w.WriteBool(v), r => r.ReadBool());
        else if (t == typeof(byte)) Set<byte>((w, v) => w.WriteByte(v), r => r.ReadByte());
        else if (t == typeof(int)) Set<int>((w, v) => w.WriteVarInt(v), r => (int)r.ReadVarInt());
        else if (t == typeof(uint)) Set<uint>((w, v) => w.WriteVarUInt(v), r => (uint)r.ReadVarUInt());
        else if (t == typeof(long)) Set<long>((w, v) => w.WriteVarInt(v), r => r.ReadVarInt());
        else if (t == typeof(ulong)) Set<ulong>((w, v) => w.WriteUInt64(v), r => r.ReadUInt64());
        else if (t == typeof(float)) Set<float>((w, v) => w.WriteFloat(v), r => r.ReadFloat());
        else if (t == typeof(double)) Set<double>((w, v) => w.WriteDouble(v), r => r.ReadDouble());
        else if (t == typeof(string)) Set<string>((w, v) => w.WriteString(v), r => r.ReadString());
        else if (t == typeof(Vector3)) Set<Vector3>((w, v) => w.WriteVector3(v), r => r.ReadVector3());
        else if (t == typeof(Quaternion)) Set<Quaternion>((w, v) => w.WriteQuaternion(v), r => r.ReadQuaternion());
        else if (t == typeof(byte[])) Set<byte[]>((w, v) => w.WriteBytes(v ?? []), r => r.ReadBytes());
        else if (t.IsEnum)
        {
            Write = (w, v) => w.WriteVarInt(Convert.ToInt64(v));
            Read = r => (T)Enum.ToObject(t, r.ReadVarInt());
        }
        else if (typeof(Actor).IsAssignableFrom(t))
        {
            Write = (w, v) => w.WriteActor(v as Actor);
            Read = r => r.ReadActor() is T a ? a : default;
        }
        else if (typeof(INetSerializable).IsAssignableFrom(t) && t.IsValueType)
        {
            Write = (w, v) => ((INetSerializable)v).NetWrite(w);
            Read = r =>
            {
                INetSerializable v = (INetSerializable)default(T);
                v.NetRead(r);
                return (T)v;
            };
        }
        else throw new NotSupportedException($"RPC arguments of type {t.Name} can't be sent");
    }

    static void Set<TV>(Action<NetWriter, TV> write, Func<NetReader, TV> read)
    {
        Write = (Action<NetWriter, T>)(object)write;
        Read = (Func<NetReader, T>)(object)read;
    }
}

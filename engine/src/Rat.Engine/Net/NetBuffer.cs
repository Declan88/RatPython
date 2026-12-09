using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Rat.Framework;

namespace Rat.Net;

/// <summary>Turns actors into the numbers both ends know them by (the <see cref="NetDriver"/>'s guids) and back.</summary>
public interface INetObjectMap
{
    /// <summary>0 for null, or an actor the other end can't know.</summary>
    uint GuidOf(Actor actor);
    /// <summary>The actor with that guid here, or null.</summary>
    Actor Resolve(uint guid);
}

/// <summary>Bad or truncated data from the network.</summary>
public sealed class NetFormatException(string message) : Exception(message);

/// <summary>
/// Writes the compact binary form messages travel in: variable-length integers, little-endian floats, UTF-8 strings
/// with a length, and actors as guids through <see cref="Map"/>. Reused between messages (<see cref="Clear"/>).
/// </summary>
public sealed class NetWriter
{
    byte[] _buffer;
    int _length;

    /// <summary>How actor references are written (null: as none).</summary>
    public INetObjectMap Map;

    public NetWriter(int capacity = 256) => _buffer = new byte[Math.Max(16, capacity)];

    public int Length => _length;
    public ReadOnlySpan<byte> Span => _buffer.AsSpan(0, _length);
    public byte[] ToArray() => Span.ToArray();
    public void Clear() => _length = 0;

    Span<byte> Reserve(int count)
    {
        if (_length + count > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
        var span = _buffer.AsSpan(_length, count);
        _length += count;
        return span;
    }

    public void WriteByte(byte value) => Reserve(1)[0] = value;
    public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteVarUInt(ulong value)
    {
        while (value >= 0x80)
        {
            WriteByte((byte)(value | 0x80));
            value >>= 7;
        }
        WriteByte((byte)value);
    }

    /// <summary>Zigzag: small negative numbers stay small.</summary>
    public void WriteVarInt(long value) => WriteVarUInt((ulong)((value << 1) ^ (value >> 63)));

    public void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Reserve(4), value);
    public void WriteUInt64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Reserve(8), value);
    public void WriteFloat(float value) => BinaryPrimitives.WriteSingleLittleEndian(Reserve(4), value);
    public void WriteDouble(double value) => BinaryPrimitives.WriteDoubleLittleEndian(Reserve(8), value);

    public void WriteVector3(Vector3 v)
    {
        WriteFloat(v.X);
        WriteFloat(v.Y);
        WriteFloat(v.Z);
    }

    public void WriteQuaternion(Quaternion q)
    {
        WriteFloat(q.X);
        WriteFloat(q.Y);
        WriteFloat(q.Z);
        WriteFloat(q.W);
    }

    /// <summary>Null and "" both read back as "".</summary>
    public void WriteString(string value)
    {
        value ??= "";
        int count = Encoding.UTF8.GetByteCount(value);
        WriteVarUInt((ulong)count);
        Encoding.UTF8.GetBytes(value, Reserve(count));
    }

    /// <summary>Bytes with their length in front.</summary>
    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteVarUInt((ulong)bytes.Length);
        WriteRaw(bytes);
    }

    /// <summary>Bytes as they are (the reader must know how many).</summary>
    public void WriteRaw(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Reserve(bytes.Length));

    public void WriteActor(Actor actor) => WriteVarUInt(actor == null ? 0 : Map?.GuidOf(actor) ?? 0);
}

/// <summary>Reads what a <see cref="NetWriter"/> wrote. Reading past the end throws <see cref="NetFormatException"/>.</summary>
public sealed class NetReader
{
    readonly byte[] _data;
    int _position;
    readonly int _end;

    /// <summary>How actor references are looked up (null: all read as null).</summary>
    public INetObjectMap Map;
    /// <summary>An actor reference named an actor this end doesn't have (yet).</summary>
    public bool Unresolved { get; set; }

    public NetReader(byte[] data) : this(data, 0, data.Length) { }

    public NetReader(byte[] data, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset + count > data.Length) throw new NetFormatException("bad slice");
        _data = data;
        _position = offset;
        _end = offset + count;
    }

    public bool AtEnd => _position >= _end;
    public int Remaining => _end - _position;

    ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _position + count > _end) throw new NetFormatException("message ended early");
        var span = _data.AsSpan(_position, count);
        _position += count;
        return span;
    }

    /// <summary>The next <paramref name="count"/> bytes as their own reader (sharing the actor map).</summary>
    public NetReader Slice(int count)
    {
        if (count < 0 || _position + count > _end) throw new NetFormatException("message ended early");
        var slice = new NetReader(_data, _position, count) { Map = Map };
        _position += count;
        return slice;
    }

    public byte ReadByte() => Take(1)[0];
    public bool ReadBool() => ReadByte() != 0;

    public ulong ReadVarUInt()
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            byte b = ReadByte();
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return value;
        }
        throw new NetFormatException("varint too long");
    }

    public long ReadVarInt()
    {
        ulong raw = ReadVarUInt();
        return (long)(raw >> 1) ^ -(long)(raw & 1);
    }

    /// <summary>A count or length that must fit what's left (so garbage can't ask for gigabytes).</summary>
    public int ReadCount()
    {
        ulong n = ReadVarUInt();
        if (n > (ulong)Remaining) throw new NetFormatException("count larger than the message");
        return (int)n;
    }

    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
    public float ReadFloat() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
    public Vector3 ReadVector3() => new(ReadFloat(), ReadFloat(), ReadFloat());
    public Quaternion ReadQuaternion() => new(ReadFloat(), ReadFloat(), ReadFloat(), ReadFloat());
    public string ReadString() => Encoding.UTF8.GetString(Take(ReadCount()));
    public byte[] ReadBytes() => Take(ReadCount()).ToArray();
    public ReadOnlySpan<byte> ReadRaw(int count) => Take(count);

    /// <summary>Reads an actor reference; false if it named one this end doesn't have (leave the old value).</summary>
    public bool TryReadActor(out Actor actor)
    {
        uint guid = (uint)ReadVarUInt();
        actor = guid == 0 ? null : Map?.Resolve(guid);
        if (guid == 0 || actor != null) return true;
        Unresolved = true;
        return false;
    }

    public Actor ReadActor()
    {
        uint guid = (uint)ReadVarUInt();
        if (guid == 0) return null;
        var actor = Map?.Resolve(guid);
        if (actor == null) Unresolved = true;
        return actor;
    }
}

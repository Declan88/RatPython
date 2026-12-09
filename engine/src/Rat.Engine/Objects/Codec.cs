using System.Buffers;
using System.Numerics;
using System.Text.Json;
using Rat.Net;

namespace Rat.Objects;

/// <summary>Reads, writes, compares and deep-copies values of one type. Property metadata holds one per property;
/// the source generator picks it at compile time, so no runtime reflection is involved.</summary>
public abstract class Codec
{
    public abstract Type ValueType { get; }
}

// What an editor needs to show and change a value without knowing its type at compile time (boxed values).

/// <summary>A [RatStruct]'s codec: its fields.</summary>
public interface IStructCodec
{
    IReadOnlyList<PropertyMeta> Fields { get; }
    object GetField(object value, int field);
    /// <summary>The value with one field changed (structs are copied, classes changed in place).</summary>
    object WithField(object value, int field, object fieldValue);
    object CreateDefault();
}

/// <summary>A list's or array's codec: the element codec and a new element.</summary>
public interface IElementCodec
{
    Codec Element { get; }
    object CreateElement();
    /// <summary>A deep copy of an element (a new item copying another must not share its lists or objects).</summary>
    object CloneElement(object item);
}

/// <summary>A ClassRef&lt;T&gt;'s codec: classes it accepts, and wrapping one as a value.</summary>
public interface IClassRefCodec
{
    Type BaseType { get; }
    RatClass ClassOf(object value);
    object FromClass(RatClass cls);
}

/// <summary>An object reference's codec (another actor in the level): the type it accepts.</summary>
public interface IObjectRefCodec
{
    Type ObjectType { get; }
}

public abstract class Codec<T> : Codec
{
    public override Type ValueType => typeof(T);
    public abstract void Write(Utf8JsonWriter w, T value, WriteContext ctx);
    public abstract T Read(JsonElement e, ReadContext ctx);
    public virtual bool Equal(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);
    /// <summary>Deep copy (lists, structs holding lists...). Plain values are returned as is.</summary>
    public virtual T Clone(T value) => value;

    /// <summary>Writes the value for the network (replicated properties). By default its JSON text; the common types
    /// write a compact binary form instead.</summary>
    public virtual void NetWrite(NetWriter w, T value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer)) Write(json, value, WriteContext.Default);
        w.WriteBytes(buffer.WrittenSpan);
    }

    public virtual T NetRead(NetReader r)
    {
        using var doc = JsonDocument.Parse(r.ReadBytes());
        return Read(doc.RootElement, ReadContext.Default);
    }
}

public class WriteContext
{
    public static readonly WriteContext Default = new();
}

/// <summary>State shared while reading one file: object lookup for references, and warnings.</summary>
public class ReadContext
{
    public string Source = "";
    public readonly List<string> Warnings = new();
    /// <summary>Finds an object written in the same file by its Id (actor references).</summary>
    public Func<Guid, RatObject> Resolve;

    public static ReadContext Default => new();

    public void Warn(string message)
    {
        string text = string.IsNullOrEmpty(Source) ? message : $"{Source}: {message}";
        Warnings.Add(text);
        Rat.Core.Log.Warn(text);
    }
}

/// <summary>Built-in codecs. Composite ones (List, Dict, Nullable...) are built from element codecs.</summary>
public static class Codecs
{
    public static readonly Codec<bool> Bool = new BoolCodec();
    public static readonly Codec<byte> Byte = new ByteCodec();
    public static readonly Codec<int> Int = new IntCodec();
    public static readonly Codec<uint> UInt = new UIntCodec();
    public static readonly Codec<long> Long = new LongCodec();
    public static readonly Codec<float> Float = new FloatCodec();
    public static readonly Codec<double> Double = new DoubleCodec();
    public static readonly Codec<string> String = new StringCodec();
    public static readonly Codec<Guid> Guid = new GuidCodec();
    public static readonly Codec<Vector2> Vector2 = new FloatsCodec<Vector2>(2, v => [v.X, v.Y], f => new(f[0], f[1]));
    public static readonly Codec<Vector3> Vector3 = new FloatsCodec<Vector3>(3, v => [v.X, v.Y, v.Z], f => new(f[0], f[1], f[2]));
    public static readonly Codec<Vector4> Vector4 =
        new FloatsCodec<Vector4>(4, v => [v.X, v.Y, v.Z, v.W], f => new(f[0], f[1], f[2], f[3]));
    public static readonly Codec<Quaternion> Quaternion = new QuaternionCodec();

    public static Codec<T> Enum<T>() where T : struct, System.Enum => EnumCodec<T>.Instance;
    public static Codec<T?> Nullable<T>(Codec<T> inner) where T : struct => new NullableCodec<T>(inner);
    public static Codec<List<T>> List<T>(Codec<T> element) => new ListCodec<T>(element);
    public static Codec<T[]> Array<T>(Codec<T> element) => new ArrayCodec<T>(element);
    public static Codec<Dictionary<string, T>> Dict<T>(Codec<T> value) => new DictCodec<T>(value);
    public static Codec<AssetRef<T>> AssetRef<T>() where T : Asset => AssetRefCodec<T>.Instance;
    public static Codec<T> ObjectRef<T>() where T : RatObject => ObjectRefCodec<T>.Instance;
    public static Codec<ClassRef<T>> ClassRef<T>() where T : RatObject => ClassRefCodec<T>.Instance;

    // ---- scalars ----

    sealed class BoolCodec : Codec<bool>
    {
        public override void Write(Utf8JsonWriter w, bool v, WriteContext c) => w.WriteBooleanValue(v);
        public override bool Read(JsonElement e, ReadContext c) => e.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => e.GetDouble() != 0,
            _ => throw new FormatException($"expected true/false, got {e.ValueKind}"),
        };
        public override void NetWrite(NetWriter w, bool v) => w.WriteBool(v);
        public override bool NetRead(NetReader r) => r.ReadBool();
    }

    sealed class ByteCodec : Codec<byte>
    {
        public override void Write(Utf8JsonWriter w, byte v, WriteContext c) => w.WriteNumberValue(v);
        public override byte Read(JsonElement e, ReadContext c) => (byte)Math.Clamp(Math.Round(e.GetDouble()), 0, 255);
        public override void NetWrite(NetWriter w, byte v) => w.WriteByte(v);
        public override byte NetRead(NetReader r) => r.ReadByte();
    }

    sealed class IntCodec : Codec<int>
    {
        public override void Write(Utf8JsonWriter w, int v, WriteContext c) => w.WriteNumberValue(v);
        public override int Read(JsonElement e, ReadContext c) => e.TryGetInt32(out int i) ? i : (int)Math.Round(e.GetDouble());
        public override void NetWrite(NetWriter w, int v) => w.WriteVarInt(v);
        public override int NetRead(NetReader r) => (int)r.ReadVarInt();
    }

    sealed class UIntCodec : Codec<uint>
    {
        public override void Write(Utf8JsonWriter w, uint v, WriteContext c) => w.WriteNumberValue(v);
        public override uint Read(JsonElement e, ReadContext c) => e.GetUInt32();
        public override void NetWrite(NetWriter w, uint v) => w.WriteVarUInt(v);
        public override uint NetRead(NetReader r) => (uint)r.ReadVarUInt();
    }

    sealed class LongCodec : Codec<long>
    {
        public override void Write(Utf8JsonWriter w, long v, WriteContext c) => w.WriteNumberValue(v);
        public override long Read(JsonElement e, ReadContext c) => e.GetInt64();
        public override void NetWrite(NetWriter w, long v) => w.WriteVarInt(v);
        public override long NetRead(NetReader r) => r.ReadVarInt();
    }

    internal static void WriteFloat(Utf8JsonWriter w, double v)
    {
        if (double.IsFinite(v)) w.WriteNumberValue(v);
        else w.WriteStringValue(double.IsNaN(v) ? "NaN" : v > 0 ? "Infinity" : "-Infinity");
    }

    internal static double ReadFloat(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.String => e.GetString() switch
        {
            "NaN" => double.NaN,
            "Infinity" => double.PositiveInfinity,
            "-Infinity" => double.NegativeInfinity,
            var s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture),
        },
        _ => throw new FormatException($"expected a number, got {e.ValueKind}"),
    };

    sealed class FloatCodec : Codec<float>
    {
        public override void Write(Utf8JsonWriter w, float v, WriteContext c)
        {
            if (float.IsFinite(v)) w.WriteNumberValue(v);   // float overload writes the shortest round-trip form
            else WriteFloat(w, v);
        }
        public override float Read(JsonElement e, ReadContext c) => (float)ReadFloat(e);
        public override bool Equal(float a, float b) => a.Equals(b);   // NaN == NaN for diffing
        public override void NetWrite(NetWriter w, float v) => w.WriteFloat(v);
        public override float NetRead(NetReader r) => r.ReadFloat();
    }

    sealed class DoubleCodec : Codec<double>
    {
        public override void Write(Utf8JsonWriter w, double v, WriteContext c) => WriteFloat(w, v);
        public override double Read(JsonElement e, ReadContext c) => ReadFloat(e);
        public override bool Equal(double a, double b) => a.Equals(b);
        public override void NetWrite(NetWriter w, double v) => w.WriteDouble(v);
        public override double NetRead(NetReader r) => r.ReadDouble();
    }

    sealed class StringCodec : Codec<string>
    {
        public override void Write(Utf8JsonWriter w, string v, WriteContext c)
        {
            if (v == null) w.WriteNullValue(); else w.WriteStringValue(v);
        }
        public override string Read(JsonElement e, ReadContext c) => e.ValueKind == JsonValueKind.Null ? null : e.GetString();
        public override bool Equal(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);
        /// <summary>Null travels as "".</summary>
        public override void NetWrite(NetWriter w, string v) => w.WriteString(v);
        public override string NetRead(NetReader r) => r.ReadString();
    }

    sealed class GuidCodec : Codec<Guid>
    {
        public override void Write(Utf8JsonWriter w, Guid v, WriteContext c) => w.WriteStringValue(v.ToString("N"));
        public override Guid Read(JsonElement e, ReadContext c) => System.Guid.Parse(e.GetString());
    }

    sealed class FloatsCodec<T>(int count, Func<T, float[]> split, Func<float[], T> join) : Codec<T>
    {
        public override void Write(Utf8JsonWriter w, T v, WriteContext c)
        {
            w.WriteStartArray();
            foreach (float f in split(v)) Float.Write(w, f, c);
            w.WriteEndArray();
        }

        public override T Read(JsonElement e, ReadContext c)
        {
            var f = new float[count];
            if (e.ValueKind == JsonValueKind.Number)      // a single number fills every component
            {
                System.Array.Fill(f, (float)e.GetDouble());
                return join(f);
            }
            int i = 0;
            foreach (var item in e.EnumerateArray())
            {
                if (i >= count) break;
                f[i++] = (float)ReadFloat(item);
            }
            if (i != count) throw new FormatException($"expected {count} numbers, got {i}");
            return join(f);
        }

        public override void NetWrite(NetWriter w, T v)
        {
            foreach (float f in split(v)) w.WriteFloat(f);
        }

        public override T NetRead(NetReader r)
        {
            var f = new float[count];
            for (int i = 0; i < count; i++) f[i] = r.ReadFloat();
            return join(f);
        }
    }

    /// <summary>Written as [x, y, z, w]; also reads [pitch, yaw, roll] in degrees for hand-written files
    /// (yaw about +Y, pitch about +X, roll about +Z).</summary>
    sealed class QuaternionCodec : Codec<Quaternion>
    {
        public override void Write(Utf8JsonWriter w, Quaternion v, WriteContext c)
        {
            w.WriteStartArray();
            Float.Write(w, v.X, c); Float.Write(w, v.Y, c); Float.Write(w, v.Z, c); Float.Write(w, v.W, c);
            w.WriteEndArray();
        }

        public override Quaternion Read(JsonElement e, ReadContext c)
        {
            var f = new List<float>(4);
            foreach (var item in e.EnumerateArray()) f.Add((float)ReadFloat(item));
            const float rad = MathF.PI / 180f;
            return f.Count switch
            {
                4 => new Quaternion(f[0], f[1], f[2], f[3]),
                3 => System.Numerics.Quaternion.CreateFromYawPitchRoll(f[1] * rad, f[0] * rad, f[2] * rad),
                _ => throw new FormatException($"expected [x,y,z,w] or [pitch,yaw,roll], got {f.Count} numbers"),
            };
        }
        public override void NetWrite(NetWriter w, Quaternion v) => w.WriteQuaternion(v);
        public override Quaternion NetRead(NetReader r) => r.ReadQuaternion();
    }

    sealed class ClassRefCodec<T> : Codec<ClassRef<T>>, IClassRefCodec where T : RatObject
    {
        public static readonly ClassRefCodec<T> Instance = new();
        public Type BaseType => typeof(T);
        public RatClass ClassOf(object value) => value is ClassRef<T> r ? r.Class : null;
        public object FromClass(RatClass cls) => new ClassRef<T>(cls);
        public override void Write(Utf8JsonWriter w, ClassRef<T> v, WriteContext c)
        {
            if (v.IsNull) w.WriteNullValue(); else w.WriteStringValue(v.Class.Name);
        }

        public override ClassRef<T> Read(JsonElement e, ReadContext c)
        {
            if (e.ValueKind == JsonValueKind.Null) return default;
            string name = e.GetString();
            var cls = RatClasses.Find(name);
            if (cls == null) { c.Warn($"unknown class '{name}'"); return default; }
            if (!typeof(T).IsAssignableFrom(cls.ClrType)) { c.Warn($"class '{name}' is not a {typeof(T).Name}"); return default; }
            return new ClassRef<T>(cls);
        }

        public override void NetWrite(NetWriter w, ClassRef<T> v) => w.WriteString(v.IsNull ? "" : v.Class.Name);
        public override ClassRef<T> NetRead(NetReader r) =>
            RatClasses.Find(r.ReadString()) is { } cls && typeof(T).IsAssignableFrom(cls.ClrType) ? new ClassRef<T>(cls) : default;
    }

    sealed class EnumCodec<T> : Codec<T> where T : struct, System.Enum
    {
        public static readonly EnumCodec<T> Instance = new();
        public override void Write(Utf8JsonWriter w, T v, WriteContext c) => w.WriteStringValue(v.ToString());
        public override T Read(JsonElement e, ReadContext c)
        {
            if (e.ValueKind == JsonValueKind.Number)
                return (T)System.Enum.ToObject(typeof(T), e.GetInt64());
            return System.Enum.Parse<T>(e.GetString(), ignoreCase: true);
        }
        public override void NetWrite(NetWriter w, T v) => w.WriteVarInt(Convert.ToInt64(v));
        public override T NetRead(NetReader r) => (T)System.Enum.ToObject(typeof(T), r.ReadVarInt());
    }

    // ---- composites ----

    sealed class NullableCodec<T>(Codec<T> inner) : Codec<T?> where T : struct
    {
        public override void Write(Utf8JsonWriter w, T? v, WriteContext c)
        {
            if (v.HasValue) inner.Write(w, v.Value, c); else w.WriteNullValue();
        }
        public override T? Read(JsonElement e, ReadContext c) => e.ValueKind == JsonValueKind.Null ? null : inner.Read(e, c);
        public override bool Equal(T? a, T? b) => a.HasValue == b.HasValue && (!a.HasValue || inner.Equal(a.Value, b.Value));
        public override T? Clone(T? v) => v.HasValue ? inner.Clone(v.Value) : null;
    }

    sealed class ListCodec<T>(Codec<T> element) : Codec<List<T>>, IElementCodec
    {
        public Codec Element => element;
        public object CreateElement() => element is IStructCodec s ? s.CreateDefault() : default(T);
        public object CloneElement(object item) => element.Clone((T)item);

        public override void Write(Utf8JsonWriter w, List<T> v, WriteContext c)
        {
            if (v == null) { w.WriteNullValue(); return; }
            w.WriteStartArray();
            foreach (var item in v) element.Write(w, item, c);
            w.WriteEndArray();
        }

        public override List<T> Read(JsonElement e, ReadContext c)
        {
            if (e.ValueKind == JsonValueKind.Null) return null;
            var list = new List<T>(e.GetArrayLength());
            foreach (var item in e.EnumerateArray()) list.Add(element.Read(item, c));
            return list;
        }

        public override bool Equal(List<T> a, List<T> b)
        {
            if (ReferenceEquals(a, b)) return true;
            // An empty list and no list are the same value for diffing (no need to write "Tags": []).
            if (a == null || b == null) return (a?.Count ?? 0) == 0 && (b?.Count ?? 0) == 0;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!element.Equal(a[i], b[i])) return false;
            return true;
        }

        public override List<T> Clone(List<T> v)
        {
            if (v == null) return null;
            var copy = new List<T>(v.Count);
            foreach (var item in v) copy.Add(element.Clone(item));
            return copy;
        }
    }

    sealed class ArrayCodec<T>(Codec<T> element) : Codec<T[]>, IElementCodec
    {
        public Codec Element => element;
        public object CreateElement() => element is IStructCodec s ? s.CreateDefault() : default(T);
        public object CloneElement(object item) => element.Clone((T)item);

        public override void Write(Utf8JsonWriter w, T[] v, WriteContext c)
        {
            if (v == null) { w.WriteNullValue(); return; }
            w.WriteStartArray();
            foreach (var item in v) element.Write(w, item, c);
            w.WriteEndArray();
        }

        public override T[] Read(JsonElement e, ReadContext c)
        {
            if (e.ValueKind == JsonValueKind.Null) return null;
            var arr = new T[e.GetArrayLength()];
            int i = 0;
            foreach (var item in e.EnumerateArray()) arr[i++] = element.Read(item, c);
            return arr;
        }

        public override bool Equal(T[] a, T[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return (a?.Length ?? 0) == 0 && (b?.Length ?? 0) == 0;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!element.Equal(a[i], b[i])) return false;
            return true;
        }

        public override T[] Clone(T[] v)
        {
            if (v == null) return null;
            var copy = new T[v.Length];
            for (int i = 0; i < v.Length; i++) copy[i] = element.Clone(v[i]);
            return copy;
        }
    }

    sealed class DictCodec<T>(Codec<T> value) : Codec<Dictionary<string, T>>
    {
        public override void Write(Utf8JsonWriter w, Dictionary<string, T> v, WriteContext c)
        {
            if (v == null) { w.WriteNullValue(); return; }
            w.WriteStartObject();
            // Sorted keys: stable files, clean diffs.
            foreach (var key in v.Keys.Order(StringComparer.Ordinal))
            {
                w.WritePropertyName(key);
                value.Write(w, v[key], c);
            }
            w.WriteEndObject();
        }

        public override Dictionary<string, T> Read(JsonElement e, ReadContext c)
        {
            if (e.ValueKind == JsonValueKind.Null) return null;
            var dict = new Dictionary<string, T>();
            foreach (var p in e.EnumerateObject()) dict[p.Name] = value.Read(p.Value, c);
            return dict;
        }

        public override bool Equal(Dictionary<string, T> a, Dictionary<string, T> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return (a?.Count ?? 0) == 0 && (b?.Count ?? 0) == 0;
            if (a.Count != b.Count) return false;
            foreach (var (k, va) in a)
                if (!b.TryGetValue(k, out var vb) || !value.Equal(va, vb)) return false;
            return true;
        }

        public override Dictionary<string, T> Clone(Dictionary<string, T> v)
        {
            if (v == null) return null;
            var copy = new Dictionary<string, T>(v.Count);
            foreach (var (k, item) in v) copy[k] = value.Clone(item);
            return copy;
        }
    }

    sealed class AssetRefCodec<T> : Codec<AssetRef<T>> where T : Asset
    {
        public static readonly AssetRefCodec<T> Instance = new();
        public override void Write(Utf8JsonWriter w, AssetRef<T> v, WriteContext c)
        {
            if (v.IsNull) w.WriteNullValue(); else w.WriteStringValue(v.Path);
        }
        public override AssetRef<T> Read(JsonElement e, ReadContext c) =>
            e.ValueKind == JsonValueKind.Null ? default : new AssetRef<T>(e.GetString());
    }

    /// <summary>A reference to another object in the same file (e.g. an actor pointing at a target actor), saved
    /// as its Id. Files are read in two phases (create every object, then read properties) so the target exists.</summary>
    sealed class ObjectRefCodec<T> : Codec<T>, IObjectRefCodec where T : RatObject
    {
        public static readonly ObjectRefCodec<T> Instance = new();
        public Type ObjectType => typeof(T);
        public override void Write(Utf8JsonWriter w, T v, WriteContext c)
        {
            if (v == null) w.WriteNullValue(); else w.WriteStringValue(v.Id.ToString("N"));
        }

        public override T Read(JsonElement e, ReadContext c)
        {
            if (e.ValueKind == JsonValueKind.Null) return null;
            var id = System.Guid.Parse(e.GetString());
            var obj = c.Resolve?.Invoke(id);
            if (obj == null) c.Warn($"reference to missing object {id:N}");
            else if (obj is not T) c.Warn($"reference {id:N} is a {obj.Class.Name}, expected {typeof(T).Name}");
            return obj as T;
        }

        public override bool Equal(T a, T b) => ReferenceEquals(a, b);

        /// <summary>An actor travels as its network guid (anything else, or one the other end can't know, as null).</summary>
        public override void NetWrite(NetWriter w, T v) => w.WriteActor(v as Rat.Framework.Actor);
        public override T NetRead(NetReader r) => r.ReadActor() as T;
    }
}

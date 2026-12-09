using System.Text.Json;

namespace Rat.Objects;

/// <summary>Metadata shared by object properties and struct fields: what the editor and serializers need to know.</summary>
public abstract class PropertyMeta
{
    public string Name { get; }
    public Codec Codec { get; }
    public Type ValueType => Codec.ValueType;
    public string Category { get; init; }
    public string DisplayName { get; init; }
    public string Tooltip { get; init; }
    public double Min { get; init; } = double.NaN;
    public double Max { get; init; } = double.NaN;
    public PropertyFlags Flags { get; init; }
    public string[] FormerNames { get; init; } = [];

    public bool IsSaved => (Flags & PropertyFlags.Transient) == 0;
    public bool IsReplicated => (Flags & PropertyFlags.Replicated) != 0;
    public bool IsVisible => (Flags & PropertyFlags.Hidden) == 0;
    public bool IsEditable => (Flags & (PropertyFlags.Hidden | PropertyFlags.ReadOnly)) == 0;

    protected PropertyMeta(string name, Codec codec)
    {
        Name = name;
        Codec = codec;
    }

    public override string ToString() => $"{Name} : {ValueType.Name}";
}

/// <summary>A property of a RatObject class (Unreal's FProperty).</summary>
public abstract class RatProperty : PropertyMeta
{
    public RatClass Owner { get; internal set; }

    protected RatProperty(string name, Codec codec) : base(name, codec) { }

    public abstract object GetBoxed(RatObject obj);
    public abstract void SetBoxed(RatObject obj, object value);
    public abstract bool Identical(RatObject a, RatObject b);
    /// <summary>Deep-copies the value from one object to another of the same class.</summary>
    public abstract void Copy(RatObject from, RatObject to);
    public abstract void WriteValue(Utf8JsonWriter w, RatObject obj, WriteContext ctx);
    public abstract void ReadValue(JsonElement e, RatObject obj, ReadContext ctx);
    /// <summary>The value in its network form (replication).</summary>
    public abstract void NetWrite(Rat.Net.NetWriter w, RatObject obj);
    public abstract void NetRead(Rat.Net.NetReader r, RatObject obj);
}

public sealed class RatProperty<T> : RatProperty
{
    public new Codec<T> Codec { get; }
    readonly Func<RatObject, T> _get;
    readonly Action<RatObject, T> _set;

    public RatProperty(string name, Codec<T> codec, Func<RatObject, T> get, Action<RatObject, T> set) : base(name, codec)
    {
        Codec = codec;
        _get = get;
        _set = set;
    }

    public T Get(RatObject obj) => _get(obj);
    public void Set(RatObject obj, T value) => _set(obj, value);

    public override object GetBoxed(RatObject obj) => _get(obj);
    public override void SetBoxed(RatObject obj, object value) => _set(obj, (T)value);
    public override bool Identical(RatObject a, RatObject b) => Codec.Equal(_get(a), _get(b));
    public override void Copy(RatObject from, RatObject to) => _set(to, Codec.Clone(_get(from)));
    public override void WriteValue(Utf8JsonWriter w, RatObject obj, WriteContext ctx) => Codec.Write(w, _get(obj), ctx);
    public override void ReadValue(JsonElement e, RatObject obj, ReadContext ctx) => _set(obj, Codec.Read(e, ctx));
    public override void NetWrite(Rat.Net.NetWriter w, RatObject obj) => Codec.NetWrite(w, _get(obj));
    public override void NetRead(Rat.Net.NetReader r, RatObject obj) => _set(obj, Codec.NetRead(r));
}

/// <summary>A field of a [RatStruct] type. Setting returns the updated value so it works for structs and classes.</summary>
public abstract class StructField<TStruct> : PropertyMeta
{
    protected StructField(string name, Codec codec) : base(name, codec) { }

    public abstract object GetBoxed(TStruct s);
    public abstract TStruct WithBoxed(TStruct s, object value);
    public abstract bool Identical(TStruct a, TStruct b);
    public abstract TStruct CopyInto(TStruct from, TStruct to);
    public abstract void WriteValue(Utf8JsonWriter w, TStruct s, WriteContext ctx);
    public abstract TStruct ReadValue(JsonElement e, TStruct s, ReadContext ctx);
}

public sealed class StructField<TStruct, T> : StructField<TStruct>
{
    public new Codec<T> Codec { get; }
    readonly Func<TStruct, T> _get;
    readonly Func<TStruct, T, TStruct> _with;

    public StructField(string name, Codec<T> codec, Func<TStruct, T> get, Func<TStruct, T, TStruct> with) : base(name, codec)
    {
        Codec = codec;
        _get = get;
        _with = with;
    }

    public T Get(TStruct s) => _get(s);
    public TStruct With(TStruct s, T value) => _with(s, value);

    public override object GetBoxed(TStruct s) => _get(s);
    public override TStruct WithBoxed(TStruct s, object value) => _with(s, (T)value);
    public override bool Identical(TStruct a, TStruct b) => Codec.Equal(_get(a), _get(b));
    public override TStruct CopyInto(TStruct from, TStruct to) => _with(to, Codec.Clone(_get(from)));
    public override void WriteValue(Utf8JsonWriter w, TStruct s, WriteContext ctx) => Codec.Write(w, _get(s), ctx);
    public override TStruct ReadValue(JsonElement e, TStruct s, ReadContext ctx) => _with(s, Codec.Read(e, ctx));
}

/// <summary>Generated metadata for a [RatStruct] type (Unreal's UScriptStruct). Its codec writes a JSON object holding
/// only the fields that differ from a default-constructed value.</summary>
public sealed class StructInfo<T>
{
    public string Name { get; }
    public string FullName { get; }
    public Func<T> Factory { get; }
    public StructField<T>[] Fields { get; }
    public Codec<T> Codec { get; }
    readonly Dictionary<string, StructField<T>> _byName = new(StringComparer.OrdinalIgnoreCase);

    public StructInfo(string name, string fullName, Func<T> factory, StructField<T>[] fields)
    {
        Name = name;
        FullName = fullName;
        Factory = factory;
        Fields = fields;
        foreach (var f in fields)
        {
            _byName[f.Name] = f;
            foreach (var old in f.FormerNames) _byName.TryAdd(old, f);
        }
        Codec = new StructCodec(this);
    }

    public StructField<T> FindField(string name) => _byName.GetValueOrDefault(name);

    sealed class StructCodec(StructInfo<T> info) : Codec<T>, IStructCodec
    {
        public IReadOnlyList<PropertyMeta> Fields => info.Fields;
        public object GetField(object value, int field) => info.Fields[field].GetBoxed((T)value);
        public object WithField(object value, int field, object fieldValue) => info.Fields[field].WithBoxed((T)value, fieldValue);
        public object CreateDefault() => info.Factory();
        public override void Write(Utf8JsonWriter w, T v, WriteContext c)
        {
            if (v == null) { w.WriteNullValue(); return; }
            var defaults = info.Factory();
            w.WriteStartObject();
            foreach (var f in info.Fields)
            {
                if (!f.IsSaved || f.Identical(v, defaults)) continue;
                w.WritePropertyName(f.Name);
                f.WriteValue(w, v, c);
            }
            w.WriteEndObject();
        }

        public override T Read(JsonElement e, ReadContext c)
        {
            if (e.ValueKind == JsonValueKind.Null) return default;
            var v = info.Factory();
            foreach (var p in e.EnumerateObject())
            {
                var f = info.FindField(p.Name);
                if (f == null) { c.Warn($"{info.Name}: unknown field '{p.Name}' ignored"); continue; }
                try { v = f.ReadValue(p.Value, v, c); }
                catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or OverflowException)
                {
                    c.Warn($"{info.Name}.{f.Name}: {ex.Message}");
                }
            }
            return v;
        }

        public override bool Equal(T a, T b)
        {
            if (a == null || b == null) return a == null && b == null;
            foreach (var f in info.Fields)
                if (!f.Identical(a, b)) return false;
            return true;
        }

        public override T Clone(T v)
        {
            if (v == null) return default;
            var copy = info.Factory();
            foreach (var f in info.Fields) copy = f.CopyInto(v, copy);
            return copy;
        }
    }
}

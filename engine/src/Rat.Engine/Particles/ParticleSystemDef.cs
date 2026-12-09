using System.Numerics;
using System.Text;
using Rat.Core;

namespace Rat.Particles;

/// <summary>
/// A function's parameters (a .pcf element's attributes): numbers, booleans, strings, vectors and colours, read with
/// a fallback. Values are kept as the file stored them; the getters convert (an int or bool reads as a float, a
/// colour as a 0..255 vector).
/// </summary>
public sealed class ParticleParams
{
    readonly Dictionary<string, object> _values;

    public ParticleParams(Dictionary<string, object> values = null) => _values = values ?? new();

    public IReadOnlyDictionary<string, object> Values => _values;
    public object this[string key] { get => _values.GetValueOrDefault(key); set => _values[key] = value; }
    public bool Has(string key) => _values.ContainsKey(key);

    public float F(string key, float fallback = 0f) => _values.TryGetValue(key, out var v) ? v switch
    {
        float f => f,
        int i => i,
        bool b => b ? 1f : 0f,
        double d => (float)d,
        _ => fallback,
    } : fallback;

    public int I(string key, int fallback = 0) => _values.TryGetValue(key, out var v) ? v switch
    {
        int i => i,
        float f => (int)f,
        bool b => b ? 1 : 0,
        double d => (int)d,
        _ => fallback,
    } : fallback;

    public bool B(string key, bool fallback = false) => _values.TryGetValue(key, out var v) ? v switch
    {
        bool b => b,
        int i => i != 0,
        float f => f != 0,
        _ => fallback,
    } : fallback;

    public string S(string key, string fallback = "") => _values.TryGetValue(key, out var v) && v is string s ? s : fallback;

    public Vector3 V3(string key, Vector3 fallback = default) => _values.TryGetValue(key, out var v) ? v switch
    {
        Vector3 x => x,
        Vector4 x => new Vector3(x.X, x.Y, x.Z),
        float f => new Vector3(f),
        _ => fallback,
    } : fallback;

    /// <summary>A colour (0..255 per channel; code-built systems may go past 255 to brighten a dark texture).</summary>
    public Vector4 Color(string key, Vector4 fallback) => _values.TryGetValue(key, out var v) ? v switch
    {
        Vector4 x => x,
        Vector3 x => new Vector4(x, 255f),
        _ => fallback,
    } : fallback;

    /// <summary>A per-function cache of values worked out once (gravity in world units...).</summary>
    internal object Cached;
}

/// <summary>One emitter/initializer/operator/renderer/constraint: a Source function name and its parameters.</summary>
public sealed class ParticleFunction
{
    public string Name;
    public ParticleParams Params;

    public ParticleFunction(string name, ParticleParams p = null)
    {
        Name = name;
        Params = p ?? new ParticleParams();
    }

    /// <summary>Builds one in code: <c>new("Lifetime Random", ("lifetime_min", 0.4f), ...)</c>.</summary>
    public ParticleFunction(string name, params (string Key, object Value)[] values)
        : this(name, new ParticleParams(values.ToDictionary(v => v.Key, v => v.Value))) { }

    public override string ToString() => Name;
}

/// <summary>
/// A particle system definition (pcf.py's ParticleSystemDef): its own parameters (material, max_particles, radius,
/// colour...) and its function lists, plus child systems started with it after a delay. Read from a .pcf or built in
/// code.
/// </summary>
public sealed class ParticleSystemDef
{
    public string Name;
    public ParticleParams Params = new();
    public List<ParticleFunction> Emitters = new(), Initializers = new(), Operators = new(), Forces = new(),
        Constraints = new(), Renderers = new();
    public List<(ParticleSystemDef System, float Delay)> Children = new();

    public string Material => Params.S("material");

    public override string ToString() => Name;
}

/// <summary>
/// Reads Source particle files (.pcf): a Valve DMX binary (encodings 2 and 5, what Source tools write) holding a list
/// of particle system definitions, each an element whose attributes are its parameters and whose element arrays
/// are its functions and children.
/// </summary>
public static class PcfReader
{
    const int ElementType = 1, IntType = 2, FloatType = 3, BoolType = 4, StringType = 5, BinaryType = 6, TimeType = 7,
        ColorType = 8, Vec2Type = 9, Vec3Type = 10, Vec4Type = 11, AngleType = 12, QuatType = 13, MatrixType = 14, ArrayOffset = 14;

    static readonly string[] FunctionLists = ["emitters", "initializers", "operators", "forces", "constraints", "renderers"];

    readonly record struct ElementRef(int Index);

    sealed class Element
    {
        public string Type, Name;
        public readonly Dictionary<string, object> Attrs = new();
    }

    /// <summary>Every particle system in the file, by name.</summary>
    public static Dictionary<string, ParticleSystemDef> Load(string path) => Read(Vfs.ReadAllBytes(path));

    public static Dictionary<string, ParticleSystemDef> Read(byte[] data)
    {
        var elements = Parse(data);
        var built = new Dictionary<Element, ParticleSystemDef>();
        Element Resolve(object o) => o is ElementRef r && r.Index >= 0 && r.Index < elements.Count ? elements[r.Index] : null;

        ParticleSystemDef Build(Element e)
        {
            if (built.TryGetValue(e, out var s)) return s;
            s = built[e] = new ParticleSystemDef { Name = e.Name };
            foreach (var (k, v) in e.Attrs)
                if (k != "children" && Array.IndexOf(FunctionLists, k) < 0) s.Params[k] = v;
            List<ParticleFunction>[] lists = [s.Emitters, s.Initializers, s.Operators, s.Forces, s.Constraints, s.Renderers];
            for (int i = 0; i < FunctionLists.Length; i++)
                if (e.Attrs.TryGetValue(FunctionLists[i], out var arr) && arr is List<object> refs)
                    foreach (var f in refs.Select(Resolve).Where(f => f != null))
                    {
                        var p = new Dictionary<string, object>(f.Attrs);
                        string name = p.Remove("functionName", out var fn) && fn is string str ? str : f.Name;
                        lists[i].Add(new ParticleFunction(name, new ParticleParams(p)));
                    }
            if (e.Attrs.TryGetValue("children", out var children) && children is List<object> childRefs)
                foreach (var c in childRefs.Select(Resolve).Where(c => c != null))
                {
                    // A child entry is a DmeParticleChild wrapping the real system.
                    var target = Resolve(c.Attrs.GetValueOrDefault("child")) ?? c;
                    float delay = c.Attrs.GetValueOrDefault("delay") is float d ? d : 0f;
                    s.Children.Add((Build(target), delay));
                }
            return s;
        }

        var result = new Dictionary<string, ParticleSystemDef>();
        foreach (var e in elements)
            if (e.Type == "DmeParticleSystemDefinition") result[e.Name] = Build(e);
        return result;
    }

    static List<Element> Parse(byte[] data)
    {
        var r = new BinaryReader(new MemoryStream(data));
        string header = CString(r);
        int at = header.IndexOf("encoding binary", StringComparison.Ordinal);
        if (at < 0) throw new InvalidDataException("not a binary DMX file (text PCFs aren't supported)");
        int version = int.Parse(header[(at + 15)..].Trim().Split(' ')[0]);
        if (version != 2 && version != 5) throw new InvalidDataException($"unsupported DMX binary version {version}");
        // A shared string table: version 2 counts it in 16 bits and indexes in 16, version 5 in 32.
        int count = version >= 5 ? r.ReadInt32() : r.ReadUInt16();
        var strings = new string[count];
        for (int i = 0; i < count; i++) strings[i] = CString(r);
        string Indexed() => strings[version >= 5 ? r.ReadInt32() : r.ReadUInt16()];

        var elements = new List<Element>();
        int elementCount = r.ReadInt32();
        for (int i = 0; i < elementCount; i++)
        {
            var e = new Element { Type = Indexed() };
            e.Name = version >= 4 ? Indexed() : CString(r);
            r.ReadBytes(16);   // GUID
            elements.Add(e);
        }
        foreach (var e in elements)
        {
            int attrs = r.ReadInt32();
            for (int i = 0; i < attrs; i++)
            {
                string name = Indexed();
                int kind = r.ReadByte();
                if (kind > ArrayOffset)
                {
                    int n = r.ReadInt32();
                    var list = new List<object>(n);
                    for (int j = 0; j < n; j++) list.Add(Value(r, kind - ArrayOffset));
                    e.Attrs[name] = list;
                }
                else e.Attrs[name] = Value(r, kind);
            }
        }
        return elements;
    }

    static object Value(BinaryReader r, int kind) => kind switch
    {
        ElementType => new ElementRef(r.ReadInt32()),
        IntType => r.ReadInt32(),
        FloatType => r.ReadSingle(),
        BoolType => r.ReadByte() != 0,
        StringType => CString(r),
        BinaryType => r.ReadBytes(r.ReadInt32()),
        TimeType => r.ReadInt32() / 10000f,
        ColorType => new Vector4(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()),
        Vec2Type => new Vector2(r.ReadSingle(), r.ReadSingle()),
        Vec3Type or AngleType => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
        Vec4Type or QuatType => new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
        MatrixType => Enumerable.Range(0, 16).Select(_ => r.ReadSingle()).ToArray(),
        _ => throw new InvalidDataException($"unsupported DMX attribute type {kind}"),
    };

    static string CString(BinaryReader r)
    {
        var bytes = new List<byte>();
        for (byte b; (b = r.ReadByte()) != 0;) bytes.Add(b);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}

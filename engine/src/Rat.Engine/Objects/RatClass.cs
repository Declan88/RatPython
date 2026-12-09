namespace Rat.Objects;

/// <summary>
/// Compile-time metadata for a RatObject class (Unreal's UClass), emitted by the source generator as the class's
/// static <c>StaticClass</c> field: name, parent, factory and properties.
/// </summary>
public sealed class RatClass
{
    /// <summary>Short name, unique across the engine and game (it is what level files store).</summary>
    public string Name { get; }
    public string FullName { get; }
    public Type ClrType { get; }
    public RatClass Parent { get; }
    /// <summary>Creates an instance; null for abstract classes and classes without a parameterless constructor.</summary>
    public Func<RatObject> Factory { get; }
    /// <summary>Properties declared by this class itself.</summary>
    public RatProperty[] OwnProperties { get; }

    public bool Placeable { get; init; }
    public string Category { get; init; }
    public string DisplayName { get; init; }
    public string[] FormerNames { get; init; } = [];

    public bool IsAbstract => Factory == null;

    RatProperty[] _all;
    Dictionary<string, RatProperty> _byName;
    RatObject _default;

    public RatClass(string name, string fullName, Type clrType, RatClass parent, Func<RatObject> factory,
        RatProperty[] properties)
    {
        Name = name;
        FullName = fullName;
        ClrType = clrType;
        Parent = parent;
        Factory = factory;
        OwnProperties = properties;
        foreach (var p in properties) p.Owner = this;
    }

    /// <summary>All properties, inherited ones first.</summary>
    public RatProperty[] Properties
    {
        get
        {
            if (_all == null)
            {
                var list = new List<RatProperty>();
                for (var c = this; c != null; c = c.Parent) list.InsertRange(0, c.OwnProperties);
                _all = list.ToArray();
            }
            return _all;
        }
    }

    public RatProperty FindProperty(string name)
    {
        if (_byName == null)
        {
            var map = new Dictionary<string, RatProperty>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Properties) map[p.Name] = p;          // derived classes win over parents (shadowing)
            foreach (var p in Properties)
                foreach (var old in p.FormerNames) map.TryAdd(old, p);
            _byName = map;
        }
        return _byName.GetValueOrDefault(name);
    }

    public bool IsChildOf(RatClass other)
    {
        for (var c = this; c != null; c = c.Parent)
            if (c == other) return true;
        return false;
    }

    /// <summary>
    /// The class default object (Unreal's CDO): a fresh instance holding the default value of every property.
    /// Saving writes only values that differ from it. Constructors must therefore not touch the world.
    /// </summary>
    public RatObject Default
    {
        get
        {
            if (_default == null && Factory != null)
            {
                var d = Factory();
                d.IsClassDefault = true;
                d.Name = "Default__" + Name;
                _default = d;
            }
            return _default;
        }
    }

    public RatObject Create(string name = null)
    {
        if (Factory == null) throw new InvalidOperationException($"class {Name} cannot be instantiated");
        var obj = Factory();
        obj.Name = name ?? Name;
        return obj;
    }

    public override string ToString() => Name;
}

/// <summary>Every RatObject class in the engine and the loaded game modules, by name (Unreal's class iterator).</summary>
public static class RatClasses
{
    static readonly Dictionary<string, RatClass> _byName = new(StringComparer.Ordinal);
    static readonly List<RatClass> _all = new();
    static readonly object _lock = new();

    public static IReadOnlyList<RatClass> All
    {
        get { lock (_lock) return _all.ToArray(); }
    }

    /// <summary>Called by generated module initializers.</summary>
    public static void Register(RatClass c)
    {
        lock (_lock)
        {
            if (_byName.TryGetValue(c.Name, out var existing))
            {
                if (existing == c) return;
                throw new InvalidOperationException(
                    $"two classes are named '{c.Name}': {existing.FullName} and {c.FullName} (class names must be unique)");
            }
            _byName[c.Name] = c;
            _byName.TryAdd(c.FullName, c);
            foreach (var old in c.FormerNames) _byName.TryAdd(old, c);
            _all.Add(c);
        }
    }

    public static RatClass Find(string name)
    {
        lock (_lock) return _byName.GetValueOrDefault(name);
    }

    /// <summary>The class of a C# type (cached per type).</summary>
    public static RatClass Of<T>() where T : RatObject => ClassCache<T>.Class ??= FindByType(typeof(T));

    static RatClass FindByType(Type t)
    {
        lock (_lock)
            foreach (var c in _all)
                if (c.ClrType == t) return c;
        throw new InvalidOperationException($"{t.Name} is not a registered RatObject class");
    }

    static class ClassCache<T> { public static RatClass Class; }

    public static IEnumerable<RatClass> DerivedFrom(RatClass baseClass, bool includeAbstract = false) =>
        All.Where(c => c.IsChildOf(baseClass) && (includeAbstract || !c.IsAbstract));
}

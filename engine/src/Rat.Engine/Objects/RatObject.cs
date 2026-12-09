namespace Rat.Objects;

/// <summary>
/// Base of everything that has an identity and properties and can be saved (Unreal's UObject): actors, components,
/// assets, game modes. Subclasses must be declared <c>partial</c>: the source generator adds their
/// <c>StaticClass</c> metadata and the <see cref="Class"/> override.
/// </summary>
/// <remarks>Constructors must not touch the world or other global state: they also build the class default object.</remarks>
public abstract partial class RatObject
{
    public string Name;
    /// <summary>Stable identity across saves: editor selection, undo, prefab links, references between actors.</summary>
    public Guid Id = Guid.NewGuid();
    /// <summary>The object that owns this one (component → actor → level).</summary>
    public RatObject Outer { get; internal set; }
    public bool IsClassDefault { get; internal set; }
    public bool IsPendingKill { get; protected internal set; }

    /// <summary>Called after properties were read from a file.</summary>
    public virtual void PostLoad() { }

    /// <summary>Called after the editor (or undo) changed a property. Builder actors rebuild their geometry here.</summary>
    public virtual void PostEditChange(RatProperty property) { }

    public bool IsA(RatClass c) => Class.IsChildOf(c);

    /// <summary>The innermost outer of the given type (e.g. the actor that owns a component).</summary>
    public T GetTypedOuter<T>() where T : RatObject
    {
        for (var o = Outer; o != null; o = o.Outer)
            if (o is T t) return t;
        return null;
    }

    public override string ToString() => $"{Class.Name} '{Name}'";
}

/// <summary>Base of loadable assets (meshes, textures, materials, sounds, levels...).</summary>
public abstract partial class Asset : RatObject
{
    /// <summary>The virtual path the asset was loaded from, e.g. <c>Models/Map/mainmap.glb</c>.</summary>
    public string AssetPath { get; internal set; }
}

/// <summary>
/// A soft reference to an asset by path (Unreal's TSoftObjectPtr): saved as the path, loaded on demand through the
/// asset manager. Assigning a string is allowed: <c>Sky = "textures/skybox/borealis.png"</c>.
/// </summary>
public readonly struct AssetRef<T> : IEquatable<AssetRef<T>> where T : Asset
{
    public string Path { get; }
    public bool IsNull => string.IsNullOrEmpty(Path);

    public AssetRef(string path) => Path = string.IsNullOrEmpty(path) ? null : path.Replace('\\', '/');

    public static implicit operator AssetRef<T>(string path) => new(path);

    public bool Equals(AssetRef<T> other) => string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);
    public override bool Equals(object obj) => obj is AssetRef<T> other && Equals(other);
    public override int GetHashCode() => Path == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Path);
    public static bool operator ==(AssetRef<T> a, AssetRef<T> b) => a.Equals(b);
    public static bool operator !=(AssetRef<T> a, AssetRef<T> b) => !a.Equals(b);
    public override string ToString() => Path ?? "None";
}

/// <summary>
/// A reference to a class (Unreal's TSubclassOf): <c>DefaultPawnClass = SpectatorPawn.StaticClass</c>. Saved as the
/// class name. Holds only classes that derive from <typeparamref name="T"/>.
/// </summary>
public readonly struct ClassRef<T> : IEquatable<ClassRef<T>> where T : RatObject
{
    public RatClass Class { get; }
    public bool IsNull => Class == null;

    public ClassRef(RatClass c)
    {
        if (c != null && !typeof(T).IsAssignableFrom(c.ClrType))
            throw new ArgumentException($"{c.Name} is not a {typeof(T).Name}");
        Class = c;
    }

    public static implicit operator ClassRef<T>(RatClass c) => new(c);

    /// <summary>The class default object, holding the class's default settings.</summary>
    public T Default => (T)Class?.Default;

    public bool Equals(ClassRef<T> other) => Class == other.Class;
    public override bool Equals(object obj) => obj is ClassRef<T> other && Equals(other);
    public override int GetHashCode() => Class?.GetHashCode() ?? 0;
    public static bool operator ==(ClassRef<T> a, ClassRef<T> b) => a.Equals(b);
    public static bool operator !=(ClassRef<T> a, ClassRef<T> b) => !a.Equals(b);
    public override string ToString() => Class?.Name ?? "None";
}

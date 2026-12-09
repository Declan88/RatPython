namespace Rat.Objects;

/// <summary>
/// Marks a field or property of a RatObject subclass or a [RatStruct] as a property (Unreal's UPROPERTY): it is
/// saved in levels/prefabs, shown in the editor's Details panel, covered by undo, and optionally replicated.
/// The source generator reads these at compile time; nothing here is used through runtime reflection.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false)]
public sealed class PropertyAttribute : Attribute
{
    public string Category;
    public string DisplayName;
    public string Tooltip;
    public double Min = double.NaN;
    public double Max = double.NaN;
    /// <summary>Not saved (runtime-only state that the editor may still show).</summary>
    public bool Transient;
    /// <summary>Sent from the authority to clients when it changes.</summary>
    public bool Replicated;
    /// <summary>Included in save games.</summary>
    public bool SaveGame;
    /// <summary>Not shown in the editor.</summary>
    public bool Hidden;
    /// <summary>Shown in the editor but not editable.</summary>
    public bool ReadOnly;
    /// <summary>Comma-separated old names, so files written before a rename still load.</summary>
    public string FormerNames;
}

/// <summary>Optional class metadata (Unreal's UCLASS specifiers).</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RatClassAttribute : Attribute
{
    /// <summary>Listed in the editor's Place panel.</summary>
    public bool Placeable;
    public string Category;
    public string DisplayName;
    /// <summary>Comma-separated old class names, so levels written before a rename still load.</summary>
    public string FormerNames;
}

/// <summary>
/// A plain data type (struct or class, not a RatObject) whose [Property] members are saved and edited as one value,
/// like Unreal's USTRUCT. Must be declared partial.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RatStructAttribute : Attribute { }

[Flags]
public enum PropertyFlags
{
    None = 0,
    Transient = 1,
    Replicated = 2,
    SaveGame = 4,
    Hidden = 8,
    ReadOnly = 16,
}

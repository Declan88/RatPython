using System.Text.Json;

namespace Rat.Objects;

/// <summary>Property-level saving, loading and copying, driven entirely by generated class metadata.</summary>
public static class ObjectSerializer
{
    /// <summary>
    /// Writes <c>"Name": value</c> pairs for every saved property of <paramref name="obj"/> whose value differs from
    /// <paramref name="defaults"/> (normally the class default object; null writes everything). The caller has
    /// already started the enclosing JSON object.
    /// </summary>
    public static void WriteProperties(Utf8JsonWriter w, RatObject obj, RatObject defaults, WriteContext ctx = null)
    {
        ctx ??= WriteContext.Default;
        if (defaults != null && defaults.Class != obj.Class)
            throw new ArgumentException($"defaults are a {defaults.Class.Name}, object is a {obj.Class.Name}");
        foreach (var p in obj.Class.Properties)
        {
            if (!p.IsSaved || (defaults != null && p.Identical(obj, defaults))) continue;
            w.WritePropertyName(p.Name);
            p.WriteValue(w, obj, ctx);
        }
    }

    /// <summary>True if any saved property differs from <paramref name="defaults"/> (always true when it is null).</summary>
    public static bool HasChanges(RatObject obj, RatObject defaults)
    {
        if (defaults == null) return true;
        foreach (var p in obj.Class.Properties)
            if (p.IsSaved && !p.Identical(obj, defaults)) return true;
        return false;
    }

    /// <summary>Writes the changed properties as a JSON object (<c>{}</c> when nothing differs).</summary>
    public static void WritePropertiesObject(Utf8JsonWriter w, RatObject obj, RatObject defaults, WriteContext ctx = null)
    {
        w.WriteStartObject();
        WriteProperties(w, obj, defaults, ctx);
        w.WriteEndObject();
    }

    /// <summary>
    /// Reads property values from a JSON object into <paramref name="obj"/>. Unknown names and bad values are
    /// reported as warnings and skipped, so a level from an older or newer build still loads.
    /// </summary>
    public static void ReadProperties(JsonElement props, RatObject obj, ReadContext ctx = null)
    {
        ctx ??= ReadContext.Default;
        if (props.ValueKind != JsonValueKind.Object) return;
        foreach (var jp in props.EnumerateObject())
        {
            var p = obj.Class.FindProperty(jp.Name);
            if (p == null)
            {
                ctx.Warn($"{obj.Class.Name} '{obj.Name}': unknown property '{jp.Name}' ignored");
                continue;
            }
            try
            {
                p.ReadValue(jp.Value, obj, ctx);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or OverflowException or KeyNotFoundException)
            {
                ctx.Warn($"{obj.Class.Name} '{obj.Name}'.{p.Name}: {ex.Message}");
            }
        }
    }

    /// <summary>Deep-copies every property (saved or not) between two objects of the same class.</summary>
    public static void CopyProperties(RatObject from, RatObject to)
    {
        if (from.Class != to.Class)
            throw new ArgumentException($"cannot copy a {from.Class.Name} into a {to.Class.Name}");
        foreach (var p in from.Class.Properties) p.Copy(from, to);
    }

    /// <summary>Serializes the saved properties to a standalone JSON string (copy/paste, undo snapshots, debugging).</summary>
    public static string ToJson(RatObject obj, bool onlyChanged = true, bool indented = false)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented }))
            WritePropertiesObject(w, obj, onlyChanged ? obj.Class.Default : null);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static void FromJson(string json, RatObject obj, ReadContext ctx = null)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        ReadProperties(doc.RootElement, obj, ctx);
    }
}

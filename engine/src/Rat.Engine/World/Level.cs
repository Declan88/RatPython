using System.Text;
using System.Text.Json;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>A set of actors loaded from one .ratlevel file (Unreal's ULevel). Its WorldSettings is one of them.</summary>
public partial class Level : RatObject
{
    public readonly List<Actor> Actors = new();
    public WorldSettings WorldSettings { get; internal set; }
    public World OwningWorld { get; internal set; }
    /// <summary>Virtual path of the .ratlevel this came from (null for new levels).</summary>
    public string AssetPath { get; internal set; }
}

/// <summary>
/// Reads and writes .ratlevel files: JSON listing actors by class with only the properties that differ from the
/// class defaults.
/// <code>
/// { "format": 1, "actors": [
///   { "class": "PlayerStart", "name": "PlayerStart_2", "id": "…",
///     "props": { "PlayerStartTag": "red" },
///     "components": { "Capsule": { "RelativeLocation": [3, 0.9, -4] } },
///     "addedComponents": [ { "class": "BoxComponent", "name": "Trigger", "attachTo": "Capsule", "props": { … } } ] } ] }
/// </code>
/// Loading is tolerant: unknown classes, components and properties are skipped with warnings.
/// </summary>
public static class LevelSerializer
{
    public const int Format = 1;

    static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // ---------------------------------------------------------------- save

    public static string SaveToString(Level level, bool indented = true)
    {
        using var stream = new MemoryStream();
        Save(level, stream, indented);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static void SaveToFile(Level level, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        string tmp = path + ".tmp";
        using (var f = File.Create(tmp)) Save(level, f, true);
        File.Move(tmp, path, overwrite: true);                 // never leave a half-written level behind
    }

    public static void Save(Level level, Stream stream, bool indented = true)
    {
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented });
        var ctx = WriteContext.Default;
        w.WriteStartObject();
        w.WriteNumber("format", Format);
        w.WriteStartArray("actors");
        foreach (var actor in level.Actors)
        {
            if (actor.IsTransient || actor.IsPendingKill) continue;
            WriteActor(w, actor, ctx);
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    static void WriteActor(Utf8JsonWriter w, Actor actor, WriteContext ctx)
    {
        var cdo = (Actor)actor.Class.Default;
        w.WriteStartObject();
        w.WriteString("class", actor.Class.Name);
        w.WriteString("name", actor.Name);
        w.WriteString("id", actor.Id.ToString("N"));

        if (ObjectSerializer.HasChanges(actor, cdo))
        {
            w.WritePropertyName("props");
            ObjectSerializer.WritePropertiesObject(w, actor, cdo, ctx);
        }

        bool wroteComponents = false;
        foreach (var c in actor.Components)
        {
            if (c.CreationMethod != ComponentCreationMethod.Native) continue;
            var defaults = DefaultFor(c, cdo);
            if (!ObjectSerializer.HasChanges(c, defaults)) continue;
            if (!wroteComponents)
            {
                w.WriteStartObject("components");
                wroteComponents = true;
            }
            w.WritePropertyName(c.Name);
            ObjectSerializer.WritePropertiesObject(w, c, defaults, ctx);
        }
        if (wroteComponents) w.WriteEndObject();

        var added = actor.Components.Where(c => c.CreationMethod == ComponentCreationMethod.Instance).ToList();
        if (added.Count > 0)
        {
            w.WriteStartArray("addedComponents");
            foreach (var c in added)
            {
                w.WriteStartObject();
                w.WriteString("class", c.Class.Name);
                w.WriteString("name", c.Name);
                if (c is SceneComponent { AttachParent: { } parent } sc && parent.Owner == actor)
                {
                    w.WriteString("attachTo", parent.Name);
                    if (sc.AttachSocketName != null) w.WriteString("socket", sc.AttachSocketName);
                }
                var defaults = c.Class.Default;
                if (ObjectSerializer.HasChanges(c, defaults))
                {
                    w.WritePropertyName("props");
                    ObjectSerializer.WritePropertiesObject(w, c, defaults, ctx);
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    /// <summary>The defaults a native component is compared with: the same component on the class default actor.</summary>
    static RatObject DefaultFor(ActorComponent c, Actor cdo)
    {
        var match = cdo?.FindComponent(c.Name);
        return match != null && match.Class == c.Class ? match : c.Class.Default;
    }

    // ---------------------------------------------------------------- load

    /// <summary>Creates the level's actors in <paramref name="world"/>: all objects first, then properties (so actor
    /// references resolve), then registration and construction.</summary>
    public static List<Actor> LoadInto(World world, string json, string source = null)
    {
        var level = world.PersistentLevel;
        var ctx = new ReadContext { Source = source ?? "level", Resolve = world.FindActor };
        using var doc = JsonDocument.Parse(json, ReadOptions);
        var root = doc.RootElement;

        if (root.TryGetProperty("format", out var fmt) && fmt.GetInt32() > Format)
            ctx.Warn($"written by a newer build (format {fmt.GetInt32()}, this build reads {Format}); loading what it can");

        var loaded = new List<(Actor actor, JsonElement e)>();
        if (root.TryGetProperty("actors", out var actors))
        {
            // Phase 1: create every actor (constructors make their default components) with its saved id.
            foreach (var e in actors.EnumerateArray())
            {
                string className = e.TryGetProperty("class", out var cn) ? cn.GetString() : null;
                var cls = className == null ? null : RatClasses.Find(className);
                if (cls == null || cls.IsAbstract || !cls.IsChildOf(Actor.StaticClass))
                {
                    ctx.Warn(cls == null ? $"unknown actor class '{className}' skipped" : $"'{className}' cannot be placed (abstract or not an actor)");
                    continue;
                }
                var actor = (Actor)cls.Create();
                actor.Name = world.MakeUniqueActorName(e.TryGetProperty("name", out var n) ? n.GetString() : cls.Name);
                if (e.TryGetProperty("id", out var id) && Guid.TryParse(id.GetString(), out var guid))
                {
                    if (world.FindActor(guid) != null) ctx.Warn($"duplicate actor id {guid:N} ({actor.Name}); given a new one");
                    else actor.Id = guid;
                }
                actor.IsTransient = false;
                actor.EnsureRootComponent();
                world.AddToLevel(actor);
                loaded.Add((actor, e));
            }

            // Phase 2: properties, components, attachments.
            foreach (var (actor, e) in loaded)
            {
                if (e.TryGetProperty("props", out var props)) ObjectSerializer.ReadProperties(props, actor, ctx);

                if (e.TryGetProperty("components", out var comps))
                {
                    foreach (var cp in comps.EnumerateObject())
                    {
                        var c = actor.FindComponent(cp.Name);
                        if (c == null) ctx.Warn($"{actor.Name}: no component '{cp.Name}' (removed from {actor.Class.Name}?)");
                        else ObjectSerializer.ReadProperties(cp.Value, c, ctx);
                    }
                }

                if (e.TryGetProperty("addedComponents", out var added))
                    ReadAddedComponents(actor, added, ctx);

                actor.PostLoad();
                foreach (var c in actor.Components) c.PostLoad();
                if (actor is WorldSettings ws && level.WorldSettings == null) level.WorldSettings = ws;
            }
        }

        // Phase 3: register, construct, initialize.
        foreach (var (actor, _) in loaded)
            if (!actor.IsPendingKill) world.InitializeActor(actor);
        return loaded.Select(l => l.actor).Where(a => !a.IsPendingKill).ToList();
    }

    // ---------------------------------------------------------------- single actors (editor: undo, copy and paste)

    /// <summary>One actor as a JSON object in the level format (an undo snapshot, or the clipboard).</summary>
    public static string ActorToJson(Actor actor)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream)) WriteActor(w, actor, WriteContext.Default);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Spawns actors written by <see cref="ActorToJson"/> into <paramref name="world"/> (each keeps its id
    /// unless the world already has it: a paste gets new ones).</summary>
    public static List<Actor> SpawnFromJson(World world, IEnumerable<string> actorJson) =>
        LoadInto(world, "{\"actors\":[" + string.Join(",", actorJson) + "]}", "editor");

    /// <summary>Puts <paramref name="actor"/> back to a snapshot from <see cref="ActorToJson"/>, in place (other
    /// actors' references to it stay good): saved properties and native components go back to their defaults, the
    /// snapshot's values are read over them, and construction runs again.</summary>
    public static void ApplyJson(Actor actor, string json)
    {
        var ctx = new ReadContext { Source = "editor", Resolve = actor.World != null ? actor.World.FindActor : null };
        using var doc = JsonDocument.Parse(json, ReadOptions);
        var e = doc.RootElement;
        var cdo = (Actor)actor.Class.Default;
        ResetSaved(cdo, actor);
        if (e.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n) actor.Name = n;
        if (e.TryGetProperty("props", out var props)) ObjectSerializer.ReadProperties(props, actor, ctx);
        e.TryGetProperty("components", out var comps);
        foreach (var c in actor.Components.ToArray())
        {
            if (c.CreationMethod != ComponentCreationMethod.Native) continue;
            ResetSaved(DefaultFor(c, cdo), c);
            if (comps.ValueKind == JsonValueKind.Object && comps.TryGetProperty(c.Name, out var cp)) ObjectSerializer.ReadProperties(cp, c, ctx);
            c.PostEditChange(null);
        }
        actor.PostEditChange(null);
    }

    static void ResetSaved(RatObject defaults, RatObject obj)
    {
        if (defaults == null || defaults.Class != obj.Class) return;
        foreach (var p in obj.Class.Properties)
            if (p.IsSaved && !p.Identical(obj, defaults)) p.Copy(defaults, obj);
    }

    static void ReadAddedComponents(Actor actor, JsonElement added, ReadContext ctx)
    {
        var pending = new List<(ActorComponent c, string attachTo, string socket)>();
        foreach (var ce in added.EnumerateArray())
        {
            string className = ce.TryGetProperty("class", out var cn) ? cn.GetString() : null;
            var cls = className == null ? null : RatClasses.Find(className);
            if (cls == null || cls.IsAbstract || !cls.IsChildOf(ActorComponent.StaticClass))
            {
                ctx.Warn($"{actor.Name}: unknown component class '{className}' skipped");
                continue;
            }
            var c = (ActorComponent)cls.Create();
            actor.AddComponentInternal(c, ce.TryGetProperty("name", out var n) ? n.GetString() : null, ComponentCreationMethod.Instance);
            if (ce.TryGetProperty("props", out var props)) ObjectSerializer.ReadProperties(props, c, ctx);
            pending.Add((c, ce.TryGetProperty("attachTo", out var at) ? at.GetString() : null,
                ce.TryGetProperty("socket", out var so) ? so.GetString() : null));
        }
        // Attach after all exist: a component may be attached to one listed after it.
        foreach (var (c, attachTo, socket) in pending)
        {
            if (c is not SceneComponent sc || sc == actor.RootComponent) continue;
            var parent = attachTo == null ? actor.RootComponent : actor.FindComponent(attachTo) as SceneComponent;
            if (parent == null)
            {
                ctx.Warn($"{actor.Name}.{c.Name}: attach parent '{attachTo}' not found; attached to the root");
                parent = actor.RootComponent;
            }
            sc.SetupAttachment(parent, socket);
        }
    }
}

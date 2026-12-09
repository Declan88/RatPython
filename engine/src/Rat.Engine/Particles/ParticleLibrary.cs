using System.Numerics;
using System.Text.Json;
using Rat.Core;
using StbImageSharp;

namespace Rat.Particles;

/// <summary>
/// A particle material: its image (premultiplied by alpha, until the renderer uploads it), whether it adds light or
/// blends over, and its sprite sheet: the frame rectangles (left, top, right, bottom in 0..1 from the image's top left)
/// and, per sequence, its first frame and frame count.
/// </summary>
public sealed class ParticleMaterial
{
    public string Name;
    /// <summary>The image file it came from (null: the soft round fallback sprite).</summary>
    public string Image;
    public bool Additive;
    public Vector4[] Rects = [new(0, 0, 1, 1)];
    public int[] SequenceStart = [0], SequenceCount = [1];
    /// <summary>Premultiplied RGBA, top row first; released once the renderer has its texture.</summary>
    public byte[] Pixels;
    public int Width, Height;
    /// <summary>The renderer's own data (its texture and where the rects went).</summary>
    public object RenderData;

    public override string ToString() => Name;
}

/// <summary>
/// Every particle system definition a game has loaded, and how their materials resolve to images (particle_system.py's
/// ParticleManager loading half). Shared by every world: definitions and materials are read once. Images are searched
/// for in <see cref="TextureFolders"/> by the material's name, an alias set for it, or its file name alone; a sheet
/// comes from a <c>.sheet.json</c> (the table Source keeps in the .vtf) or a <c>.sheet</c> grid ("columns rows
/// [frames per sequence]") beside the image.
/// </summary>
public sealed class ParticleLibrary
{
    public static ParticleLibrary Shared { get; } = new();

    static readonly string[] ImageExtensions = [".png", ".tga", ".jpg", ".jpeg", ".bmp"];

    public readonly ParticleModules Modules = new();
    public readonly Dictionary<string, ParticleSystemDef> Definitions = new();
    /// <summary>Folders searched for images, first match wins (a loaded .pcf's own folder goes first).</summary>
    public readonly List<string> TextureFolders = ["particles", "particles/particleimgs", "textures"];
    /// <summary>Material key → image name for materials whose .vmt isn't around to say.</summary>
    public readonly Dictionary<string, string> MaterialAliases = new();
    /// <summary>Material key → factor on its sprites' radii (smoke authored too big for this game).</summary>
    public readonly Dictionary<string, float> RadiusScales = new();
    /// <summary>Material key → factor on its particles' lifetimes.</summary>
    public readonly Dictionary<string, float> LifetimeScales = new();
    /// <summary>Drops sheet frames: (material key, mean 0..255 rgb of the frame) → keep it?</summary>
    public Func<string, Vector3, bool> FrameFilter;

    readonly Dictionary<string, ParticleMaterial> _materials = new();
    readonly HashSet<string> _warned = new();
    readonly HashSet<string> _loadedFiles = new();
    ParticleMaterial _fallback;

    /// <summary>A material path as the alias and scale tables key it: lower case, forward slashes, no .vmt.</summary>
    public static string MaterialKey(string name)
    {
        var key = (name ?? "").Replace('\\', '/').ToLowerInvariant();
        return key.EndsWith(".vmt") ? key[..^4] : key;
    }

    public float RadiusScaleFor(string material) => RadiusScales.GetValueOrDefault(MaterialKey(material), 1f);
    public float LifetimeScaleFor(string material) => LifetimeScales.GetValueOrDefault(MaterialKey(material), 1f);

    public void SetAliases(IEnumerable<KeyValuePair<string, string>> aliases)
    {
        foreach (var (k, v) in aliases) MaterialAliases[MaterialKey(k)] = v;
    }

    public void WarnUnsupported(string name)
    {
        lock (_warned)
            if (_warned.Add(name)) Log.Warn($"[Particles] '{name}' isn't supported yet - skipped");
    }

    /// <summary>
    /// Reads a .pcf and registers its systems (only the named ones, when given: their children come along either
    /// way); returns their names. Loading a file again does nothing.
    /// </summary>
    public IReadOnlyList<string> Load(string path, IEnumerable<string> only = null)
    {
        var key = Vfs.Normalize(path) + (only == null ? "" : "|" + string.Join(",", only));
        if (!_loadedFiles.Add(key)) return [];
        var systems = PcfReader.Load(path);
        var wanted = only?.ToHashSet();
        var names = new List<string>();
        foreach (var (name, def) in systems)
        {
            if (wanted != null && !wanted.Contains(name)) continue;
            Definitions[name] = def;
            names.Add(name);
        }
        var folder = Path.GetDirectoryName(Vfs.Normalize(path))?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(folder) && !TextureFolders.Contains(folder)) TextureFolders.Insert(0, folder);
        return names;
    }

    public ParticleSystemDef Find(string name) => name != null ? Definitions.GetValueOrDefault(name) : null;

    /// <summary>Adds Movement Lock to Control Point to the named systems (wherever they sit, children included), for a
    /// part the source effect leaves free (a muzzle flash's shock ring) that should ride the muzzle like the rest.</summary>
    public void LockToControlPoint(params string[] systemNames)
    {
        var seen = new HashSet<ParticleSystemDef>();
        void Visit(ParticleSystemDef d)
        {
            if (!seen.Add(d)) return;
            if (systemNames.Contains(d.Name) && !d.Operators.Any(f => f.Name == "Movement Lock to Control Point"))
                d.Operators.Add(new ParticleFunction("Movement Lock to Control Point", ("control_point_number", (object)0)));
            foreach (var (child, _) in d.Children) Visit(child);
        }
        foreach (var d in Definitions.Values) Visit(d);
    }

    // ---------------------------------------------------------------- materials

    /// <summary>The material by name (from a definition's "material"), read on first use.</summary>
    public ParticleMaterial Material(string name)
    {
        name ??= "";
        lock (_materials)
        {
            if (_materials.TryGetValue(name, out var m)) return m;
            m = LoadMaterial(name);
            _materials[name] = m;
            return m;
        }
    }

    /// <summary>Every loaded system's material (children's included), read now if they weren't.</summary>
    public IReadOnlyCollection<ParticleMaterial> AllMaterials()
    {
        var seen = new HashSet<ParticleSystemDef>();
        var found = new HashSet<ParticleMaterial>();
        void Visit(ParticleSystemDef d)
        {
            if (!seen.Add(d)) return;
            if (Material(d.Material) is { } m) found.Add(m);
            foreach (var (c, _) in d.Children) Visit(c);
        }
        foreach (var d in Definitions.Values) Visit(d);
        return found;
    }

    /// <summary>The names a material's image may go by: an alias set for it, then its own.</summary>
    List<string> TextureNames(string material)
    {
        var stem = MaterialKey(material);
        var names = new List<string>();
        if (MaterialAliases.TryGetValue(stem, out var alias)) names.Add(alias.Replace('\\', '/'));
        names.Add(stem);
        return names;
    }

    string FindFile(IEnumerable<string> names, IEnumerable<string> extensions)
    {
        foreach (var name in names)
        {
            var file = Path.GetFileName(name);
            foreach (var folder in TextureFolders)
                foreach (var candidate in new[] { $"{folder}/{name}", $"{folder}/{file}" })
                    foreach (var ext in extensions)
                        if (Vfs.Exists(candidate + ext)) return candidate + ext;
        }
        return null;
    }

    ParticleMaterial LoadMaterial(string name)
    {
        string image = name.Length > 0 ? FindFile(TextureNames(name), ImageExtensions) : null;
        if (image == null)
        {
            if (name.Length > 0 && _warned.Add(name)) Log.Warn($"[Particles] no image found for material '{name}' - using a soft round sprite");
            return Fallback(name);
        }
        ImageResult decoded;
        try
        {
            decoded = ImageResult.FromMemory(Vfs.ReadAllBytes(image), ColorComponents.RedGreenBlueAlpha);
        }
        catch (Exception e)
        {
            Log.Warn($"[Particles] couldn't load {image}: {e.Message}");
            return Fallback(name);
        }
        var m = new ParticleMaterial { Name = name, Image = image, Width = decoded.Width, Height = decoded.Height };
        var pixels = decoded.Data;

        // A material named additive is; otherwise an image with real transparency blends (smoke) and a fully opaque
        // one adds (glows).
        if (name.Contains("additive", StringComparison.OrdinalIgnoreCase)) m.Additive = true;
        else
        {
            byte min = 255;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] < min) min = pixels[i];
            m.Additive = min == 255;
        }

        var imageStem = image[..^Path.GetExtension(image).Length];
        var names = TextureNames(name);
        names.Add(imageStem);
        if (ReadSheetTable(FindFile(names, [".sheet.json"])) is { } table) SetLayout(m, table);
        else if (ReadGrid(imageStem + ".sheet") is { } grid && grid.Columns * grid.Rows > 1) SetLayout(m, GridLayout(grid.Columns, grid.Rows, grid.PerSequence));
        if (m.Rects.Length > 1 && FrameFilter != null) FilterFrames(m, pixels, MaterialKey(name));

        for (int i = 0; i < pixels.Length; i += 4)
        {
            int a = pixels[i + 3];
            pixels[i] = (byte)(pixels[i] * a / 255);
            pixels[i + 1] = (byte)(pixels[i + 1] * a / 255);
            pixels[i + 2] = (byte)(pixels[i + 2] * a / 255);
        }
        m.Pixels = pixels;
        return m;
    }

    /// <summary>A soft round sprite, white in colour and alpha alike (additive sprites read the colour).</summary>
    ParticleMaterial Fallback(string name)
    {
        if (_fallback == null)
        {
            const int size = 64;
            var data = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = x / (size - 1f) * 2 - 1, v = y / (size - 1f) * 2 - 1;
                    float a = MathF.Pow(Math.Clamp(1f - MathF.Sqrt(u * u + v * v), 0f, 1f), 1.5f);
                    byte b = (byte)(a * 255);
                    int i = (y * size + x) * 4;
                    data[i] = data[i + 1] = data[i + 2] = data[i + 3] = b;
                }
            _fallback = new ParticleMaterial { Name = "(fallback)", Additive = true, Pixels = data, Width = size, Height = size };
        }
        // The same texture under the asked-for name, so the renderer uploads it once.
        return name.Length == 0 ? _fallback : new ParticleMaterial
        {
            Name = name, Additive = true, Pixels = _fallback.Pixels, Width = _fallback.Width, Height = _fallback.Height,
        };
    }

    // ---------------------------------------------------------------- sheets

    /// <summary>Per sequence, its frames' rectangles: [[[seconds, [l, t, r, b]], ...], ...].</summary>
    static List<List<Vector4>> ReadSheetTable(string path)
    {
        if (path == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(Vfs.ReadAllBytes(path));
            var sequences = new List<List<Vector4>>();
            foreach (var seq in doc.RootElement.EnumerateArray())
            {
                var frames = new List<Vector4>();
                foreach (var frame in seq.EnumerateArray())
                {
                    var r = frame[1];
                    frames.Add(new Vector4(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle()));
                }
                sequences.Add(frames);
            }
            return sequences;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IndexOutOfRangeException or FormatException)
        {
            Log.Warn($"[Particles] couldn't read {path}: {e.Message}");
            return null;
        }
    }

    static (int Columns, int Rows, int PerSequence)? ReadGrid(string path)
    {
        if (!Vfs.Exists(path)) return null;
        var parts = Vfs.ReadAllText(path).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && int.TryParse(parts[0], out int c) && int.TryParse(parts[1], out int r))
            return (c, r, parts.Length > 2 && int.TryParse(parts[2], out int s) ? s : 1);
        Log.Warn($"[Particles] couldn't read {path} (expected: columns rows [frames per sequence])");
        return null;
    }

    static List<List<Vector4>> GridLayout(int columns, int rows, int perSequence)
    {
        perSequence = Math.Max(1, perSequence);
        var all = new List<Vector4>();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
                all.Add(new Vector4(c / (float)columns, r / (float)rows, (c + 1) / (float)columns, (r + 1) / (float)rows));
        var sequences = new List<List<Vector4>>();
        for (int s = 0; s + perSequence <= all.Count; s += perSequence) sequences.Add(all.GetRange(s, perSequence));
        return sequences;
    }

    static void SetLayout(ParticleMaterial m, List<List<Vector4>> sequences)
    {
        var rects = new List<Vector4>();
        var start = new int[sequences.Count];
        var count = new int[sequences.Count];
        for (int s = 0; s < sequences.Count; s++)
        {
            var frames = sequences[s].Count > 0 ? sequences[s] : [new Vector4(0, 0, 1, 1)];   // a hole in the numbering
            start[s] = rects.Count;
            count[s] = frames.Count;
            rects.AddRange(frames);
        }
        if (rects.Count == 0) return;
        m.Rects = rects.ToArray();
        m.SequenceStart = start;
        m.SequenceCount = count;
    }

    /// <summary>Drops the frames <see cref="FrameFilter"/> rejects (a sequence left with none keeps its first).</summary>
    void FilterFrames(ParticleMaterial m, byte[] pixels, string key)
    {
        var sequences = new List<List<Vector4>>();
        for (int s = 0; s < m.SequenceStart.Length; s++)
        {
            var kept = new List<Vector4>();
            for (int f = 0; f < m.SequenceCount[s]; f++)
            {
                var r = m.Rects[m.SequenceStart[s] + f];
                if (FrameFilter(key, MeanColor(pixels, m.Width, m.Height, r))) kept.Add(r);
            }
            if (kept.Count == 0) kept.Add(m.Rects[m.SequenceStart[s]]);
            sequences.Add(kept);
        }
        SetLayout(m, sequences);
    }

    static Vector3 MeanColor(byte[] pixels, int width, int height, Vector4 rect)
    {
        int x0 = (int)(rect.X * width), y0 = (int)(rect.Y * height);
        int x1 = Math.Max((int)(rect.Z * width), x0 + 1), y1 = Math.Max((int)(rect.W * height), y0 + 1);
        x1 = Math.Min(x1, width);
        y1 = Math.Min(y1, height);
        double r = 0, g = 0, b = 0;
        long n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * width + x) * 4;
                r += pixels[i]; g += pixels[i + 1]; b += pixels[i + 2];
                n++;
            }
        return n == 0 ? Vector3.Zero : new Vector3((float)(r / n), (float)(g / n), (float)(b / n));
    }
}

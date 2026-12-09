using System.Numerics;
using Rat.Assets;
using Rat.Core;
using Rat.Objects;

namespace Rat.Building;

public enum ModelAxis
{
    /// <summary>The model's +X runs along the path.</summary>
    X,
    /// <summary>The model's forward (-Z) runs along the path.</summary>
    Forward,
}

/// <summary>
/// A model repeated along a path: lamp posts, bollards, kerb stones, pipes, cables, track. Each copy is either
/// placed upright at its spot (<see cref="Bend"/> off) or bent to follow the path (on: pieces join up round curves).
/// The copies fill the path exactly, so the spacing stretches a little to fit.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Along path")]
public partial class AlongPathActor : BuilderActor
{
    [Property(Category = "Path")] public List<PathPoint> Points = [new(0, 0), new(6, 0)];
    [Property(Category = "Path")] public bool Closed;
    /// <summary>The .glb to repeat (its materials come with it).</summary>
    [Property(Category = "Model")] public string Model = "";
    [Property(Category = "Model")] public ModelAxis Axis = ModelAxis.X;
    /// <summary>Metres between copies (0: the model's own length, so pieces touch).</summary>
    [Property(Category = "Model", Min = 0)] public float Spacing;
    [Property(Category = "Model")] public bool Bend = true;
    [Property(Category = "Model", Min = 0.01)] public float Scale = 1f;
    /// <summary>Moves the copies to the left of the path (negative: right) and up.</summary>
    [Property(Category = "Model")] public Vector2 Offset;

    static readonly Dictionary<string, List<(string material, MeshData mesh)>> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A model's meshes merged per material (read once).</summary>
    public static List<(string material, MeshData mesh)> LoadModel(string path)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var parts)) return parts;
            parts = new();
            try
            {
                var model = GltfLoader.Load(path, new GltfLoadOptions { MergeByMaterial = true, LoadAnimations = false, LoadTextures = false });
                foreach (var p in model.Parts.Where(p => !p.Skinned && p.Mesh?.Positions?.Length > 0))
                    parts.Add((string.IsNullOrEmpty(p.Material?.Name) ? "" : $"{path}#{p.Material.Name}", p.Mesh));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or FormatException)
            {
                Log.Warn($"[Build] model '{path}': {e.Message}");
            }
            return Cache[path] = parts;
        }
    }

    /// <summary>Forgets models read (after one changed on disk).</summary>
    public static void ReloadModels()
    {
        lock (Cache) Cache.Clear();
    }

    /// <summary>A model point in path terms: (along, up, to the right).</summary>
    Vector3 Frame(Vector3 p) => (Axis == ModelAxis.X ? new Vector3(p.X, p.Y, p.Z) : new Vector3(-p.Z, p.Y, p.X)) * Scale;

    protected override void Build(MeshBuilder mesh)
    {
        if (string.IsNullOrEmpty(Model) || !Vfs.Exists(Model)) return;
        var parts = LoadModel(Model);
        if (parts.Count == 0) return;
        var path = PathMath.Flatten(Points, Closed && (Points.Count > 2 || Points.Count == 2 && Points.Any(p => p.Bend != 0)));
        if (path.Count < 2 || path.Length < 1e-3f) return;

        // The model's extent along the path.
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var (_, m) in parts)
            foreach (var p in m.Positions)
            {
                float a = Frame(p).X;
                lo = MathF.Min(lo, a);
                hi = MathF.Max(hi, a);
            }
        float length = MathF.Max(1e-3f, hi - lo);
        float spacing = Spacing > 1e-3f ? Spacing : length;
        int count = Math.Max(1, (int)MathF.Round(path.Length / spacing));
        float step = path.Length / count;
        // Bent pieces stretch to fill their step exactly; upright ones keep their size.
        float stretch = Bend && Spacing <= 1e-3f ? step / length : 1f;

        var unitLeft = PathMath.Offset(path.Points, path.Closed, 1f);
        for (int i = 0; i < count; i++)
        {
            float start = i * step, mid = start + step * 0.5f;
            var centre = PathMath.Sample(path, mid, out var midDir);
            foreach (var (material, m) in parts)
                mesh.AddMesh(material, m, p =>
                {
                    var f = Frame(p);
                    float along = (f.X - (lo + hi) * 0.5f) * stretch;
                    Vector2 at, dir, right;
                    if (Bend)
                    {
                        // Past the ends of an open path the pieces carry straight on.
                        at = PathMath.SampleWithLeft(path, unitLeft, mid + along, out dir, out var left);
                        right = -left;
                        along = 0;
                    }
                    else
                    {
                        at = centre;
                        dir = midDir;
                        right = -PathMath.Left(dir);
                    }
                    var flat = at + dir * along + right * f.Z - right * Offset.X;
                    return new Vector3(flat.X, f.Y + Offset.Y, flat.Y);
                });
        }
    }
}

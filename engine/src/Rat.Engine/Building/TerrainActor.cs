using System.Numerics;
using Rat.Core;
using Rat.Objects;

namespace Rat.Building;

/// <summary>Height grids on disk (.ratheight): "RATH", width and depth in points (int32), then the heights row by
/// row from -Z to +Z, each row -X to +X (float32, little-endian). Written by the editor's sculpting tools.</summary>
public static class TerrainHeights
{
    public static void Save(string path, int width, int depth, float[] heights)
    {
        if (heights.Length != width * depth) throw new ArgumentException("heights don't match the size");
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RATH"u8);
        w.Write(width);
        w.Write(depth);
        foreach (float h in heights) w.Write(h);
    }

    public static (int width, int depth, float[] heights) Load(string vfsPath)
    {
        var bytes = Vfs.ReadAllBytes(vfsPath);
        if (bytes.Length < 12 || bytes[0] != 'R' || bytes[1] != 'A' || bytes[2] != 'T' || bytes[3] != 'H') throw new InvalidDataException("not a .ratheight file");
        int width = BitConverter.ToInt32(bytes, 4), depth = BitConverter.ToInt32(bytes, 8);
        if (width < 2 || depth < 2 || bytes.Length < 12 + width * depth * 4) throw new InvalidDataException("bad size");
        var h = new float[width * depth];
        Buffer.BlockCopy(bytes, 12, h, 0, h.Length * 4);
        return (width, depth, h);
    }
}

/// <summary>
/// Ground: a grid of heights over a rectangle centred on the actor, drawn and culled in chunks. The heights come from
/// a height file (sculpted in the editor), plus optional rolling hills made from noise (quick ground, or detail on
/// top of a file). Smooth-shaded; the texture tiles in metres.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Terrain")]
public partial class TerrainActor : BuilderActor
{
    [Property(Category = "Terrain")] public Vector2 Size = new(64, 64);
    /// <summary>Grid cells along X (along Z in proportion, so cells are square).</summary>
    [Property(Category = "Terrain", Min = 2, Max = 1024)] public int Resolution = 64;
    /// <summary>A .ratheight file (empty: flat, plus any noise). Stretched to fit the size.</summary>
    [Property(Category = "Terrain")] public string HeightFile = "";
    [Property(Category = "Noise", Min = 0)] public float NoiseHeight;
    /// <summary>Metres across one hill, roughly.</summary>
    [Property(Category = "Noise", Min = 0.5)] public float NoiseScale = 20f;
    [Property(Category = "Noise")] public int Seed = 1;
    /// <summary>Grid cells per drawn piece, each side.</summary>
    [Property(Category = "Terrain", Min = 4, Max = 256)] public int ChunkCells = 32;
    [Property(Category = "Materials")] public string Material = "";

    float[] _heights = [];
    int _cx, _cz;

    public int CellsX => Math.Max(2, Resolution);
    public int CellsZ => Math.Max(2, (int)MathF.Round(Resolution * MathF.Max(0.01f, Size.Y) / MathF.Max(0.01f, Size.X)));

    /// <summary>The ground height at a point (actor space, X/Z), from the last build; 0 outside.</summary>
    public float HeightAt(Vector2 p)
    {
        if (_heights.Length == 0) return 0f;
        float fx = (p.X + Size.X * 0.5f) / Size.X * _cx, fz = (p.Y + Size.Y * 0.5f) / Size.Y * _cz;
        if (fx < 0 || fz < 0 || fx > _cx || fz > _cz) return 0f;
        int x = Math.Min((int)fx, _cx - 1), z = Math.Min((int)fz, _cz - 1);
        float tx = fx - x, tz = fz - z;
        float H(int i, int j) => _heights[j * (_cx + 1) + i];
        // The same split as the drawn triangles (corner 0,0 to 1,1).
        return tx >= tz
            ? H(x, z) + (H(x + 1, z) - H(x, z)) * tx + (H(x + 1, z + 1) - H(x + 1, z)) * tz
            : H(x, z) + (H(x, z + 1) - H(x, z)) * tz + (H(x + 1, z + 1) - H(x, z + 1)) * tx;
    }

    float[] Heights(int cx, int cz)
    {
        var h = new float[(cx + 1) * (cz + 1)];
        if (!string.IsNullOrEmpty(HeightFile))
        {
            try
            {
                var (w, d, src) = TerrainHeights.Load(HeightFile);
                for (int j = 0; j <= cz; j++)
                    for (int i = 0; i <= cx; i++)
                    {
                        float sx = (float)i / cx * (w - 1), sz = (float)j / cz * (d - 1);
                        int x0 = Math.Min((int)sx, w - 2), z0 = Math.Min((int)sz, d - 2);
                        float tx = sx - x0, tz = sz - z0;
                        float a = src[z0 * w + x0], b = src[z0 * w + x0 + 1], c = src[(z0 + 1) * w + x0], e = src[(z0 + 1) * w + x0 + 1];
                        h[j * (cx + 1) + i] = (a + (b - a) * tx) * (1 - tz) + (c + (e - c) * tx) * tz;
                    }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or FileNotFoundException)
            {
                Log.Warn($"{this}: height file '{HeightFile}': {e.Message}");
            }
        }
        if (NoiseHeight > 0)
            for (int j = 0; j <= cz; j++)
                for (int i = 0; i <= cx; i++)
                {
                    float x = -Size.X * 0.5f + Size.X * i / cx, z = -Size.Y * 0.5f + Size.Y * j / cz;
                    h[j * (cx + 1) + i] += NoiseHeight * Fbm(x / NoiseScale, z / NoiseScale, Seed);
                }
        return h;
    }

    protected override void Build(MeshBuilder mesh)
    {
        _cx = CellsX;
        _cz = CellsZ;
        _heights = Heights(_cx, _cz);
        float dx = Size.X / _cx, dz = Size.Y / _cz;
        Vector3 P(int i, int j) => new(-Size.X * 0.5f + i * dx, _heights[j * (_cx + 1) + i], -Size.Y * 0.5f + j * dz);
        Vector3 N(int i, int j)
        {
            float hl = _heights[j * (_cx + 1) + Math.Max(0, i - 1)], hr = _heights[j * (_cx + 1) + Math.Min(_cx, i + 1)];
            float hd = _heights[Math.Max(0, j - 1) * (_cx + 1) + i], hu = _heights[Math.Min(_cz, j + 1) * (_cx + 1) + i];
            float sx = (i > 0 && i < _cx ? 2 : 1) * dx, sz = (j > 0 && j < _cz ? 2 : 1) * dz;
            return Vector3.Normalize(new Vector3(-(hr - hl) / sx, 1f, -(hu - hd) / sz));
        }
        int chunk = Math.Max(4, ChunkCells), chunksX = (_cx + chunk - 1) / chunk;
        for (int j = 0; j < _cz; j++)
            for (int i = 0; i < _cx; i++)
            {
                mesh.Piece = (j / chunk) * chunksX + i / chunk;
                var a = P(i, j);
                var b = P(i + 1, j);
                var c = P(i + 1, j + 1);
                var d = P(i, j + 1);
                mesh.Quad(Material, a, b, c, d, Vector3.UnitY, new(a.X, a.Z), new(b.X, b.Z), new(c.X, c.Z), new(d.X, d.Z),
                    [N(i, j), N(i + 1, j), N(i + 1, j + 1), N(i, j + 1)]);
            }
        mesh.Piece = 0;
    }

    // ---------------------------------------------------------------- noise

    static float Hash(int x, int z, int seed)
    {
        uint h = (uint)(x * 374761393 + z * 668265263 + seed * 144665);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xffffff) / (float)0xffffff;
    }

    static float ValueNoise(float x, float z, int seed)
    {
        int x0 = (int)MathF.Floor(x), z0 = (int)MathF.Floor(z);
        float tx = x - x0, tz = z - z0;
        tx = tx * tx * (3 - 2 * tx);
        tz = tz * tz * (3 - 2 * tz);
        float a = Hash(x0, z0, seed), b = Hash(x0 + 1, z0, seed), c = Hash(x0, z0 + 1, seed), d = Hash(x0 + 1, z0 + 1, seed);
        return (a + (b - a) * tx) * (1 - tz) + (c + (d - c) * tx) * tz;
    }

    /// <summary>Rolling noise in 0..1: four octaves.</summary>
    static float Fbm(float x, float z, int seed)
    {
        float sum = 0, amp = 0.5f, norm = 0;
        for (int o = 0; o < 4; o++)
        {
            sum += ValueNoise(x, z, seed + o * 31) * amp;
            norm += amp;
            x *= 2;
            z *= 2;
            amp *= 0.5f;
        }
        return sum / norm;
    }
}

/// <summary>A water surface over an outline at the actor's height: give it a water material (a .ratmat with panned
/// normals, see <see cref="BuilderMaterials"/>). Not solid.</summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Water")]
public partial class WaterActor : BuilderActor
{
    [Property(Category = "Water")] public List<PathPoint> Outline = [new(-10, -10), new(10, -10), new(10, 10), new(-10, 10)];
    [Property(Category = "Materials")] public string Material = "";

    public WaterActor()
    {
        Collision = false;
    }

    protected override void Build(MeshBuilder mesh)
    {
        var outline = PathMath.Flatten(Outline, true).Points;
        if (outline.Count >= 3) mesh.HorizontalPolygon(Material, outline, null, 0f, true);
    }
}

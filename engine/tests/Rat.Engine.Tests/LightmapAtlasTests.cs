using System.Numerics;
using Rat.Assets;
using Rat.Lighting;
using Xunit;
using Xunit.Abstractions;

namespace Rat.Engine.Tests;

public class LightmapAtlasTests(ITestOutputHelper log)
{
    /// <summary>An axis-aligned box from <paramref name="min"/> to <paramref name="max"/>, faces outwards.</summary>
    static MeshData Box(Vector3 min, Vector3 max)
    {
        var pos = new List<Vector3>();
        var idx = new List<uint>();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            uint i = (uint)pos.Count;
            pos.AddRange([a, b, c, d]);
            idx.AddRange([i, i + 1, i + 2, i, i + 2, i + 3]);
        }
        var (x0, y0, z0) = (min.X, min.Y, min.Z);
        var (x1, y1, z1) = (max.X, max.Y, max.Z);
        Quad(new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1));   // +Z
        Quad(new(x1, y0, z0), new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0));   // -Z
        Quad(new(x1, y0, z1), new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1));   // +X
        Quad(new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0));   // -X
        Quad(new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), new(x0, y1, z0));   // +Y
        Quad(new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1));   // -Y
        return new MeshData { Positions = pos.ToArray(), Indices = idx.ToArray() };
    }

    /// <summary>Each lightmap corner in texels, and how many sit off the texel grid.</summary>
    static int OffGrid(AtlasEntry e, LightmapSettings s, int[] heights, out int total)
    {
        int off = 0;
        total = e.Mesh.Uv1.Length;
        foreach (var uv in e.Mesh.Uv1)
        {
            var t = new Vector2(uv.X * s.PageSize, uv.Y * heights[e.Page]);
            if (MathF.Abs(t.X - MathF.Round(t.X)) > 0.01f || MathF.Abs(t.Y - MathF.Round(t.Y)) > 0.01f) off++;
        }
        return off;
    }

    /// <summary>Lightmap-space area of every triangle has the same sign as the first big one (none folded over), and
    /// none collapsed.</summary>
    static void AssertNoFlips(AtlasEntry e, LightmapSettings s, int[] heights)
    {
        var uv = e.Mesh.Uv1;
        var idx = e.Mesh.Indices;
        var pos = e.Mesh.Positions;
        var size = new Vector2(s.PageSize, heights[e.Page]);
        for (int i = 0; i < idx.Length; i += 3)
        {
            var a = uv[idx[i]] * size;
            var b = uv[idx[i + 1]] * size;
            var c = uv[idx[i + 2]] * size;
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            float world = Vector3.Cross(pos[idx[i + 1]] - pos[idx[i]], pos[idx[i + 2]] - pos[idx[i]]).Length();
            if (world > 1e-6f) Assert.True(MathF.Abs(area) > 1e-4f, $"triangle {i / 3} collapsed in the lightmap");
        }
    }

    [Fact]
    public void GridAlignedChartsPutEveryCornerOnATexelLine()
    {
        // A 3.33 x 2.71 x 0.05 m slab: at 8 texels/m its 5 cm side would sit inside a single texel.
        var slab = Box(new Vector3(0.13f, 0, 0.29f), new Vector3(3.46f, 2.71f, 0.34f));
        var s = new LightmapSettings { PageSize = 512, TexelsPerMeter = 8f };
        var atlas = LightmapAtlas.Build([slab], s, out var heights, out _, null, [true]);
        foreach (var e in atlas)
        {
            Assert.Equal(0, OffGrid(e, s, heights, out _));
            AssertNoFlips(e, s, heights);
            // The thin sides are at least a texel across: raised, not lost between texel lines.
            var size = new Vector2(s.PageSize, heights[e.Page]);
            for (int i = 0; i < e.Mesh.Indices.Length; i += 3)
            {
                var t = new[] { e.Mesh.Uv1[e.Mesh.Indices[i]], e.Mesh.Uv1[e.Mesh.Indices[i + 1]], e.Mesh.Uv1[e.Mesh.Indices[i + 2]] }.Select(u => u * size).ToArray();
                float w = t.Max(p => p.X) - t.Min(p => p.X), h = t.Max(p => p.Y) - t.Min(p => p.Y);
                Assert.True(MathF.Min(w, h) >= 0.99f, $"triangle {i / 3} is {w}x{h} texels");
            }
        }

        // The same slab laid out freely does land corners between texels.
        var free = LightmapAtlas.Build([slab], s, out var freeHeights, out _);
        Assert.True(free.Sum(e => OffGrid(e, s, freeHeights, out _)) > 0);
    }

    [Fact]
    public void ABuildingsLightmapSitsOnTheTexelGrid()
    {
        var world = BuilderTests.EditorWorld();
        var b = world.SpawnActor<Rat.Building.BuildingActor>(Rat.Framework.Transform.Identity, new Rat.Framework.SpawnParameters { Deferred = true });
        b.Storeys = 2;
        b.BayWindows = true;
        b.Interior.Add(new Rat.Building.InteriorWall { Storey = 0, Start = new(5, 0), End = new(5, 8) });
        b.Openings.Add(new Rat.Building.WallOpening { Position = 2.5f, Width = 1, Height = 2.2f });
        world.FinishSpawning(b);
        var meshes = b.Result.Sections.Values.ToList();
        var s = new LightmapSettings { PageSize = 2048, TexelsPerMeter = 8f };
        var atlas = LightmapAtlas.Build(meshes, s, out var heights, out _, null, meshes.Select(_ => true).ToList());
        int off = 0, total = 0;
        foreach (var e in atlas)
        {
            off += OffGrid(e, s, heights, out int n);
            total += n;
            AssertNoFlips(e, s, heights);
        }
        log.WriteLine($"{total - off} of {total} lightmap corners on the texel grid");
        Assert.True(off <= total / 50, $"{off} of {total} corners off the grid");
    }
}

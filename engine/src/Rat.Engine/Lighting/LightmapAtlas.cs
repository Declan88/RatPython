using System.Numerics;
using Rat.Assets;
using Rat.Core;

namespace Rat.Lighting;

public sealed class LightmapSettings
{
    /// <summary>Target density; lowered automatically if the atlas would need more than <see cref="MaxPages"/>.</summary>
    public float TexelsPerMeter = 8f;
    public int PageSize = 4096;
    public int MaxPages = 4;
    /// <summary>Empty texels around each chart (dilation fills them so bilinear filtering never reads black).</summary>
    public int Padding = 2;
    /// <summary>Neighbouring triangles join one chart while their normals stay within this of the chart's first one.</summary>
    public float ChartAngleDegrees = 35f;
    /// <summary>Charts never get smaller than this many texels across (tiny pieces would otherwise cover no texel).</summary>
    public int MinChartTexels = 3;
    /// <summary>Grid-aligned charts (buildings): how far a chart's density may be raised so every corner gets a texel
    /// line of its own; past it, lines too close together are pushed a texel apart instead.</summary>
    public float MaxAlignRaise = 4f;
    public int SunShadowResolution = 8192;
    public int PointShadowResolution = 512;
    public int DilateIterations = 4;
    /// <summary>0: direct light only, the sky added evenly at runtime (the quick preview). More: a full bake, with
    /// light bounced between surfaces that many times and the sky's light shadowed by what's in the way.</summary>
    public int Bounces;
    /// <summary>Rays per texel for each bounce of a full bake (lowered on big levels to keep the bake in time).</summary>
    public int RaysPerTexel = 96;

    /// <summary>The full bake's settings: three bounces and sky light.</summary>
    public static LightmapSettings Full(float texelsPerMeter) => new() { TexelsPerMeter = texelsPerMeter, Bounces = 3 };
}

/// <summary>Where one mesh landed in the atlas: the mesh rebuilt with a lightmap UV channel, and its page.</summary>
public sealed class AtlasEntry
{
    public int Source;      // index of the input mesh this piece came from
    public MeshData Mesh;
    public int Page;
}

/// <summary>Generates lightmap UVs for a set of world-space meshes and packs every chart of all of them into a few
/// shared atlas pages (the C# take on lightmap_uv_generator.py: planar charts, flattened, shelf-packed).</summary>
public static class LightmapAtlas
{
    private sealed class Chart
    {
        public int Mesh;
        public List<int> Tris = new();        // triangle start offsets into the mesh's index array
        public Vector2[] Corners;             // 2D coordinates (metres) per corner, 3 per tri, chart-local
        public Vector2 Size;                  // metres
        public float Scale = 1f;              // texels per metre actually used
        public float DensityScale = 1f;
        public int W, H;                      // texels including padding
        public int Page, X, Y;
        // Grid-aligned charts (buildings): every corner on a texel line, so no texel is split between surfaces.
        public bool Aligned;
        public float[] Xs, Ys;                // distinct corner coordinates (metres), ascending from 0
        public int[] Xi, Yi;                  // each corner's index into Xs / Ys
        public float MinGap = float.MaxValue; // the smallest gap between neighbouring coordinates
        public Vector2[] Texels;              // corners in texels as last packed (null: laid out by Scale)
    }

    /// <param name="densityScale">Optional per-mesh multiplier on the texel density (large dull surfaces need far less).</param>
    /// <param name="gridAligned">Optional per mesh: lay its charts out on the texel grid (buildings: flat faces with
    /// straight sides), each corner on a texel line, raising a chart's density where lines would share a texel.</param>
    public static List<AtlasEntry> Build(IReadOnlyList<MeshData> meshes, LightmapSettings s, out int[] pageHeights, out float density,
        IReadOnlyList<float> densityScale = null, IReadOnlyList<bool> gridAligned = null)
    {
        var charts = new List<Chart>();
        for (int m = 0; m < meshes.Count; m++) BuildCharts(meshes[m], m, s, charts, densityScale?[m] ?? 1f, gridAligned?[m] ?? false);

        density = s.TexelsPerMeter;
        int pages, lastHeight;
        while (true)
        {
            pages = Pack(charts, s, density, out lastHeight);
            if (pages <= s.MaxPages || density < 0.5f) break;
            density *= 0.85f;
        }
        // Pages are PageSize square except the last, which is cut to the rows actually used.
        pageHeights = new int[pages];
        for (int p = 0; p < pages; p++) pageHeights[p] = s.PageSize;
        pageHeights[^1] = Math.Min(s.PageSize, (lastHeight + 63) / 64 * 64);
        long texels = pageHeights.Sum(h => (long)h * s.PageSize);
        if (Environment.GetEnvironmentVariable("RAT_LM_STATS") != null)
        {
            long used = charts.Sum(c => (long)c.W * c.H);
            long inner = charts.Sum(c => (long)(c.W - 2 * s.Padding) * (c.H - 2 * s.Padding));
            int tiny = charts.Count(c => c.W - 2 * s.Padding <= s.MinChartTexels && c.H - 2 * s.Padding <= s.MinChartTexels);
            Log.Info($"[Lightmap] chart texels {used} ({used * 100 / texels}% of pages), inside padding {inner}, tiny charts {tiny}");
            foreach (var g in charts.GroupBy(c => c.Mesh).Select(g => (mesh: g.Key, area: g.Sum(c => (long)c.W * c.H), n: g.Count())).OrderByDescending(x => x.area).Take(int.Parse(Environment.GetEnvironmentVariable("RAT_LM_STATS"))))
                Log.Info($"[Lightmap]   mesh {g.mesh}: {g.area} texels in {g.n} charts, tris {meshes[g.mesh].Indices.Length / 3}, bounds {meshes[g.mesh].Bounds().Min}..{meshes[g.mesh].Bounds().Max}");
        }
        int aligned = charts.Count(c => c.Texels != null), raised = 0;
        foreach (var c in charts) if (c.Texels != null && c.Scale > density * c.DensityScale * 1.001f) raised++;
        Log.Info($"[Lightmap] {charts.Count} charts from {meshes.Count} meshes -> {pages} page(s) {s.PageSize} wide " +
                 $"(last {pageHeights[^1]} tall) at {density:F1} texels/m, {texels * 5 / (1024 * 1024)} MB" +
                 (aligned > 0 ? $"; {aligned} on the texel grid, {raised} raised to fit it" : ""));

        var byMesh = new List<Chart>[meshes.Count];
        foreach (var c in charts) (byMesh[c.Mesh] ??= new()).Add(c);
        // A mesh whose charts landed on several pages becomes one piece per page.
        var result = new List<AtlasEntry>(meshes.Count);
        var heights = pageHeights;
        for (int m = 0; m < meshes.Count; m++)
            foreach (var group in (byMesh[m] ?? new()).GroupBy(c => c.Page))
                result.Add(new AtlasEntry { Source = m, Page = group.Key, Mesh = Rebuild(meshes[m], group.ToList(), s.PageSize, heights[group.Key], s.Padding) });
        return result;
    }

    // ------------------------------------------------------------------ charts

    private static void BuildCharts(MeshData mesh, int meshIndex, LightmapSettings s, List<Chart> charts, float densityScale, bool aligned)
    {
        var idx = mesh.Indices;
        var pos = mesh.Positions;
        int triCount = idx.Length / 3;
        if (triCount == 0) return;

        // Weld by position so UV/normal seams in the source don't split otherwise flat surfaces into many charts.
        var weld = new int[pos.Length];
        var lookup = new Dictionary<(int, int, int), int>(pos.Length);
        for (int i = 0; i < pos.Length; i++)
        {
            var k = ((int)MathF.Round(pos[i].X * 1000f), (int)MathF.Round(pos[i].Y * 1000f), (int)MathF.Round(pos[i].Z * 1000f));
            if (!lookup.TryGetValue(k, out int w)) lookup[k] = w = i;
            weld[i] = w;
        }

        var normals = new Vector3[triCount];
        for (int t = 0; t < triCount; t++)
        {
            var a = pos[idx[t * 3]];
            var n = Vector3.Cross(pos[idx[t * 3 + 1]] - a, pos[idx[t * 3 + 2]] - a);
            float len = n.Length();
            normals[t] = len > 1e-12f ? n / len : Vector3.Zero;
        }

        // Edge → triangles sharing it.
        var edges = new Dictionary<(int, int), List<int>>(triCount * 2);
        for (int t = 0; t < triCount; t++)
            for (int e = 0; e < 3; e++)
            {
                int a = weld[idx[t * 3 + e]], b = weld[idx[t * 3 + (e + 1) % 3]];
                var key = a < b ? (a, b) : (b, a);
                if (!edges.TryGetValue(key, out var list)) edges[key] = list = new List<int>(2);
                list.Add(t);
            }

        float cosLimit = MathF.Cos(MathUtil.Radians(s.ChartAngleDegrees));
        var assigned = new bool[triCount];
        var queue = new Queue<int>();
        for (int seed = 0; seed < triCount; seed++)
        {
            if (assigned[seed]) continue;
            var chart = new Chart { Mesh = meshIndex, DensityScale = densityScale, Aligned = aligned };
            var n0 = normals[seed];
            assigned[seed] = true;
            queue.Enqueue(seed);
            while (queue.Count > 0)
            {
                int t = queue.Dequeue();
                chart.Tris.Add(t * 3);
                if (n0 == Vector3.Zero) continue;   // degenerate seed: chart of one
                for (int e = 0; e < 3; e++)
                {
                    int a = weld[idx[t * 3 + e]], b = weld[idx[t * 3 + (e + 1) % 3]];
                    foreach (int nb in edges[a < b ? (a, b) : (b, a)])
                    {
                        if (assigned[nb] || normals[nb] == Vector3.Zero || Vector3.Dot(normals[nb], n0) < cosLimit) continue;
                        assigned[nb] = true;
                        queue.Enqueue(nb);
                    }
                }
            }
            Flatten(chart, mesh, n0);
            charts.Add(chart);
        }
    }

    private static void Flatten(Chart c, MeshData mesh, Vector3 normal)
    {
        if (normal == Vector3.Zero) normal = Vector3.UnitY;
        var u = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX));
        var v = Vector3.Cross(normal, u);
        c.Corners = new Vector2[c.Tris.Count * 3];
        int k = 0;
        foreach (int t in c.Tris)
            for (int j = 0; j < 3; j++)
            {
                var p = mesh.Positions[mesh.Indices[t + j]];
                c.Corners[k++] = new Vector2(Vector3.Dot(p, u), Vector3.Dot(p, v));
            }

        // Turn the chart so its longest edge lies along X: long thin charts (trims, beams) pack far tighter. A
        // grid-aligned one turns so most of its sides run along the axes instead (a wall's edges, not the diagonals
        // of its triangles), which lines them up with the texel grid.
        float best = 0f;
        Vector2 dir = Vector2.UnitX;
        if (c.Aligned) (dir, best) = (AxisDirection(c.Corners), 1f);
        else
            for (int i = 0; i < c.Corners.Length; i += 3)
                for (int j = 0; j < 3; j++)
                {
                    var d = c.Corners[i + (j + 1) % 3] - c.Corners[i + j];
                    float l = d.LengthSquared();
                    if (l > best) { best = l; dir = d; }
                }
        if (best > 0f)
        {
            dir = Vector2.Normalize(dir);
            for (int i = 0; i < c.Corners.Length; i++)
            {
                var p = c.Corners[i];
                c.Corners[i] = new Vector2(p.X * dir.X + p.Y * dir.Y, -p.X * dir.Y + p.Y * dir.X);
            }
        }
        var mn = new Vector2(float.MaxValue);
        var mx = new Vector2(float.MinValue);
        foreach (var p in c.Corners) { mn = Vector2.Min(mn, p); mx = Vector2.Max(mx, p); }
        for (int i = 0; i < c.Corners.Length; i++) c.Corners[i] -= mn;
        c.Size = mx - mn;
        // Keep it landscape (shelves are filled by height).
        if (c.Size.Y > c.Size.X)
        {
            for (int i = 0; i < c.Corners.Length; i++) c.Corners[i] = new Vector2(c.Corners[i].Y, c.Corners[i].X);
            c.Size = new Vector2(c.Size.Y, c.Size.X);
        }
        if (c.Aligned)
        {
            (c.Xs, c.Xi, float gx) = Lines(c.Corners, p => p.X);
            (c.Ys, c.Yi, float gy) = Lines(c.Corners, p => p.Y);
            c.MinGap = MathF.Min(gx, gy);
        }
    }

    /// <summary>The direction most of a chart's edge length runs along or across (edges folded into a quarter turn,
    /// each edge once however many triangles share it).</summary>
    private static Vector2 AxisDirection(Vector2[] corners)
    {
        var seen = new HashSet<(long, long, long, long)>();
        var weight = new float[900];   // tenths of a degree
        static long Q(float v) => (long)MathF.Round(v * 1000f);
        for (int i = 0; i + 2 < corners.Length; i += 3)
            for (int j = 0; j < 3; j++)
            {
                Vector2 a = corners[i + j], b = corners[i + (j + 1) % 3];
                var ka = (Q(a.X), Q(a.Y));
                var kb = (Q(b.X), Q(b.Y));
                if (!seen.Add(ka.CompareTo(kb) < 0 ? (ka.Item1, ka.Item2, kb.Item1, kb.Item2) : (kb.Item1, kb.Item2, ka.Item1, ka.Item2))) continue;
                var d = b - a;
                float len = d.Length();
                if (len < 1e-5f) continue;
                float deg = MathF.Atan2(d.Y, d.X) * 180f / MathF.PI;
                deg = ((deg % 90f) + 90f) % 90f;
                weight[(int)MathF.Round(deg * 10f) % 900] += len;
            }
        int bestBucket = 0;
        float bestWeight = -1f;
        for (int k = 0; k < 900; k++)
        {
            float w = weight[k] + 0.5f * (weight[(k + 1) % 900] + weight[(k + 899) % 900]);   // a hair either side counts too
            if (w > bestWeight) (bestWeight, bestBucket) = (w, k);
        }
        float angle = bestBucket / 10f * MathF.PI / 180f;
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    }

    /// <summary>A chart's distinct corner coordinates along one axis (within a few mm of each other counts as one),
    /// ascending; each corner's index into them; and the smallest gap between neighbours.</summary>
    private static (float[] Values, int[] Index, float MinGap) Lines(Vector2[] corners, Func<Vector2, float> axis)
    {
        const float together = 0.004f;
        var order = Enumerable.Range(0, corners.Length).OrderBy(i => axis(corners[i])).ToArray();
        var values = new List<float>();
        var index = new int[corners.Length];
        float start = 0f;
        foreach (int i in order)
        {
            float v = axis(corners[i]);
            if (values.Count == 0 || v - start > together)
            {
                values.Add(v);
                start = v;
            }
            index[i] = values.Count - 1;
        }
        float gap = float.MaxValue;
        for (int i = 1; i < values.Count; i++) gap = MathF.Min(gap, values[i] - values[i - 1]);
        return (values.ToArray(), index, gap);
    }

    // ------------------------------------------------------------------ packing

    /// <summary>Shelf packing, tallest first. Returns the page count.</summary>
    private static int Pack(List<Chart> charts, LightmapSettings s, float density, out int lastHeight)
    {
        int page = s.PageSize, pad = s.Padding;
        int maxInner = page - 2 * pad;
        foreach (var c in charts)
        {
            c.Scale = density * c.DensityScale;
            float big = MathF.Max(c.Size.X, c.Size.Y) * c.Scale;
            if (big > maxInner) c.Scale *= maxInner / big;   // huge surfaces get a lower density
            if (c.Aligned && AlignToGrid(c, s, maxInner, out int w, out int h))
            {
                c.W = w + 2 * pad;
                c.H = h + 2 * pad;
                continue;
            }
            c.Texels = null;
            c.W = Math.Max(s.MinChartTexels, (int)MathF.Ceiling(c.Size.X * c.Scale)) + 2 * pad;
            c.H = Math.Max(s.MinChartTexels, (int)MathF.Ceiling(c.Size.Y * c.Scale)) + 2 * pad;
        }
        charts.Sort((a, b) => b.H != a.H ? b.H.CompareTo(a.H) : b.W.CompareTo(a.W));
        int pages = 1, x = 0, y = 0, shelf = 0;
        foreach (var c in charts)
        {
            if (x + c.W > page) { y += shelf; x = 0; shelf = 0; }
            if (y + c.H > page) { pages++; x = 0; y = 0; shelf = 0; }
            c.Page = pages - 1;
            c.X = x;
            c.Y = y;
            x += c.W;
            shelf = Math.Max(shelf, c.H);
        }
        lastHeight = y + shelf;
        return pages;
    }

    /// <summary>Lays a grid-aligned chart out at its density (<see cref="Chart.Scale"/>, raised if need be): each of
    /// its distinct coordinates onto a whole texel line, the nearest one, never the same one as its neighbour, so
    /// every texel inside it lies wholly on one face and its sides run along texel edges. The density goes up (as
    /// far as <see cref="LightmapSettings.MaxAlignRaise"/>) until neighbouring lines are a texel apart; past that,
    /// lines are pushed a texel apart. False (laid out the usual way) if snapping would fold a triangle over or the
    /// chart wouldn't fit a page.</summary>
    private static bool AlignToGrid(Chart c, LightmapSettings s, int maxInner, out int w, out int h)
    {
        w = h = 0;
        float d = c.Scale, cap = c.Scale * MathF.Max(1f, s.MaxAlignRaise);
        float size = MathF.Max(c.Size.X, c.Size.Y);
        if (size > 1e-6f) cap = MathF.Min(cap, MathF.Max(d, (maxInner - 1) / size));
        if (c.MinGap < float.MaxValue && c.MinGap * d < 1f) d = MathF.Min(cap, 1.0001f / MathF.Max(c.MinGap, 1e-6f));
        var tx = Snap(c.Xs, d);
        var ty = Snap(c.Ys, d);
        w = Math.Max(1, tx[^1]);
        h = Math.Max(1, ty[^1]);
        if (w > maxInner || h > maxInner) return false;
        var texels = new Vector2[c.Corners.Length];
        for (int k = 0; k < texels.Length; k++) texels[k] = new Vector2(tx[c.Xi[k]], ty[c.Yi[k]]);
        // Snapping moves corners by up to half a texel: a sliver could turn over. Then the chart can't be aligned.
        for (int k = 0; k + 2 < texels.Length; k += 3)
        {
            float before = Cross(c.Corners[k + 1] - c.Corners[k], c.Corners[k + 2] - c.Corners[k]);
            float after = Cross(texels[k + 1] - texels[k], texels[k + 2] - texels[k]);
            if (MathF.Abs(before) * d * d > 0.05f && MathF.Sign(before) != MathF.Sign(after)) return false;
        }
        c.Texels = texels;
        c.Scale = d;
        return true;
    }

    /// <summary>Coordinates (ascending) onto whole texel lines at a density: the nearest line, but always past the last.</summary>
    private static int[] Snap(float[] values, float density)
    {
        var lines = new int[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            lines[i] = (int)MathF.Round(values[i] * density);
            if (i > 0 && lines[i] <= lines[i - 1]) lines[i] = lines[i - 1] + 1;
        }
        return lines;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    // ------------------------------------------------------------------ mesh rebuild

    private static MeshData Rebuild(MeshData mesh, List<Chart> charts, int pageWidth, int pageHeight, int pad)
    {
        // A vertex used by two charts needs two copies (different lightmap UVs).
        var remap = new Dictionary<(uint v, int chart), uint>();
        var source = new List<uint>();
        var uv1 = new List<Vector2>();
        var indices = new List<uint>(charts.Sum(c => c.Tris.Count) * 3);
        for (int ci = 0; ci < charts.Count; ci++)
        {
            var c = charts[ci];
            int k = 0;
            foreach (int t in c.Tris)
                for (int j = 0; j < 3; j++, k++)
                {
                    uint v = mesh.Indices[t + j];
                    if (!remap.TryGetValue((v, ci), out uint nv))
                    {
                        remap[(v, ci)] = nv = (uint)source.Count;
                        source.Add(v);
                        var p = (c.Texels != null ? c.Texels[k] : c.Corners[k] * c.Scale) + new Vector2(c.X + pad, c.Y + pad);
                        uv1.Add(new Vector2(p.X / pageWidth, p.Y / pageHeight));
                    }
                    indices.Add(nv);
                }
        }
        T[] Pick<T>(T[] src) => src == null ? null : source.Select(v => src[v]).ToArray();
        var rebuilt = new MeshData
        {
            Positions = Pick(mesh.Positions), Normals = Pick(mesh.Normals), Uvs = Pick(mesh.Uvs), Colors = Pick(mesh.Colors),
            Tangents = Pick(mesh.Tangents), Joints = Pick(mesh.Joints), Weights = Pick(mesh.Weights),
            MorphPositions = Pick(mesh.MorphPositions), MorphNormals = Pick(mesh.MorphNormals),
            Uv1 = uv1.ToArray(), Indices = indices.ToArray(),
        };
        return rebuilt;
    }
}

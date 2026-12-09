using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Rat.Assets;
using Rat.Core;
using Rat.Graphics;
using Rat.Rhi;
using SDL;

namespace Rat.Lighting;

/// <summary>
/// The full bake's indirect light, on the CPU over the GPU's direct light: every lightmap texel casts rays over its
/// hemisphere into a <see cref="RayScene"/> of the level. A ray that escapes brings the sky's light (so rooms and
/// overhangs are shaded by what's over them); one that hits a surface brings what that surface gives off, its colour
/// times the light on it. Repeating that passes light on from surface to surface, one bounce per round. The sum is
/// added to the direct light, and the shader then adds no ambient of its own for these surfaces.
///
/// Light units follow the lightmap's: a surface shows albedo x (lightmap value), so a texel's indirect value is the
/// cosine-weighted average of what its rays bring back.
/// </summary>
public static class LightmapGi
{
    struct Texel
    {
        public Vector3 P, N;
        public int Item, Page, X, Y;
    }

    /// <summary>What the bounced light needs from the main thread: each piece's colour (textures read back from the
    /// GPU) and the sky's light, as they are when the bake starts.</summary>
    public sealed class Prepared
    {
        internal Vector3[] Albedo;
        internal Func<Vector3, Vector3> Sky;
    }

    /// <summary>How far <see cref="Compute"/> has got: texels gathered over all bounces.</summary>
    public sealed class Progress
    {
        internal long Done, Total;
        public double Fraction => Interlocked.Read(ref Total) <= 0 ? 0 : Math.Min(1.0, Interlocked.Read(ref Done) / (double)Interlocked.Read(ref Total));
    }

    /// <summary>Adds bounced light and sky light into the direct-light pages (RGBA half floats, rgb light, a the
    /// sun's share, which stays as it is).</summary>
    public static void Add(IReadOnlyList<BakeItem> items, Half[][] pages, int width, int[] heights, RenderWorld world, LightmapSettings s)
    {
        var sw = Stopwatch.StartNew();
        var prepared = Prepare(items, world);
        LoadingPump.Run(() =>
        {
            Compute(items, pages, width, heights, prepared, s);
            return 0;
        });
        Log.Info($"[Lightmap] bounced light and sky in {sw.Elapsed.TotalSeconds:F2}s");
    }

    /// <summary>On the main thread (GPU readback): albedo per piece (its material's colour; textures averaged) and the sky.</summary>
    public static Prepared Prepare(IReadOnlyList<BakeItem> items, RenderWorld world)
    {
        var albedo = new Vector3[items.Count];
        for (int i = 0; i < items.Count; i++)
            if (items[i].Data != null) albedo[i] = AverageAlbedo(items[i].Material);
        return new Prepared { Albedo = albedo, Sky = SkyFunction(world) };
    }

    /// <summary>The rays, on any thread (touches no GPU): bounced light and sky added into <paramref name="pages"/>.
    /// Stops with <see cref="OperationCanceledException"/> when <paramref name="cancel"/> is set.</summary>
    public static void Compute(IReadOnlyList<BakeItem> items, Half[][] pages, int width, int[] heights, Prepared prepared, LightmapSettings s,
        Progress progress = null, CancellationToken cancel = default)
    {
        var albedo = prepared.Albedo;
        var sky = prepared.Sky;
        var clock = Stopwatch.StartNew();
        var scene = new RayScene();
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Data == null || it.Material.AlphaMode == AlphaModeKind.Blend) continue;   // glass lets light through
            if (it.Page < 0 && !it.CastShadow) continue;
            scene.Add(i, it.Data);
        }
        cancel.ThrowIfCancellationRequested();
        scene.Build();
        cancel.ThrowIfCancellationRequested();
        double buildSeconds = clock.Elapsed.TotalSeconds;

        // Every texel a receiver covers, with its point and normal.
        var maps = new int[pages.Length][];
        for (int p = 0; p < pages.Length; p++)
        {
            maps[p] = new int[width * heights[p]];
            Array.Fill(maps[p], -1);
        }
        var texels = new List<Texel>();
        for (int i = 0; i < items.Count; i++)
            if (items[i].Page >= 0 && items[i].Data is { Uv1: not null } d)
                Rasterise(i, items[i].Page, d, width, heights[items[i].Page], maps[items[i].Page], texels);
        var tx = texels.ToArray();
        int n = tx.Length;
        if (n == 0) return;

        var direct = new Vector3[n];
        for (int t = 0; t < n; t++)
        {
            var page = pages[tx[t].Page];
            int o = (tx[t].Y * width + tx[t].X) * 4;
            direct[t] = new Vector3((float)page[o], (float)page[o + 1], (float)page[o + 2]);
        }

        // Rays: as many as asked, fewer on big levels so a bake stays within a few hundred million rays; very big
        // ones gather on every other texel and fill the rest from their neighbours.
        int bounces = Math.Max(1, s.Bounces);
        int rays = (int)Math.Clamp(400_000_000L / ((long)n * bounces), 16, Math.Max(16, s.RaysPerTexel));
        int stride = n > 4_000_000 ? 2 : 1;
        var indirect = new Vector3[n];
        var next = new Vector3[n];
        var emit = new Vector3[n];
        var gathered = new bool[n];
        if (progress != null) Interlocked.Exchange(ref progress.Total, (long)n * bounces);
        // One core left for the main thread: the editor keeps drawing (and the camera moving) through a bake.
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1), CancellationToken = cancel };
        for (int b = 0; b < bounces; b++)
        {
            for (int t = 0; t < n; t++) emit[t] = albedo[tx[t].Item] * (direct[t] + indirect[t]);
            Parallel.For(0, n, options, t =>
            {
                ref var texel = ref tx[t];
                gathered[t] = stride == 1 || (texel.X % stride == 0 && texel.Y % stride == 0);
                if (gathered[t]) next[t] = Gather(texel, t, rays, scene, items, emit, maps, width, heights, sky);
                if (progress != null) Interlocked.Increment(ref progress.Done);
            });
            cancel.ThrowIfCancellationRequested();
            if (stride > 1) FillGaps(tx, next, gathered, maps, width, stride, (t) => Gather(tx[t], t, rays, scene, items, emit, maps, width, heights, sky));
            Smooth(tx, next, maps, width);
            (indirect, next) = (next, indirect);
        }

        for (int t = 0; t < n; t++)
        {
            var page = pages[tx[t].Page];
            int o = (tx[t].Y * width + tx[t].X) * 4;
            var c = direct[t] + indirect[t];
            page[o] = (Half)c.X;
            page[o + 1] = (Half)c.Y;
            page[o + 2] = (Half)c.Z;
        }
        Log.Info($"[Lightmap] {n} texels x {rays} rays x {bounces} bounces over {scene.TriangleCount} triangles (tree {buildSeconds:F2}s, total {clock.Elapsed.TotalSeconds:F2}s)");
    }

    // ---------------------------------------------------------------- texels

    /// <summary>Marks the texels a receiver's triangles cover in lightmap space (centres inside, or within about half a
    /// texel of an edge, so every texel the GPU coloured gets a value too).</summary>
    static void Rasterise(int item, int page, MeshData d, int w, int h, int[] map, List<Texel> texels)
    {
        var idx = d.Indices;
        var uv = d.Uv1;
        var pos = d.Positions;
        var nor = d.Normals;
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            uint ia = idx[i], ib = idx[i + 1], ic = idx[i + 2];
            var a = uv[ia] * new Vector2(w, h);
            var b = uv[ib] * new Vector2(w, h);
            var c = uv[ic] * new Vector2(w, h);
            var face = Vector3.Cross(pos[ib] - pos[ia], pos[ic] - pos[ia]);
            if (face.LengthSquared() < 1e-14f) continue;
            face = Vector3.Normalize(face);
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 1));
            int x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)) + 1));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 1));
            int y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + 1));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int m = y * w + x;
                    if (map[m] >= 0) continue;
                    var q = new Vector2(x + 0.5f, y + 0.5f);
                    var (ba, bb, bc, dist) = Closest(q, a, b, c);
                    if (dist > 0.75f) continue;
                    var p = pos[ia] * ba + pos[ib] * bb + pos[ic] * bc;
                    var nn = nor != null ? nor[ia] * ba + nor[ib] * bb + nor[ic] * bc : face;
                    if (nn.LengthSquared() < 1e-8f) nn = face;
                    map[m] = texels.Count;
                    texels.Add(new Texel { P = p, N = Vector3.Normalize(nn), Item = item, Page = page, X = x, Y = y });
                }
        }
    }

    /// <summary>The point of triangle abc nearest q, as barycentrics, and how far it is.</summary>
    static (float, float, float, float) Closest(Vector2 q, Vector2 a, Vector2 b, Vector2 c)
    {
        var v0 = b - a;
        var v1 = c - a;
        var v2 = q - a;
        float d00 = Vector2.Dot(v0, v0), d01 = Vector2.Dot(v0, v1), d11 = Vector2.Dot(v1, v1);
        float d20 = Vector2.Dot(v2, v0), d21 = Vector2.Dot(v2, v1);
        float den = d00 * d11 - d01 * d01;
        if (MathF.Abs(den) < 1e-12f) return (1, 0, 0, float.MaxValue);
        float v = (d11 * d20 - d01 * d21) / den;
        float u = (d00 * d21 - d01 * d20) / den;
        if (v >= 0 && u >= 0 && u + v <= 1) return (1 - u - v, v, u, 0f);
        // Outside: the nearest point on the three edges.
        (float, float, float, float) best = (1, 0, 0, float.MaxValue);
        void Edge(Vector2 p0, Vector2 p1, int i0, int i1)
        {
            var e = p1 - p0;
            float t = Math.Clamp(Vector2.Dot(q - p0, e) / MathF.Max(1e-12f, e.LengthSquared()), 0, 1);
            float dist = Vector2.Distance(q, p0 + e * t);
            if (dist >= best.Item4) return;
            var w = new float[3];
            w[i0] = 1 - t;
            w[i1] = t;
            best = (w[0], w[1], w[2], dist);
        }
        Edge(a, b, 0, 1);
        Edge(b, c, 1, 2);
        Edge(c, a, 2, 0);
        return best;
    }

    // ---------------------------------------------------------------- gathering

    static Vector3 Gather(in Texel texel, int t, int rays, RayScene scene, IReadOnlyList<BakeItem> items, Vector3[] emit, int[][] maps, int width, int[] heights, Func<Vector3, Vector3> sky)
    {
        var n = texel.N;
        // An orthonormal basis round the normal (Duff et al.).
        float sign = MathF.CopySign(1f, n.Z);
        float a = -1f / (sign + n.Z);
        float bb = n.X * n.Y * a;
        var tx = new Vector3(1f + sign * n.X * n.X * a, sign * bb, -sign * n.X);
        var ty = new Vector3(bb, sign + n.Y * n.Y * a, -n.Y);
        var origin = texel.P + n * 0.02f;
        // Hammersley points, shifted per texel (so neighbours' noise doesn't line up).
        uint hash = Hash((uint)t);
        float shiftU = (hash & 0xFFFF) / 65536f, shiftV = (hash >> 16) / 65536f;
        var sum = Vector3.Zero;
        int behind = 0;
        for (int r = 0; r < rays; r++)
        {
            float u1 = (r + 0.5f) / rays + shiftU;
            if (u1 >= 1f) u1 -= 1f;
            float u2 = RadicalInverse((uint)r) + shiftV;
            if (u2 >= 1f) u2 -= 1f;
            // Cosine-weighted over the hemisphere: the average of what comes back is the light on the texel.
            float rr = MathF.Sqrt(u1), phi = MathF.Tau * u2;
            var dir = tx * (rr * MathF.Cos(phi)) + ty * (rr * MathF.Sin(phi)) + n * MathF.Sqrt(MathF.Max(0f, 1f - u1));
            if (!scene.Trace(origin, dir, 0.001f, 1e5f, out var hit))
            {
                sum += sky(dir);
                continue;
            }
            var item = items[hit.Owner];
            if (!hit.Front && !item.Material.DoubleSided)
            {
                behind++;   // the inside of something: no light
                continue;
            }
            if (item.Page < 0 || item.Data?.Uv1 == null) continue;
            int at = Lookup(item, hit, maps[item.Page], width, heights[item.Page]);
            if (at >= 0) sum += emit[at];
        }
        // Mostly looking at backs of faces: the texel is buried in something (under a wall); leave it dark.
        if (behind > rays / 2) return Vector3.Zero;
        return sum / rays;
    }

    /// <summary>The texel under a hit point (or a covered neighbour, at a chart's edge).</summary>
    static int Lookup(BakeItem item, in RayHit hit, int[] map, int w, int h)
    {
        var d = item.Data;
        var uv = d.Uv1[d.Indices[hit.FirstIndex]] * (1 - hit.U - hit.V) + d.Uv1[d.Indices[hit.FirstIndex + 1]] * hit.U + d.Uv1[d.Indices[hit.FirstIndex + 2]] * hit.V;
        int x = Math.Clamp((int)(uv.X * w), 0, w - 1), y = Math.Clamp((int)(uv.Y * h), 0, h - 1);
        int m = map[y * w + x];
        if (m >= 0) return m;
        for (int r = 1; r <= 2; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                    if ((m = map[yy * w + xx]) >= 0) return m;
                }
        return -1;
    }

    static uint Hash(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352d;
        x ^= x >> 15; x *= 0x846ca68b;
        x ^= x >> 16;
        return x;
    }

    static float RadicalInverse(uint bits)
    {
        bits = (bits << 16) | (bits >> 16);
        bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
        bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
        bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
        bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
        return bits * 2.3283064365386963e-10f;
    }

    // ---------------------------------------------------------------- clean-up

    static bool Alike(in Texel a, in Texel b) =>
        Vector3.Dot(a.N, b.N) > 0.9f && MathF.Abs(Vector3.Dot(b.P - a.P, a.N)) < 0.08f && Vector3.DistanceSquared(a.P, b.P) < 0.6f * 0.6f;

    /// <summary>Texels skipped on a big level take the average of gathered neighbours on the same surface (or gather
    /// for themselves if there are none).</summary>
    static void FillGaps(Texel[] tx, Vector3[] values, bool[] gathered, int[][] maps, int width, int stride, Func<int, Vector3> gather)
    {
        Parallel.For(0, tx.Length, t =>
        {
            if (gathered[t]) return;
            ref var texel = ref tx[t];
            var map = maps[texel.Page];
            int h = map.Length / width;
            var sum = Vector3.Zero;
            int count = 0;
            for (int dy = -stride; dy <= stride; dy++)
                for (int dx = -stride; dx <= stride; dx++)
                {
                    int x = texel.X + dx, y = texel.Y + dy;
                    if (x < 0 || y < 0 || x >= width || y >= h) continue;
                    int m = map[y * width + x];
                    if (m < 0 || !gathered[m] || !Alike(texel, tx[m])) continue;
                    sum += values[m];
                    count++;
                }
            values[t] = count > 0 ? sum / count : gather(t);
        });
    }

    /// <summary>Takes the edge off the noise: each texel averaged with its neighbours on the same surface (5 x 5,
    /// weighted towards the middle). Shadows from bounced light are soft anyway.</summary>
    static void Smooth(Texel[] tx, Vector3[] values, int[][] maps, int width)
    {
        var copy = (Vector3[])values.Clone();
        Parallel.For(0, tx.Length, t =>
        {
            ref var texel = ref tx[t];
            var map = maps[texel.Page];
            int h = map.Length / width;
            var sum = Vector3.Zero;
            float weight = 0;
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int x = texel.X + dx, y = texel.Y + dy;
                    if (x < 0 || y < 0 || x >= width || y >= h) continue;
                    int m = map[y * width + x];
                    if (m < 0 || (m != t && !Alike(texel, tx[m]))) continue;
                    float wgt = MathF.Exp(-(dx * dx + dy * dy) / 4.5f);
                    sum += copy[m] * wgt;
                    weight += wgt;
                }
            values[t] = sum / weight;
        });
    }

    // ---------------------------------------------------------------- materials and sky

    static readonly ConditionalWeakTable<Texture2D, StrongBox<Vector3>> TextureAverages = new();

    /// <summary>A material's colour as bounced light sees it: its base colour times its texture's average (decoded
    /// as the shader does), kept below 0.9 so light always fades bounce by bounce.</summary>
    static Vector3 AverageAlbedo(Material m)
    {
        var c = new Vector3(m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z);
        if (m.Albedo is { Gpu: not null } tex) c *= TextureAverage(tex);
        return Vector3.Clamp(c, Vector3.Zero, new Vector3(0.9f));
    }

    static Vector3 TextureAverage(Texture2D tex)
    {
        if (TextureAverages.TryGetValue(tex, out var known)) return known.Value;
        var result = new Vector3(0.5f);
        var f = tex.Gpu.Format;
        bool bgra = f is SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_B8G8R8A8_UNORM or SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_B8G8R8A8_UNORM_SRGB;
        if (bgra || f is SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM or SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB)
        {
            try
            {
                var px = GpuDevice.Current.Download(tex.Gpu);
                int count = px.Length / 4;
                int step = Math.Max(1, count / 65536);
                double r = 0, g = 0, b = 0;
                int used = 0;
                for (int i = 0; i < count; i += step)
                {
                    double x = Math.Pow(px[i * 4] / 255.0, 2.2), y = Math.Pow(px[i * 4 + 1] / 255.0, 2.2), z = Math.Pow(px[i * 4 + 2] / 255.0, 2.2);
                    if (bgra) (x, z) = (z, x);
                    r += x; g += y; b += z;
                    used++;
                }
                if (used > 0) result = new Vector3((float)(r / used), (float)(g / used), (float)(b / used));
            }
            catch (Exception e) when (e is InvalidOperationException)
            {
                Log.Warn($"[Lightmap] couldn't read {tex.Name} for bounced light: {e.Message}");
            }
        }
        TextureAverages.AddOrUpdate(tex, new StrongBox<Vector3>(result));
        return result;
    }

    /// <summary>The sky's light from a direction, as the shader's ambient term gives it (the environment's
    /// spherical harmonics, or the sky/ground blend).</summary>
    static Func<Vector3, Vector3> SkyFunction(RenderWorld world)
    {
        float k = world.AmbientIntensity;
        if (world.UseEnvironmentSh && world.EnvironmentSh is { Length: >= 9 } sh)
        {
            var c = sh.Select(v => v * k).ToArray();
            float yaw = world.SkyYawDegrees * MathF.PI / 180f, cs = MathF.Cos(yaw), sn = MathF.Sin(yaw);
            return d =>
            {
                var n = new Vector3(cs * d.X + sn * d.Z, d.Y, -sn * d.X + cs * d.Z);
                var e = c[0] * 0.282095f
                    + c[1] * (0.488603f * n.Y) + c[2] * (0.488603f * n.Z) + c[3] * (0.488603f * n.X)
                    + c[4] * (1.092548f * n.X * n.Y) + c[5] * (1.092548f * n.Y * n.Z)
                    + c[6] * (0.315392f * (3f * n.Z * n.Z - 1f))
                    + c[7] * (1.092548f * n.X * n.Z) + c[8] * (0.546274f * (n.X * n.X - n.Y * n.Y));
                return Vector3.Max(e, Vector3.Zero);
            };
        }
        var skyColor = world.SkyColor * k;
        var ground = world.GroundColor * k;
        return d => Vector3.Lerp(ground, skyColor, d.Y * 0.5f + 0.5f);
    }
}

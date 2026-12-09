using System.Numerics;
using Rat.Objects;

namespace Rat.Building;

public enum OpeningShape { Rectangle, Arch, Round }

/// <summary>A door, window or gap in a wall: where along the wall its centre is, its size and shape, and optionally a
/// row of them.</summary>
[RatStruct]
public partial class WallOpening
{
    /// <summary>Metres along the wall from its first point to the (first) opening's centre.</summary>
    [Property] public float Position = 1f;
    /// <summary>Height of its bottom above the wall's base (0 for a door).</summary>
    [Property(Min = 0)] public float Bottom;
    [Property(Min = 0.05)] public float Width = 0.9f;
    /// <summary>Full height, including an arch's round top.</summary>
    [Property(Min = 0.05)] public float Height = 2.1f;
    [Property] public OpeningShape Shape;
    /// <summary>How many in a row (centre to centre <see cref="Spacing"/> apart).</summary>
    [Property(Min = 1)] public int Count = 1;
    [Property(Min = 0)] public float Spacing = 2f;
}

/// <summary>One opening's hole: across [U0, U1] along the wall, from <see cref="Bottom"/> up (wall-relative).</summary>
public readonly record struct WallCut(float U0, float U1, float Bottom, float Height, OpeningShape Shape)
{
    public float Center => (U0 + U1) * 0.5f;

    /// <summary>The hole's vertical extent at <paramref name="u"/> (false outside it).</summary>
    public bool HoleAt(float u, out float lo, out float hi)
    {
        lo = hi = 0;
        if (u < U0 - 1e-4f || u > U1 + 1e-4f) return false;
        float half = (U1 - U0) * 0.5f;
        float x = half > 1e-6f ? Math.Clamp((u - Center) / half, -1f, 1f) : 0f;
        float curve = MathF.Sqrt(MathF.Max(0f, 1f - x * x));
        switch (Shape)
        {
            case OpeningShape.Arch:
                float rise = MathF.Min(half, Height);
                lo = Bottom;
                hi = Bottom + Height - rise + rise * curve;
                break;
            case OpeningShape.Round:
                float ry = Height * 0.5f, cy = Bottom + ry;
                lo = cy - ry * curve;
                hi = cy + ry * curve;
                break;
            default:
                lo = Bottom;
                hi = Bottom + Height;
                break;
        }
        return true;
    }

    /// <summary>Extra places along the wall where a curved top or bottom needs a vertex.</summary>
    public IEnumerable<float> Samples()
    {
        if (Shape == OpeningShape.Rectangle) yield break;
        const int n = 12;
        float half = (U1 - U0) * 0.5f;
        for (int i = 1; i < n; i++) yield return Center - half * MathF.Cos(MathF.PI * i / n);
    }

    public static IEnumerable<WallCut> From(WallOpening o, float baseOffset = 0f)
    {
        for (int i = 0; i < Math.Max(1, o.Count); i++)
        {
            float c = o.Position + i * o.Spacing;
            yield return new WallCut(c - o.Width * 0.5f, c + o.Width * 0.5f, o.Bottom + baseOffset, o.Height, o.Shape);
        }
    }
}

/// <summary>Everything needed to build one wall run.</summary>
public sealed class WallSpec
{
    public FlatPath Path;
    public float Height = 3f, Thickness = 0.3f, Base;
    /// <summary>A top that changes along the wall: metres along it → its height there (null: <see cref="Height"/> all
    /// the way). It's straight between <see cref="UBreaks"/>, so put one wherever it bends.</summary>
    public Func<float, float> TopAt;
    /// <summary>Moves the wall this far to the left of its path (negative: right), e.g. a kerb inside a slab's edge.</summary>
    public float Offset;
    public string LeftMaterial = "", RightMaterial = "", TopMaterial = "";
    /// <summary>Insides of openings (null: <see cref="TopMaterial"/>).</summary>
    public string RevealMaterial;
    public bool TopFace = true, BottomFace, Caps = true;
    public readonly List<WallCut> Cuts = new();
    /// <summary>Extra splits along the wall and up it, so <see cref="FaceMaterial"/> can change material there
    /// (where a room's inside wall meets an outside wall, at each storey).</summary>
    public readonly List<float> UBreaks = new(), YBreaks = new();
    /// <summary>A face's material from where it is: (a point just in front of it, seen from above; the height of its
    /// middle; whether it's the left side) → material, or null for that side's own.</summary>
    public Func<Vector2, float, bool, string> FaceMaterial;
    /// <summary>Where a face's texture starts going up: (the height of its middle, whether it's the left side) →
    /// the height of its texture's bottom edge (null: the ground). Inside a building each storey's walls start at
    /// their own floor, so skirting boards painted into a texture sit on every floor.</summary>
    public Func<float, bool, float> TextureFloor;
}

/// <summary>
/// Builds wall runs: both faces, top, end caps and the insides of openings. Openings are cut without CSG: the wall is
/// cut into vertical strips at every opening edge (and along curved tops), and each strip keeps only its solid parts,
/// so curved walls, arches, round windows and stacked windows all come out of the same few lines.
/// </summary>
public static class WallGeometry
{
    const float Eps = 1e-4f;

    public static void Build(MeshBuilder mesh, WallSpec w)
    {
        var path = w.Path;
        if (path == null || path.Count < 2 || w.Height <= Eps) return;
        float half = w.Thickness * 0.5f;
        var left = PathMath.Offset(path.Points, path.Closed, w.Offset + half);
        var right = PathMath.Offset(path.Points, path.Closed, w.Offset - half);
        string reveal = w.RevealMaterial ?? w.TopMaterial;
        var cuts = w.Cuts.Where(c => c.U1 - c.U0 > Eps && c.Height > Eps).ToList();
        float Top(float u) => w.TopAt?.Invoke(u) ?? w.Height;

        // Per-point normals: smoothed inside arcs, otherwise each piece keeps its own.
        int segs = path.Segments;
        var segNormal = new Vector2[segs];
        for (int s = 0; s < segs; s++) segNormal[s] = PathMath.Left(PathMath.Dir(path.SegmentStart(s), path.SegmentEnd(s)));
        Vector2 NormalAt(int s, bool end)
        {
            int p = end ? (s + 1) % path.Count : s;
            if (!path.Smooth[p]) return segNormal[s];
            int other = end ? (s + 1) % segs : (s - 1 + segs) % segs;
            if (!path.Closed && (end ? s + 1 >= segs : s == 0)) return segNormal[s];
            var m = segNormal[s] + segNormal[other];
            return m.LengthSquared() > 1e-8f ? Vector2.Normalize(m) : segNormal[s];
        }

        for (int s = 0; s < segs; s++)
        {
            int e = (s + 1) % path.Count;
            float u0 = path.SegmentU0(s), u1 = path.SegmentU1(s), len = u1 - u0;
            if (len < Eps) continue;
            var dir = PathMath.Dir(path.SegmentStart(s), path.SegmentEnd(s));
            var nStart = NormalAt(s, false);
            var nEnd = NormalAt(s, true);
            // A point on a face across from u on the path. The faces of a straight piece run parallel to it, so it's
            // straight across (a doorway's sides square to the wall), not the same fraction along: at a mitred corner
            // one face is longer than the path and the other shorter. Its ends are the corners themselves, and in a
            // curve (smoothed points) the faces fan out with the normals, so there it's the fraction.
            bool straight = !path.Smooth[s] && !path.Smooth[e];
            float offL = w.Offset + half, offR = w.Offset - half;
            var pathStart = path.SegmentStart(s);
            Vector2 Across(float u, List<Vector2> side, float off)
            {
                if (u <= u0 + Eps) return side[s];
                if (u >= u1 - Eps) return side[e];
                if (!straight) return Vector2.Lerp(side[s], side[e], (u - u0) / len);
                var foot = pathStart + dir * (u - u0) + segNormal[s] * off;
                // Kept between the face's own ends (an opening right in an inside corner).
                float t = Vector2.Dot(foot - side[s], dir), end = Vector2.Dot(side[e] - side[s], dir);
                return side[s] + dir * Math.Clamp(t, 0f, MathF.Max(0f, end));
            }
            Vector2 L(float u) => Across(u, left, offL);
            Vector2 R(float u) => Across(u, right, offR);
            Vector2 N(float u) => Vector2.Normalize(Vector2.Lerp(nStart, nEnd, (u - u0) / len));

            // Where this piece is cut into strips.
            var breaks = new List<float> { u0, u1 };
            foreach (var c in cuts)
            {
                breaks.Add(c.U0);
                breaks.Add(c.U1);
                breaks.AddRange(c.Samples());
            }
            breaks.AddRange(w.UBreaks);
            breaks = breaks.Where(b => b >= u0 - Eps && b <= u1 + Eps).Select(b => Math.Clamp(b, u0, u1)).OrderBy(b => b).ToList();
            var strips = new List<float>();
            foreach (float b in breaks)
                if (strips.Count == 0 || b - strips[^1] > 1e-3f) strips.Add(b);
            if (strips[^1] < u1 - Eps) strips.Add(u1);

            for (int k = 0; k + 1 < strips.Count; k++)
            {
                float ua = strips[k], ub = strips[k + 1];
                float topA = Top(ua), topB = Top(ub);
                var holes = new List<(float loA, float hiA, float loB, float hiB, WallCut cut)>();
                foreach (var c in cuts)
                {
                    if (c.U0 > ua + Eps || c.U1 < ub - Eps) continue;
                    c.HoleAt(ua, out float la, out float ha);
                    c.HoleAt(ub, out float lb, out float hb);
                    holes.Add((Math.Clamp(la, 0f, topA), Math.Clamp(ha, 0f, topA), Math.Clamp(lb, 0f, topB), Math.Clamp(hb, 0f, topB), c));
                }
                holes.Sort((x, y) => (x.loA + x.loB).CompareTo(y.loA + y.loB));

                // The solid pieces between the holes.
                var solids = new List<(float loA, float hiA, float loB, float hiB)>();
                float curA = 0, curB = 0;
                foreach (var h in holes)
                {
                    if (h.loA - curA > Eps || h.loB - curB > Eps) solids.Add((curA, MathF.Max(curA, h.loA), curB, MathF.Max(curB, h.loB)));
                    curA = MathF.Max(curA, h.hiA);
                    curB = MathF.Max(curB, h.hiB);
                }
                if (topA - curA > Eps || topB - curB > Eps) solids.Add((curA, topA, curB, topB));
                solids = SplitAtHeights(solids, w.YBreaks.Select(y => y - w.Base));

                var la2 = L(ua); var lb2 = L(ub); var ra2 = R(ua); var rb2 = R(ub);
                var na = N(ua); var nb = N(ub);
                foreach (var (loA, hiA, loB, hiB) in solids)
                {
                    float yMid = w.Base + (loA + hiA + loB + hiB) * 0.25f;
                    var mid = (la2 + lb2) * 0.5f;
                    var nm = Vector2.Normalize(na + nb);
                    string lm = w.FaceMaterial?.Invoke(mid + nm * 0.05f, yMid, true) ?? w.LeftMaterial;
                    float v = w.Base - (w.TextureFloor?.Invoke(yMid, true) ?? 0f);
                    mesh.Quad(lm,
                        P(la2, loA), P(lb2, loB), P(lb2, hiB), P(la2, hiA), V3(nm),
                        new(ua, v + loA), new(ub, v + loB), new(ub, v + hiB), new(ua, v + hiA),
                        [V3(na), V3(nb), V3(nb), V3(na)]);
                    var rmid = (ra2 + rb2) * 0.5f;
                    string rm = w.FaceMaterial?.Invoke(rmid - nm * 0.05f, yMid, false) ?? w.RightMaterial;
                    v = w.Base - (w.TextureFloor?.Invoke(yMid, false) ?? 0f);
                    mesh.Quad(rm,
                        P(ra2, loA), P(rb2, loB), P(rb2, hiB), P(ra2, hiA), -V3(nm),
                        new(-ua, v + loA), new(-ub, v + loB), new(-ub, v + hiB), new(-ua, v + hiA),
                        [-V3(na), -V3(nb), -V3(nb), -V3(na)]);
                }

                // The insides of the holes: the top (lintel or arch) and the bottom (sill) of each.
                foreach (var h in holes)
                {
                    if (h.hiA < topA - Eps || h.hiB < topB - Eps)
                        mesh.Quad(reveal, P(la2, h.hiA), P(lb2, h.hiB), P(rb2, h.hiB), P(ra2, h.hiA), -Vector3.UnitY);
                    // The bottom: a window's sill, or a door's threshold (floors stop at the wall's faces, so without
                    // it there'd be a gap the wall's thickness wide under the door).
                    mesh.Quad(reveal, P(la2, h.loA), P(lb2, h.loB), P(rb2, h.loB), P(ra2, h.loA), Vector3.UnitY);
                }
                // A changing top is built strip by strip.
                if (w.TopFace && w.TopAt != null)
                    mesh.Quad(w.TopMaterial, P(la2, topA), P(lb2, topB), P(rb2, topB), P(ra2, topA), Vector3.UnitY);
            }

            // Jambs: the sides of each hole, where its edge falls in this piece.
            foreach (var c in cuts)
                foreach (var (u, into) in new[] { (c.U0, 1f), (c.U1, -1f) })
                {
                    bool inPiece = u >= u0 - Eps && (u < u1 - Eps || (!path.Closed && s == segs - 1 && u <= u1 + Eps));
                    if (!inPiece || !c.HoleAt(u, out float lo, out float hi)) continue;
                    float top = Top(Math.Clamp(u, u0, u1));
                    lo = Math.Clamp(lo, 0, top);
                    hi = Math.Clamp(hi, 0, top);
                    if (hi - lo < Eps) continue;
                    var l2 = L(Math.Clamp(u, u0, u1));
                    var r2 = R(Math.Clamp(u, u0, u1));
                    mesh.Quad(reveal, P(l2, lo), P(r2, lo), P(r2, hi), P(l2, hi), V3(dir * into));
                }

            if (w.TopFace && w.TopAt == null)
                mesh.Quad(w.TopMaterial, P(left[s], w.Height), P(left[e], w.Height), P(right[e], w.Height), P(right[s], w.Height), Vector3.UnitY);
            if (w.BottomFace)
                mesh.Quad(w.TopMaterial, P(left[s], 0), P(left[e], 0), P(right[e], 0), P(right[s], 0), -Vector3.UnitY);
        }

        if (w.Caps && !path.Closed)
        {
            var d0 = PathMath.Dir(path.Points[0], path.Points[1]);
            float t0 = Top(0f), t1 = Top(path.Length);
            mesh.Quad(w.TopMaterial, P(left[0], 0), P(right[0], 0), P(right[0], t0), P(left[0], t0), -V3(d0));
            int n = path.Count - 1;
            var d1 = PathMath.Dir(path.Points[n - 1], path.Points[n]);
            mesh.Quad(w.TopMaterial, P(left[n], 0), P(right[n], 0), P(right[n], t1), P(left[n], t1), V3(d1));
        }

        Vector3 P(Vector2 p, float y) => PathMath.To3(p, w.Base + y);
    }

    static Vector3 V3(Vector2 d) => new(d.X, 0, d.Y);

    /// <summary>Splits solid pieces at the given heights where the piece is straight-edged there (an arch's curved
    /// top is left whole).</summary>
    static List<(float, float, float, float)> SplitAtHeights(List<(float loA, float hiA, float loB, float hiB)> solids, IEnumerable<float> heights)
    {
        var hs = heights.OrderBy(h => h).ToList();
        if (hs.Count == 0) return solids;
        var result = new List<(float, float, float, float)>();
        foreach (var piece in solids)
        {
            var (loA, hiA, loB, hiB) = piece;
            foreach (float h in hs)
            {
                if (h > loA + Eps && h > loB + Eps && h < hiA - Eps && h < hiB - Eps)
                {
                    result.Add((loA, h, loB, h));
                    loA = loB = h;
                }
            }
            result.Add((loA, hiA, loB, hiB));
        }
        return result;
    }
}

using System.Numerics;
using Rat.Objects;

namespace Rat.Building;

/// <summary>
/// One point of a builder's path or outline, in the actor's local ground plane (X, Z), with the bend of the edge that
/// starts here: how far the middle of that edge bows out to its left (metres; negative bows right, 0 is straight).
/// A bent edge is a circular arc through both points.
/// </summary>
[RatStruct]
public partial struct PathPoint : IEquatable<PathPoint>
{
    [Property] public Vector2 Position;
    [Property] public float Bend;

    public PathPoint(float x, float z, float bend = 0f)
    {
        Position = new Vector2(x, z);
        Bend = bend;
    }

    public bool Equals(PathPoint other) => Position == other.Position && Bend == other.Bend;
    public override bool Equals(object obj) => obj is PathPoint p && Equals(p);
    public override int GetHashCode() => HashCode.Combine(Position, Bend);
}

/// <summary>A path with its arcs cut into short straight pieces.</summary>
public sealed class FlatPath
{
    public readonly List<Vector2> Points = new();
    /// <summary>Distance along the path to each point.</summary>
    public readonly List<float> U = new();
    /// <summary>True where the point is inside an arc (normals are smoothed across it).</summary>
    public readonly List<bool> Smooth = new();
    /// <summary>Which source edge each point starts (the edge index of the <see cref="PathPoint"/> list).</summary>
    public readonly List<int> Edge = new();
    public bool Closed;
    public float Length;

    public int Count => Points.Count;
    /// <summary>Straight pieces: n-1 for an open path, n for a loop.</summary>
    public int Segments => Closed ? Points.Count : Math.Max(0, Points.Count - 1);
    public Vector2 SegmentStart(int s) => Points[s];
    public Vector2 SegmentEnd(int s) => Points[(s + 1) % Points.Count];
    public float SegmentU0(int s) => U[s];
    public float SegmentU1(int s) => s + 1 < Points.Count ? U[s + 1] : Length;
}

public static class PathMath
{
    /// <summary>Arcs are cut into pieces turning at most this much.</summary>
    public const float ArcStepDegrees = 7.5f;

    /// <summary>The left side of travel direction <paramref name="d"/>, seen from above (+Y up, X right, Z toward the viewer).</summary>
    public static Vector2 Left(Vector2 d) => new(d.Y, -d.X);

    public static Vector3 To3(Vector2 p, float y) => new(p.X, y, p.Y);

    public static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>Shoelace area of a loop in (X, Z): positive when the inside is on the right of travel, seen from above.</summary>
    public static float SignedArea(IReadOnlyList<Vector2> loop)
    {
        float a = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            var p = loop[i];
            var q = loop[(i + 1) % loop.Count];
            a += p.X * q.Y - q.X * p.Y;
        }
        return a * 0.5f;
    }

    public static FlatPath Flatten(IReadOnlyList<PathPoint> points, bool closed, float arcStepDegrees = ArcStepDegrees)
    {
        var path = new FlatPath { Closed = closed };
        int n = points.Count;
        if (n == 0) return path;
        int edges = closed ? n : n - 1;
        float u = 0;
        void Add(Vector2 p, bool smooth, int edge)
        {
            if (path.Points.Count > 0) u += Vector2.Distance(path.Points[^1], p);
            path.Points.Add(p);
            path.U.Add(u);
            path.Smooth.Add(smooth);
            path.Edge.Add(edge);
        }
        for (int e = 0; e < Math.Max(edges, n == 1 ? 1 : 0); e++)
        {
            var a = points[e].Position;
            Add(a, false, e);
            if (e >= edges) break;
            var b = points[(e + 1) % n].Position;
            foreach (var p in ArcInterior(a, b, points[e].Bend, arcStepDegrees)) Add(p, true, e);
        }
        if (!closed && n > 1) Add(points[n - 1].Position, false, n - 1);
        path.Length = closed && path.Points.Count > 1 ? u + Vector2.Distance(path.Points[^1], path.Points[0]) : u;
        // Drop repeated points (two path points on top of each other), keeping the first.
        for (int i = path.Points.Count - 1; i > 0; i--)
            if (Vector2.DistanceSquared(path.Points[i], path.Points[i - 1]) < 1e-8f) RemoveAt(path, i);
        if (closed && path.Points.Count > 1 && Vector2.DistanceSquared(path.Points[^1], path.Points[0]) < 1e-8f) RemoveAt(path, path.Points.Count - 1);
        return path;
    }

    static void RemoveAt(FlatPath p, int i)
    {
        p.Points.RemoveAt(i);
        p.U.RemoveAt(i);
        p.Smooth.RemoveAt(i);
        p.Edge.RemoveAt(i);
    }

    /// <summary>The points strictly between <paramref name="a"/> and <paramref name="b"/> on the arc whose middle
    /// bows <paramref name="bend"/> to the left of a→b.</summary>
    public static List<Vector2> ArcInterior(Vector2 a, Vector2 b, float bend, float arcStepDegrees = ArcStepDegrees)
    {
        var result = new List<Vector2>();
        float chord = Vector2.Distance(a, b);
        if (MathF.Abs(bend) < 1e-4f || chord < 1e-5f) return result;
        float h = chord * 0.5f, s = MathF.Abs(bend);
        float r = (h * h + s * s) / (2f * s);
        var dir = (b - a) / chord;
        var left = Left(dir);
        var apex = (a + b) * 0.5f + left * bend;
        var center = apex - left * MathF.Sign(bend) * r;
        float a0 = MathF.Atan2(a.Y - center.Y, a.X - center.X);
        float a1 = MathF.Atan2(b.Y - center.Y, b.X - center.X);
        float am = MathF.Atan2(apex.Y - center.Y, apex.X - center.X);
        float sweep = Wrap(a1 - a0);
        float toApex = Wrap(am - a0);
        // Go the way round that passes the apex.
        if (MathF.Sign(toApex) != MathF.Sign(sweep) || MathF.Abs(toApex) > MathF.Abs(sweep)) sweep -= MathF.Sign(sweep) * MathF.Tau;
        int steps = Math.Max(2, (int)MathF.Ceiling(MathF.Abs(sweep) / (arcStepDegrees * MathF.PI / 180f)));
        for (int k = 1; k < steps; k++)
        {
            float t = a0 + sweep * k / steps;
            result.Add(center + new Vector2(MathF.Cos(t), MathF.Sin(t)) * r);
        }
        return result;
    }

    static float Wrap(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a <= -MathF.PI) a += MathF.Tau;
        return a;
    }

    /// <summary>The path moved <paramref name="distance"/> to its left (negative: right), corners mitred (the mitre is
    /// capped at four times the distance, for very sharp turns).</summary>
    public static List<Vector2> Offset(IReadOnlyList<Vector2> pts, bool closed, float distance)
    {
        int n = pts.Count;
        var result = new List<Vector2>(n);
        for (int i = 0; i < n; i++)
        {
            bool hasPrev = closed || i > 0, hasNext = closed || i < n - 1;
            Vector2? dPrev = hasPrev ? Dir(pts[(i - 1 + n) % n], pts[i]) : null;
            Vector2? dNext = hasNext ? Dir(pts[i], pts[(i + 1) % n]) : null;
            if (dPrev == null && dNext == null)
            {
                result.Add(pts[i]);
                continue;
            }
            if (dPrev == null || dNext == null)
            {
                result.Add(pts[i] + Left(dPrev ?? dNext.Value) * distance);
                continue;
            }
            var n0 = Left(dPrev.Value);
            var n1 = Left(dNext.Value);
            var m = n0 + n1;
            if (m.LengthSquared() < 1e-8f) m = n0;
            m = Vector2.Normalize(m);
            float cos = MathF.Max(Vector2.Dot(m, n0), 0.25f);
            result.Add(pts[i] + m * (distance / cos));
        }
        RemoveFolds(pts, result, closed);
        return result;
    }

    /// <summary>On the inside of a bend tighter than the offset, an offset line runs backwards for a stretch (it
    /// folds over itself). Each backward piece is pulled together to one point, repeatedly, so the line keeps one
    /// point per path point but never doubles back: faces built on it there are simply empty.</summary>
    static void RemoveFolds(IReadOnlyList<Vector2> pts, List<Vector2> line, bool closed)
    {
        int n = pts.Count, segs = closed ? n : n - 1;
        for (int pass = 0; pass < n; pass++)
        {
            bool changed = false;
            for (int i = 0; i < segs; i++)
            {
                int j = (i + 1) % n;
                var along = pts[j] - pts[i];
                if (Vector2.Dot(line[j] - line[i], along) >= -1e-7f) continue;
                var mid = (line[i] + line[j]) * 0.5f;
                line[i] = line[j] = mid;
                changed = true;
            }
            if (!changed) break;
        }
    }

    public static Vector2 Dir(Vector2 a, Vector2 b)
    {
        var d = b - a;
        float l = d.Length();
        return l > 1e-8f ? d / l : Vector2.UnitX;
    }

    public static bool PointInPolygon(Vector2 p, IReadOnlyList<Vector2> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>The closest point to <paramref name="p"/> on segment a–b, and how far along it is (0..1).</summary>
    public static Vector2 ClosestOnSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        t = len2 < 1e-12f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0f, 1f);
        return a + ab * t;
    }

    /// <summary>The point <paramref name="u"/> metres along a path and the direction it runs there (clamped to its
    /// ends; wrapped round when closed).</summary>
    public static Vector2 Sample(FlatPath path, float u, out Vector2 dir)
    {
        dir = Vector2.UnitX;
        if (path.Count == 0) return Vector2.Zero;
        if (path.Count == 1) return path.Points[0];
        if (path.Closed && path.Length > 0) u = ((u % path.Length) + path.Length) % path.Length;
        int segs = path.Segments;
        for (int s = 0; s < segs; s++)
        {
            float u0 = path.SegmentU0(s), u1 = path.SegmentU1(s);
            if (u > u1 && s < segs - 1) continue;
            var a = path.SegmentStart(s);
            var b = path.SegmentEnd(s);
            dir = Dir(a, b);
            float t = u1 > u0 ? Math.Clamp((u - u0) / (u1 - u0), 0f, 1f) : 0f;
            return Vector2.Lerp(a, b, t);
        }
        return path.Points[^1];
    }

    /// <summary>Like <see cref="Sample"/>, also giving the way to the left there, blended smoothly between path points
    /// from <paramref name="unitLeft"/> (the path offset one metre left), so it never jumps at a joint.</summary>
    public static Vector2 SampleWithLeft(FlatPath path, IReadOnlyList<Vector2> unitLeft, float u, out Vector2 dir, out Vector2 left)
    {
        dir = Vector2.UnitX;
        left = Left(dir);
        if (path.Count < 2) return path.Count == 1 ? path.Points[0] : Vector2.Zero;
        if (path.Closed && path.Length > 0) u = ((u % path.Length) + path.Length) % path.Length;
        int segs = path.Segments;
        for (int s = 0; s < segs; s++)
        {
            float u0 = path.SegmentU0(s), u1 = path.SegmentU1(s);
            if (u > u1 && s < segs - 1) continue;
            int i = s, j = (s + 1) % path.Count;
            dir = Dir(path.Points[i], path.Points[j]);
            float t = u1 > u0 ? (u - u0) / (u1 - u0) : 0f;
            if (s > 0 && s < segs - 1 || path.Closed) t = Math.Clamp(t, 0f, 1f);
            var p = Vector2.Lerp(path.Points[i], path.Points[j], t);
            left = Vector2.Lerp(unitLeft[i] - path.Points[i], unitLeft[j] - path.Points[j], Math.Clamp(t, 0f, 1f));
            return p;
        }
        return path.Points[^1];
    }

    /// <summary>Where along <paramref name="path"/> (distance from its start) the point closest to <paramref name="p"/> is.</summary>
    public static float ProjectU(FlatPath path, Vector2 p, out float distance)
    {
        distance = float.MaxValue;
        float best = 0;
        for (int s = 0; s < path.Segments; s++)
        {
            var c = ClosestOnSegment(p, path.SegmentStart(s), path.SegmentEnd(s), out float t);
            float d = Vector2.Distance(c, p);
            if (d < distance)
            {
                distance = d;
                best = path.SegmentU0(s) + (path.SegmentU1(s) - path.SegmentU0(s)) * t;
            }
        }
        return best;
    }
}

/// <summary>Ear clipping for simple polygons with holes (holes joined to the outline by bridge edges first).</summary>
public static class Triangulator
{
    /// <summary>Triangles as index triples into <paramref name="vertices"/>: the outline's points followed by each
    /// hole's. Orientation of the inputs doesn't matter.</summary>
    public static List<int> Triangulate(IReadOnlyList<Vector2> outline, IReadOnlyList<IReadOnlyList<Vector2>> holes, out List<Vector2> vertices)
    {
        vertices = new List<Vector2>(outline);
        var ring = new List<int>();
        bool outerPositive = PathMath.SignedArea(outline) > 0;
        for (int i = 0; i < outline.Count; i++) ring.Add(outerPositive ? i : outline.Count - 1 - i);

        var holeRings = new List<List<int>>();
        if (holes != null)
            foreach (var h in holes)
            {
                if (h == null || h.Count < 3) continue;
                int start = vertices.Count;
                vertices.AddRange(h);
                bool positive = PathMath.SignedArea(h) > 0;
                var r = new List<int>();
                for (int i = 0; i < h.Count; i++) r.Add(positive ? start + h.Count - 1 - i : start + i);   // holes run the other way
                holeRings.Add(r);
            }
        var verts = vertices;
        // Rightmost holes first, each bridged to the nearest outline vertex it can see.
        foreach (var hole in holeRings.OrderByDescending(r => r.Max(i => verts[i].X)))
        {
            int m = hole.OrderByDescending(i => verts[i].X).First();
            int best = -1;
            float bestD = float.MaxValue;
            for (int k = 0; k < ring.Count; k++)
            {
                int c = ring[k];
                float d = Vector2.DistanceSquared(verts[c], verts[m]);
                if (d >= bestD || !Visible(verts, ring, holeRings, m, c)) continue;
                bestD = d;
                best = k;
            }
            if (best < 0) best = ring.IndexOf(ring.OrderBy(i => Vector2.DistanceSquared(verts[i], verts[m])).First());
            int hm = hole.IndexOf(m);
            var insert = new List<int>();
            for (int k = 0; k <= hole.Count; k++) insert.Add(hole[(hm + k) % hole.Count]);
            insert.Add(ring[best]);
            ring.InsertRange(best + 1, insert);
        }
        return Clip(verts, ring);
    }

    public static List<int> Triangulate(IReadOnlyList<Vector2> outline) => Triangulate(outline, null, out _);

    static bool Visible(List<Vector2> v, List<int> ring, List<List<int>> holes, int a, int b)
    {
        var p = v[a];
        var q = v[b];
        bool Hits(List<int> loop)
        {
            for (int i = 0; i < loop.Count; i++)
            {
                int i0 = loop[i], i1 = loop[(i + 1) % loop.Count];
                if (i0 == a || i1 == a || i0 == b || i1 == b) continue;
                if (SegmentsCross(p, q, v[i0], v[i1])) return true;
            }
            return false;
        }
        if (Hits(ring)) return false;
        foreach (var h in holes) if (Hits(h)) return false;
        return true;
    }

    static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        float d1 = PathMath.Cross(b - a, c - a), d2 = PathMath.Cross(b - a, d - a);
        float d3 = PathMath.Cross(d - c, a - c), d4 = PathMath.Cross(d - c, b - c);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    static List<int> Clip(List<Vector2> v, List<int> ring)
    {
        var tris = new List<int>();
        var r = new List<int>(ring);
        int guard = 0;
        while (r.Count > 3 && guard++ < 100000)
        {
            bool clipped = false;
            for (int i = 0; i < r.Count; i++)
            {
                int ia = r[(i - 1 + r.Count) % r.Count], ib = r[i], ic = r[(i + 1) % r.Count];
                var a = v[ia];
                var b = v[ib];
                var c = v[ic];
                float cross = PathMath.Cross(b - a, c - b);
                if (cross <= 1e-9f) continue;   // reflex or flat
                bool empty = true;
                foreach (int j in r)
                {
                    if (j == ia || j == ib || j == ic) continue;
                    var p = v[j];
                    if (p == a || p == b || p == c) continue;   // bridge duplicates
                    if (InTriangle(p, a, b, c)) { empty = false; break; }
                }
                if (!empty) continue;
                tris.Add(ia); tris.Add(ib); tris.Add(ic);
                r.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped)
            {
                // Degenerate input (overlaps, zero-area spikes): drop a flat vertex, else clip anything to finish.
                int flat = -1;
                for (int i = 0; i < r.Count && flat < 0; i++)
                {
                    var a = v[r[(i - 1 + r.Count) % r.Count]];
                    var b = v[r[i]];
                    var c = v[r[(i + 1) % r.Count]];
                    if (MathF.Abs(PathMath.Cross(b - a, c - b)) <= 1e-9f) flat = i;
                }
                if (flat >= 0) r.RemoveAt(flat);
                else
                {
                    tris.Add(r[^1]); tris.Add(r[0]); tris.Add(r[1]);
                    r.RemoveAt(0);
                }
            }
        }
        if (r.Count == 3 && PathMath.Cross(v[r[1]] - v[r[0]], v[r[2]] - v[r[1]]) > 1e-9f)
        {
            tris.Add(r[0]); tris.Add(r[1]); tris.Add(r[2]);
        }
        return tris;
    }

    static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = PathMath.Cross(b - a, p - a), d2 = PathMath.Cross(c - b, p - b), d3 = PathMath.Cross(a - c, p - c);
        return d1 >= 0 && d2 >= 0 && d3 >= 0;
    }
}

using System.Numerics;

namespace Rat.Building;

/// <summary>One closed area found between walls.</summary>
public sealed class FoundArea
{
    public List<Vector2> Outline = new();
    /// <summary>Areas inside this one that belong to something else (a free-standing closed room in the middle).</summary>
    public List<List<Vector2>> Holes = new();
    public float Area;

    public bool Contains(Vector2 p) => PathMath.PointInPolygon(p, Outline) && !Holes.Any(h => PathMath.PointInPolygon(p, h));
}

/// <summary>
/// Finds the closed areas a set of wall lines makes (rooms): the lines are split where they cross or touch, loose ends
/// are trimmed away (a half wall doesn't make a room), and each face of what's left is walked by always taking the
/// sharpest turn. Faces walked with the inside on the right are areas; the outer edge of a separate group of lines
/// becomes a hole in the area around it.
/// </summary>
public static class RoomFinder
{
    public static List<FoundArea> Find(IReadOnlyList<(Vector2 A, Vector2 B)> lines, float tolerance = 1e-3f)
    {
        // 1. Split every line where another crosses it or ends on it.
        var verts = new List<Vector2>();
        int Vertex(Vector2 p)
        {
            for (int i = 0; i < verts.Count; i++)
                if (Vector2.DistanceSquared(verts[i], p) <= tolerance * tolerance) return i;
            verts.Add(p);
            return verts.Count - 1;
        }
        var edges = new HashSet<(int, int)>();
        for (int i = 0; i < lines.Count; i++)
        {
            var (a, b) = lines[i];
            var d = b - a;
            float len2 = d.LengthSquared();
            if (len2 < tolerance * tolerance) continue;
            var ts = new List<float> { 0f, 1f };
            for (int j = 0; j < lines.Count; j++)
            {
                if (j == i) continue;
                var (c, e) = lines[j];
                foreach (var p in new[] { c, e })
                {
                    PathMath.ClosestOnSegment(p, a, b, out float t);
                    if (Vector2.Distance(a + d * t, p) <= tolerance) ts.Add(t);
                }
                if (Intersect(a, b, c, e, out float tc)) ts.Add(tc);
            }
            ts.Sort();
            int prev = -1;
            foreach (float t in ts)
            {
                int v = Vertex(a + d * t);
                if (prev >= 0 && prev != v) edges.Add(prev < v ? (prev, v) : (v, prev));
                prev = v;
            }
        }

        // 2. Trim loose ends until every point joins at least two lines.
        var adj = new List<HashSet<int>>();
        for (int i = 0; i < verts.Count; i++) adj.Add(new HashSet<int>());
        foreach (var (u, v) in edges)
        {
            adj[u].Add(v);
            adj[v].Add(u);
        }
        var queue = new Queue<int>(Enumerable.Range(0, verts.Count).Where(v => adj[v].Count == 1));
        while (queue.Count > 0)
        {
            int v = queue.Dequeue();
            foreach (int u in adj[v].ToList())
            {
                adj[u].Remove(v);
                if (adj[u].Count == 1) queue.Enqueue(u);
            }
            adj[v].Clear();
        }

        // 3. Walk every face.
        var sorted = adj.Select((set, v) => set.OrderBy(u => MathF.Atan2(verts[u].Y - verts[v].Y, verts[u].X - verts[v].X)).ToList()).ToList();
        var visited = new HashSet<(int, int)>();
        var faces = new List<List<int>>();
        for (int v0 = 0; v0 < verts.Count; v0++)
            foreach (int v1 in sorted[v0])
            {
                if (visited.Contains((v0, v1))) continue;
                var face = new List<int>();
                int a = v0, b = v1;
                while (visited.Add((a, b)))
                {
                    face.Add(a);
                    var around = sorted[b];
                    int idx = around.IndexOf(a);
                    int next = around[(idx - 1 + around.Count) % around.Count];
                    a = b;
                    b = next;
                }
                RemoveSpikes(face);
                if (face.Count >= 3) faces.Add(face);
            }

        // 4. Group lines into connected pieces, so a piece's outer edge can be put in the area around it.
        var group = new int[verts.Count];
        Array.Fill(group, -1);
        for (int v = 0, g = 0; v < verts.Count; v++)
        {
            if (group[v] >= 0 || adj[v].Count == 0) continue;
            var stack = new Stack<int>([v]);
            group[v] = g;
            while (stack.Count > 0)
                foreach (int u in adj[stack.Pop()])
                    if (group[u] < 0)
                    {
                        group[u] = g;
                        stack.Push(u);
                    }
            g++;
        }

        var areas = new List<(FoundArea area, int group)>();
        var outers = new List<(List<Vector2> loop, float area, int group)>();
        foreach (var face in faces)
        {
            var loop = Simplify(face.Select(i => verts[i]).ToList());
            if (loop.Count < 3) continue;
            float area = PathMath.SignedArea(loop);
            if (area > tolerance * tolerance) areas.Add((new FoundArea { Outline = loop, Area = area }, group[face[0]]));
            else if (area < -tolerance * tolerance) outers.Add((loop, -area, group[face[0]]));
        }
        foreach (var (loop, size, g) in outers)
        {
            // The smallest area of another group around this group's outer edge.
            FoundArea around = null;
            foreach (var (area, ag) in areas)
                if (ag != g && PathMath.PointInPolygon(loop[0], area.Outline) && (around == null || area.Outline.Count > 0 && PathMath.SignedArea(area.Outline) < PathMath.SignedArea(around.Outline)))
                    around = area;
            if (around == null) continue;
            around.Holes.Add(loop);
            around.Area -= size;
        }
        return areas.Select(a => a.area).ToList();
    }

    /// <summary>Where segment a–b properly crosses c–e, as a fraction along a–b.</summary>
    static bool Intersect(Vector2 a, Vector2 b, Vector2 c, Vector2 e, out float t)
    {
        t = 0;
        var r = b - a;
        var s = e - c;
        float den = PathMath.Cross(r, s);
        if (MathF.Abs(den) < 1e-10f) return false;
        t = PathMath.Cross(c - a, s) / den;
        float u = PathMath.Cross(c - a, r) / den;
        return t > 0 && t < 1 && u >= 0 && u <= 1;
    }

    /// <summary>Drops back-and-forth visits (a, b, a) left by a line joining two loops.</summary>
    static void RemoveSpikes(List<int> face)
    {
        bool changed = true;
        while (changed && face.Count >= 3)
        {
            changed = false;
            for (int i = 0; i < face.Count; i++)
            {
                int prev = face[(i - 1 + face.Count) % face.Count];
                int next = face[(i + 1) % face.Count];
                if (prev != next) continue;
                // Remove the tip and one copy of the point it came from.
                int tip = i, back = (i + 1) % face.Count;
                face.RemoveAt(Math.Max(tip, back));
                face.RemoveAt(Math.Min(tip, back));
                changed = true;
                break;
            }
        }
    }

    /// <summary>Drops points in the middle of straight runs (where a line was split by one that ends on it).</summary>
    static List<Vector2> Simplify(List<Vector2> loop)
    {
        for (int i = loop.Count - 1; i >= 0 && loop.Count >= 3; i--)
        {
            var prev = loop[(i - 1 + loop.Count) % loop.Count];
            var p = loop[i % loop.Count];
            var next = loop[(i + 1) % loop.Count];
            var d0 = p - prev;
            var d1 = next - p;
            if (MathF.Abs(PathMath.Cross(d0, d1)) < 1e-6f * MathF.Max(1e-6f, d0.Length() * d1.Length()) && Vector2.Dot(d0, d1) > 0)
                loop.RemoveAt(i % loop.Count);
        }
        return loop;
    }
}

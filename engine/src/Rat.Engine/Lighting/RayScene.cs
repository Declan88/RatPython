using System.Numerics;
using Rat.Assets;

namespace Rat.Lighting;

/// <summary>Where a ray met a triangle: its distance, barycentrics (of corners 1 and 2), the triangle (the owner's
/// number and the triangle's first index into that owner's mesh indices), and whether it hit the front.</summary>
public struct RayHit
{
    public float T, U, V;
    public int Owner, FirstIndex;
    public bool Front;
}

/// <summary>
/// Triangles from many meshes in one bounding volume hierarchy (binned surface-area splits), for casting rays on
/// the CPU: the full lightmap bake's bounced light and sky visibility. Add meshes, Build once, then Trace from any
/// number of threads.
/// </summary>
public sealed class RayScene
{
    struct Node
    {
        public Vector3 Min, Max;
        public int Start, Count;   // a leaf when Count > 0; else children at Start and Start + 1
    }

    readonly List<Vector3> _p0 = new(), _p1 = new(), _p2 = new();
    readonly List<int> _owner = new(), _first = new();
    Vector3[] _v0 = [], _e1 = [], _e2 = [];
    int[] _triOwner = [], _triFirst = [];
    Node[] _nodes = [];

    public int TriangleCount => _v0.Length;

    /// <summary>Adds a mesh's triangles (world space) for <paramref name="owner"/>.</summary>
    public void Add(int owner, MeshData mesh)
    {
        if (mesh?.Positions == null || mesh.Indices == null) return;
        var p = mesh.Positions;
        var idx = mesh.Indices;
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            var a = p[idx[i]];
            var b = p[idx[i + 1]];
            var c = p[idx[i + 2]];
            if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-14f) continue;
            _p0.Add(a); _p1.Add(b); _p2.Add(c);
            _owner.Add(owner);
            _first.Add(i);
        }
    }

    public void Build()
    {
        int n = _p0.Count;
        var cent = new Vector3[n];
        var bmin = new Vector3[n];
        var bmax = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            bmin[i] = Vector3.Min(_p0[i], Vector3.Min(_p1[i], _p2[i]));
            bmax[i] = Vector3.Max(_p0[i], Vector3.Max(_p1[i], _p2[i]));
            cent[i] = (bmin[i] + bmax[i]) * 0.5f;
        }
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        var nodes = new List<Node> { new() { Start = 0, Count = n } };
        var stack = new Stack<int>();
        if (n > 0) stack.Push(0);
        const int Bins = 12;
        var binMin = new Vector3[Bins];
        var binMax = new Vector3[Bins];
        var binCount = new int[Bins];
        while (stack.Count > 0)
        {
            int ni = stack.Pop();
            var node = nodes[ni];
            int start = node.Start, count = node.Count;
            var mn = new Vector3(float.MaxValue);
            var mx = new Vector3(float.MinValue);
            var cmn = new Vector3(float.MaxValue);
            var cmx = new Vector3(float.MinValue);
            for (int i = start; i < start + count; i++)
            {
                int t = order[i];
                mn = Vector3.Min(mn, bmin[t]);
                mx = Vector3.Max(mx, bmax[t]);
                cmn = Vector3.Min(cmn, cent[t]);
                cmx = Vector3.Max(cmx, cent[t]);
            }
            node.Min = mn;
            node.Max = mx;
            nodes[ni] = node;
            if (count <= 4) continue;
            var ext = cmx - cmn;
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            float lo = Get(cmn, axis), span = Get(ext, axis);
            if (span < 1e-6f) continue;   // all centres together: a leaf, however many
            Array.Fill(binMin, new Vector3(float.MaxValue));
            Array.Fill(binMax, new Vector3(float.MinValue));
            Array.Clear(binCount);
            float k = Bins / span * 0.9999f;
            for (int i = start; i < start + count; i++)
            {
                int t = order[i];
                int b = (int)((Get(cent[t], axis) - lo) * k);
                binCount[b]++;
                binMin[b] = Vector3.Min(binMin[b], bmin[t]);
                binMax[b] = Vector3.Max(binMax[b], bmax[t]);
            }
            // Cost of each split plane: area x count on both sides.
            float bestCost = float.MaxValue;
            int bestSplit = -1;
            var leftArea = new float[Bins];
            var leftCount = new int[Bins];
            var lmn = new Vector3(float.MaxValue);
            var lmx = new Vector3(float.MinValue);
            int lc = 0;
            for (int b = 0; b < Bins - 1; b++)
            {
                lc += binCount[b];
                if (binCount[b] > 0)
                {
                    lmn = Vector3.Min(lmn, binMin[b]);
                    lmx = Vector3.Max(lmx, binMax[b]);
                }
                leftCount[b] = lc;
                leftArea[b] = lc > 0 ? Area(lmn, lmx) : 0;
            }
            var rmn = new Vector3(float.MaxValue);
            var rmx = new Vector3(float.MinValue);
            int rc = 0;
            for (int b = Bins - 1; b > 0; b--)
            {
                rc += binCount[b];
                if (binCount[b] > 0)
                {
                    rmn = Vector3.Min(rmn, binMin[b]);
                    rmx = Vector3.Max(rmx, binMax[b]);
                }
                if (leftCount[b - 1] == 0 || rc == 0) continue;
                float cost = leftArea[b - 1] * leftCount[b - 1] + Area(rmn, rmx) * rc;
                if (cost < bestCost) (bestCost, bestSplit) = (cost, b);
            }
            int mid;
            if (bestSplit < 0) mid = start + count / 2;
            else
            {
                // Partition: centres in bins below the split go first.
                int i = start, j = start + count - 1;
                while (i <= j)
                {
                    if ((int)((Get(cent[order[i]], axis) - lo) * k) < bestSplit) i++;
                    else (order[i], order[j]) = (order[j--], order[i]);
                }
                mid = i;
                if (mid == start || mid == start + count) mid = start + count / 2;
            }
            int left = nodes.Count;
            nodes.Add(new Node { Start = start, Count = mid - start });
            nodes.Add(new Node { Start = mid, Count = start + count - mid });
            node.Start = left;
            node.Count = 0;
            nodes[ni] = node;
            stack.Push(left);
            stack.Push(left + 1);
        }
        _nodes = nodes.ToArray();
        // Triangles in leaf order, stored as a corner and two edges.
        _v0 = new Vector3[n];
        _e1 = new Vector3[n];
        _e2 = new Vector3[n];
        _triOwner = new int[n];
        _triFirst = new int[n];
        for (int i = 0; i < n; i++)
        {
            int t = order[i];
            _v0[i] = _p0[t];
            _e1[i] = _p1[t] - _p0[t];
            _e2[i] = _p2[t] - _p0[t];
            _triOwner[i] = _owner[t];
            _triFirst[i] = _first[t];
        }
        _p0.Clear(); _p1.Clear(); _p2.Clear(); _owner.Clear(); _first.Clear();
    }

    static float Get(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    static float Area(Vector3 mn, Vector3 mx)
    {
        var d = mx - mn;
        return d.X * d.Y + d.Y * d.Z + d.Z * d.X;
    }

    /// <summary>The nearest triangle along <paramref name="d"/> (a unit direction) from <paramref name="o"/>, beyond
    /// <paramref name="tMin"/> and within <paramref name="tMax"/>.</summary>
    public bool Trace(Vector3 o, Vector3 d, float tMin, float tMax, out RayHit hit)
    {
        hit = default;
        if (_nodes.Length == 0) return false;
        var inv = new Vector3(1f / (MathF.Abs(d.X) > 1e-12f ? d.X : 1e-12f), 1f / (MathF.Abs(d.Y) > 1e-12f ? d.Y : 1e-12f), 1f / (MathF.Abs(d.Z) > 1e-12f ? d.Z : 1e-12f));
        Span<int> stack = stackalloc int[96];
        int sp = 0;
        stack[sp++] = 0;
        float best = tMax;
        int found = -1;
        float bu = 0, bv = 0, bdet = 0;
        while (sp > 0)
        {
            ref var node = ref _nodes[stack[--sp]];
            if (!Box(node.Min, node.Max, o, inv, best, out _)) continue;
            if (node.Count > 0)
            {
                for (int i = node.Start; i < node.Start + node.Count; i++)
                {
                    var e1 = _e1[i];
                    var e2 = _e2[i];
                    var p = Vector3.Cross(d, e2);
                    float det = Vector3.Dot(e1, p);
                    if (MathF.Abs(det) < 1e-12f) continue;
                    float invDet = 1f / det;
                    var s = o - _v0[i];
                    float u = Vector3.Dot(s, p) * invDet;
                    if (u < 0f || u > 1f) continue;
                    var q = Vector3.Cross(s, e1);
                    float v = Vector3.Dot(d, q) * invDet;
                    if (v < 0f || u + v > 1f) continue;
                    float t = Vector3.Dot(e2, q) * invDet;
                    if (t <= tMin || t >= best) continue;
                    (best, found, bu, bv, bdet) = (t, i, u, v, det);
                }
                continue;
            }
            // Nearer child last, so it's searched first.
            int a = node.Start, b = node.Start + 1;
            bool ha = Box(_nodes[a].Min, _nodes[a].Max, o, inv, best, out float ta);
            bool hb = Box(_nodes[b].Min, _nodes[b].Max, o, inv, best, out float tb);
            if (sp + 2 > stack.Length) return false;
            if (ha && hb)
            {
                if (ta < tb) { stack[sp++] = b; stack[sp++] = a; }
                else { stack[sp++] = a; stack[sp++] = b; }
            }
            else if (ha) stack[sp++] = a;
            else if (hb) stack[sp++] = b;
        }
        if (found < 0) return false;
        // The determinant is positive when the ray meets the side the winding faces (counter-clockwise front).
        hit = new RayHit { T = best, U = bu, V = bv, Owner = _triOwner[found], FirstIndex = _triFirst[found], Front = bdet > 0 };
        return true;
    }

    static bool Box(Vector3 mn, Vector3 mx, Vector3 o, Vector3 inv, float tMax, out float tEnter)
    {
        var t0 = (mn - o) * inv;
        var t1 = (mx - o) * inv;
        var lo = Vector3.Min(t0, t1);
        var hi = Vector3.Max(t0, t1);
        tEnter = MathF.Max(MathF.Max(lo.X, lo.Y), MathF.Max(lo.Z, 0f));
        float exit = MathF.Min(MathF.Min(hi.X, hi.Y), MathF.Min(hi.Z, tMax));
        return tEnter <= exit;
    }
}

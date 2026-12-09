using System.Numerics;
using Rat.Assets;
using Rat.Core;

namespace Rat.Building;

/// <summary>
/// Collects a builder's triangles in the actor's local space, one section per material, with UVs in metres (scaled
/// by each material's tile size when finished). Faces are given with a hint of which way they face; the winding is
/// worked out from it, so callers never think about triangle order. Collision is the render triangles unless the
/// builder adds its own (a stair's smooth ramp).
/// </summary>
public sealed class MeshBuilder
{
    sealed class Section
    {
        public readonly List<Vector3> P = new(), N = new();
        public readonly List<Vector2> Uv = new();
        public readonly List<uint> I = new();
    }

    readonly Dictionary<string, Section> _sections = new();
    /// <summary>Which piece new faces go into: pieces are drawn (and culled) separately; terrain uses one per chunk.</summary>
    public int Piece;

    Matrix4x4 _local = Matrix4x4.Identity;
    bool _hasLocal;
    /// <summary>A placement applied to every face added from now on (a roof turned onto a footprint, a stair flight
    /// turned at a landing). Must not mirror or scale unevenly.</summary>
    public Matrix4x4 Local
    {
        get => _local;
        set
        {
            _local = value;
            _hasLocal = !value.IsIdentity;
        }
    }

    Vector3 Lp(Vector3 p) => _hasLocal ? Vector3.Transform(p, _local) : p;
    Vector3 Ln(Vector3 n) => _hasLocal ? Vector3.TransformNormal(n, _local) : n;
    readonly List<Vector3> _collisionP = new();
    readonly List<uint> _collisionI = new();
    bool _customCollision;

    public int TriangleCount => _sections.Values.Sum(s => s.I.Count / 3);

    Section Get(string material, bool modelUv = false) => Get(material, Piece, modelUv);

    Section Get(string material, int piece, bool modelUv)
    {
        string key = BuildResult.Key(material ?? "", piece, modelUv);
        if (!_sections.TryGetValue(key, out var s)) _sections[key] = s = new Section();
        return s;
    }

    /// <summary>Moves the faces of one piece into others, each triangle to the piece <paramref name="pieceOf"/> picks
    /// from its middle (in the builder's space): a building's walls sorted into storeys after they're built whole.</summary>
    public void SplitPiece(int piece, Func<Vector3, int> pieceOf)
    {
        foreach (var key in _sections.Keys.Where(k => BuildResult.PieceOf(k) == piece).ToList())
        {
            var s = _sections[key];
            _sections.Remove(key);
            string material = BuildResult.MaterialOf(key);
            bool model = BuildResult.HasModelUv(key);
            var moved = new Dictionary<(int Piece, uint Vertex), uint>();
            for (int i = 0; i + 2 < s.I.Count; i += 3)
            {
                var middle = (s.P[(int)s.I[i]] + s.P[(int)s.I[i + 1]] + s.P[(int)s.I[i + 2]]) / 3f;
                int to = pieceOf(middle);
                var t = Get(material, to, model);
                for (int k = 0; k < 3; k++)
                {
                    uint v = s.I[i + k];
                    if (!moved.TryGetValue((to, v), out uint nv))
                    {
                        nv = (uint)t.P.Count;
                        t.P.Add(s.P[(int)v]);
                        t.N.Add(s.N[(int)v]);
                        t.Uv.Add(s.Uv[(int)v]);
                        moved[(to, v)] = nv;
                    }
                    t.I.Add(nv);
                }
            }
        }
    }

    /// <summary>Adds a model's mesh, each point moved by <paramref name="map"/> (a placement, or a bend along a path).
    /// Normals follow the mapping; the model keeps its own texture coordinates. The mapping must not mirror.</summary>
    public void AddMesh(string material, MeshData mesh, Func<Vector3, Vector3> map)
    {
        if (mesh?.Positions == null || mesh.Indices == null) return;
        var s = Get(material, modelUv: true);
        uint first = (uint)s.P.Count;
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            var p = mesh.Positions[i];
            var q = Lp(map(p));
            var n = mesh.Normals != null && i < mesh.Normals.Length ? mesh.Normals[i] : Vector3.UnitY;
            s.P.Add(q);
            s.N.Add(MathUtil.SafeNormalize(Lp(map(p + n * 0.01f)) - q, n));
            s.Uv.Add(mesh.Uvs != null && i < mesh.Uvs.Length ? mesh.Uvs[i] : Vector2.Zero);
        }
        foreach (uint i in mesh.Indices) s.I.Add(first + i);
    }

    /// <summary>A triangle facing <paramref name="facing"/> (any vector on its front side), one normal for all corners.</summary>
    public void Triangle(string material, Vector3 a, Vector3 b, Vector3 c, Vector3 facing, Vector2 ua, Vector2 ub, Vector2 uc)
    {
        if (_hasLocal)
        {
            (a, b, c, facing) = (Lp(a), Lp(b), Lp(c), Ln(facing));
        }
        var n = Vector3.Cross(b - a, c - a);
        if (n.LengthSquared() < 1e-14f) return;
        if (Vector3.Dot(n, facing) < 0)
        {
            (b, c) = (c, b);
            (ub, uc) = (uc, ub);
            n = -n;
        }
        n = Vector3.Normalize(n);
        var s = Get(material);
        uint i = (uint)s.P.Count;
        s.P.Add(a); s.P.Add(b); s.P.Add(c);
        s.N.Add(n); s.N.Add(n); s.N.Add(n);
        s.Uv.Add(ua); s.Uv.Add(ub); s.Uv.Add(uc);
        s.I.Add(i); s.I.Add(i + 1); s.I.Add(i + 2);
    }

    /// <summary>A four-cornered face (corners in order round its edge) facing <paramref name="facing"/>, with a normal
    /// per corner (null: the flat face normal). Degenerate quads (two corners together) become one triangle.</summary>
    public void Quad(string material, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 facing,
        Vector2 u0, Vector2 u1, Vector2 u2, Vector2 u3, Vector3[] normals = null)
    {
        if (_hasLocal)
        {
            (p0, p1, p2, p3, facing) = (Lp(p0), Lp(p1), Lp(p2), Lp(p3), Ln(facing));
            if (normals != null) normals = normals.Select(Ln).ToArray();
        }
        var n = Vector3.Cross(p2 - p0, p3 - p1);
        if (n.LengthSquared() < 1e-14f)
        {
            n = Vector3.Cross(p1 - p0, p2 - p0);
            if (n.LengthSquared() < 1e-14f) n = Vector3.Cross(p2 - p0, p3 - p0);
            if (n.LengthSquared() < 1e-14f) return;
        }
        bool flip = Vector3.Dot(n, facing) < 0;
        if (flip) n = -n;
        n = Vector3.Normalize(n);
        var s = Get(material);
        uint i = (uint)s.P.Count;
        Vector3[] ps = [p0, p1, p2, p3];
        Vector2[] us = [u0, u1, u2, u3];
        for (int k = 0; k < 4; k++)
        {
            s.P.Add(ps[k]);
            s.N.Add(normals?[k] ?? n);
            s.Uv.Add(us[k]);
        }
        void Tri(uint a, uint b, uint c)
        {
            // Skip the collapsed half of a quad with two corners on top of each other.
            if (Vector3.Cross(s.P[(int)(i + b)] - s.P[(int)(i + a)], s.P[(int)(i + c)] - s.P[(int)(i + a)]).LengthSquared() < 1e-14f) return;
            if (flip) { s.I.Add(i + a); s.I.Add(i + c); s.I.Add(i + b); }
            else { s.I.Add(i + a); s.I.Add(i + b); s.I.Add(i + c); }
        }
        Tri(0, 1, 2);
        Tri(0, 2, 3);
    }

    /// <summary>A quad with UVs projected from its own plane (see <see cref="PlanarUv"/>).</summary>
    public void Quad(string material, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 facing)
    {
        var n = Vector3.Cross(p2 - p0, p3 - p1);
        if (Vector3.Dot(n, facing) < 0) n = -n;
        if (n.LengthSquared() < 1e-14f) n = facing;
        n = Vector3.Normalize(n);
        Quad(material, p0, p1, p2, p3, facing, PlanarUv(p0, n), PlanarUv(p1, n), PlanarUv(p2, n), PlanarUv(p3, n));
    }

    /// <summary>A flat polygon (with holes) at height <paramref name="y"/>, facing up or down, UVs from the ground plane.</summary>
    public void HorizontalPolygon(string material, IReadOnlyList<Vector2> outline, IReadOnlyList<IReadOnlyList<Vector2>> holes, float y, bool up)
    {
        if (outline.Count < 3) return;
        var tris = Triangulator.Triangulate(outline, holes, out var v);
        var facing = up ? Vector3.UnitY : -Vector3.UnitY;
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            var a = v[tris[t]];
            var b = v[tris[t + 1]];
            var c = v[tris[t + 2]];
            Triangle(material, PathMath.To3(a, y), PathMath.To3(b, y), PathMath.To3(c, y), facing, a, b, c);
        }
    }

    /// <summary>A polygon (with holes) laid over a height at each point, such as a sloping floor: facing up or down,
    /// UVs from the ground plane.</summary>
    public void HorizontalPolygon(string material, IReadOnlyList<Vector2> outline, IReadOnlyList<IReadOnlyList<Vector2>> holes, Func<Vector2, float> y, bool up)
    {
        if (outline.Count < 3) return;
        var tris = Triangulator.Triangulate(outline, holes, out var v);
        var facing = up ? Vector3.UnitY : -Vector3.UnitY;
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            var a = v[tris[t]];
            var b = v[tris[t + 1]];
            var c = v[tris[t + 2]];
            Triangle(material, PathMath.To3(a, y(a)), PathMath.To3(b, y(b)), PathMath.To3(c, y(c)), facing, a, b, c);
        }
    }

    /// <summary>A flat polygon in any vertical plane: <paramref name="outline"/> is in (along <paramref name="axis"/>,
    /// height) coordinates from <paramref name="origin"/>.</summary>
    public void VerticalPolygon(string material, IReadOnlyList<Vector2> outline, Vector3 origin, Vector3 axis, Vector3 facing)
    {
        if (outline.Count < 3) return;
        var tris = Triangulator.Triangulate(outline, null, out var v);
        Vector3 P(Vector2 q) => origin + axis * q.X + Vector3.UnitY * q.Y;
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            var a = v[tris[t]];
            var b = v[tris[t + 1]];
            var c = v[tris[t + 2]];
            Triangle(material, P(a), P(b), P(c), facing, a, b, c);
        }
    }

    /// <summary>Texture coordinates in metres from a point and its face normal: the ground plane for floors and
    /// ceilings, (along the wall, height) for walls.</summary>
    public static Vector2 PlanarUv(Vector3 p, Vector3 n)
    {
        if (MathF.Abs(n.Y) > 0.7f) return new Vector2(p.X, p.Z);
        var t = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n));
        return new Vector2(Vector3.Dot(p, t), p.Y);
    }

    // ---------------------------------------------------------------- collision

    /// <summary>Gives this builder its own collision shape: after the first call, render triangles no longer collide.</summary>
    public void CollisionTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        _customCollision = true;
        uint i = (uint)_collisionP.Count;
        _collisionP.Add(Lp(a)); _collisionP.Add(Lp(b)); _collisionP.Add(Lp(c));
        _collisionI.Add(i); _collisionI.Add(i + 1); _collisionI.Add(i + 2);
    }

    public void CollisionQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        CollisionTriangle(a, b, c);
        CollisionTriangle(a, c, d);
    }

    // ---------------------------------------------------------------- output

    /// <summary>The finished meshes in world space (through <paramref name="world"/>), UVs scaled by each material's
    /// tile size, and the collision triangles.</summary>
    public BuildResult Finish(Matrix4x4 world, Func<string, float> tileSize)
    {
        var result = new BuildResult();
        Matrix4x4.Invert(world, out var inv);
        var normalMatrix = Matrix4x4.Transpose(inv);
        foreach (var (key, s) in _sections)
        {
            if (s.I.Count == 0) continue;
            float tile = BuildResult.HasModelUv(key) ? 1f : MathF.Max(1e-3f, tileSize?.Invoke(BuildResult.MaterialOf(key)) ?? 1f);
            var data = new MeshData
            {
                Positions = s.P.Select(p => Vector3.Transform(p, world)).ToArray(),
                Normals = s.N.Select(n => MathUtil.SafeNormalize(Vector3.TransformNormal(n, normalMatrix), Vector3.UnitY)).ToArray(),
                Uvs = s.Uv.Select(u => u / tile).ToArray(),
                Indices = s.I.ToArray(),
            };
            result.Sections[key] = data;
        }
        if (_customCollision)
        {
            result.CollisionPositions = _collisionP.Select(p => Vector3.Transform(p, world)).ToArray();
            result.CollisionIndices = _collisionI.ToArray();
        }
        else
        {
            var p = new List<Vector3>();
            var idx = new List<uint>();
            foreach (var data in result.Sections.Values)
            {
                uint first = (uint)p.Count;
                p.AddRange(data.Positions);
                idx.AddRange(data.Indices.Select(i => i + first));
            }
            result.CollisionPositions = p.ToArray();
            result.CollisionIndices = idx.ToArray();
        }
        return result;
    }
}

/// <summary>What a builder made: world-space meshes per material reference (and piece), and its collision triangles.</summary>
public sealed class BuildResult
{
    /// <summary>By key: the material reference, with "|piece" for pieces after the first and "|model" for model meshes
    /// (their own UVs); see <see cref="MaterialOf"/>.</summary>
    public readonly Dictionary<string, MeshData> Sections = new();

    public static string Key(string material, int piece, bool modelUv) =>
        material + (piece != 0 ? $"|{piece}" : "") + (modelUv ? "|model" : "");
    public static string MaterialOf(string key) => key.Split('|')[0];
    /// <summary>Which piece a key's faces belong to (0 for the first).</summary>
    public static int PieceOf(string key)
    {
        var parts = key.Split('|');
        for (int i = 1; i < parts.Length; i++)
            if (int.TryParse(parts[i], out int piece)) return piece;
        return 0;
    }
    public static bool HasModelUv(string key) => key.EndsWith("|model", StringComparison.Ordinal);
    public Vector3[] CollisionPositions = [];
    public uint[] CollisionIndices = [];

    public int TriangleCount => Sections.Values.Sum(s => s.Indices.Length / 3);

    public Aabb Bounds
    {
        get
        {
            var b = Aabb.Empty;
            foreach (var s in Sections.Values)
                foreach (var p in s.Positions) b.Include(p);
            return b;
        }
    }
}

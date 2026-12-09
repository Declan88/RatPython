using System.Numerics;

namespace Rat.Building;

/// <summary>Solid shapes the build tools share: boxes, beams, cylinders, spheres, and profiles swept along paths.</summary>
public static class Shapes
{
    /// <summary>A box from its centre, half sizes and axes (unit, at right angles).</summary>
    public static void Box(this MeshBuilder mesh, string material, Vector3 centre, Vector3 half, Vector3 ax, Vector3 ay, Vector3 az,
        bool bottom = true, bool top = true)
    {
        Vector3 C(float x, float y, float z) => centre + ax * (x * half.X) + ay * (y * half.Y) + az * (z * half.Z);
        if (top) mesh.Quad(material, C(-1, 1, -1), C(1, 1, -1), C(1, 1, 1), C(-1, 1, 1), ay);
        if (bottom) mesh.Quad(material, C(-1, -1, -1), C(1, -1, -1), C(1, -1, 1), C(-1, -1, 1), -ay);
        mesh.Quad(material, C(1, -1, -1), C(1, 1, -1), C(1, 1, 1), C(1, -1, 1), ax);
        mesh.Quad(material, C(-1, -1, -1), C(-1, 1, -1), C(-1, 1, 1), C(-1, -1, 1), -ax);
        mesh.Quad(material, C(-1, -1, 1), C(1, -1, 1), C(1, 1, 1), C(-1, 1, 1), az);
        mesh.Quad(material, C(-1, -1, -1), C(1, -1, -1), C(1, 1, -1), C(-1, 1, -1), -az);
    }

    /// <summary>An upright axis-aligned box.</summary>
    public static void Box(this MeshBuilder mesh, string material, Vector3 centre, Vector3 half, bool bottom = true, bool top = true) =>
        mesh.Box(material, centre, half, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, bottom, top);

    /// <summary>A beam from <paramref name="a"/> to <paramref name="b"/> with a rectangular cross-section, kept
    /// upright (its sides vertical) unless it runs straight up.</summary>
    public static void Beam(this MeshBuilder mesh, string material, Vector3 a, Vector3 b, float width, float height)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1e-5f) return;
        d /= len;
        var side = Vector3.Cross(Vector3.UnitY, d);
        side = side.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(side);
        var up = Vector3.Cross(d, side);
        mesh.Box(material, (a + b) * 0.5f, new Vector3(width * 0.5f, height * 0.5f, len * 0.5f), side, up, d);
    }

    /// <summary>A cylinder from <paramref name="a"/> to <paramref name="b"/>, smooth-shaded, with end caps.</summary>
    public static void Cylinder(this MeshBuilder mesh, string material, Vector3 a, Vector3 b, float radius, int sides = 12, bool caps = true)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1e-5f || radius <= 0) return;
        d /= len;
        var x = Vector3.Cross(MathF.Abs(d.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY, d);
        x = Vector3.Normalize(x);
        var y = Vector3.Cross(d, x);
        sides = Math.Max(3, sides);
        Vector3 Dir(int i) => x * MathF.Cos(MathF.Tau * i / sides) + y * MathF.Sin(MathF.Tau * i / sides);
        float arc = MathF.Tau * radius / sides;
        for (int i = 0; i < sides; i++)
        {
            var n0 = Dir(i);
            var n1 = Dir(i + 1);
            mesh.Quad(material, a + n0 * radius, a + n1 * radius, b + n1 * radius, b + n0 * radius, n0 + n1,
                new(i * arc, 0), new((i + 1) * arc, 0), new((i + 1) * arc, len), new(i * arc, len), [n0, n1, n1, n0]);
        }
        if (!caps) return;
        for (int i = 0; i < sides; i++)
        {
            var p0 = Dir(i) * radius;
            var p1 = Dir(i + 1) * radius;
            mesh.Triangle(material, a, a + p0, a + p1, -d, Vector2.Zero, new(Vector3.Dot(p0, x), Vector3.Dot(p0, y)), new(Vector3.Dot(p1, x), Vector3.Dot(p1, y)));
            mesh.Triangle(material, b, b + p0, b + p1, d, Vector2.Zero, new(Vector3.Dot(p0, x), Vector3.Dot(p0, y)), new(Vector3.Dot(p1, x), Vector3.Dot(p1, y)));
        }
    }

    /// <summary>An ellipsoid (a sphere when the radii match), smooth-shaded.</summary>
    public static void Ellipsoid(this MeshBuilder mesh, string material, Vector3 centre, Vector3 radii, int sides = 16)
    {
        sides = Math.Max(4, sides);
        int rings = Math.Max(2, sides / 2);
        Vector3 N(int i, int j)
        {
            float lat = MathF.PI * j / rings - MathF.PI / 2, lon = MathF.Tau * i / sides;
            return new Vector3(MathF.Cos(lat) * MathF.Cos(lon), MathF.Sin(lat), MathF.Cos(lat) * MathF.Sin(lon));
        }
        Vector3 P(Vector3 n) => centre + n * radii;
        Vector3 Nrm(Vector3 n) => Vector3.Normalize(n / Vector3.Max(radii, new Vector3(1e-4f)));
        float r = (radii.X + radii.Z) * 0.5f;
        for (int j = 0; j < rings; j++)
            for (int i = 0; i < sides; i++)
            {
                var a = N(i, j);
                var b = N(i + 1, j);
                var c = N(i + 1, j + 1);
                var d = N(i, j + 1);
                Vector2 Uv(int ii, int jj) => new(MathF.Tau * r * ii / sides, MathF.PI * radii.Y * jj / rings);
                mesh.Quad(material, P(a), P(b), P(c), P(d), a + b + c + d, Uv(i, j), Uv(i + 1, j), Uv(i + 1, j + 1), Uv(i, j + 1),
                    [Nrm(a), Nrm(b), Nrm(c), Nrm(d)]);
            }
    }

    /// <summary>A cross-section swept along a path. <paramref name="profile"/> points are (to the left of the path,
    /// height); faces turn toward (<paramref name="inward"/>) or away from <paramref name="centre"/> in the
    /// profile's plane. Smooth profiles and arcs in the path get smooth normals. UVs: (along the path, along the
    /// profile) in metres.</summary>
    public static void Sweep(this MeshBuilder mesh, string material, FlatPath path, IReadOnlyList<Vector2> profile, bool profileClosed,
        Vector2 centre, bool inward, bool smoothProfile, float baseY = 0f)
    {
        int n = path.Count, m = profile.Count;
        if (n < 2 || m < 2) return;
        // Per path point: where each profile offset lands (mitred), and the sideways direction for normals.
        var lines = profile.Select(q => PathMath.Offset(path.Points, path.Closed, q.X)).ToList();
        var unit = PathMath.Offset(path.Points, path.Closed, 1f);
        var mitre = new Vector2[n];
        for (int i = 0; i < n; i++) mitre[i] = unit[i] - path.Points[i];

        // Profile normals (pointing out of or into the shape) and lengths along it.
        int segs = profileClosed ? m : m - 1;
        var segNormal = new Vector2[segs];
        for (int k = 0; k < segs; k++)
        {
            var a = profile[k];
            var b = profile[(k + 1) % m];
            var nrm = PathMath.Left(PathMath.Dir(a, b));
            var away = (a + b) * 0.5f - centre;
            if (Vector2.Dot(nrm, away) < 0) nrm = -nrm;
            segNormal[k] = inward ? -nrm : nrm;
        }
        var v = new float[m + 1];
        for (int k = 0; k < m; k++) v[k + 1] = v[k] + Vector2.Distance(profile[k], profile[(k + 1) % m]);
        Vector2 VertexNormal(int k, int seg)
        {
            if (!smoothProfile) return segNormal[seg];
            int prev = k == 0 ? (profileClosed ? segs - 1 : -1) : k - 1;
            int next = k < segs ? k : (profileClosed ? 0 : -1);
            var sum = (prev >= 0 ? segNormal[prev] : Vector2.Zero) + (next >= 0 ? segNormal[next] : Vector2.Zero);
            return sum.LengthSquared() > 1e-8f ? Vector2.Normalize(sum) : segNormal[seg];
        }

        for (int s = 0; s < path.Segments; s++)
        {
            int i = s, j = (s + 1) % n;
            var segLeft = PathMath.Left(PathMath.Dir(path.Points[i], path.Points[j]));
            var leftI = path.Smooth[i] ? Vector2.Normalize(mitre[i]) : segLeft;
            var leftJ = path.Smooth[j] ? Vector2.Normalize(mitre[j]) : segLeft;
            float u0 = path.SegmentU0(s), u1 = path.SegmentU1(s);
            for (int k = 0; k < segs; k++)
            {
                int k1 = (k + 1) % m;
                Vector3 P(int pi, int pk) => PathMath.To3(lines[pk][pi], baseY + profile[pk].Y);
                Vector3 Nrm(Vector2 left, Vector2 pn) => Vector3.Normalize(PathMath.To3(left * pn.X, 0) + Vector3.UnitY * pn.Y);
                var na = VertexNormal(k, k);
                var nb = VertexNormal(k + 1 == m ? 0 : k + 1, k);
                var facing = Nrm(segLeft, segNormal[k]);
                mesh.Quad(material, P(i, k), P(j, k), P(j, k1), P(i, k1), facing,
                    new(u0, v[k]), new(u1, v[k]), new(u1, v[k + 1]), new(u0, v[k + 1]),
                    [Nrm(leftI, na), Nrm(leftJ, na), Nrm(leftJ, nb), Nrm(leftI, nb)]);
            }
        }
    }

    /// <summary>The profile's position at one end of a path, in 3D: for end caps.</summary>
    public static Vector3 ProfilePoint(FlatPath path, bool end, Vector2 q, float baseY = 0f)
    {
        int i = end ? path.Count - 1 : 0;
        var line = PathMath.Offset(path.Points, path.Closed, q.X);
        return PathMath.To3(line[i], baseY + q.Y);
    }
}

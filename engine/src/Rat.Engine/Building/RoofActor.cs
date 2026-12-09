using System.Numerics;
using Rat.Objects;

namespace Rat.Building;

/// <summary>The shape of a roof. None: no roof at all (a building open to the sky: ruins, yards, walled pens).</summary>
public enum RoofShape { Flat, Shed, Gable, Hip, None }

/// <summary>Materials of a roof: the top, the underside (soffits), the edges (fascia, verges) and the walls a gable
/// or shed roof closes off.</summary>
public readonly record struct RoofMaterials(string Top, string Under, string Edge, string Gable);

/// <summary>
/// Roofs over a rectangle: flat, shed (one slope rising toward -Z), gable (ridge along X) and hip (four slopes; the
/// ridge along the longer side). Built in the rectangle's own space: X across its width, Z across its depth, centred, with
/// y = 0 where the roof meets the wall tops. The overhang carries every slope on past the walls.
/// </summary>
public static class RoofGeometry
{
    /// <summary>How high the roof rises above the wall tops.</summary>
    public static float Rise(RoofShape shape, float width, float depth, float pitchDegrees)
    {
        float t = MathF.Tan(Math.Clamp(pitchDegrees, 1f, 75f) * MathF.PI / 180f);
        return shape switch
        {
            RoofShape.Shed => depth * t,
            RoofShape.Gable => depth * 0.5f * t,
            RoofShape.Hip => MathF.Min(width, depth) * 0.5f * t,
            _ => 0f,
        };
    }

    public static void Build(MeshBuilder mesh, RoofShape shape, float width, float depth, float pitchDegrees, float overhang, float thickness,
        RoofMaterials m, bool gableWalls = true)
    {
        if (width <= 0.01f || depth <= 0.01f || shape == RoofShape.None) return;
        if (shape == RoofShape.Hip && width < depth)
        {
            // Build it with the ridge along X, turned a quarter.
            var saved = mesh.Local;
            mesh.Local = Matrix4x4.CreateRotationY(MathF.PI / 2) * saved;
            Build(mesh, shape, depth, width, pitchDegrees, overhang, thickness, m, gableWalls);
            mesh.Local = saved;
            return;
        }
        float t = MathF.Tan(Math.Clamp(pitchDegrees, 1f, 75f) * MathF.PI / 180f);
        float hw = width * 0.5f, hd = depth * 0.5f, o = MathF.Max(0, overhang);
        float ex = hw + o, ez = hd + o;      // the eave rectangle
        float drop = o * t;                  // eaves sit lower than the wall tops by the overhang's fall
        thickness = MathF.Max(0.01f, thickness);
        var tops = new List<Vector3[]>();
        switch (shape)
        {
            case RoofShape.Flat:
                tops.Add([new(-ex, thickness, ez), new(ex, thickness, ez), new(ex, thickness, -ez), new(-ex, thickness, -ez)]);
                break;
            case RoofShape.Shed:
            {
                float high = depth * t + drop;
                tops.Add([new(-ex, -drop, ez), new(ex, -drop, ez), new(ex, high, -ez), new(-ex, high, -ez)]);
                if (gableWalls)
                {
                    Vector2[] side = [new(0, 0), new(depth, 0), new(depth, depth * t)];
                    mesh.VerticalPolygon(m.Gable, side, new(-hw, 0, hd), -Vector3.UnitZ, -Vector3.UnitX);
                    mesh.VerticalPolygon(m.Gable, side, new(hw, 0, hd), -Vector3.UnitZ, Vector3.UnitX);
                    mesh.Quad(m.Gable, new(-hw, 0, -hd), new(hw, 0, -hd), new(hw, depth * t, -hd), new(-hw, depth * t, -hd), -Vector3.UnitZ);
                }
                break;
            }
            case RoofShape.Gable:
            {
                float ridge = hd * t;
                tops.Add([new(-ex, -drop, ez), new(ex, -drop, ez), new(ex, ridge, 0), new(-ex, ridge, 0)]);
                tops.Add([new(ex, -drop, -ez), new(-ex, -drop, -ez), new(-ex, ridge, 0), new(ex, ridge, 0)]);
                if (gableWalls)
                {
                    Vector2[] side = [new(0, 0), new(depth, 0), new(hd, ridge)];
                    mesh.VerticalPolygon(m.Gable, side, new(-hw, 0, hd), -Vector3.UnitZ, -Vector3.UnitX);
                    mesh.VerticalPolygon(m.Gable, side, new(hw, 0, hd), -Vector3.UnitZ, Vector3.UnitX);
                }
                break;
            }
            case RoofShape.Hip:
            {
                float ridge = hd * t, rx = hw - hd;   // the ridge runs between x = ±rx
                tops.Add([new(-ex, -drop, ez), new(ex, -drop, ez), new(rx, ridge, 0), new(-rx, ridge, 0)]);
                tops.Add([new(ex, -drop, -ez), new(-ex, -drop, -ez), new(-rx, ridge, 0), new(rx, ridge, 0)]);
                tops.Add([new(ex, -drop, ez), new(ex, -drop, -ez), new(rx, ridge, 0)]);
                tops.Add([new(-ex, -drop, -ez), new(-ex, -drop, ez), new(-rx, ridge, 0)]);
                break;
            }
        }

        // Slopes, their undersides (the roof's thickness measured square to the slope), and the edges round them.
        foreach (var poly in tops)
        {
            var n = Vector3.Normalize(Vector3.Cross(poly[1] - poly[0], poly[2] - poly[0]));
            if (n.Y < 0) n = -n;
            float down = shape == RoofShape.Flat ? thickness : thickness / MathF.Max(0.2f, n.Y);
            Face(mesh, m.Top, poly, n, 0f);
            Face(mesh, m.Under, poly, -n, -down);
        }
        foreach (var (a, b, n) in OpenEdges(tops))
        {
            var mid = (a + b) * 0.5f;
            var outward = new Vector3(mid.X, 0, mid.Z);
            float down = shape == RoofShape.Flat ? thickness : thickness / MathF.Max(0.2f, n.Y);
            var d = new Vector3(0, -down, 0);
            float len = Vector3.Distance(a, b);
            mesh.Quad(m.Edge, a + d, b + d, b, a, outward, new(0, 0), new(len, 0), new(len, down), new(0, down));
        }
    }

    /// <summary>A flat face, its texture laid along the slope (u level, v up the slope, in metres).</summary>
    static void Face(MeshBuilder mesh, string material, Vector3[] poly, Vector3 facing, float lift)
    {
        var up = Vector3.UnitY;
        var n = Vector3.Normalize(facing);
        var level = Vector3.Cross(up, n);
        level = level.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(level);
        var slope = Vector3.Cross(n, level);
        Vector2 Uv(Vector3 p) => new(Vector3.Dot(p, level), Vector3.Dot(p, slope));
        var lifted = poly.Select(p => p + new Vector3(0, lift, 0)).ToArray();
        if (lifted.Length == 3) mesh.Triangle(material, lifted[0], lifted[1], lifted[2], facing, Uv(lifted[0]), Uv(lifted[1]), Uv(lifted[2]));
        else mesh.Quad(material, lifted[0], lifted[1], lifted[2], lifted[3], facing, Uv(lifted[0]), Uv(lifted[1]), Uv(lifted[2]), Uv(lifted[3]));
    }

    /// <summary>Edges of the slopes not shared with another slope (eaves and verges), with their slope's normal.</summary>
    static List<(Vector3 a, Vector3 b, Vector3 n)> OpenEdges(List<Vector3[]> polys)
    {
        var edges = new List<(Vector3 a, Vector3 b, Vector3 n)>();
        foreach (var poly in polys)
        {
            var n = Vector3.Normalize(Vector3.Cross(poly[1] - poly[0], poly[2] - poly[0]));
            if (n.Y < 0) n = -n;
            for (int i = 0; i < poly.Length; i++) edges.Add((poly[i], poly[(i + 1) % poly.Length], n));
        }
        static bool Same(Vector3 p, Vector3 q) => Vector3.DistanceSquared(p, q) < 1e-6f;
        bool Shared(int i)
        {
            for (int j = 0; j < edges.Count; j++)
                if (j != i && (Same(edges[i].a, edges[j].b) && Same(edges[i].b, edges[j].a) || Same(edges[i].a, edges[j].a) && Same(edges[i].b, edges[j].b)))
                    return true;
            return false;
        }
        return edges.Where((_, i) => !Shared(i)).ToList();
    }
}

/// <summary>A roof over a rectangle centred on the actor: its bottom edge at the actor's height, where it meets
/// the wall tops.</summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Roof")]
public partial class RoofActor : BuilderActor
{
    [Property(Category = "Roof")] public RoofShape Shape = RoofShape.Gable;
    /// <summary>Along X (a gable's ridge runs this way).</summary>
    [Property(Category = "Roof", Min = 0.1)] public float Width = 8f;
    [Property(Category = "Roof", Min = 0.1)] public float Depth = 6f;
    [Property(Category = "Roof", Min = 1, Max = 75)] public float Pitch = 30f;
    [Property(Category = "Roof", Min = 0)] public float Overhang = 0.3f;
    [Property(Category = "Roof", Min = 0.01)] public float Thickness = 0.15f;
    /// <summary>Close the triangle (gable) or the high side (shed) under the roof down to the wall tops.</summary>
    [Property(Category = "Roof")] public bool GableWalls = true;
    [Property(Category = "Materials")] public string Material = "";
    /// <summary>The underside (empty: <see cref="Material"/>).</summary>
    [Property(Category = "Materials")] public string UnderMaterial = "";
    [Property(Category = "Materials")] public string EdgeMaterial = "";
    [Property(Category = "Materials")] public string GableMaterial = "";

    protected override void Build(MeshBuilder mesh)
    {
        string Or(string s, string f) => string.IsNullOrEmpty(s) ? f : s;
        string under = Or(UnderMaterial, Material);
        RoofGeometry.Build(mesh, Shape, Width, Depth, Pitch, Overhang, Thickness,
            new RoofMaterials(Material, under, Or(EdgeMaterial, under), Or(GableMaterial, Material)), GableWalls);
    }
}

using System.Numerics;
using Rat.Objects;

namespace Rat.Building;

/// <summary>
/// An arch or tunnel: an opening's shape (square, arched or round) with a shell around it, swept along a path. A
/// short straight path is a free-standing archway or gate; a long or bent one is a tunnel, underpass or pipe.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Arch & tunnel")]
public partial class TunnelActor : BuilderActor
{
    /// <summary>The middle of the floor, along the way through.</summary>
    [Property(Category = "Tunnel")] public List<PathPoint> Points = [new(0, 0), new(0, -6)];
    [Property(Category = "Tunnel")] public OpeningShape Shape = OpeningShape.Arch;
    /// <summary>The opening, inside the shell.</summary>
    [Property(Category = "Tunnel", Min = 0.2)] public float Width = 3f;
    [Property(Category = "Tunnel", Min = 0.2)] public float Height = 3.5f;
    [Property(Category = "Tunnel", Min = 0.02)] public float Thickness = 0.4f;
    /// <summary>A floor inside (off when it stands on other ground).</summary>
    [Property(Category = "Tunnel")] public bool Floor;
    [Property(Category = "Materials")] public string InsideMaterial = "";
    [Property(Category = "Materials")] public string OutsideMaterial = "";
    /// <summary>The ends and the shell's feet.</summary>
    [Property(Category = "Materials")] public string EdgeMaterial = "";
    [Property(Category = "Materials")] public string FloorMaterial = "";

    /// <summary>The opening's outline, (to the left, height), from the right foot over the top to the left foot (a
    /// round one closes on itself). <paramref name="grow"/> widens it on every side (the shell's outside).</summary>
    public static List<Vector2> Profile(OpeningShape shape, float width, float height, float grow)
    {
        float hw = width * 0.5f + grow;
        var pts = new List<Vector2>();
        const int arc = 16;
        switch (shape)
        {
            case OpeningShape.Rectangle:
                pts.AddRange([new(-hw, 0), new(-hw, height + grow), new(hw, height + grow), new(hw, 0)]);
                break;
            case OpeningShape.Arch:
            {
                // Straight sides, then a half ellipse (a half circle when the opening is tall enough).
                float rise = MathF.Min(width * 0.5f, height) + grow;
                float spring = height + grow - rise;
                pts.Add(new(-hw, 0));
                for (int i = 0; i <= arc; i++)
                    pts.Add(new(-MathF.Cos(MathF.PI * i / arc) * hw, spring + MathF.Sin(MathF.PI * i / arc) * rise));
                pts.Add(new(hw, 0));
                break;
            }
            case OpeningShape.Round:
            {
                float ry = height * 0.5f + grow, cy = height * 0.5f;
                for (int i = 0; i < arc * 2; i++)
                {
                    float a = -MathF.PI / 2 - MathF.Tau * i / (arc * 2);
                    pts.Add(new(MathF.Cos(a) * hw, cy + MathF.Sin(a) * ry));
                }
                break;
            }
        }
        // Drop repeats (a half circle's springing point lands on the side's top).
        for (int i = pts.Count - 1; i > 0; i--)
            if (Vector2.DistanceSquared(pts[i], pts[i - 1]) < 1e-8f) pts.RemoveAt(i);
        return pts;
    }

    protected override void Build(MeshBuilder mesh)
    {
        var path = PathMath.Flatten(Points, false);
        if (path.Count < 2) return;
        bool round = Shape == OpeningShape.Round;
        var inner = Profile(Shape, Width, Height, 0f);
        var outer = Profile(Shape, Width, Height, Thickness);
        var centre = new Vector2(0, Height * 0.5f);
        string edge = string.IsNullOrEmpty(EdgeMaterial) ? OutsideMaterial : EdgeMaterial;
        bool smooth = Shape != OpeningShape.Rectangle;
        mesh.Sweep(InsideMaterial, path, inner, round, centre, inward: true, smooth);
        mesh.Sweep(OutsideMaterial, path, outer, round, centre, inward: false, smooth);

        // Ends: the band between the opening and the outside, at both ends of the path.
        foreach (bool end in new[] { false, true })
        {
            int i = end ? path.Count - 1 : 0;
            var d = end ? PathMath.Dir(path.Points[i - 1], path.Points[i]) : -PathMath.Dir(path.Points[0], path.Points[1]);
            var facing = PathMath.To3(d, 0);
            int n = inner.Count;
            int segs = round ? n : n - 1;
            for (int k = 0; k < segs; k++)
            {
                int k1 = (k + 1) % n;
                mesh.Quad(edge, Shapes.ProfilePoint(path, end, inner[k]), Shapes.ProfilePoint(path, end, inner[k1]),
                    Shapes.ProfilePoint(path, end, outer[k1]), Shapes.ProfilePoint(path, end, outer[k]), facing);
            }
        }
        if (!round)
        {
            // The shell's feet, along each side.
            var feet = new List<Vector2> { inner[^1], outer[^1] };
            mesh.Sweep(edge, path, feet, false, new Vector2(0, 1), inward: false, smoothProfile: false);
            feet = [outer[0], inner[0]];
            mesh.Sweep(edge, path, feet, false, new Vector2(0, 1), inward: false, smoothProfile: false);
            if (Floor) mesh.Sweep(string.IsNullOrEmpty(FloorMaterial) ? InsideMaterial : FloorMaterial, path,
                [inner[0], inner[^1]], false, new Vector2(0, 1), inward: true, smoothProfile: false);
        }
    }
}

using System.Numerics;
using Rat.Objects;

namespace Rat.Building;

public enum BrushShape { Box, Cylinder, Wedge, Sphere }

/// <summary>
/// A plain solid: box, cylinder, wedge (a ramp rising toward the actor's forward, -Z) or sphere, sitting on the
/// actor's origin (centred across, bottom at y = 0). For blocking out, plinths, pillars, ramps and the odd dome.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Brush")]
public partial class BrushActor : BuilderActor
{
    [Property(Category = "Brush")] public BrushShape Shape;
    /// <summary>Width (X), height (Y) and depth (Z).</summary>
    [Property(Category = "Brush")] public Vector3 Size = new(2, 2, 2);
    /// <summary>Sides of a cylinder or sphere.</summary>
    [Property(Category = "Brush", Min = 3, Max = 64)] public int Sides = 16;
    [Property(Category = "Materials")] public string Material = "";
    /// <summary>The top (empty: <see cref="Material"/>).</summary>
    [Property(Category = "Materials")] public string TopMaterial = "";

    protected override void Build(MeshBuilder mesh)
    {
        var s = Vector3.Max(Size, new Vector3(0.01f));
        var h = s * 0.5f;
        string top = string.IsNullOrEmpty(TopMaterial) ? Material : TopMaterial;
        switch (Shape)
        {
            case BrushShape.Box:
                mesh.Box(Material, new Vector3(0, h.Y, 0), h, top: false);
                mesh.Quad(top, new(-h.X, s.Y, -h.Z), new(h.X, s.Y, -h.Z), new(h.X, s.Y, h.Z), new(-h.X, s.Y, h.Z), Vector3.UnitY);
                break;
            case BrushShape.Cylinder:
            {
                int n = Math.Max(3, Sides);
                var ring = Enumerable.Range(0, n).Select(i => new Vector2(MathF.Cos(MathF.Tau * i / n) * h.X, MathF.Sin(MathF.Tau * i / n) * h.Z)).ToList();
                for (int i = 0; i < n; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + 1) % n];
                    var na = Vector3.Normalize(new Vector3(a.X / (h.X * h.X), 0, a.Y / (h.Z * h.Z)));
                    var nb = Vector3.Normalize(new Vector3(b.X / (h.X * h.X), 0, b.Y / (h.Z * h.Z)));
                    float ua = i * MathF.Tau * (h.X + h.Z) * 0.5f / n, ub = (i + 1) * MathF.Tau * (h.X + h.Z) * 0.5f / n;
                    mesh.Quad(Material, PathMath.To3(a, 0), PathMath.To3(b, 0), PathMath.To3(b, s.Y), PathMath.To3(a, s.Y), na + nb,
                        new(ua, 0), new(ub, 0), new(ub, s.Y), new(ua, s.Y), [na, nb, nb, na]);
                }
                mesh.HorizontalPolygon(top, ring, null, s.Y, true);
                mesh.HorizontalPolygon(Material, ring, null, 0, false);
                break;
            }
            case BrushShape.Wedge:
            {
                // Low edge at +Z (the front), high edge at -Z.
                Vector3 P(float x, float y, float z) => new(x * h.X, y, z * h.Z);
                mesh.Quad(top, P(-1, 0, 1), P(1, 0, 1), P(1, s.Y, -1), P(-1, s.Y, -1), new Vector3(0, s.Z, s.Y));
                mesh.Quad(Material, P(-1, 0, -1), P(1, 0, -1), P(1, s.Y, -1), P(-1, s.Y, -1), -Vector3.UnitZ);
                mesh.Quad(Material, P(-1, 0, 1), P(1, 0, 1), P(1, 0, -1), P(-1, 0, -1), -Vector3.UnitY);
                Vector2[] side = [new(0, 0), new(s.Z, 0), new(s.Z, s.Y)];
                mesh.VerticalPolygon(Material, side, P(-1, 0, 1), -Vector3.UnitZ, -Vector3.UnitX);
                mesh.VerticalPolygon(Material, side, P(1, 0, 1), -Vector3.UnitZ, Vector3.UnitX);
                break;
            }
            case BrushShape.Sphere:
                mesh.Ellipsoid(Material, new Vector3(0, h.Y, 0), h, Math.Max(4, Sides));
                break;
        }
    }
}

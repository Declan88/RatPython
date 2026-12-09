using System.Numerics;
using Rat.Objects;

namespace Rat.Building;

public enum StairShape { Straight, L, U, Spiral }

/// <summary>
/// Stairs climbing away from the actor's origin along its forward (-Z): straight, L (a quarter turn at a landing),
/// U (a half turn: the second flight comes back beside the first) or spiral (round a column at the origin). The step
/// count comes from the height and the tallest step allowed; collision is a smooth ramp over the step noses, so
/// characters walk up without catching on each riser.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Stairs")]
public partial class StairsActor : BuilderActor
{
    [Property(Category = "Stairs")] public StairShape Shape;
    [Property(Category = "Stairs", Min = 0.05)] public float Height = 3f;
    [Property(Category = "Stairs", Min = 0.2)] public float Width = 1.2f;
    /// <summary>Tallest step allowed; steps are all the same height, no taller than this.</summary>
    [Property(Category = "Stairs", Min = 0.05)] public float MaxRise = 0.18f;
    /// <summary>Depth of each step (at the middle of a spiral's steps).</summary>
    [Property(Category = "Stairs", Min = 0.1)] public float Run = 0.28f;
    /// <summary>L and U stairs turn left (else right); spiral stairs climb anticlockwise seen from above (else clockwise).</summary>
    [Property(Category = "Stairs")] public bool TurnLeft = true;
    /// <summary>A spiral's central column (0: none, the steps meet in the middle).</summary>
    [Property(Category = "Stairs", Min = 0)] public float ColumnRadius = 0.12f;
    [Property(Category = "Materials")] public string Material = "";
    /// <summary>The sides, back, landings' sides and the column (empty: <see cref="Material"/>).</summary>
    [Property(Category = "Materials")] public string SideMaterial = "";

    public int StepCount => Math.Max(1, (int)MathF.Ceiling(Height / MathF.Max(0.01f, MaxRise) - 1e-4f));
    /// <summary>How far a straight flight reaches forward.</summary>
    public float Length => StepCount * Run;

    string Side => string.IsNullOrEmpty(SideMaterial) ? Material : SideMaterial;

    protected override void Build(MeshBuilder mesh)
    {
        int n = StepCount;
        float rise = Height / n;
        if (Shape == StairShape.Spiral)
        {
            Spiral(mesh, n, rise);
            return;
        }
        if (Shape == StairShape.Straight || n < 2)
        {
            Flight(mesh, n, rise, 0f);
            return;
        }

        // Two flights with a landing between: the first takes half the steps.
        int n1 = n / 2, n2 = n - n1;
        float y0 = n1 * rise, l1 = n1 * Run, w = Width, gap = 0.1f;
        Flight(mesh, n1, rise, 0f);
        float side = TurnLeft ? -1f : 1f;
        var saved = mesh.Local;
        if (Shape == StairShape.L)
        {
            Landing(mesh, new Vector3(0, 0, -l1 - w * 0.5f), new Vector2(w, w), y0);
            mesh.Local = Matrix4x4.CreateRotationY(-side * MathF.PI / 2) * Matrix4x4.CreateTranslation(side * w * 0.5f, 0, -l1 - w * 0.5f) * saved;
        }
        else
        {
            float span = 2 * w + gap;
            Landing(mesh, new Vector3(side * (w + gap) * 0.5f, 0, -l1 - w * 0.5f), new Vector2(span, w), y0);
            mesh.Local = Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(side * (w + gap), 0, -l1) * saved;
        }
        Flight(mesh, n2, rise, y0);
        mesh.Local = saved;
    }

    /// <summary>A straight flight of <paramref name="n"/> steps from <paramref name="y0"/>, climbing -Z from the
    /// origin, centred on x = 0, solid down to the ground.</summary>
    void Flight(MeshBuilder mesh, int n, float rise, float y0)
    {
        float x0 = -Width * 0.5f, x1 = Width * 0.5f, length = n * Run, top = y0 + n * rise;
        Vector3 P(float x, float y, float d) => new(x, y, -d);
        for (int i = 0; i < n; i++)
        {
            float d0 = i * Run, d1 = (i + 1) * Run, ya = y0 + i * rise, yb = y0 + (i + 1) * rise;
            mesh.Quad(Material, P(x0, ya, d0), P(x1, ya, d0), P(x1, yb, d0), P(x0, yb, d0), Vector3.UnitZ);
            mesh.Quad(Material, P(x0, yb, d0), P(x1, yb, d0), P(x1, yb, d1), P(x0, yb, d1), Vector3.UnitY);
        }
        if (y0 > 1e-4f) mesh.Quad(Side, P(x0, 0, 0), P(x1, 0, 0), P(x1, y0, 0), P(x0, y0, 0), Vector3.UnitZ);
        mesh.Quad(Side, P(x0, 0, length), P(x1, 0, length), P(x1, top, length), P(x0, top, length), -Vector3.UnitZ);

        var profile = new List<Vector2> { new(0, 0) };
        for (int i = 0; i < n; i++)
        {
            profile.Add(new Vector2(i * Run, y0 + (i + 1) * rise));
            profile.Add(new Vector2((i + 1) * Run, y0 + (i + 1) * rise));
        }
        profile.Add(new Vector2(length, 0));
        mesh.VerticalPolygon(Side, profile, new Vector3(x0, 0, 0), -Vector3.UnitZ, -Vector3.UnitX);
        mesh.VerticalPolygon(Side, profile, new Vector3(x1, 0, 0), -Vector3.UnitZ, Vector3.UnitX);

        // Collision: a ramp from the first nose to the last, flat across the top step.
        var ramp = new List<Vector2> { new(0, 0), new(0, y0 + rise), new((n - 1) * Run, top), new(length, top), new(length, 0) };
        for (int i = ramp.Count - 1; i > 0; i--)
            if (Vector2.DistanceSquared(ramp[i], ramp[i - 1]) < 1e-8f) ramp.RemoveAt(i);
        for (int i = 0; i < ramp.Count; i++)
        {
            var a = ramp[i];
            var b = ramp[(i + 1) % ramp.Count];
            mesh.CollisionQuad(P(x0, a.Y, a.X), P(x1, a.Y, a.X), P(x1, b.Y, b.X), P(x0, b.Y, b.X));
        }
        var tris = Triangulator.Triangulate(ramp, null, out var v);
        for (int t = 0; t + 2 < tris.Count; t += 3)
            foreach (float x in new[] { x0, x1 })
                mesh.CollisionTriangle(P(x, v[tris[t]].Y, v[tris[t]].X), P(x, v[tris[t + 1]].Y, v[tris[t + 1]].X), P(x, v[tris[t + 2]].Y, v[tris[t + 2]].X));
    }

    /// <summary>A solid landing block from the ground up to <paramref name="top"/>.</summary>
    void Landing(MeshBuilder mesh, Vector3 centre, Vector2 size, float top)
    {
        var half = new Vector3(size.X * 0.5f, top * 0.5f, size.Y * 0.5f);
        mesh.Box(Side, centre + new Vector3(0, top * 0.5f, 0), half, bottom: false, top: false);
        mesh.Quad(Material, centre + new Vector3(-half.X, top, -half.Z), centre + new Vector3(half.X, top, -half.Z),
            centre + new Vector3(half.X, top, half.Z), centre + new Vector3(-half.X, top, half.Z), Vector3.UnitY);
        var c = centre + new Vector3(0, top, 0);
        mesh.CollisionQuad(c + new Vector3(-half.X, 0, -half.Z), c + new Vector3(half.X, 0, -half.Z), c + new Vector3(half.X, 0, half.Z), c + new Vector3(-half.X, 0, half.Z));
        foreach (var (a, b) in new[] { (new Vector3(-1, 0, -1), new Vector3(1, 0, -1)), (new Vector3(1, 0, -1), new Vector3(1, 0, 1)),
                     (new Vector3(1, 0, 1), new Vector3(-1, 0, 1)), (new Vector3(-1, 0, 1), new Vector3(-1, 0, -1)) })
        {
            var pa = centre + a * half;
            var pb = centre + b * half;
            mesh.CollisionQuad(pa, pb, pb + new Vector3(0, top, 0), pa + new Vector3(0, top, 0));
        }
    }

    /// <summary>Steps round a column: each a wedge from the column to the outside, a full turn every
    /// (circumference at mid-width ÷ run) steps.</summary>
    void Spiral(MeshBuilder mesh, int n, float rise)
    {
        float r0 = MathF.Max(0f, ColumnRadius), r1 = r0 + Width, mid = (r0 + r1) * 0.5f;
        float step = Run / mid * (TurnLeft ? -1f : 1f);   // radians per step; anticlockwise from above is -angle here
        Vector3 At(float r, float a, float y) => new(MathF.Cos(a) * r, y, MathF.Sin(a) * r);
        const int sub = 3;
        for (int i = 0; i < n; i++)
        {
            float a0 = i * step, a1 = (i + 1) * step, ya = i * rise, yb = (i + 1) * rise;
            // The way up at the start and end of this step.
            Vector3 Climb(float a) => Vector3.Cross(At(1, a, 0), Vector3.UnitY) * MathF.Sign(step);
            // Riser, facing back down the stairs.
            mesh.Quad(Material, At(r0, a0, ya), At(r1, a0, ya), At(r1, a0, yb), At(r0, a0, yb), -Climb(a0));
            for (int k = 0; k < sub; k++)
            {
                float b0 = a0 + (a1 - a0) * k / sub, b1 = a0 + (a1 - a0) * (k + 1) / sub;
                mesh.Quad(Material, At(r0, b0, yb), At(r1, b0, yb), At(r1, b1, yb), At(r0, b1, yb), Vector3.UnitY);
                mesh.Quad(Side, At(r0, b0, ya), At(r1, b0, ya), At(r1, b1, ya), At(r0, b1, ya), -Vector3.UnitY);
                var o0 = At(1, b0, 0);
                var o1 = At(1, b1, 0);
                mesh.Quad(Side, At(r1, b0, ya), At(r1, b1, ya), At(r1, b1, yb), At(r1, b0, yb), o0 + o1,
                    new(b0 * r1, ya), new(b1 * r1, ya), new(b1 * r1, yb), new(b0 * r1, yb), [o0, o1, o1, o0]);
                if (r0 > 1e-3f && ColumnRadius <= 1e-3f)
                    mesh.Quad(Side, At(r0, b0, ya), At(r0, b1, ya), At(r0, b1, yb), At(r0, b0, yb), -(o0 + o1));
                // Collision: the ramp through the noses (flat on the last step).
                float ca = MathF.Min(Height, yb + rise * k / sub), cb = MathF.Min(Height, yb + rise * (k + 1) / sub);
                if (i == n - 1) ca = cb = Height;
                mesh.CollisionQuad(At(r0, b0, ca), At(r1, b0, ca), At(r1, b1, cb), At(r0, b1, cb));
            }
            // The last step's back.
            if (i == n - 1) mesh.Quad(Side, At(r0, a1, ya), At(r1, a1, ya), At(r1, a1, yb), At(r0, a1, yb), Climb(a1));
        }
        mesh.CollisionQuad(At(r0, 0, 0), At(r1, 0, 0), At(r1, 0, rise), At(r0, 0, rise));
        if (ColumnRadius > 1e-3f)
        {
            mesh.Cylinder(Side, Vector3.Zero, new Vector3(0, Height + rise, 0), r0, 16);
            const int cs = 12;
            for (int k = 0; k < cs; k++)
            {
                float a = MathF.Tau * k / cs, b = MathF.Tau * (k + 1) / cs;
                mesh.CollisionQuad(At(r0, a, 0), At(r0, b, 0), At(r0, b, Height + rise), At(r0, a, Height + rise));
            }
        }
    }
}

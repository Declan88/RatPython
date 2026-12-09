using System.Numerics;
using Rat.Objects;

namespace Rat.Building;

/// <summary>A gap in a railing or fence (a gate, a way through).</summary>
[RatStruct]
public partial class RailingGap
{
    /// <summary>Middle of the gap, along the path from its start.</summary>
    [Property] public float Position = 1f;
    [Property(Min = 0.1)] public float Width = 1f;
}

/// <summary>
/// Railings and fences along a path: posts (at every corner and at most a spacing apart), rails between them, and
/// optionally a panel filling each bay (chain link, mesh, boards: give it a see-through material for wire).
/// Collision is one solid sheet along the path, so nothing slips between the rails; gaps leave both out.
/// </summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Railing & fence")]
public partial class RailingActor : BuilderActor
{
    [Property(Category = "Railing")] public List<PathPoint> Points = [new(0, 0), new(4, 0)];
    [Property(Category = "Railing")] public bool Closed;
    [Property(Category = "Railing", Min = 0.2)] public float Height = 1f;
    [Property(Category = "Railing", Min = 0.2)] public float PostSpacing = 1.5f;
    [Property(Category = "Railing", Min = 0.01)] public float PostSize = 0.06f;
    /// <summary>Rails from the top down, evenly spaced (0: posts only).</summary>
    [Property(Category = "Railing", Min = 0, Max = 10)] public int Rails = 2;
    [Property(Category = "Railing", Min = 0.01)] public float RailSize = 0.05f;
    /// <summary>Round posts and rails instead of square.</summary>
    [Property(Category = "Railing")] public bool Round = true;
    /// <summary>Fill each bay with a panel in <see cref="PanelMaterial"/>.</summary>
    [Property(Category = "Railing")] public bool Panel;
    [Property(Category = "Railing")] public List<RailingGap> Gaps = new();
    [Property(Category = "Materials")] public string PostMaterial = "";
    /// <summary>Empty: <see cref="PostMaterial"/>.</summary>
    [Property(Category = "Materials")] public string RailMaterial = "";
    [Property(Category = "Materials")] public string PanelMaterial = "";

    /// <summary>Where the posts stand, along the path (corners always get one).</summary>
    public List<float> PostPositions(FlatPath path)
    {
        var stops = new List<float> { 0f };
        for (int i = 1; i < path.Count; i++)
            if (!path.Smooth[i]) stops.Add(path.U[i]);
        stops.Add(path.Length);
        foreach (var g in Gaps)
        {
            stops.Add(g.Position - g.Width * 0.5f);
            stops.Add(g.Position + g.Width * 0.5f);
        }
        stops = stops.Where(u => u >= -1e-4f && u <= path.Length + 1e-4f).Select(u => Math.Clamp(u, 0f, path.Length)).Order().ToList();
        var posts = new List<float>();
        for (int i = 0; i < stops.Count; i++)
        {
            if (posts.Count > 0 && stops[i] - posts[^1] < 1e-3f) continue;
            if (posts.Count > 0)
            {
                // Evenly between the last post and this stop, no more than the spacing apart.
                float from = posts[^1], gap = stops[i] - from;
                int n = (int)MathF.Ceiling(gap / MathF.Max(0.2f, PostSpacing) - 1e-4f);
                for (int k = 1; k < n; k++) posts.Add(from + gap * k / n);
            }
            posts.Add(stops[i]);
        }
        if (path.Closed && posts.Count > 1 && path.Length - posts[^1] < 1e-3f) posts.RemoveAt(posts.Count - 1);
        return posts;
    }

    bool InGap(float u0, float u1) => Gaps.Any(g => u0 >= g.Position - g.Width * 0.5f - 1e-3f && u1 <= g.Position + g.Width * 0.5f + 1e-3f);

    protected override void Build(MeshBuilder mesh)
    {
        var path = PathMath.Flatten(Points, Closed && (Points.Count > 2 || Points.Count == 2 && Points.Any(p => p.Bend != 0)));
        if (path.Count < 2) return;
        string rail = string.IsNullOrEmpty(RailMaterial) ? PostMaterial : RailMaterial;
        var posts = PostPositions(path);
        Vector3 At(float u, float y) => PathMath.To3(PathMath.Sample(path, u, out _), y);

        foreach (float u in posts)
        {
            if (Round) mesh.Cylinder(PostMaterial, At(u, 0), At(u, Height), PostSize * 0.5f, 8);
            else mesh.Box(PostMaterial, At(u, Height * 0.5f), new Vector3(PostSize * 0.5f, Height * 0.5f, PostSize * 0.5f), bottom: false);
        }

        var bays = new List<(float a, float b)>();
        for (int i = 0; i + 1 < posts.Count; i++) bays.Add((posts[i], posts[i + 1]));
        if (path.Closed && posts.Count > 1) bays.Add((posts[^1], posts[0] + path.Length));
        foreach (var (a, b) in bays)
        {
            if (InGap(a, b)) continue;
            var pa = At(a, 0);
            var pb = At(b, 0);
            for (int r = 0; r < Rails; r++)
            {
                // The top rail at the top, the rest evenly below it down toward the ground.
                float topY = Height - RailSize * 0.5f;
                float y = topY - r * (topY - 0.1f) / Rails;
                var ya = pa + new Vector3(0, y, 0);
                var yb = pb + new Vector3(0, y, 0);
                if (Round) mesh.Cylinder(rail, ya, yb, RailSize * 0.5f, 8, caps: false);
                else mesh.Beam(rail, ya, yb, RailSize, RailSize);
            }
            if (Panel)
            {
                var d = Vector3.Normalize(pb - pa);
                var side = Vector3.Cross(Vector3.UnitY, d);
                float len = Vector3.Distance(pa, pb);
                // Both sides: a panel is seen from either.
                Vector3 top = new(0, Height - RailSize, 0), low = new(0, 0.05f, 0);
                mesh.Quad(PanelMaterial, pa + low, pb + low, pb + top, pa + top, side, new(0, low.Y), new(len, low.Y), new(len, top.Y), new(0, top.Y));
                mesh.Quad(PanelMaterial, pa + low, pb + low, pb + top, pa + top, -side, new(0, low.Y), new(len, low.Y), new(len, top.Y), new(0, top.Y));
            }
            // Collision: a sheet from the ground to the top along the bay.
            mesh.CollisionQuad(pa, pb, pb + new Vector3(0, Height, 0), pa + new Vector3(0, Height, 0));
        }
    }
}

using System.Numerics;
using Rat.Core;
using Rat.Framework;
using Rat.Graphics;
using Rat.Objects;
using Rat.Rhi;

namespace Rat.Building;

/// <summary>
/// Base of every build tool's actor (wall, slab, building, stairs...). It keeps only its parameters; its mesh and
/// collision are rebuilt from them in <see cref="OnConstruction"/> whenever one changes, so nothing is ever frozen
/// (non-destructive), and a level saves just the numbers. The geometry is static: lightmapped and batched like any
/// imported level mesh. Subclasses fill a <see cref="MeshBuilder"/> in local space.
/// </summary>
[RatClass(Category = "Build")]
public abstract partial class BuilderActor : Actor
{
    /// <summary>Lightmap texel density multiplier (0: lit in real time only).</summary>
    [Property(Category = "Lighting", Min = 0)] public float LightmapScale = 1f;
    [Property(Category = "Collision")] public bool Collision = true;
    /// <summary>Surface type for footsteps and impacts (empty: default).</summary>
    [Property(Category = "Collision")] public string PhysicalMaterial = "";

    /// <summary>The built meshes and collider (null before the first build or when nothing was made).</summary>
    public StaticGeometryComponent Geometry { get; private set; }
    /// <summary>What the last build made (world space).</summary>
    public BuildResult Result { get; private set; }
    public int TriangleCount => Result?.TriangleCount ?? 0;

    protected BuilderActor()
    {
        var root = CreateDefaultSubobject<SceneComponent>("Root");
        root.Mobility = Mobility.Static;
    }

    /// <summary>Adds this builder's faces, in the actor's local space (+Y up, ground at y = 0).</summary>
    protected abstract void Build(MeshBuilder mesh);

    readonly List<Actor> _generated = new();

    /// <summary>Spawns a helper actor that belongs to this builder (a ladder's climbing volume): never saved, and
    /// replaced on every rebuild.</summary>
    protected T SpawnGenerated<T>(Transform transform, string name = null) where T : Actor
    {
        if (World == null) return null;
        var actor = World.SpawnActor<T>(transform, new SpawnParameters { Owner = this, Transient = true, Name = name });
        if (actor != null) _generated.Add(actor);
        return actor;
    }

    /// <summary>Records an actor spawned some other way (by a game's factory) as this builder's helper.</summary>
    protected void AdoptGenerated(Actor actor)
    {
        if (actor != null) _generated.Add(actor);
    }

    void DestroyGenerated()
    {
        foreach (var a in _generated) a.Destroy();
        _generated.Clear();
    }

    public override void EndPlay(EndPlayReason reason)
    {
        if (reason == EndPlayReason.Destroyed) DestroyGenerated();
        base.EndPlay(reason);
    }

    public override void Destroyed()
    {
        DestroyGenerated();
        base.Destroyed();
    }

    /// <summary>Runs after the mesh is built, in world space through <paramref name="transform"/> (spawn helpers here).</summary>
    protected virtual void AfterBuild(Transform transform) { }

    readonly List<(int Piece, MeshRenderer Renderer)> _pieceRenderers = new();

    /// <summary>Whether a piece of the built mesh is drawn (all are, unless a subclass hides some: a building cut away
    /// above the storey being edited).</summary>
    public virtual bool PieceShown(int piece) => true;

    /// <summary>Applies <see cref="PieceShown"/> to the built pieces again (after what it depends on changed).</summary>
    protected void ShowPieces()
    {
        if (Geometry == null) return;
        foreach (var (piece, r) in _pieceRenderers) Geometry.SetPieceHidden(r, !PieceShown(piece));
    }

    public override void OnConstruction(Transform transform)
    {
        base.OnConstruction(transform);
        Geometry = null;
        _pieceRenderers.Clear();
        DestroyGenerated();
        var builder = new MeshBuilder();
        try
        {
            Build(builder);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException or NullReferenceException)
        {
            Log.Warn($"{this}: build failed: {e.Message}");
        }
        Result = builder.Finish(transform.ToMatrix(), BuilderMaterials.TileSize);
        AfterBuild(transform);
        if (Result.Sections.Count == 0) return;

        Geometry = AddComponent<StaticGeometryComponent>("Geometry");
        Geometry.Mobility = Mobility.Static;
        Geometry.GridAlignedLightmaps = true;   // walls, floors, roofs: their lightmap charts on whole texels
        if (GpuDevice.Current != null)
            foreach (var (key, data) in Result.Sections)
            {
                var material = BuilderMaterials.Get(BuildResult.MaterialOf(key));
                if (material.Normal != null) data.ComputeTangents();
                var r = new MeshRenderer
                {
                    Mesh = new Mesh(data), Material = material, Name = material.Name, IsStatic = true, CastShadow = material.CastShadow, Owner = this,
                };
                _pieceRenderers.Add((BuildResult.PieceOf(key), r));
                if (!PieceShown(BuildResult.PieceOf(key))) Geometry.SetPieceHidden(r, true);
                Geometry.AddPiece(r, data, LightmapScale);
            }
        if (Collision && Result.CollisionIndices.Length >= 3)
            Geometry.SetColliders([new ImportedCollisionMesh
            {
                Name = Name, Positions = Result.CollisionPositions, Indices = Result.CollisionIndices,
                PhysicalMaterial = string.IsNullOrEmpty(PhysicalMaterial) ? null : PhysicalMaterial,
            }]);
    }

}

/// <summary>A wall run along a path: straight or bent edges, mitred corners, doors and windows cut in.</summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Wall")]
public partial class WallActor : BuilderActor
{
    [Property(Category = "Wall")] public List<PathPoint> Points = [new(0, 0), new(4, 0)];
    /// <summary>Joins the last point back to the first.</summary>
    [Property(Category = "Wall")] public bool Closed;
    [Property(Category = "Wall", Min = 0.05)] public float Height = 3f;
    [Property(Category = "Wall", Min = 0.01)] public float Thickness = 0.3f;
    [Property(Category = "Wall")] public List<WallOpening> Openings = new();
    /// <summary>The face on the left when walking from the first point to the last.</summary>
    [Property(Category = "Materials")] public string LeftMaterial = "";
    [Property(Category = "Materials")] public string RightMaterial = "";
    /// <summary>Top, ends and the insides of openings.</summary>
    [Property(Category = "Materials")] public string TopMaterial = "";

    protected override void Build(MeshBuilder mesh)
    {
        // Two points close into a shape when an edge is bent (two half circles make a ring).
        var path = PathMath.Flatten(Points, Closed && (Points.Count > 2 || Points.Count == 2 && Points.Any(p => p.Bend != 0)));
        if (path.Count < 2) return;
        var spec = new WallSpec
        {
            Path = path, Height = Height, Thickness = Thickness,
            LeftMaterial = LeftMaterial, RightMaterial = RightMaterial, TopMaterial = TopMaterial,
        };
        foreach (var o in Openings) spec.Cuts.AddRange(WallCut.From(o));
        WallGeometry.Build(mesh, spec);
    }
}

/// <summary>A hole in a floor slab.</summary>
[RatStruct]
public partial class SlabHole
{
    [Property] public List<PathPoint> Points = new();
}

/// <summary>A flat slab from an outline (edges straight or bent), with holes: floors, platforms, walkways. Its top is
/// at the actor's height; raise the actor to make a platform.</summary>
[RatClass(Placeable = true, Category = "Build", DisplayName = "Floor slab")]
public partial class FloorSlabActor : BuilderActor
{
    [Property(Category = "Slab")] public List<PathPoint> Outline = [new(0, 0), new(4, 0), new(4, 4), new(0, 4)];
    [Property(Category = "Slab")] public List<SlabHole> Holes = new();
    [Property(Category = "Slab", Min = 0.01)] public float Thickness = 0.2f;
    /// <summary>Build the underside (off for slabs lying on the ground).</summary>
    [Property(Category = "Slab")] public bool BottomFace;
    [Property(Category = "Materials")] public string TopMaterial = "";
    [Property(Category = "Materials")] public string SideMaterial = "";
    [Property(Category = "Materials")] public string BottomMaterial = "";
    /// <summary>A raised kerb round the outer edge, this high (0: none).</summary>
    [Property(Category = "Edge", Min = 0)] public float Kerb;
    [Property(Category = "Edge", Min = 0.02)] public float KerbWidth = 0.15f;
    [Property(Category = "Edge")] public string KerbMaterial = "";
    /// <summary>A painted band this wide along the top of the outer edge (a hazard stripe, a platform edge; 0: none).
    /// Its texture runs along the edge.</summary>
    [Property(Category = "Edge", Min = 0)] public float EdgeStripe;
    [Property(Category = "Edge")] public string StripeMaterial = "";

    protected override void Build(MeshBuilder mesh)
    {
        var flat = PathMath.Flatten(Outline, true);
        var outer = flat.Points;
        if (outer.Count < 3) return;
        // Inward is to the right when the outline runs with its inside on the right (positive area), else left.
        float inward = PathMath.SignedArea(outer) > 0 ? -1f : 1f;
        if (Kerb > 1e-3f)
            WallGeometry.Build(mesh, new WallSpec
            {
                Path = flat, Height = Kerb, Thickness = KerbWidth, Offset = inward * KerbWidth * 0.5f, Caps = false,
                LeftMaterial = KerbMaterial, RightMaterial = KerbMaterial, TopMaterial = KerbMaterial,
            });
        if (EdgeStripe > 1e-3f)
        {
            // Inside the kerb if there is one, a hair above the top so it never fights it.
            float from = Kerb > 1e-3f ? KerbWidth : 0f;
            var a = PathMath.Offset(outer, true, inward * from);
            var b = PathMath.Offset(outer, true, inward * (from + EdgeStripe));
            for (int i = 0; i < outer.Count; i++)
            {
                int j = (i + 1) % outer.Count;
                float u0 = flat.U[i], u1 = j == 0 ? flat.Length : flat.U[j];
                mesh.Quad(StripeMaterial, PathMath.To3(a[i], 0.003f), PathMath.To3(a[j], 0.003f), PathMath.To3(b[j], 0.003f), PathMath.To3(b[i], 0.003f),
                    Vector3.UnitY, new(u0, 0), new(u1, 0), new(u1, EdgeStripe), new(u0, EdgeStripe));
            }
        }
        var holes = Holes.Select(h => (IReadOnlyList<Vector2>)PathMath.Flatten(h.Points, true).Points).Where(h => h.Count >= 3).ToList();
        mesh.HorizontalPolygon(TopMaterial, outer, holes, 0f, true);
        if (BottomFace) mesh.HorizontalPolygon(BottomMaterial, outer, holes, -Thickness, false);
        SlabSides(mesh, SideMaterial, outer, holes, -Thickness, 0f);
    }

    /// <summary>The edge faces of a slab between two heights, each facing out of the solid part.</summary>
    internal static void SlabSides(MeshBuilder mesh, string material, IReadOnlyList<Vector2> outer, IReadOnlyList<IReadOnlyList<Vector2>> holes, float bottom, float top, bool outerRing = true)
    {
        bool Solid(Vector2 p) => PathMath.PointInPolygon(p, outer) && !holes.Any(h => PathMath.PointInPolygon(p, h));
        foreach (var ring in outerRing ? holes.Prepend(outer) : holes)
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                var n = PathMath.Left(PathMath.Dir(a, b));
                if (Solid((a + b) * 0.5f + n * 0.01f)) n = -n;
                mesh.Quad(material, PathMath.To3(a, bottom), PathMath.To3(b, bottom), PathMath.To3(b, top), PathMath.To3(a, top), new Vector3(n.X, 0, n.Y));
            }
    }
}

using System.Numerics;
using Rat.Assets;
using Rat.Core;
using Rat.Graphics;


namespace Rat.Framework;

/// <summary>
/// Static level geometry made in code (an imported scene, a builder's walls): many render pieces in world space under
/// one component (one component per piece would be hundreds), registered with the RenderScene for drawing and
/// lightmapping, plus static triangle colliders.
/// </summary>
public partial class StaticGeometryComponent : PrimitiveComponent
{
    readonly List<(MeshRenderer Renderer, MeshData Data, float LightmapScale)> _pieces = new();
    readonly HashSet<MeshRenderer> _hidden = new();
    readonly List<Material> _materials = new();
    readonly List<ImportedCollisionMesh> _colliders = new();
    readonly List<PhysicsBodyId> _bodies = new();
    RenderScene _scene;
    PhysicsScene _physics;
    Aabb _bounds = Aabb.Empty;

    public IEnumerable<MeshRenderer> Pieces => _pieces.Select(p => p.Renderer);
    /// <summary>Lay this geometry's lightmap charts out on the texel grid (built geometry: flat faces, straight sides).
    /// Set before pieces are added.</summary>
    public bool GridAlignedLightmaps;
    public IReadOnlyList<ImportedCollisionMesh> Colliders => _colliders;
    public int TriangleCount => _pieces.Sum(p => p.Data.Indices.Length / 3);

    public StaticGeometryComponent()
    {
        Mobility = Mobility.Static;
    }

    public void AddPiece(MeshRenderer r, MeshData data, float lightmapScale)
    {
        _pieces.Add((r, data, lightmapScale));
        _bounds.Include(r.WorldBounds);
        r.Visible = IsVisibleInWorld && !_hidden.Contains(r);
        _scene?.AddStaticPrimitive(r, data, lightmapScale, GridAlignedLightmaps);
    }

    /// <summary>Hides one piece (a building's storeys above the one being edited) without taking it out of the scene:
    /// it still casts shadows and is still baked.</summary>
    public void SetPieceHidden(MeshRenderer r, bool hidden)
    {
        if (hidden ? !_hidden.Add(r) : !_hidden.Remove(r)) return;
        ShowPiece(r);
    }

    void ShowPiece(MeshRenderer r)
    {
        bool visible = IsVisibleInWorld && !_hidden.Contains(r);
        if (_scene != null) _scene.SetVisible(r, visible);
        else r.Visible = visible;
    }

    public void OwnMaterials(IEnumerable<Material> materials) => _materials.AddRange(materials);

    public void SetColliders(IEnumerable<ImportedCollisionMesh> colliders)
    {
        RemoveColliders();
        _colliders.Clear();
        _colliders.AddRange(colliders);
        AddColliders();
    }

    void AddColliders()
    {
        if (_physics == null) return;
        foreach (var c in _colliders)
        {
            var id = _physics.AddStaticMesh(c.Positions, c.Indices, CollisionChannels.WorldStatic, this, c.PhysicalMaterial);
            if (id.IsValid) _bodies.Add(id);
        }
    }

    void RemoveColliders()
    {
        if (_physics != null)
            foreach (var id in _bodies) _physics.RemoveBody(id);
        _bodies.Clear();
    }

    public override Aabb CalcBounds(Transform world) => _bounds;   // pieces are already in world space

    public override void OnRegister()
    {
        base.OnRegister();
        _physics = PhysicsScene.Of(World);
        AddColliders();
        _scene = RenderScene.Of(World);
        if (_scene == null) return;
        foreach (var (r, data, scale) in _pieces) _scene.AddStaticPrimitive(r, data, scale, GridAlignedLightmaps);
    }

    public override void OnUnregister()
    {
        RemoveColliders();
        _physics = null;
        if (_scene != null)
            foreach (var (r, _, _) in _pieces) _scene.RemovePrimitive(r);
        _scene = null;
        foreach (var (r, _, _) in _pieces) r.Mesh?.Dispose();
        foreach (var m in _materials) m.Dispose();
        _pieces.Clear();
        _materials.Clear();
        base.OnUnregister();
    }

    protected internal override void OnVisibilityChanged()
    {
        base.OnVisibilityChanged();
        foreach (var (r, _, _) in _pieces) ShowPiece(r);
    }
}

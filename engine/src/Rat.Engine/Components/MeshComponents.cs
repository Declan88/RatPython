using System.Runtime.InteropServices;
using System.Numerics;
using Rat.Animation;
using Rat.Assets;
using Rat.Core;
using Rat.Graphics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// A model file's GPU data, loaded once per (path, skin, nodes) and shared by every component showing it: meshes,
/// materials (components clone them to tint), the skeleton with its clips, and the optional hat parts.
/// </summary>
public sealed class ModelAsset
{
    public string Path { get; private init; }
    public Skeleton Skeleton { get; private init; }
    public readonly List<(Mesh Mesh, Material Material, string Node)> Parts = new();
    public readonly Dictionary<string, List<(Mesh Mesh, Material Material, string Node)>> Hats = new(StringComparer.OrdinalIgnoreCase);
    public Aabb Bounds = Aabb.Empty;

    static readonly Dictionary<string, ModelAsset> Cache = new();

    /// <summary>The model at <paramref name="path"/> (null if missing or broken; the reason is logged once).</summary>
    public static ModelAsset Get(string path, int skin = -1, IReadOnlyCollection<string> nodes = null)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string key = $"{Vfs.Normalize(path)}|{skin}|{(nodes == null ? "" : string.Join(",", nodes))}";
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
            ModelAsset asset = null;
            try
            {
                if (!Vfs.Exists(path)) Log.Warn($"[Model] {path}: not found");
                else asset = Load(path, skin, nodes);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
            {
                Log.Warn($"[Model] {path}: {e.Message}");
            }
            return Cache[key] = asset;
        }
    }

    /// <summary>How strongly skinned meshes apply their normal map, as a fraction of the authored strength (0 = off).
    /// Read when a model first loads.</summary>
    public static float SkinnedNormalScale = 0.35f;

    static ModelAsset Load(string path, int skin, IReadOnlyCollection<string> nodes)
    {
        var model = GltfLoader.Load(path, new GltfLoadOptions { SkinIndex = skin, Nodes = nodes, Exclude = GltfLoader.IsCollisionOnly });
        var asset = new ModelAsset { Path = path, Skeleton = model.Skeleton };
        bool gpu = Rhi.GpuDevice.Current != null;
        var materials = new Dictionary<(MaterialData, bool), Material>();
        // Skinned parts get a softer normal map: the characters' art was tuned without one (the Python skeletal shader
        // never applied it), and at full strength their fur maps come out as dark blotches.
        Material MaterialOf(ModelPart part)
        {
            var key = (part.Material, part.Skinned);
            if (materials.TryGetValue(key, out var m)) return m;
            if (!gpu) return materials[key] = new Material { Name = part.Material.Name };
            m = Material.FromData(part.Material);
            if (part.Skinned && SkinnedNormalScale <= 0f) m.Normal = null;
            else if (part.Skinned) m.NormalScale *= SkinnedNormalScale;
            return materials[key] = m;
        }
        foreach (var part in model.Parts)
        {
            var data = part.World.IsIdentity ? part.Mesh : MeshData.Merge([(part.Mesh, part.World)]);
            foreach (var p in data.Positions) asset.Bounds.Include(p);
            asset.Parts.Add((gpu ? new Mesh(data) : null, MaterialOf(part), part.NodeName));
        }
        foreach (var (hat, parts) in model.Hats)
            asset.Hats[hat] = parts.Select(p => (gpu ? new Mesh(p.Mesh) : null, MaterialOf(p), p.NodeName)).ToList();
        return asset;
    }

    /// <summary>Merges <paramref name="path"/>'s animations onto this model's skeleton (by joint name), renamed by
    /// <paramref name="rename"/> (only those listed, when given). Returns the clip names added; each file is merged
    /// once per rename table.</summary>
    public IReadOnlyList<string> LoadClips(string path, IReadOnlyDictionary<string, string> rename = null, float timeScale = 1f)
    {
        if (Skeleton == null) return [];
        string key = $"{Vfs.Normalize(path)}|{(rename == null ? "*" : string.Join(",", rename.Select(r => r.Key + "=" + r.Value)))}|{timeScale}";
        lock (_merged)
        {
            if (_merged.TryGetValue(key, out var done)) return done;
            List<string> added = [];
            try
            {
                if (Vfs.Exists(path)) added = GltfLoader.LoadClipsInto(Skeleton, path, rename, timeScale);
                else Log.Warn($"[Model] {path}: animation file not found");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
            {
                Log.Warn($"[Model] {path}: {e.Message}");
            }
            return _merged[key] = added;
        }
    }

    readonly Dictionary<string, List<string>> _merged = new();
}

/// <summary>
/// Shows a model's parts at the component (Unreal's UMeshComponent): one render proxy per part, registered with the
/// world's RenderScene. Per-instance look: a fur <see cref="Tint"/> (through the material's tint mask), the
/// specular strength, hidden-but-shadowed (a first-person body), the viewmodel layer, spawn and dissolve effects.
/// </summary>
public abstract partial class ModelComponent : PrimitiveComponent
{
    [Property(Category = "Rendering")] public string Model;
    /// <summary>Drawn in colour passes; false keeps only the shadow (your own body in first person).</summary>
    [Property(Category = "Rendering")] public bool VisibleInColor = true;
    /// <summary>A texture whose red channel says where <see cref="Tint"/> applies (fur, not eyes).</summary>
    [Property(Category = "Rendering")] public string TintMask;
    /// <summary>The materials <see cref="TintMask"/> applies to (null: all of them).</summary>
    [Property(Category = "Rendering")] public List<string> TintMaterials;
    /// <summary>Specular strength per material name, ahead of <see cref="SpecularOverride"/> (matte fur, wet flesh).</summary>
    [Property(Category = "Rendering")] public Dictionary<string, float> MaterialSpecular;
    /// <summary>Only these mesh nodes of the file (a multi-material gun, one chunk of a gib model); null: all.</summary>
    [Property(Category = "Rendering")] public List<string> Nodes;
    /// <summary>
    /// Collides as its own triangles on its <see cref="PrimitiveComponent.CollisionProfile"/>'s channel, shaped as the
    /// model is when registered (at that <see cref="MorphWeight"/>), following the component after. For props whose
    /// exact shape matters to shots; walking on one wants a simple proxy.
    /// </summary>
    [Property(Category = "Collision")] public bool MeshCollision;
    /// <summary>The mesh collider's surface type (impact effects and sounds); empty for the default.</summary>
    [Property(Category = "Collision")] public string PhysicalMaterial = "";
    /// <summary>Alpha mode per material name, replacing the authored one (a cut-out body, a see-through dome).</summary>
    [Property(Category = "Rendering")] public Dictionary<string, AlphaModeKind> MaterialAlphaModes;
    /// <summary>Alpha mode per mesh node, ahead of <see cref="MaterialAlphaModes"/>; null keeps the authored mode (a
    /// node sharing a material that another node needs overridden).</summary>
    [Property(Category = "Rendering")] public Dictionary<string, AlphaModeKind?> NodeAlphaModes;

    protected readonly List<MeshRenderer> Renderers = new();
    protected ModelAsset Asset;
    RenderScene _scene;
    Vector3? _tint;
    float _specular = -1, _dissolve, _alpha = 1, _morph;
    PhysicsScene _physics;
    PhysicsBodyId _body;
    RenderLayer _layer;
    SpawnEffect _spawn;

    public ModelAsset ModelAsset => Asset;

    /// <summary>Fur colour (linear 0..1), or null for the texture's own.</summary>
    public Vector3? Tint
    {
        get => _tint;
        set
        {
            _tint = value;
            foreach (var r in Renderers)
                if (r.Material.TintMask != null)
                {
                    r.Material.Tint = value;
                    r.Material.MarkDirty();
                }
        }
    }

    /// <summary>Overrides every part's specular strength (below zero: the material's own).</summary>
    public float SpecularOverride
    {
        get => _specular;
        set
        {
            _specular = value;
            foreach (var r in Renderers)
                r.SpecularOverride = MaterialSpecular != null && MaterialSpecular.TryGetValue(r.Material.Name, out float own) ? own : value;
        }
    }

    public RenderLayer Layer
    {
        get => _layer;
        set { _layer = value; foreach (var r in Renderers) r.Layer = value; }
    }

    /// <summary>0 whole .. 1 gone (the Zap death's dissolve).</summary>
    public float Dissolve
    {
        get => _dissolve;
        set { _dissolve = value; foreach (var r in Renderers) r.Dissolve = value; }
    }

    /// <summary>How far toward the model's morph target its shape is (the file's own range: the cheese pile runs
    /// -1 full to 1 empty).</summary>
    public float MorphWeight
    {
        get => _morph;
        set { _morph = value; foreach (var r in Renderers) r.MorphWeight = value; }
    }

    public float AlphaScale
    {
        get => _alpha;
        set { _alpha = value; foreach (var r in Renderers) r.AlphaScale = value; }
    }

    /// <summary>The materialise effect (null: none); shared by every part, change its fields to animate it.</summary>
    public SpawnEffect Spawn
    {
        get => _spawn;
        set { _spawn = value; foreach (var r in Renderers) r.Spawn = value; }
    }

    protected virtual int SkinIndex => -1;
    protected virtual IReadOnlyCollection<string> NodeFilter => Nodes;

    /// <summary>Loads <see cref="Model"/> now (normally on register), e.g. to read its skeleton before play.</summary>
    public void EnsureLoaded()
    {
        if (Asset != null || string.IsNullOrEmpty(Model)) return;
        Asset = ModelAsset.Get(Model, SkinIndex, NodeFilter);
        if (Asset == null) return;
        foreach (var (mesh, material, node) in Asset.Parts) AddRenderer(mesh, material, node);
        OnModelLoaded();
    }

    protected virtual void OnModelLoaded() { }

    /// <param name="tinted">Whether the fur <see cref="Tint"/> can reach it (not a worn hat: it shares the body's
    /// material but has its own UVs, so the body's tint mask means nothing on it).</param>
    protected MeshRenderer AddRenderer(Mesh mesh, Material material, string node, bool tinted = true)
    {
        if (mesh == null) return null;
        var m = material.Clone();
        if (node != null && NodeAlphaModes != null && NodeAlphaModes.TryGetValue(node, out var nodeMode))
        {
            if (nodeMode is { } mode) m.AlphaMode = mode;
        }
        else if (MaterialAlphaModes != null && MaterialAlphaModes.TryGetValue(m.Name, out var materialMode)) m.AlphaMode = materialMode;
        if (m.AlphaMode != AlphaModeKind.Opaque) m.DoubleSided = true;
        if (tinted && !string.IsNullOrEmpty(TintMask) && (TintMaterials == null || TintMaterials.Contains(m.Name)))
        {
            m.TintMask = Rat.UI.TextureCache.Get(TintMask);
            m.Tint = _tint;
        }
        var r = new MeshRenderer
        {
            Mesh = mesh, Material = m, Name = node ?? "", Owner = this, Layer = _layer,
            Visible = VisibleInColor && IsVisibleInWorld, CastShadow = CastShadow, SpecularOverride = _specular,
            Dissolve = _dissolve, AlphaScale = _alpha, Spawn = _spawn, World = ComponentTransform.ToMatrix(), MorphWeight = _morph,
        };
        if (MaterialSpecular != null && MaterialSpecular.TryGetValue(m.Name, out float specular)) r.SpecularOverride = specular;
        ConfigureRenderer(r);
        Renderers.Add(r);
        _scene?.AddPrimitive(r);
        return r;
    }

    protected void RemoveRenderer(MeshRenderer r)
    {
        if (Renderers.Remove(r)) _scene?.RemovePrimitive(r);
    }

    protected virtual void ConfigureRenderer(MeshRenderer r) { }

    public override Aabb CalcBounds(Transform world) =>
        Asset == null || !Asset.Bounds.IsValid ? TransformBox(world, Vector3.Zero, Vector3.Zero)
        : TransformBox(world, Asset.Bounds.Center, Asset.Bounds.Extents);

    public override void OnRegister()
    {
        base.OnRegister();
        EnsureLoaded();
        _scene = RenderScene.Of(World);
        if (_scene != null)
            foreach (var r in Renderers) _scene.AddPrimitive(r);
        CreateMeshCollision();
    }

    public override void OnUnregister()
    {
        DestroyMeshCollision();
        if (_scene != null)
            foreach (var r in Renderers) _scene.RemovePrimitive(r);
        _scene = null;
        base.OnUnregister();
    }

    protected override void OnUpdateTransform()
    {
        base.OnUpdateTransform();
        var m = ComponentTransform.ToMatrix();
        foreach (var r in Renderers) r.World = m;
        _physics?.SetBodyPose(_body, ComponentTransform.Location, ComponentTransform.Rotation);
    }

    /// <summary>Rebuilds the mesh collider (after a change of model, profile, scale or morph that shots should see).</summary>
    public void RecreateMeshCollision()
    {
        if (!IsRegistered) return;
        DestroyMeshCollision();
        CreateMeshCollision();
    }

    void CreateMeshCollision()
    {
        if (!MeshCollision || string.IsNullOrEmpty(Model)) return;
        uint channel = CollisionProfiles.ChannelFor(CollisionProfile, Mobility);
        if (channel == 0 || PhysicsScene.Of(World) is not { Simulation: not null } physics) return;
        GltfModel model;
        try
        {
            model = GltfLoader.Load(Model, new GltfLoadOptions { LoadAnimations = false, Nodes = NodeFilter, SkinIndex = SkinIndex });
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Log.Warn($"{this}: no mesh collision from '{Model}': {e.Message}");
            return;
        }
        var positions = new List<Vector3>();
        var indices = new List<uint>();
        var scale = ComponentTransform.Scale;
        foreach (var part in model.Parts)
        {
            var mesh = part.Mesh;
            if (mesh?.Positions == null || mesh.Indices == null) continue;
            uint first = (uint)positions.Count;
            for (int i = 0; i < mesh.Positions.Length; i++)
            {
                var p = mesh.Positions[i];
                if (_morph != 0 && mesh.MorphPositions != null) p += mesh.MorphPositions[i] * _morph;
                positions.Add(Vector3.Transform(p, part.World) * scale);
            }
            foreach (uint index in mesh.Indices) indices.Add(first + index);
        }
        var body = physics.AddStaticMesh(CollectionsMarshal.AsSpan(positions), CollectionsMarshal.AsSpan(indices), channel, this,
            string.IsNullOrEmpty(PhysicalMaterial) ? null : PhysicalMaterial);
        if (!body.IsValid) return;
        physics.SetBodyPose(body, ComponentTransform.Location, ComponentTransform.Rotation);
        _physics = physics;
        _body = body;
    }

    void DestroyMeshCollision()
    {
        _physics?.RemoveBody(_body);
        _physics = null;
        _body = default;
    }

    /// <summary>Puts the parts at <paramref name="world"/> directly (a viewmodel glued to the camera), bypassing the
    /// component transform.</summary>
    public void SetRenderMatrix(Matrix4x4 world)
    {
        foreach (var r in Renderers) r.World = world;
    }

    protected internal override void OnVisibilityChanged()
    {
        base.OnVisibilityChanged();
        RefreshVisibility();
    }

    public void SetVisibleInColor(bool visible)
    {
        VisibleInColor = visible;
        RefreshVisibility();
    }

    protected void RefreshVisibility()
    {
        bool shown = IsVisibleInWorld;
        foreach (var r in Renderers)
        {
            r.Visible = shown && VisibleInColor;
            r.CastShadow = shown && CastShadow;
        }
    }
}

/// <summary>A rigid model (a prop, a gun on the ground).</summary>
public partial class StaticMeshComponent : ModelComponent
{
}

/// <summary>
/// A skinned model played by an <see cref="AnimationController"/> (Unreal's USkeletalMeshComponent): ticks the
/// animation, uploads the bone palette shared by its parts, and gives joint positions (muzzles, hands, the head)
/// as sockets. Optional hats from the model's "hat_*" parts.
/// </summary>
public partial class SkeletalMeshComponent : ModelComponent
{
    /// <summary>Which rig in a file holding several (a viewmodel's arms and gun); below zero for the first.</summary>
    [Property(Category = "Rendering")] public int Skin = -1;
    /// <summary>Animation keeps running while hidden (a hidden first-person body still casts its shadow).</summary>
    [Property(Category = "Animation")] public bool AnimateWhenHidden = true;

    public AnimationController Animation { get; private set; }
    readonly BonePalette _bones = new();
    readonly List<MeshRenderer> _hat = new();
    string _hatName;

    public SkeletalMeshComponent()
    {
        PrimaryComponentTick.CanEverTick = true;
        PrimaryComponentTick.Group = TickGroup.PostPhysics;
    }

    protected override int SkinIndex => Skin;
    public Skeleton Skeleton => Asset?.Skeleton;

    protected override void OnModelLoaded()
    {
        if (Asset.Skeleton != null)
        {
            Animation = new AnimationController(Asset.Skeleton);
            UploadBones();
        }
    }

    protected override void ConfigureRenderer(MeshRenderer r)
    {
        if (r.Mesh.Skinned && Asset?.Skeleton != null)
        {
            r.Bones = _bones;
            r.BoundsPadding = 0.5f;
        }
    }

    /// <summary>Shows the model's "hat_<paramref name="name"/>" parts (null or unknown: no hat).</summary>
    public void SetHat(string name)
    {
        if (name == _hatName) return;
        _hatName = name;
        foreach (var r in _hat) RemoveRenderer(r);
        _hat.Clear();
        if (name == null || Asset == null || !Asset.Hats.TryGetValue(name, out var parts)) return;
        foreach (var (mesh, material, node) in parts)
            if (AddRenderer(mesh, material, node, tinted: false) is { } r) _hat.Add(r);   // a hat keeps its own colours
    }

    public IEnumerable<string> HatNames => Asset?.Hats.Keys ?? Enumerable.Empty<string>();

    /// <summary>Merges an animation file's clips onto the skeleton (see <see cref="ModelAsset.LoadClips"/>).</summary>
    public IReadOnlyList<string> LoadClips(string path, IReadOnlyDictionary<string, string> rename = null, float timeScale = 1f)
    {
        EnsureLoaded();
        return Asset?.LoadClips(path, rename, timeScale) ?? [];
    }

    public override void TickComponent(float deltaSeconds)
    {
        base.TickComponent(deltaSeconds);
        Advance(deltaSeconds);
    }

    /// <summary>Steps the animation and uploads the pose (the tick does this; call it to pose at a chosen moment).</summary>
    public void Advance(float deltaSeconds)
    {
        if (Animation == null || (!AnimateWhenHidden && !IsVisibleInWorld)) return;
        Animation.Update(deltaSeconds);
        UploadBones();
    }

    void UploadBones()
    {
        var src = Animation.Skinning;
        int n = Math.Min(src.Length, _bones.Matrices.Length);
        Array.Copy(src, _bones.Matrices, n);
        _bones.MarkDirty();
    }

    // ------------------------------------------------------------------ sockets

    /// <summary>Joint <paramref name="joint"/>'s transform in model space (null if there is no such joint).</summary>
    public Matrix4x4? JointModelMatrix(string joint)
    {
        int i = Skeleton?.IndexOf(joint) ?? -1;
        return i < 0 || Animation == null ? null : Animation.JointModelMatrix(i);
    }

    /// <summary>A point given in joint <paramref name="joint"/>'s space, in world space through
    /// <paramref name="modelToWorld"/> (the component's transform when null).</summary>
    public Vector3? JointWorldPosition(string joint, Vector3 offset = default, Matrix4x4? modelToWorld = null)
    {
        if (JointModelMatrix(joint) is not { } m) return null;
        return Vector3.Transform(Vector3.Transform(offset, m), modelToWorld ?? ComponentTransform.ToMatrix());
    }

    public override bool HasSocket(string socket) => Skeleton?.IndexOf(socket) >= 0;

    /// <summary>A joint's frame in the world, without the joint's own scale (a rig's joints carry a unit-conversion
    /// scale, rat.glb's 0.024, that would shrink whatever is attached).</summary>
    public override Transform GetSocketTransform(string socket)
    {
        if (JointFrame(socket) is not { } frame) return base.GetSocketTransform(socket);
        Matrix4x4.Decompose(frame * ComponentTransform.ToMatrix(), out var scale, out var rotation, out var translation);
        return new Transform(translation, rotation, scale);
    }

    /// <summary>Joint <paramref name="joint"/>'s position and rotation in model space, scale dropped (null if there is
    /// no such joint).</summary>
    public Matrix4x4? JointFrame(string joint)
    {
        if (JointModelMatrix(joint) is not { } m) return null;
        Matrix4x4.Decompose(m, out _, out var rotation, out var translation);
        return Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    public override IEnumerable<string> GetSocketNames() => Skeleton?.Joints.Select(j => j.Name) ?? [];
}

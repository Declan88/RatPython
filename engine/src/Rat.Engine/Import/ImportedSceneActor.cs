using System.Numerics;
using System.Text.RegularExpressions;
using Rat.Assets;
using Rat.Core;
using Rat.Graphics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>Per-material changes applied to an imported scene (unset values keep what the file says).</summary>
[RatStruct]
public partial class ImportedMaterialOverride
{
    [Property] public AlphaModeKind? AlphaMode;
    [Property] public float? Metallic, Roughness, BaseAlpha, SpecularStrength, NormalScale;
    [Property] public bool? CastShadow, SelfIllum, DoubleSided, Ssr;
    /// <summary>Source-style water: two panned normal-map samples (uv per second each), with their own uv scales.</summary>
    [Property] public Vector2? Pan1, Pan2;
    [Property] public float? UvScale, Uv2Scale;
    /// <summary>Lightmap texel density multiplier (0.25 = a quarter as many texels per meter); 0 = not lightmapped
    /// (lit in real time).</summary>
    [Property] public float? LightmapScale;
}

/// <summary>Glow settings for a "bloom_*" node.</summary>
[RatStruct]
public partial class ImportedBloom
{
    [Property(Min = 0)] public float Intensity = 1f;
    [Property(Min = 0.1)] public float Radius = 1f;
}

/// <summary>World-space triangles of one collider from an imported scene (used by the physics scene).</summary>
public sealed class ImportedCollisionMesh
{
    public string Name;
    public Vector3[] Positions;
    public uint[] Indices;
    /// <summary>Surface type for footsteps and impacts (null = default).</summary>
    public string PhysicalMaterial;
}

/// <summary>Turns a named marker node of an imported scene into an actor. Games add their own rules.</summary>
public sealed record ImportedMarkerRule(Regex Pattern, Func<ImportedSceneActor, NodeMarker, Match, Actor> Spawn);

/// <summary>
/// Places an artist-made glb (the Datasmith pattern): the file stays the source of truth and is re-imported on
/// load, so a re-export from Blender just shows up. Its meshes become static geometry (merged per material, split
/// into cells, lightmapped), its KHR point lights become <see cref="PointLight"/> actors, and marker nodes become
/// actors through <see cref="MarkerRules"/>. Per-material and per-object overrides are properties.
/// </summary>
[RatClass(Placeable = true, Category = "Basic")]
public partial class ImportedSceneActor : Actor
{
    /// <summary>The .glb, e.g. <c>Models/Map/mainmap.glb</c>.</summary>
    [Property(Category = "Import")] public string Source = "";
    /// <summary>Cull every opaque material not overridden otherwise (Blender exports double-sided by default).</summary>
    [Property(Category = "Import")] public bool IgnoreSourceDoubleSided;
    /// <summary>Static geometry is merged per material and split into cells this big (meters, XZ).</summary>
    [Property(Category = "Import", Min = 1)] public float CellSize = 16f;
    [Property(Category = "Materials")] public Dictionary<string, ImportedMaterialOverride> Materials = new();
    /// <summary>"bloom_*" node name → glow.</summary>
    [Property(Category = "Materials")] public Dictionary<string, ImportedBloom> Bloom = new();

    [Property(Category = "Lights")] public bool ImportLights = true;
    [Property(Category = "Lights", Min = 0)] public float LightRadiusScale = 1f;
    [Property(Category = "Lights", Min = 0)] public float LightIntensityScale = 1f;
    /// <summary>Radius of lights the file gives no range.</summary>
    [Property(Category = "Lights", Min = 0.01)] public float DefaultLightRadius = 8f;
    [Property(Category = "Lights")] public bool LightsCastStaticShadows;

    [Property(Category = "Markers")] public bool ImportMarkers = true;

    [Property(Category = "Collision")] public bool Collision = true;
    /// <summary>Surface type of the whole collider (empty = default).</summary>
    [Property(Category = "Collision")] public string PhysicalMaterial = "";
    /// <summary>Node name → surface type, or "none" for no collider at all.</summary>
    [Property(Category = "Collision")] public Dictionary<string, string> CollisionObjects = new();

    /// <summary>Marker node rules, tried in order. The engine handles "character_spawn*" (PlayerStart); games add
    /// theirs ("ladder*", "actor_&lt;id&gt;"...) at startup.</summary>
    public static readonly List<ImportedMarkerRule> MarkerRules =
    [
        new(new Regex(@"^character_spawn", RegexOptions.IgnoreCase), SpawnPlayerStart),
    ];

    public ImportedSceneComponent Geometry { get; private set; }
    public IReadOnlyList<ImportedCollisionMesh> Colliders => _colliders;
    /// <summary>Marker nodes no rule handled (kept for game code and the editor).</summary>
    public IReadOnlyList<NodeMarker> UnhandledMarkers => _unhandled;

    readonly List<ImportedCollisionMesh> _colliders = new();
    readonly List<NodeMarker> _unhandled = new();
    readonly List<Actor> _generated = new();

    public ImportedSceneActor()
    {
        var root = CreateDefaultSubobject<SceneComponent>("Root");
        root.Mobility = Mobility.Static;
    }

    public override void OnConstruction(Transform transform)
    {
        base.OnConstruction(transform);
        DestroyGenerated();
        _colliders.Clear();
        _unhandled.Clear();
        if (string.IsNullOrEmpty(Source)) return;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        GltfModel model;
        try
        {
            model = GltfLoader.Load(Source, new GltfLoadOptions { LoadAnimations = false });
        }
        catch (Exception e)
        {
            Log.Warn($"{this}: cannot import '{Source}': {e.Message}");
            return;
        }
        var xf = transform.ToMatrix();

        Geometry = AddComponent<ImportedSceneComponent>("Geometry");
        Geometry.Mobility = Mobility.Static;
        int pieces = BuildGeometry(model, xf);
        if (Collision)
        {
            BuildColliders(model, xf);
            Geometry.SetColliders(_colliders);
        }
        if (ImportLights) SpawnLights(model, xf);
        if (ImportMarkers) SpawnMarkers(model, xf);
        Log.Info($"[Import] {Source}: {pieces} render pieces, {_colliders.Count} colliders, {_generated.Count} actors, " +
                 $"{_unhandled.Count} unhandled markers ({clock.Elapsed.TotalSeconds:F2}s)");
    }

    // ---------------------------------------------------------------- geometry

    int BuildGeometry(GltfModel model, Matrix4x4 xf)
    {
        var materials = new Dictionary<MaterialData, Material>();
        int count = 0;
        foreach (var group in model.Parts
                     .Where(p => !p.Skinned && !GltfLoader.IsCollisionOnly(p.NodeName) && !GltfLoader.IsLadder(p.NodeName))
                     .GroupBy(p => (p.Material, Bloom: GltfLoader.IsBloom(p.NodeName) ? p.NodeName : "")))
        {
            var (data, bloomName) = group.Key;
            if (!materials.TryGetValue(data, out var mat)) materials[data] = mat = BuildMaterial(data);
            var ov = Materials.GetValueOrDefault(data.Name ?? "");
            float lightmapScale = ov?.LightmapScale ?? 1f;
            var merged = MeshData.Merge(group.Select(p => (p.Mesh, p.World * xf)).ToList());
            var meshes = bloomName.Length > 0 ? [merged] : merged.SplitByCell(CellSize);
            foreach (var piece in meshes)
            {
                LoadingPump.Pulse();
                if (piece.Tangents == null && mat.Normal != null) piece.ComputeTangents();
                var r = new MeshRenderer { Mesh = new Mesh(piece), Material = mat, Name = data.Name, IsStatic = true, CastShadow = mat.CastShadow, Owner = this };
                if (bloomName.Length > 0)
                {
                    var b = Bloom.GetValueOrDefault(bloomName);
                    r.Bloom = true;
                    r.BloomIntensity = b?.Intensity ?? 1f;
                    r.BloomRadius = MathF.Max(0.1f, b?.Radius ?? 1f);
                }
                Geometry.AddPiece(r, piece, lightmapScale);
                count++;
            }
        }
        Geometry.OwnMaterials(materials.Values);
        return count;
    }

    Material BuildMaterial(MaterialData d)
    {
        var m = Material.FromData(d);
        var ov = Materials.GetValueOrDefault(d.Name ?? "");
        if (ov != null)
        {
            if (ov.AlphaMode is { } am) m.AlphaMode = am;
            if (ov.Metallic is float a) m.Metallic = a;
            if (ov.Roughness is float b) m.Roughness = b;
            if (ov.BaseAlpha is float c) m.BaseAlpha = c;
            if (ov.SpecularStrength is float s) m.SpecularStrength = s;
            if (ov.NormalScale is float ns) m.NormalScale = ns;
            if (ov.CastShadow is bool cs) m.CastShadow = cs;
            if (ov.SelfIllum is bool si) m.SelfIllum = si;
            if (ov.Pan1 is { } p1) m.NormalPan1 = p1;
            if (ov.Pan2 is { } p2) m.NormalPan2 = p2;
            if (ov.UvScale is float uv) m.NormalUvScale = uv;
            if (ov.Uv2Scale is float uv2) m.NormalUv2Scale = uv2;
            if (ov.Ssr is bool ssr) m.SsrReflections = ssr;
        }
        if (m.AlphaMode != AlphaModeKind.Opaque) m.DoubleSided = true;
        else if (ov?.DoubleSided is bool ds) m.DoubleSided = ds;
        else if (IgnoreSourceDoubleSided) m.DoubleSided = false;
        if (m.SelfIllum) m.EmissiveColor = Vector3.Zero;
        m.MarkDirty();
        return m;
    }

    // ---------------------------------------------------------------- collision

    void BuildColliders(GltfModel model, Matrix4x4 xf)
    {
        foreach (var part in model.Parts)
        {
            if (part.Skinned || GltfLoader.IsNoCollision(part.NodeName)) continue;
            string phys = string.IsNullOrEmpty(PhysicalMaterial) ? null : PhysicalMaterial;
            if (CollisionObjects.TryGetValue(part.NodeName, out var objMat))
            {
                if (string.Equals(objMat, "none", StringComparison.OrdinalIgnoreCase)) continue;
                phys = objMat;
            }
            var world = part.World * xf;
            var idx = part.Mesh.Indices;
            if (world.GetDeterminant() < 0)
            {
                idx = (uint[])idx.Clone();
                for (int i = 0; i + 2 < idx.Length; i += 3) (idx[i + 1], idx[i + 2]) = (idx[i + 2], idx[i + 1]);
            }
            _colliders.Add(new ImportedCollisionMesh
            {
                Name = part.NodeName,
                Positions = part.Mesh.Positions.Select(p => Vector3.Transform(p, world)).ToArray(),
                Indices = idx,
                PhysicalMaterial = phys,
            });
        }
    }

    // ---------------------------------------------------------------- lights and markers

    void SpawnLights(GltfModel model, Matrix4x4 xf)
    {
        foreach (var l in model.Lights)
        {
            if (l.Type != "point")
            {
                Log.Warn($"{this}: skipping {l.Type} light in {Source} (only point lights are supported)");
                continue;
            }
            var light = SpawnGenerated<PointLight>(new Transform(Vector3.Transform(l.Position, xf)), "Light");
            if (light == null) continue;
            var c = light.Light;
            c.LightColor = l.Color;
            c.Intensity = (l.Intensity > 0 ? l.Intensity : 1f) * LightIntensityScale;
            c.AttenuationRadius = (l.Range ?? DefaultLightRadius) * LightRadiusScale;
            c.CastStaticShadows = LightsCastStaticShadows;
            c.PostEditChange(null);
        }
    }

    void SpawnMarkers(GltfModel model, Matrix4x4 xf)
    {
        foreach (var node in model.Nodes)
        {
            var name = node.Name ?? "";
            if (name.Length == 0) continue;
            LoadingPump.Pulse();
            var placed = new NodeMarker { Name = name, World = node.World * xf, LocalMeshBounds = node.LocalMeshBounds };
            bool handled = false;
            foreach (var rule in MarkerRules)
            {
                var m = rule.Pattern.Match(name);
                if (!m.Success) continue;
                var actor = rule.Spawn(this, placed, m);
                if (actor != null) _generated.Add(actor);
                handled = true;
                break;
            }
            if (!handled && (GltfLoader.IsLadder(name) || name.StartsWith("actor_", StringComparison.OrdinalIgnoreCase)))
                _unhandled.Add(placed);
        }
    }

    /// <summary>Spawns an actor owned by this one: not saved, and rebuilt with it.</summary>
    public T SpawnGenerated<T>(Transform transform, string name = null) where T : Actor
    {
        if (World == null) return null;
        var actor = World.SpawnActor<T>(transform, new SpawnParameters { Owner = this, Transient = true, Name = name });
        _generated.Add(actor);
        return actor;
    }

    static Actor SpawnPlayerStart(ImportedSceneActor scene, NodeMarker node, Match _)
    {
        var w = node.World;
        var forward = -new Vector3(w.M31, w.M32, w.M33);
        float yaw = MathF.Atan2(-forward.X, -forward.Z) * (180f / MathF.PI);
        var start = scene.World?.SpawnActor<PlayerStart>(
            new Transform(w.Translation + new Vector3(0, 0.9f, 0), new Rotator(0, yaw, 0).ToQuaternion()),
            new SpawnParameters { Owner = scene, Transient = true, Name = "PlayerStart" });
        return start;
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
}

/// <summary>The static geometry of an imported scene (see <see cref="StaticGeometryComponent"/>).</summary>
public partial class ImportedSceneComponent : StaticGeometryComponent
{
}

using System.Numerics;
using System.Text.RegularExpressions;
using Rat.Animation;
using Rat.Core;
using SharpGLTF.Schema2;
using GltfAnimation = SharpGLTF.Schema2.Animation;

namespace Rat.Assets;

/// <summary>CPU-side mesh. Optional streams are null when absent.</summary>
public sealed class MeshData
{
    public Vector3[] Positions;
    public Vector3[] Normals;
    public Vector2[] Uvs;
    public Vector2[] Uv1;           // lightmap UVs (authored or generated)
    public Vector4[] Colors;
    public Vector4[] Tangents;
    public Vector4[] Joints;        // as floats (indices), for the skinning shader
    public Vector4[] Weights;
    public Vector3[] MorphPositions; // one morph target's deltas (the only kind the game uses)
    public Vector3[] MorphNormals;
    public uint[] Indices;

    public int VertexCount => Positions?.Length ?? 0;

    public Aabb Bounds()
    {
        var b = Aabb.Empty;
        foreach (var p in Positions) b.Include(p);
        return b;
    }

    /// <summary>Appends <paramref name="other"/> (transformed by <paramref name="m"/>); streams missing on either side
    /// are filled with defaults so the merge never drops data.</summary>
    public static MeshData Merge(IReadOnlyList<(MeshData mesh, Matrix4x4 m)> parts)
    {
        int vtx = parts.Sum(p => p.mesh.VertexCount), idx = parts.Sum(p => p.mesh.Indices.Length);
        bool any(Func<MeshData, Array> f) => parts.Any(p => f(p.mesh) != null);
        var r = new MeshData
        {
            Positions = new Vector3[vtx], Normals = new Vector3[vtx], Indices = new uint[idx],
            Uvs = any(m => m.Uvs) ? new Vector2[vtx] : null,
            Uv1 = any(m => m.Uv1) ? new Vector2[vtx] : null,
            Colors = any(m => m.Colors) ? new Vector4[vtx] : null,
            Tangents = any(m => m.Tangents) ? new Vector4[vtx] : null,
        };
        int vo = 0, io = 0;
        foreach (var (mesh, m) in parts)
        {
            Matrix4x4.Invert(m, out var inv);
            var nm = Matrix4x4.Transpose(inv);
            bool flip = m.GetDeterminant() < 0f;
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                r.Positions[vo + i] = Vector3.Transform(mesh.Positions[i], m);
                r.Normals[vo + i] = MathUtil.SafeNormalize(Vector3.TransformNormal(mesh.Normals[i], nm), Vector3.UnitY);
                if (r.Uvs != null) r.Uvs[vo + i] = mesh.Uvs?[i] ?? Vector2.Zero;
                if (r.Uv1 != null) r.Uv1[vo + i] = mesh.Uv1?[i] ?? Vector2.Zero;
                if (r.Colors != null) r.Colors[vo + i] = mesh.Colors?[i] ?? Vector4.One;
                if (r.Tangents != null)
                {
                    var t = mesh.Tangents?[i] ?? new Vector4(1, 0, 0, 1);
                    var td = MathUtil.SafeNormalize(Vector3.TransformNormal(new Vector3(t.X, t.Y, t.Z), m), Vector3.UnitX);
                    r.Tangents[vo + i] = new Vector4(td, flip ? -t.W : t.W);
                }
            }
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                // A mirrored transform flips winding; swap two corners to keep front faces front.
                r.Indices[io + i] = mesh.Indices[i] + (uint)vo;
                r.Indices[io + i + 1] = mesh.Indices[flip ? i + 2 : i + 1] + (uint)vo;
                r.Indices[io + i + 2] = mesh.Indices[flip ? i + 1 : i + 2] + (uint)vo;
            }
            vo += mesh.VertexCount;
            io += mesh.Indices.Length;
        }
        return r;
    }

    /// <summary>Splits the mesh into pieces by which <paramref name="cellSize"/> grid cell (XZ) each triangle's centroid
    /// falls in, so big merged level geometry still culls and picks nearby lights per piece.</summary>
    public List<MeshData> SplitByCell(float cellSize)
    {
        var groups = new Dictionary<(int, int), List<int>>();
        for (int t = 0; t + 2 < Indices.Length; t += 3)
        {
            var c = (Positions[Indices[t]] + Positions[Indices[t + 1]] + Positions[Indices[t + 2]]) / 3f;
            var key = ((int)MathF.Floor(c.X / cellSize), (int)MathF.Floor(c.Z / cellSize));
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<int>();
            list.Add(t);
        }
        if (groups.Count <= 1) return [this];
        var result = new List<MeshData>(groups.Count);
        foreach (var tris in groups.Values) result.Add(ExtractTriangles(tris));
        return result;
    }

    /// <summary>A new mesh holding only the triangles starting at the given index offsets (vertices remapped).</summary>
    public MeshData ExtractTriangles(List<int> triangleStarts)
    {
        var remap = new Dictionary<uint, uint>();
        var order = new List<uint>();
        var idx = new uint[triangleStarts.Count * 3];
        int k = 0;
        foreach (int t in triangleStarts)
            for (int j = 0; j < 3; j++)
            {
                uint v = Indices[t + j];
                if (!remap.TryGetValue(v, out uint nv)) { remap[v] = nv = (uint)order.Count; order.Add(v); }
                idx[k++] = nv;
            }
        T[] Pick<T>(T[] src) => src == null ? null : order.Select(v => src[v]).ToArray();
        return new MeshData
        {
            Positions = Pick(Positions), Normals = Pick(Normals), Uvs = Pick(Uvs), Uv1 = Pick(Uv1), Colors = Pick(Colors),
            Tangents = Pick(Tangents), Joints = Pick(Joints), Weights = Pick(Weights),
            MorphPositions = Pick(MorphPositions), MorphNormals = Pick(MorphNormals), Indices = idx,
        };
    }

    /// <summary>Smooth vertex normals from the triangles (area weighted).</summary>
    public void ComputeNormals()
    {
        Normals = new Vector3[VertexCount];
        for (int i = 0; i + 2 < Indices.Length; i += 3)
        {
            uint a = Indices[i], b = Indices[i + 1], c = Indices[i + 2];
            var n = Vector3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
            Normals[a] += n; Normals[b] += n; Normals[c] += n;
        }
        for (int i = 0; i < Normals.Length; i++) Normals[i] = MathUtil.SafeNormalize(Normals[i], Vector3.UnitY);
    }

    /// <summary>Per-vertex tangents from UV derivatives (handedness in w).</summary>
    public void ComputeTangents()
    {
        if (Uvs == null || Normals == null) return;
        var tan = new Vector3[VertexCount];
        var bit = new Vector3[VertexCount];
        for (int i = 0; i + 2 < Indices.Length; i += 3)
        {
            uint a = Indices[i], b = Indices[i + 1], c = Indices[i + 2];
            var e1 = Positions[b] - Positions[a];
            var e2 = Positions[c] - Positions[a];
            var d1 = Uvs[b] - Uvs[a];
            var d2 = Uvs[c] - Uvs[a];
            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(det) < 1e-12f) continue;
            float r = 1f / det;
            var t = (e1 * d2.Y - e2 * d1.Y) * r;
            var bt = (e2 * d1.X - e1 * d2.X) * r;
            tan[a] += t; tan[b] += t; tan[c] += t;
            bit[a] += bt; bit[b] += bt; bit[c] += bt;
        }
        Tangents = new Vector4[VertexCount];
        for (int i = 0; i < VertexCount; i++)
        {
            var n = Normals[i];
            var t = MathUtil.SafeNormalize(tan[i] - n * Vector3.Dot(n, tan[i]), Vector3.UnitX);
            float w = Vector3.Dot(Vector3.Cross(n, t), bit[i]) < 0f ? -1f : 1f;
            Tangents[i] = new Vector4(t, w);
        }
    }
}

public enum AlphaModeKind { Opaque = 0, Mask = 1, Blend = 2 }

/// <summary>Material values as authored; textures are encoded image bytes keyed for caching.</summary>
public sealed class MaterialData
{
    public string Name = "";
    public Vector4 BaseColor = Vector4.One;
    public float Metallic = 0.1f, Roughness = 0.5f, NormalScale = 1f;
    public Vector3 Emissive;
    public AlphaModeKind AlphaMode;
    public float AlphaCutoff = 0.5f;
    public bool DoubleSided;
    public ImageRef BaseColorImage, MetallicRoughnessImage, NormalImage, EmissiveImage;
}

public sealed record ImageRef(string Key, byte[] Bytes);

public sealed class ModelPart
{
    public string NodeName;
    public MeshData Mesh;
    public MaterialData Material;
    public Matrix4x4 World = Matrix4x4.Identity;   // identity once baked
    public bool Skinned;
}

public sealed class LightData
{
    public string Type = "point";
    public Vector3 Position;
    public Vector3 Direction;
    public Vector3 Color = Vector3.One;
    public float Intensity = 1f;   // converted (candela / 683, like gltf_lights.py)
    public float? Range;
}

/// <summary>An Empty (or any node) in the file, by name - spawns, actors, ladders.</summary>
public sealed class NodeMarker
{
    public string Name;
    public Matrix4x4 World;
    public Aabb? LocalMeshBounds;   // if the node has a mesh (ladder volumes may be cubes)
    public Vector3 Position => World.Translation;
}

public sealed class GltfModel
{
    public string Path;
    public List<ModelPart> Parts = new();
    public Skeleton Skeleton;
    public List<LightData> Lights = new();
    public List<NodeMarker> Nodes = new();
    /// <summary>Hidden optional parts by short name (rat.glb's "hat_*" nodes).</summary>
    public Dictionary<string, List<ModelPart>> Hats = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class GltfLoadOptions
{
    /// <summary>Bake node transforms into vertices and merge parts sharing a material (level geometry).</summary>
    public bool MergeByMaterial;
    /// <summary>Skip nodes matching this (collision_ proxies, ladder volumes...).</summary>
    public Func<string, bool> Exclude;
    public float AnimationTimeScale = 1f;
    public bool LoadAnimations = true;
    /// <summary>The skin (rig) that defines the skeleton; only meshes bound to it (or rigidly to its joints) load.
    /// Below zero: the first skin, and every mesh.</summary>
    public int SkinIndex = -1;
    /// <summary>Only these mesh nodes (a gun loaded one material per node); null for all.</summary>
    public IReadOnlyCollection<string> Nodes;
    public bool LoadTextures = true;
}

/// <summary>
/// Loads .glb files (SharpGLTF) into engine-neutral data: static parts (optionally merged per material), a skinned
/// skeleton with clips, punctual lights and named nodes. Naming conventions from the Python game:
/// "collision_*" render-hidden collision proxies, "nocollision_*" render-only, "bloom_*" glow, "ladder*" volumes,
/// "actor_*" / "character_spawn" markers, "hat_*" optional skinned parts, "*_physics"/"physics_*" hidden.
/// </summary>
public static class GltfLoader
{
    private static readonly Dictionary<string, ModelRoot> RootCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsCollisionOnly(string name) => name != null && name.StartsWith("collision_", StringComparison.OrdinalIgnoreCase);
    public static bool IsNoCollision(string name) => name != null && (name.StartsWith("nocollision_", StringComparison.OrdinalIgnoreCase) || IsLadder(name));
    public static bool IsBloom(string name) => name != null && name.StartsWith("bloom_", StringComparison.OrdinalIgnoreCase);
    private static readonly Regex LadderRe = new(@"^ladder(?:[._\-].*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static bool IsLadder(string name) => name != null && LadderRe.IsMatch(name);
    public static bool IsHiddenSkinPart(string name)
    {
        name = (name ?? "").ToLowerInvariant();
        return name.StartsWith("hat_") || name.StartsWith("physics_") || name.EndsWith("_physics");
    }

    /// <summary>The parsed file, from a small cache. Thread-safe: the asset loader's thread and the game thread both
    /// read models (two racing over one file may both parse it; the cache keeps one).</summary>
    public static ModelRoot ReadRoot(string path)
    {
        lock (RootCache)
            if (RootCache.TryGetValue(path, out var cached)) return cached;
        var settings = new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.Skip };
        ModelRoot r;
        r = LoadingPump.Run(() =>   // a big map takes a while: off the main thread behind a loading screen
        {
            using var stream = Vfs.OpenRead(path);
            return ModelRoot.ReadGLB(stream, settings);
        });
        lock (RootCache)
        {
            if (RootCache.Count > 16) RootCache.Clear();
            RootCache[path] = r;
        }
        return r;
    }

    static readonly Dictionary<(string, int, string), (string Name, float Duration)?> _clipInfo = new();

    /// <summary>
    /// The name and length (seconds) of an animation in <paramref name="path"/>: the one called
    /// <paramref name="clipName"/>, or else the first that animates skin <paramref name="skinIndex"/>'s joints (a
    /// file holding several rigs has one clip per rig). Null when there is none or the file is missing. Cached.
    /// The length is when the motion ends (<see cref="MotionEnd"/>), which is what a one-shot's gameplay waits for.
    /// </summary>
    public static (string Name, float Duration)? FindClip(string path, int skinIndex = 0, string clipName = null)
    {
        var key = (Vfs.Normalize(path), skinIndex, clipName);
        lock (_clipInfo)
            if (_clipInfo.TryGetValue(key, out var cached)) return cached;
        (string, float)? result = null;
        try
        {
            if (Vfs.Exists(path))
            {
                var root = ReadRoot(path);
                GltfAnimation found = null;
                if (clipName != null) found = root.LogicalAnimations.FirstOrDefault(a => a.Name == clipName);
                else if (skinIndex >= 0 && skinIndex < root.LogicalSkins.Count)
                {
                    var skin = root.LogicalSkins[skinIndex];
                    var joints = new HashSet<Node>();
                    for (int i = 0; i < skin.JointsCount; i++) joints.Add(skin.GetJoint(i).Joint);
                    found = root.LogicalAnimations.FirstOrDefault(a => a.Channels.Any(c => joints.Contains(c.TargetNode)));
                }
                if (found != null) result = (found.Name, MotionEnd(found));
            }
            else Log.Warn($"[glTF] {path}: file not found (no clip)");
        }
        catch (Exception e)
        {
            Log.Warn($"[glTF] {path}: {e.Message}");
        }
        lock (_clipInfo) _clipInfo[key] = result;
        return result;
    }

    /// <summary>
    /// When <paramref name="anim"/> stops moving: its length minus any trailing hold of the final pose (exporters pad
    /// clips to a shared timeline; the USP's shoot clip moves for 1.03 s of its 3.83). The latest time any channel
    /// still differs from its last key; the full length if nothing moves at all.
    /// </summary>
    public static float MotionEnd(GltfAnimation anim)
    {
        float latest = 0;
        foreach (var ch in anim.Channels)
        {
            float end = ch.TargetNodePath switch
            {
                PropertyPath.translation => MotionEnd(ch.GetTranslationSampler(), v => new Vector4(v, 0)),
                PropertyPath.rotation => MotionEnd(ch.GetRotationSampler(), q => new Vector4(q.X, q.Y, q.Z, q.W)),
                PropertyPath.scale => MotionEnd(ch.GetScaleSampler(), v => new Vector4(v, 0)),
                _ => 0,
            };
            latest = Math.Max(latest, end);
        }
        return latest > 0 ? latest : anim.Duration;
    }

    private static float MotionEnd<T>(IAnimationSampler<T> sampler, Func<T, Vector4> components) where T : struct
    {
        (float Time, Vector4 Value)[] keys = sampler.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE
            ? sampler.GetCubicKeys().Select(k => (k.Key, components(k.Value.Value))).ToArray()
            : sampler.GetLinearKeys().Select(k => (k.Key, components(k.Value))).ToArray();
        if (keys.Length < 2) return 0;
        var final = keys[^1].Value;
        for (int i = keys.Length - 2; i >= 0; i--)
        {
            var d = Vector4.Abs(keys[i].Value - final);
            if (MathF.Max(MathF.Max(d.X, d.Y), MathF.Max(d.Z, d.W)) > 1e-4f) return keys[i + 1].Time;
        }
        return keys[0].Time;
    }

    public static GltfModel Load(string path, GltfLoadOptions options = null)
    {
        options ??= new GltfLoadOptions();
        var root = ReadRoot(path);
        var model = new GltfModel { Path = path };
        var materials = new Dictionary<int, MaterialData>();
        MaterialData MaterialOf(Material m)
        {
            int key = m?.LogicalIndex ?? -1;
            if (!materials.TryGetValue(key, out var md)) materials[key] = md = ReadMaterial(path, m, options.LoadTextures);
            return md;
        }

        var scene = root.DefaultScene ?? root.LogicalScenes.FirstOrDefault();
        var nodes = scene != null ? scene.VisualChildren.SelectMany(n => Flatten(n)).ToList() : root.LogicalNodes.ToList();

        foreach (var node in nodes)
        {
            LoadingPump.Pulse();
            var world = node.WorldMatrix;
            if (node.PunctualLight != null)
            {
                var l = node.PunctualLight;
                model.Lights.Add(new LightData
                {
                    Type = l.LightType.ToString().ToLowerInvariant(),
                    Position = world.Translation,
                    Direction = MathUtil.SafeNormalize(Vector3.TransformNormal(-Vector3.UnitZ, world), -Vector3.UnitY),
                    Color = l.Color,
                    Intensity = l.Intensity / 683f,
                    Range = l.Range > 0 && !float.IsInfinity(l.Range) ? l.Range : null,
                });
            }
            Aabb? meshBounds = null;
            if (node.Mesh != null)
            {
                var b = Aabb.Empty;
                foreach (var prim in node.Mesh.Primitives)
                    foreach (var p in prim.GetVertexAccessor("POSITION").AsVector3Array()) b.Include(p);
                meshBounds = b;
            }
            model.Nodes.Add(new NodeMarker { Name = node.Name ?? "", World = world, LocalMeshBounds = meshBounds });
        }

        // Skinned meshes: the chosen (or first) skin defines the skeleton.
        bool oneSkin = options.SkinIndex >= 0;
        var skin = oneSkin && options.SkinIndex < root.LogicalSkins.Count ? root.LogicalSkins[options.SkinIndex] : root.LogicalSkins.FirstOrDefault();
        Dictionary<Node, int> jointIndex = null;
        if (skin != null)
        {
            model.Skeleton = BuildSkeleton(skin, out jointIndex);
            if (options.LoadAnimations)
                foreach (var anim in root.LogicalAnimations)
                {
                    var clip = ReadClip(anim, model.Skeleton, jointIndex, options.AnimationTimeScale);
                    if (clip != null) model.Skeleton.Clips[clip.Name] = clip;
                }
        }

        var staticParts = new List<ModelPart>();
        foreach (var node in nodes)
        {
            if (node.Mesh == null) continue;
            LoadingPump.Pulse();
            var world = node.WorldMatrix;
            string name = node.Name ?? "";
            if (options.Exclude != null && options.Exclude(name)) continue;
            if (options.Nodes != null && !options.Nodes.Contains(name)) continue;
            if (oneSkin && node.Skin != null && node.Skin != skin) continue;
            bool skinned = node.Skin != null && jointIndex != null;
            foreach (var prim in node.Mesh.Primitives)
            {
                if (prim.DrawPrimitiveType != PrimitiveType.TRIANGLES) continue;
                var mesh = ReadPrimitive(prim, skinned ? jointIndex : null, node.Skin);
                if (mesh == null) continue;
                var part = new ModelPart
                {
                    NodeName = name, Mesh = mesh, Material = MaterialOf(prim.Material), Skinned = skinned,
                    World = skinned ? Matrix4x4.Identity : world,
                };
                if (skinned && IsHiddenSkinPart(name))
                {
                    if (name.StartsWith("hat_", StringComparison.OrdinalIgnoreCase))
                    {
                        string hat = name[4..];
                        if (!model.Hats.TryGetValue(hat, out var list)) model.Hats[hat] = list = new();
                        list.Add(part);
                    }
                    continue;
                }
                if (!skinned && node.Skin == null && jointIndex != null && IsHiddenSkinPart(name)) continue;
                // A rigid (unskinned) part of a rigged model parented to a joint: bind it to that joint.
                if (!skinned && jointIndex != null && TryRigidBind(node, jointIndex, mesh, out var bindWorld))
                {
                    part.Skinned = true;
                    part.World = Matrix4x4.Identity;
                    mesh.Positions = mesh.Positions.Select(p => Vector3.Transform(p, bindWorld)).ToArray();
                    mesh.Normals = mesh.Normals.Select(n => MathUtil.SafeNormalize(Vector3.TransformNormal(n, bindWorld), Vector3.UnitY)).ToArray();
                    if (IsHiddenSkinPart(name))
                    {
                        if (name.StartsWith("hat_", StringComparison.OrdinalIgnoreCase))
                        {
                            string hat = name[4..];
                            if (!model.Hats.TryGetValue(hat, out var list)) model.Hats[hat] = list = new();
                            list.Add(part);
                        }
                        continue;
                    }
                }
                else if (oneSkin && !skinned) continue;   // another rig's prop, or loose scenery in a rig file
                staticParts.Add(part);
            }
        }

        if (options.MergeByMaterial)
        {
            foreach (var group in staticParts.Where(p => !p.Skinned).GroupBy(p => (p.Material, IsBloom(p.NodeName) ? p.NodeName : "")))
            {
                var merged = MeshData.Merge(group.Select(p => (p.Mesh, p.World)).ToList());
                model.Parts.Add(new ModelPart
                {
                    NodeName = group.Key.Item2 != "" ? group.Key.Item2 : group.First().NodeName,
                    Mesh = merged, Material = group.Key.Material,
                });
            }
            model.Parts.AddRange(staticParts.Where(p => p.Skinned));
        }
        else model.Parts.AddRange(staticParts);

        foreach (var p in model.Parts.Concat(model.Hats.Values.SelectMany(h => h)))
        {
            if (p.Mesh.Normals == null) p.Mesh.ComputeNormals();
            if (p.Mesh.Tangents == null && p.Material.NormalImage != null) p.Mesh.ComputeTangents();
        }
        return model;
    }

    private static IEnumerable<Node> Flatten(Node n)
    {
        yield return n;
        foreach (var c in n.VisualChildren)
            foreach (var d in Flatten(c)) yield return d;
    }

    private static bool TryRigidBind(Node node, Dictionary<Node, int> jointIndex, MeshData mesh, out Matrix4x4 local)
    {
        local = Matrix4x4.Identity;
        for (var p = node.VisualParent; p != null; p = p.VisualParent)
        {
            if (!jointIndex.TryGetValue(p, out int j)) continue;
            // Vertices go into the joint's bind space, then skin fully to that joint.
            Matrix4x4.Invert(p.WorldMatrix, out var invJoint);
            var toJoint = node.WorldMatrix * invJoint;
            // Skinning applies InverseBind * jointWorld; pre-multiply by the bind world so the rest pose matches.
            local = toJoint * p.WorldMatrix;
            int n = mesh.VertexCount;
            mesh.Joints = new Vector4[n];
            mesh.Weights = new Vector4[n];
            for (int i = 0; i < n; i++)
            {
                mesh.Joints[i] = new Vector4(j, 0, 0, 0);
                mesh.Weights[i] = new Vector4(1, 0, 0, 0);
            }
            return true;
        }
        return false;
    }

    private static MeshData ReadPrimitive(MeshPrimitive prim, Dictionary<Node, int> jointIndex, Skin skin)
    {
        var pos = prim.GetVertexAccessor("POSITION");
        if (pos == null) return null;
        var mesh = new MeshData { Positions = pos.AsVector3Array().ToArray() };
        mesh.Normals = prim.GetVertexAccessor("NORMAL")?.AsVector3Array().ToArray();
        mesh.Uvs = prim.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array().ToArray();
        mesh.Uv1 = prim.GetVertexAccessor("TEXCOORD_1")?.AsVector2Array().ToArray();
        mesh.Tangents = prim.GetVertexAccessor("TANGENT")?.AsVector4Array().ToArray();
        var col = prim.GetVertexAccessor("COLOR_0");
        if (col != null)
            mesh.Colors = col.Dimensions == SharpGLTF.Schema2.DimensionType.VEC3
                ? col.AsVector3Array().Select(c => new Vector4(c, 1f)).ToArray()
                : col.AsVector4Array().ToArray();
        if (jointIndex != null && skin != null)
        {
            var j = prim.GetVertexAccessor("JOINTS_0");
            var w = prim.GetVertexAccessor("WEIGHTS_0");
            if (j != null && w != null)
            {
                // Primitive joint indices index the node's skin; remap to skeleton joints (same skin here).
                var map = new int[skin.JointsCount];
                for (int i = 0; i < map.Length; i++) map[i] = jointIndex.TryGetValue(skin.Joints[i], out int k) ? k : 0;
                mesh.Joints = j.AsVector4Array().Select(v => new Vector4(map[(int)v.X], map[(int)v.Y], map[(int)v.Z], map[(int)v.W])).ToArray();
                mesh.Weights = w.AsVector4Array().Select(v =>
                {
                    float s = v.X + v.Y + v.Z + v.W;
                    return s > 1e-6f ? v / s : new Vector4(1, 0, 0, 0);
                }).ToArray();
            }
        }
        if (prim.MorphTargetsCount > 0)
        {
            var target = prim.GetMorphTargetAccessors(0);
            if (target.TryGetValue("POSITION", out var dp)) mesh.MorphPositions = dp.AsVector3Array().ToArray();
            if (target.TryGetValue("NORMAL", out var dn)) mesh.MorphNormals = dn.AsVector3Array().ToArray();
        }
        var indices = prim.GetIndices();
        mesh.Indices = indices != null ? indices.ToArray() : Enumerable.Range(0, mesh.Positions.Length).Select(i => (uint)i).ToArray();
        return mesh;
    }

    /// <summary>One material of a file by name (case-insensitive), without loading its meshes; null if absent.</summary>
    public static MaterialData LoadMaterial(string path, string name, bool loadTextures = true)
    {
        var root = ReadRoot(path);
        var m = root.LogicalMaterials.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        return m == null ? null : ReadMaterial(path, m, loadTextures);
    }

    /// <summary>The names of a file's materials.</summary>
    public static IReadOnlyList<string> MaterialNames(string path) => ReadRoot(path).LogicalMaterials.Select(m => m.Name ?? "").ToList();

    private static MaterialData ReadMaterial(string path, Material m, bool loadTextures)
    {
        var md = new MaterialData();
        if (m == null) return md;
        md.Name = m.Name ?? $"material{m.LogicalIndex}";
        md.AlphaMode = m.Alpha switch { AlphaMode.MASK => AlphaModeKind.Mask, AlphaMode.BLEND => AlphaModeKind.Blend, _ => AlphaModeKind.Opaque };
        md.AlphaCutoff = m.AlphaCutoff;
        md.DoubleSided = m.DoubleSided;
        ImageRef Img(MaterialChannel? ch)
        {
            if (!loadTextures || ch?.Texture?.PrimaryImage == null) return null;
            var img = ch.Value.Texture.PrimaryImage;
            return new ImageRef($"{path}#img{img.LogicalIndex}", img.Content.Content.ToArray());
        }
        var bc = m.FindChannel("BaseColor");
        if (bc.HasValue)
        {
            md.BaseColor = bc.Value.Color;
            md.BaseColorImage = Img(bc);
        }
        var mr = m.FindChannel("MetallicRoughness");
        if (mr.HasValue)
        {
            md.Metallic = SafeFactor(mr.Value, "MetallicFactor", 1f);
            md.Roughness = SafeFactor(mr.Value, "RoughnessFactor", 1f);
            md.MetallicRoughnessImage = Img(mr);
        }
        var nm = m.FindChannel("Normal");
        if (nm.HasValue)
        {
            md.NormalImage = Img(nm);
            md.NormalScale = SafeFactor(nm.Value, "NormalScale", 1f);
        }
        var em = m.FindChannel("Emissive");
        if (em.HasValue)
        {
            var c = em.Value.Color;
            float strength = SafeFactor(em.Value, "EmissiveStrength", 1f);
            md.Emissive = new Vector3(c.X, c.Y, c.Z) * strength;
            md.EmissiveImage = Img(em);
        }
        return md;
    }

    private static float SafeFactor(MaterialChannel ch, string key, float fallback)
    {
        try { return ch.GetFactor(key); }
        catch { return fallback; }
    }

    private static Skeleton BuildSkeleton(Skin skin, out Dictionary<Node, int> index)
    {
        // Order joints parent-first so world matrices compute in one pass.
        var jointNodes = Enumerable.Range(0, skin.JointsCount).Select(i => skin.GetJoint(i)).ToList();
        var set = jointNodes.Select(j => j.Joint).ToHashSet();
        int Depth(Node n) { int d = 0; for (var p = n.VisualParent; p != null; p = p.VisualParent) if (set.Contains(p)) d++; return d; }
        var ordered = jointNodes.Select((j, i) => (j, i)).OrderBy(x => Depth(x.j.Joint)).ThenBy(x => x.i).ToList();
        index = new Dictionary<Node, int>();
        for (int i = 0; i < ordered.Count; i++) index[ordered[i].j.Joint] = i;
        var sk = new Skeleton { Joints = new Joint[ordered.Count] };
        for (int i = 0; i < ordered.Count; i++)
        {
            var (j, _) = ordered[i];
            var node = j.Joint;
            int parent = -1;
            for (var p = node.VisualParent; p != null; p = p.VisualParent)
                if (index.TryGetValue(p, out parent)) break;
                else parent = -1;
            var lt = node.LocalTransform;
            sk.Joints[i] = new Joint
            {
                Name = node.Name ?? $"joint{i}",
                Parent = parent,
                Bind = new JointPose { T = lt.Translation, R = lt.Rotation, S = lt.Scale },
                InverseBind = j.InverseBindMatrix,
            };
            if (parent < 0 && node.VisualParent != null) sk.RootTransform = node.VisualParent.WorldMatrix;
        }
        return sk;
    }

    private static AnimationClip ReadClip(GltfAnimation anim, Skeleton sk, Dictionary<Node, int> jointIndex, float timeScale)
    {
        var clip = new AnimationClip(anim.Name ?? $"anim{anim.LogicalIndex}", sk.Count);
        float duration = 0f;
        bool any = false;
        foreach (var ch in anim.Channels)
        {
            if (ch.TargetNode == null) continue;
            if (!jointIndex.TryGetValue(ch.TargetNode, out int j))
            {
                // Animations from another file are retargeted by joint name.
                j = sk.IndexOf(ch.TargetNode.Name);
                if (j < 0) continue;
            }
            switch (ch.TargetNodePath)
            {
                case PropertyPath.translation:
                    clip.Translation[j] = ReadTrack(ch.GetTranslationSampler(), timeScale, ref duration);
                    any = true;
                    break;
                case PropertyPath.rotation:
                {
                    var t = ReadTrack(ch.GetRotationSampler(), timeScale, ref duration);
                    for (int i = 1; i < t.Values.Length; i++)   // keep consecutive keys on one hemisphere
                        if (Quaternion.Dot(t.Values[i - 1], t.Values[i]) < 0f) t.Values[i] = -t.Values[i];
                    clip.Rotation[j] = t;
                    any = true;
                    break;
                }
                case PropertyPath.scale:
                    clip.Scale[j] = ReadTrack(ch.GetScaleSampler(), timeScale, ref duration);
                    any = true;
                    break;
            }
        }
        clip.Duration = duration;
        return any ? clip : null;
    }

    private static Track<T> ReadTrack<T>(IAnimationSampler<T> sampler, float timeScale, ref float duration) where T : struct
    {
        var track = new Track<T>();
        if (sampler.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE)
        {
            var keys = sampler.GetCubicKeys().ToArray();
            track.Times = keys.Select(k => k.Key * timeScale).ToArray();
            track.Values = keys.Select(k => k.Value.Value).ToArray();
        }
        else
        {
            var keys = sampler.GetLinearKeys().ToArray();
            track.Times = keys.Select(k => k.Key * timeScale).ToArray();
            track.Values = keys.Select(k => k.Value).ToArray();
            track.Step = sampler.InterpolationMode == AnimationInterpolationMode.STEP;
        }
        if (track.Times.Length > 0) duration = Math.Max(duration, track.Times[^1]);
        return track;
    }

    /// <summary>Loads the clips of another .glb onto <paramref name="skeleton"/> by joint name (pose/emote files).
    /// rename maps source clip names to new ones; with a rename map, only renamed clips are kept.
    /// Returns the clip names added.</summary>
    public static List<string> LoadClipsInto(Skeleton skeleton, string path, IReadOnlyDictionary<string, string> rename = null, float timeScale = 1f)
    {
        var root = ReadRoot(path);
        var byName = new Dictionary<Node, int>();
        foreach (var n in root.LogicalNodes)
        {
            int i = skeleton.IndexOf(n.Name);
            if (i >= 0) byName[n] = i;
        }
        var added = new List<string>();
        foreach (var anim in root.LogicalAnimations)
        {
            string name = anim.Name ?? "";
            if (rename != null)
            {
                if (!rename.TryGetValue(name, out var newName)) continue;
                name = newName;
            }
            var clip = ReadClip(anim, skeleton, byName, timeScale);
            if (clip == null) continue;
            clip.Name = name;
            skeleton.Clips[name] = clip;
            added.Add(name);
        }
        return added;
    }
}

using System.Numerics;
using System.Text.Json;
using Rat.Assets;
using Rat.Core;
using Rat.Graphics;

namespace Rat.Building;

/// <summary>A builder material as read from its reference (CPU side, no GPU needed).</summary>
public sealed class BuilderMaterialInfo
{
    public MaterialData Data;
    /// <summary>Metres of surface one repeat of the textures covers (builder UVs are in metres).</summary>
    public float TileSize = 2f;
    public bool CastShadow = true;
    // Shading extras (as the imported scene's material overrides): shine, fade, unlit, and Source-style water.
    public float SpecularStrength = 1f, BaseAlpha = 1f;
    public bool SelfIllum, Ssr;
    public Vector2 Pan1, Pan2;
    public float UvScale = 1f, Uv2Scale = 1f;

    public BuilderMaterialInfo CopyWith(MaterialData data) => new()
    {
        Data = data, TileSize = TileSize, CastShadow = CastShadow, SpecularStrength = SpecularStrength, BaseAlpha = BaseAlpha,
        SelfIllum = SelfIllum, Ssr = Ssr, Pan1 = Pan1, Pan2 = Pan2, UvScale = UvScale, Uv2Scale = Uv2Scale,
    };
}

/// <summary>
/// Materials for build tools, named by a string reference:
/// <list type="bullet">
/// <item>empty: the blockout grid (light grey, a line every metre and a faint one every 25 cm, so sizes read at a
/// glance), or plain grey if the engine's content isn't there;</item>
/// <item><c>models/map/mainmap.glb#Brick</c>: a material from a model file, by name (textures and all);</item>
/// <item><c>materials/brick_red.ratmat</c>: a small JSON file:
/// <c>{ "From": "models/map/mainmap.glb#Brick", "TileSize": 3, "BaseColor": [1,1,1,1], "BaseColorTexture": "textures/x.png",
/// "NormalTexture": "…", "MetallicRoughnessTexture": "…", "Metallic": 0, "Roughness": 0.8, "NormalScale": 1,
/// "DoubleSided": false, "AlphaMode": "Opaque", "CastShadow": true, "SpecularStrength": 1, "BaseAlpha": 1, "SelfIllum": false,
/// "Ssr": false, "Pan1": [u,v], "Pan2": [u,v], "UvScale": 1, "Uv2Scale": 1 }</c>; every key optional, "From" gives the
/// starting values. Pan/UvScale make Source-style water (two panned normal-map samples).</item>
/// </list>
/// Model materials are single-sided unless see-through: builder faces are closed and wound correctly, and the main
/// map's materials come marked double-sided from Source.
/// Each reference is read once; GPU materials are shared by every builder using them.
/// </summary>
public static class BuilderMaterials
{
    static readonly Dictionary<string, BuilderMaterialInfo> Infos = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Material> Gpu = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Texture2D> Textures = new(StringComparer.OrdinalIgnoreCase);

    public static float TileSize(string reference) => Info(reference).TileSize;

    public static BuilderMaterialInfo Info(string reference)
    {
        reference ??= "";
        lock (Infos)
        {
            if (Infos.TryGetValue(reference, out var info)) return info;
            try
            {
                info = Read(reference, 0);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                Log.Warn($"[Build] material '{reference}': {e.Message}; using plain grey");
                info = null;
            }
            return Infos[reference] = info ?? Plain();
        }
    }

    const string GridTexture = "textures/builder_grid.png";

    /// <summary>What a builder face with no material shows: the 1 m blockout grid.</summary>
    static BuilderMaterialInfo Blockout()
    {
        var info = Plain();
        if (!Vfs.Exists(GridTexture)) return info;
        info.Data.Name = "builder_grid";
        info.Data.BaseColor = Vector4.One;
        info.Data.BaseColorImage = Image(GridTexture);
        info.TileSize = 1f;
        return info;
    }

    static BuilderMaterialInfo Plain() => new()
    {
        Data = new MaterialData { Name = "builder_default", BaseColor = new Vector4(0.58f, 0.59f, 0.61f, 1f), Metallic = 0f, Roughness = 0.85f },
    };

    static BuilderMaterialInfo Read(string reference, int depth)
    {
        if (reference.Length == 0) return depth == 0 ? Blockout() : Plain();
        if (depth > 4) throw new InvalidDataException("'From' chain too deep");
        int hash = reference.IndexOf('#');
        if (hash > 0)
        {
            string file = reference[..hash], name = reference[(hash + 1)..];
            if (!Vfs.Exists(file)) throw new IOException($"{file} not found");
            var data = GltfLoader.LoadMaterial(file, name) ?? throw new InvalidDataException($"{file} has no material '{name}'");
            data.DoubleSided = data.AlphaMode != AlphaModeKind.Opaque;
            return new BuilderMaterialInfo { Data = data };
        }
        if (!Vfs.Exists(reference)) throw new IOException("not found");
        using var doc = JsonDocument.Parse(Vfs.ReadAllText(reference), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        var info = root.TryGetProperty("From", out var from) ? Read(from.GetString() ?? "", depth + 1) : Plain();
        var d = Copy(info.Data);
        d.Name = Path.GetFileNameWithoutExtension(reference);
        info = info.CopyWith(d);
        foreach (var p in root.EnumerateObject())
        {
            switch (p.Name)
            {
                case "From": break;
                case "TileSize": info.TileSize = p.Value.GetSingle(); break;
                case "CastShadow": info.CastShadow = p.Value.GetBoolean(); break;
                case "BaseColor":
                    var c = p.Value.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    d.BaseColor = new Vector4(c[0], c[1], c[2], c.Length > 3 ? c[3] : 1f);
                    break;
                case "BaseColorTexture": d.BaseColorImage = Image(p.Value.GetString()); break;
                case "NormalTexture": d.NormalImage = Image(p.Value.GetString()); break;
                case "MetallicRoughnessTexture": d.MetallicRoughnessImage = Image(p.Value.GetString()); break;
                case "Metallic": d.Metallic = p.Value.GetSingle(); break;
                case "Roughness": d.Roughness = p.Value.GetSingle(); break;
                case "NormalScale": d.NormalScale = p.Value.GetSingle(); break;
                case "DoubleSided": d.DoubleSided = p.Value.GetBoolean(); break;
                case "AlphaMode": d.AlphaMode = Enum.Parse<AlphaModeKind>(p.Value.GetString() ?? "Opaque", true); break;
                case "SpecularStrength": info.SpecularStrength = p.Value.GetSingle(); break;
                case "BaseAlpha": info.BaseAlpha = p.Value.GetSingle(); break;
                case "SelfIllum": info.SelfIllum = p.Value.GetBoolean(); break;
                case "Ssr": info.Ssr = p.Value.GetBoolean(); break;
                case "Pan1": info.Pan1 = Vec2(p.Value); break;
                case "Pan2": info.Pan2 = Vec2(p.Value); break;
                case "UvScale": info.UvScale = p.Value.GetSingle(); break;
                case "Uv2Scale": info.Uv2Scale = p.Value.GetSingle(); break;
                default: Log.Warn($"[Build] material '{reference}': unknown key '{p.Name}'"); break;
            }
        }
        return info;
    }

    static Vector2 Vec2(JsonElement e)
    {
        var c = e.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        return new Vector2(c[0], c.Length > 1 ? c[1] : 0f);
    }

    static ImageRef Image(string path) =>
        string.IsNullOrEmpty(path) ? null : Vfs.Exists(path) ? new ImageRef(Vfs.Normalize(path), Vfs.ReadAllBytes(path)) : throw new IOException($"{path} not found");

    static MaterialData Copy(MaterialData s) => new()
    {
        Name = s.Name, BaseColor = s.BaseColor, Metallic = s.Metallic, Roughness = s.Roughness, NormalScale = s.NormalScale,
        Emissive = s.Emissive, AlphaMode = s.AlphaMode, AlphaCutoff = s.AlphaCutoff, DoubleSided = s.DoubleSided,
        BaseColorImage = s.BaseColorImage, MetallicRoughnessImage = s.MetallicRoughnessImage, NormalImage = s.NormalImage, EmissiveImage = s.EmissiveImage,
    };

    /// <summary>The GPU material for a reference (needs a GPU device); shared, never disposed by a builder.</summary>
    public static Material Get(string reference)
    {
        reference ??= "";
        lock (Gpu)
        {
            if (Gpu.TryGetValue(reference, out var m)) return m;
            var info = Info(reference);
            m = new Material
            {
                Name = info.Data.Name, BaseColor = info.Data.BaseColor, Metallic = info.Data.Metallic, Roughness = info.Data.Roughness,
                NormalScale = info.Data.NormalScale, EmissiveColor = info.Data.Emissive, AlphaMode = info.Data.AlphaMode,
                AlphaCutoff = info.Data.AlphaCutoff, DoubleSided = info.Data.DoubleSided || info.Data.AlphaMode != AlphaModeKind.Opaque,
                CastShadow = info.CastShadow, SpecularStrength = info.SpecularStrength, BaseAlpha = info.BaseAlpha,
                SelfIllum = info.SelfIllum, SsrReflections = info.Ssr, NormalPan1 = info.Pan1, NormalPan2 = info.Pan2,
                NormalUvScale = info.UvScale, NormalUv2Scale = info.Uv2Scale,
                // Repeating textures: builder UVs run past 0..1 by design.
                Albedo = Texture(info.Data.BaseColorImage), MetallicRoughness = Texture(info.Data.MetallicRoughnessImage),
                Normal = Texture(info.Data.NormalImage), Emissive = Texture(info.Data.EmissiveImage),
            };
            if (m.SelfIllum) m.EmissiveColor = Vector3.Zero;
            m.MarkDirty();
            return Gpu[reference] = m;
        }
    }

    static Texture2D Texture(ImageRef img)
    {
        if (img == null) return null;
        if (Textures.TryGetValue(img.Key, out var t)) return t;
        try
        {
            t = Texture2D.FromEncoded(img.Bytes, mipmaps: true, repeat: true);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or InvalidDataException)
        {
            Log.Warn($"[Build] texture {img.Key}: {e.Message}");
            t = null;
        }
        return Textures[img.Key] = t;
    }

    /// <summary>Forgets every reference read (after a material file changed on disk).</summary>
    public static void Reload()
    {
        lock (Infos) Infos.Clear();
        lock (Gpu) Gpu.Clear();
    }
}

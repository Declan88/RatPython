using System.Collections.Frozen;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rat.Core;

/// <summary>
/// Every asset read goes through here, by logical paths relative to a content folder: "models/map/mainmap.glb".
/// Asset files and folders are named in lowercase, and lookups are lowercased too (an older "Assets/Models/..."
/// spelling still finds the file), so loose files and the pack behave the same on every platform.
///
/// Two content roots, searched in order: the game's "assets" folder, then the engine's "engine/content" folder
/// (shaders and other genre-free data). Dev runs read loose files from both, found by walking up from the
/// executable. A shipped build has assets/pack.idx: every read then comes from the encrypted pack, which holds both
/// (<see cref="PackFormat"/>), and loose files are not looked at.
/// </summary>
public static class Vfs
{
    private static FrozenDictionary<string, PackFormat.IndexEntry> _index;
    private static byte[] _key;
    private static string[] _roots;

    /// <summary>The game's content folder ("assets"); also where a shipped build keeps its pack.</summary>
    public static string GameRoot { get; private set; } = Path.Combine(AppContext.BaseDirectory, "assets");
    /// <summary>The engine's content folder ("engine/content"), or null when it isn't there (a packed build).</summary>
    public static string EngineRoot { get; private set; }
    public static string AssetRoot => GameRoot;
    public static bool IsPacked => _index != null;

    /// <summary>
    /// Finds the content roots and, if the build is packed, loads the index with <paramref name="key"/>.
    /// <paramref name="gameContent"/> names the game's content folder; by default it is the nearest "assets" folder
    /// above the executable (or beside one of those folders, for tools that live outside the game's tree).
    /// A read before any Init (a test, a tool) runs it with the defaults first.
    /// </summary>
    public static void Init(byte[] key = null, string gameContent = null)
    {
        _key = key;
        _index = null;
        gameContent ??= Environment.GetEnvironmentVariable("RAT_GAME_CONTENT");
        GameRoot = gameContent != null ? Path.GetFullPath(gameContent)
            : FindUp(d => Path.Combine(d, "assets")) ?? FindUp(d => Directory.EnumerateDirectories(d)
                .Select(c => Path.Combine(c, "assets")).FirstOrDefault(Directory.Exists))
            ?? Path.Combine(AppContext.BaseDirectory, "assets");
        EngineRoot = FindUp(d => Path.Combine(d, "engine", "content"));
        _roots = EngineRoot != null ? [GameRoot, EngineRoot] : [GameRoot];

        string idx = Path.Combine(GameRoot, PackFormat.IndexName);
        if (File.Exists(idx))
        {
            if (key == null)
                throw new InvalidOperationException("This build ships packed assets but has no asset key compiled in.");
            _index = PackFormat.DecodeIndex(File.ReadAllBytes(idx), key).ToFrozenDictionary();
            Log.Info($"Packed assets: {_index.Count} files");
        }
        else
        {
            Log.Info($"Loose assets from {GameRoot}" + (EngineRoot != null ? $" + {EngineRoot}" : ""));
        }
    }

    /// <summary>The first folder above the executable for which <paramref name="candidate"/> names an existing
    /// directory.</summary>
    private static string FindUp(Func<string, string> candidate)
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10 && dir != null; i++)
        {
            try
            {
                if (candidate(dir) is { } c && Directory.Exists(c)) return c;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        return null;
    }

    /// <summary>"Assets/Models/rat.glb", "models/rat.glb" → the logical path (and pack key) "models/rat.glb".</summary>
    public static string Normalize(string path)
    {
        path = path.Replace('\\', '/').Trim('/');
        if (path.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) path = path[7..];
        return path.ToLowerInvariant();
    }

    /// <summary>The loose file for a logical path: the first content root that has it (else the game's).</summary>
    private static string LoosePath(string path)
    {
        if (_roots == null) Init();
        if (Path.IsPathRooted(path)) return path;
        string rel = Normalize(path);
        foreach (var root in _roots)
        {
            string full = Path.Combine(root, rel);
            if (File.Exists(full) || Directory.Exists(full)) return full;
        }
        return Path.Combine(GameRoot, rel);
    }

    public static bool Exists(string path)
    {
        if (_index != null) return _index.ContainsKey(Normalize(path));
        return File.Exists(LoosePath(path));
    }

    public static byte[] ReadAllBytes(string path)
    {
        if (_index != null)
        {
            string key = Normalize(path);
            if (!_index.TryGetValue(key, out var entry))
                throw new FileNotFoundException($"Asset not in pack: {path}");
            byte[] blob = File.ReadAllBytes(Path.Combine(GameRoot, PackFormat.BlobDir, entry.Blob));
            return PackFormat.Decrypt(blob, _key, key);
        }
        return File.ReadAllBytes(LoosePath(path));
    }

    public static string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));

    public static Stream OpenRead(string path) => new MemoryStream(ReadAllBytes(path), writable: false);

    /// <summary>Logical paths of the files inside <paramref name="dir"/> across the content roots (the game's copy
    /// wins), optionally filtered by extension (".wav").</summary>
    public static IEnumerable<string> ListFiles(string dir, string extension = null, bool recursive = false)
    {
        if (_roots == null) Init();
        string prefix = Normalize(dir).TrimEnd('/');
        prefix = prefix.Length == 0 ? "" : prefix + "/";
        if (_index != null)
        {
            foreach (var (k, entry) in _index)
            {
                if (!k.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (!recursive && k.IndexOf('/', prefix.Length) >= 0) continue;
                if (extension != null && !k.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
                yield return entry.RealPath;
            }
            yield break;
        }
        var seen = new HashSet<string>();
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        foreach (var root in _roots)
        {
            string full = Path.Combine(root, prefix);
            if (!Directory.Exists(full)) continue;
            foreach (var f in Directory.EnumerateFiles(full, extension == null ? "*" : "*" + extension, option))
            {
                string rel = Path.GetRelativePath(root, f).Replace('\\', '/').ToLowerInvariant();
                if (seen.Add(rel)) yield return rel;
            }
        }
    }

    /// <summary>Last-write time for cache invalidation (the pack's recorded size stands in when packed).</summary>
    public static long Stamp(string path)
    {
        if (_index != null) return _index.TryGetValue(Normalize(path), out var e) ? e.Size : 0;
        var full = LoosePath(path);
        return File.Exists(full) ? File.GetLastWriteTimeUtc(full).Ticks ^ new FileInfo(full).Length : 0;
    }
}

/// <summary>
/// Packed asset format: assets/pack.idx (encrypted index) + assets/pk/&lt;hash&gt;.dat (one blob per asset).
///
/// Same delta-friendly design as the Python pack_format.py - one file per asset, encrypted
/// DETERMINISTICALLY, so an unchanged asset is byte-identical between builds and Steam re-sends nothing for it.
/// The cipher is stronger though: AES-256-GCM (authenticated) with a nonce derived from HMAC(key, path, content
/// hash), stored in the blob. Same content → same nonce → same bytes; different content never reuses a nonce.
/// Data is Brotli-compressed first when that saves at least 3%.
///
/// Blob: [12 nonce][16 tag][ciphertext of ( 1 flag byte (0 stored, 1 brotli) + data )]
/// </summary>
public static class PackFormat
{
    public const string IndexName = "pack.idx";
    public const string BlobDir = "pk";
    private const float CompressMinGain = 0.97f;

    public readonly record struct IndexEntry(string RealPath, string Blob, long Size);

    public static string BlobName(byte[] key, string normalizedPath)
    {
        var h = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("name\0" + normalizedPath));
        return Convert.ToHexStringLower(h, 0, 16) + ".dat";
    }

    public static byte[] Encrypt(byte[] data, byte[] key, string tag, bool compress = true)
    {
        byte[] payload;
        if (compress && TryBrotli(data, out var packed) && packed.Length < data.Length * CompressMinGain)
        {
            payload = new byte[packed.Length + 1];
            payload[0] = 1;
            packed.CopyTo(payload, 1);
        }
        else
        {
            payload = new byte[data.Length + 1];
            data.CopyTo(payload, 1);
        }
        var contentHash = SHA256.HashData(payload);
        byte[] nonceInput = [.. Encoding.UTF8.GetBytes("nonce\0" + tag + "\0"), .. contentHash];
        var nonceSource = HMACSHA256.HashData(key, nonceInput);
        var nonce = nonceSource.AsSpan(0, 12).ToArray();
        var blob = new byte[12 + 16 + payload.Length];
        nonce.CopyTo(blob, 0);
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, payload, blob.AsSpan(28), blob.AsSpan(12, 16), Encoding.UTF8.GetBytes(tag));
        return blob;
    }

    public static byte[] Decrypt(byte[] blob, byte[] key, string tag)
    {
        if (blob.Length < 29) throw new InvalidDataException("asset blob too short");
        var payload = new byte[blob.Length - 28];
        using (var aes = new AesGcm(key, 16))
        {
            try
            {
                aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), payload, Encoding.UTF8.GetBytes(tag));
            }
            catch (CryptographicException)
            {
                throw new InvalidDataException("asset blob did not decrypt (wrong key, or a corrupt/old file)");
            }
        }
        if (payload[0] == 0) return payload.AsSpan(1).ToArray();
        using var input = new MemoryStream(payload, 1, payload.Length - 1);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(payload.Length * 2);
        brotli.CopyTo(output);
        return output.ToArray();
    }

    private static bool TryBrotli(byte[] data, out byte[] packed)
    {
        // Already-compressed formats don't shrink; skip the work.
        packed = null;
        if (data.Length < 64) return false;
        var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        if (!BrotliEncoder.TryCompress(data, buffer, out int written, quality: 9, window: 22)) return false;
        packed = buffer.AsSpan(0, written).ToArray();
        return true;
    }

    public static byte[] EncodeIndex(Dictionary<string, IndexEntry> files, byte[] key)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteStartObject("files");
            foreach (var (k, e) in files.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.WriteStartArray(k);
                w.WriteStringValue(e.RealPath);
                w.WriteStringValue(e.Blob);
                w.WriteNumberValue(e.Size);
                w.WriteEndArray();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encrypt(ms.ToArray(), key, "index");
    }

    public static Dictionary<string, IndexEntry> DecodeIndex(byte[] blob, byte[] key)
    {
        var json = Decrypt(blob, key, "index");
        using var doc = JsonDocument.Parse(json);
        var result = new Dictionary<string, IndexEntry>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.GetProperty("files").EnumerateObject())
        {
            var a = p.Value;
            result[p.Name] = new IndexEntry(a[0].GetString(), a[1].GetString(), a[2].GetInt64());
        }
        return result;
    }
}

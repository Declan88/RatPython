using System.Security.Cryptography;
using Rat.Core;

// Rat.Packer: packs a game's content (and the engine's) into the encrypted, delta-friendly form a shipped build
// reads (Rat.Core.PackFormat): <out>/pack.idx plus <out>/pk/<name>.dat, one blob per asset. Encryption is
// deterministic, so an asset that didn't change is byte-identical to last build's and Steam re-sends nothing for it;
// blobs no longer in the index are deleted.
//
//   Rat.Packer <game content> <engine content> <out dir> --key <key file> [--verify]
//
// The key file (32 random bytes) is made on the first run if it doesn't exist. KEEP IT and never commit it: a new key
// re-encrypts every asset, so every player re-downloads the whole game.

string Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
var positional = args.Where((a, i) => !a.StartsWith("--") && (i == 0 || !args[i - 1].StartsWith("--key"))).ToArray();
if (positional.Length < 3 || Arg("--key") is not { } keyPath)
{
    Console.Error.WriteLine("usage: Rat.Packer <game content> <engine content> <out dir> --key <key file> [--verify]");
    return 2;
}
var (gameRoot, engineRoot, outDir) = (Path.GetFullPath(positional[0]), Path.GetFullPath(positional[1]), Path.GetFullPath(positional[2]));

byte[] key;
if (File.Exists(keyPath)) key = File.ReadAllBytes(keyPath);
else
{
    key = RandomNumberGenerator.GetBytes(32);
    File.WriteAllBytes(keyPath, key);
    Console.WriteLine($"made a new asset key: {keyPath} (back it up; never commit it)");
}
if (key.Length != 32)
{
    Console.Error.WriteLine($"{keyPath}: an asset key is 32 bytes");
    return 2;
}

var files = Packer.Collect(gameRoot, engineRoot);
var stats = Packer.Pack(files, key, outDir);
Console.WriteLine($"packed {files.Count} files ({stats.Bytes / (1024.0 * 1024.0):F1} MB) into {outDir}: " +
                  $"{stats.Written} written, {stats.Unchanged} unchanged, {stats.Removed} stale removed");
if (args.Contains("--verify"))
{
    int bad = Packer.Verify(files, key, outDir);
    Console.WriteLine(bad == 0 ? "verified: every asset decrypts to its source" : $"VERIFY FAILED: {bad} assets differ");
    if (bad != 0) return 1;
}
return 0;

/// <summary>What goes in the pack and how it's written.</summary>
public static class Packer
{
    /// <summary>Not needed at run time: shader sources (the compiled .spv/.dxil/.msl in shaders/bin are), editor files, the exe icon.</summary>
    static readonly string[] SkippedExtensions = [".hlsl", ".hlsli", ".blend", ".blend1", ".ico"];

    /// <summary>Every runtime file by logical path (lowercase, as Vfs looks it up); the game's copy wins over the
    /// engine's.</summary>
    public static SortedDictionary<string, string> Collect(string gameRoot, string engineRoot)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in new[] { gameRoot, engineRoot })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var full in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = Vfs.Normalize(Path.GetRelativePath(root, full));
                if (rel == PackFormat.IndexName || rel.StartsWith(PackFormat.BlobDir + "/", StringComparison.Ordinal)) continue;
                if (SkippedExtensions.Contains(Path.GetExtension(rel))) continue;
                files.TryAdd(rel, full);
            }
        }
        return files;
    }

    public readonly record struct Stats(int Written, int Unchanged, int Removed, long Bytes);

    /// <summary>Writes the blobs (only those whose bytes changed) and the index, and deletes stale blobs.</summary>
    public static Stats Pack(IReadOnlyDictionary<string, string> files, byte[] key, string outDir)
    {
        var blobDir = Path.Combine(outDir, PackFormat.BlobDir);
        Directory.CreateDirectory(blobDir);
        var index = new Dictionary<string, PackFormat.IndexEntry>(StringComparer.Ordinal);
        int written = 0, unchanged = 0;
        long bytes = 0;
        foreach (var (path, full) in files)
        {
            var data = File.ReadAllBytes(full);
            var blob = PackFormat.Encrypt(data, key, path);
            var name = PackFormat.BlobName(key, path);
            var target = Path.Combine(blobDir, name);
            if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(blob)) unchanged++;
            else
            {
                File.WriteAllBytes(target, blob);
                written++;
            }
            bytes += blob.Length;
            index[path] = new PackFormat.IndexEntry(path, name, data.Length);
        }
        File.WriteAllBytes(Path.Combine(outDir, PackFormat.IndexName), PackFormat.EncodeIndex(index, key));
        var live = index.Values.Select(e => e.Blob).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int removed = 0;
        foreach (var stale in Directory.EnumerateFiles(blobDir, "*.dat").Where(f => !live.Contains(Path.GetFileName(f))).ToList())
        {
            File.Delete(stale);
            removed++;
        }
        return new Stats(written, unchanged, removed, bytes);
    }

    /// <summary>Reads the pack back with the key and compares every asset with its source. Returns how many differ.</summary>
    public static int Verify(IReadOnlyDictionary<string, string> files, byte[] key, string outDir)
    {
        var index = PackFormat.DecodeIndex(File.ReadAllBytes(Path.Combine(outDir, PackFormat.IndexName)), key);
        int bad = index.Count == files.Count ? 0 : Math.Abs(index.Count - files.Count);
        foreach (var (path, full) in files)
        {
            if (!index.TryGetValue(path, out var entry)) continue;
            var data = PackFormat.Decrypt(File.ReadAllBytes(Path.Combine(outDir, PackFormat.BlobDir, entry.Blob)), key, path);
            if (!data.AsSpan().SequenceEqual(File.ReadAllBytes(full))) bad++;
        }
        return bad;
    }
}

#nullable enable
// Offline shader compiler, with DXC and spirv-cross from the Vulkan SDK. Each stage is compiled for every SDL GPU
// backend: HLSL → SPIR-V (Vulkan), HLSL → DXIL (D3D12; DXC signs it), SPIR-V → MSL source (Metal), and the SPIR-V
// is reflected for the resource counts SDL_CreateGPUShader needs. Usage: Rat.ShaderCompiler [shader dir] [--force]
// The compiled files are committed under each shader folder's bin/, so building the game never needs the SDK.

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

// Every content root's shaders: the engine's (engine/content/shaders) and each game's (<game>/assets/shaders). A
// game's shaders can include the engine's headers (beam.hlsli, common.hlsli). Each compiled stage gets bin/{name}.spv
// and bin/{name}.json (SDL's resource counts), so the content roots never share a file and the game's bin folder can
// sit beside the engine's in the virtual file system. Also bin/{name}.dxil and bin/{name}.msl.
var dirArg = args.FirstOrDefault(a => !a.StartsWith("--"));
bool force = args.Contains("--force");
string engineDir = FindEngineShaderDir();
List<string> dirs = dirArg != null ? [Path.GetFullPath(dirArg)] : FindShaderDirs(engineDir);
string sdkBin = FindSdkBin();
string dxc = Path.Combine(sdkBin, OperatingSystem.IsWindows() ? "dxc.exe" : "dxc");
string cross = Path.Combine(sdkBin, OperatingSystem.IsWindows() ? "spirv-cross.exe" : "spirv-cross");
int built = 0, failed = 0, skipped = 0;
foreach (var dir in dirs) Compile(dir);
Console.WriteLine($"{built} built, {skipped} up to date, {failed} failed");
return failed == 0 ? 0 : 1;

void Compile(string dir)
{
    string bin = Path.Combine(dir, "bin");
    Directory.CreateDirectory(bin);
    File.Delete(Path.Combine(bin, "index.json"));   // the old shared index (one file per stage now)
    var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "shaders.json")))!;
    string[] includeDirs = dir == engineDir ? [dir] : [dir, engineDir];
    // Any include change rebuilds everything that could use it.
    var includeTime = includeDirs.SelectMany(d => Directory.GetFiles(d, "*.hlsli")).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();
    Console.WriteLine($"[{dir}]");
    foreach (var entry in manifest["shaders"]!.AsArray())
    {
        string file = entry!["file"]!.GetValue<string>();
        string src = Path.Combine(dir, file);
        var srcTime = File.GetLastWriteTimeUtc(src);
        if (includeTime > srcTime) srcTime = includeTime;
        foreach (var (stage, profile, define) in new[] { ("vert", "vs_6_0", "STAGE_VERTEX"), ("frag", "ps_6_0", "STAGE_FRAGMENT") })
        {
            foreach (var variant in entry[stage]?.AsArray() ?? [])
            {
                var defines = variant!.AsArray().Select(d => d!.GetValue<string>()).ToArray();
                string name = Path.GetFileNameWithoutExtension(file) + string.Concat(defines.Select(d => "_" + d.ToLowerInvariant())) + "." + stage;
                string spv = Path.Combine(bin, name + ".spv"), meta = Path.Combine(bin, name + ".json");
                string dxil = Path.Combine(bin, name + ".dxil"), msl = Path.Combine(bin, name + ".msl");
                if (!force && new[] { spv, meta, dxil, msl }.All(f => File.Exists(f) && File.GetLastWriteTimeUtc(f) >= srcTime))
                {
                    skipped++;
                    continue;
                }
                var dxcArgs = new List<string>
                {
                    "-spirv", "-T", profile, "-E", stage == "vert" ? "VSMain" : "PSMain", "-D", define,
                    "-fvk-use-dx-layout", "-fspv-target-env=vulkan1.0", "-O3", "-HV", "2021", "-Zpc",
                };
                foreach (var inc in includeDirs) dxcArgs.AddRange(["-I", inc]);
                foreach (var d in defines) dxcArgs.AddRange(["-D", d]);
                dxcArgs.AddRange(["-Fo", spv, src]);
                var (code, output) = Run(dxc, dxcArgs);
                if (code != 0)
                {
                    Console.Error.WriteLine($"FAILED {name}:{Environment.NewLine}{output}");
                    failed++;
                    continue;
                }
                if (output.Contains("warning")) Console.WriteLine($"{name}:{Environment.NewLine}{output}");
                // DXIL: the same source and registers (common.hlsli declares both); the vk:: attributes are ignored.
                var dxilArgs = new List<string>
                {
                    "-T", profile, "-E", stage == "vert" ? "VSMain" : "PSMain", "-D", define, "-O3", "-HV", "2021", "-Zpc",
                    "-Wno-ignored-attributes",
                };
                foreach (var inc in includeDirs) dxilArgs.AddRange(["-I", inc]);
                foreach (var d in defines) dxilArgs.AddRange(["-D", d]);
                dxilArgs.AddRange(["-Fo", dxil, src]);
                (code, output) = Run(dxc, dxilArgs);
                if (code != 0)
                {
                    Console.Error.WriteLine($"FAILED {name} (DXIL):{Environment.NewLine}{output}");
                    failed++;
                    continue;
                }
                if (output.Contains("warning")) Console.WriteLine($"{name} (DXIL):{Environment.NewLine}{output}");
                var (rcode, json) = Run(cross, [spv, "--reflect"]);
                if (rcode != 0)
                {
                    Console.Error.WriteLine($"FAILED reflect {name}:{Environment.NewLine}{json}");
                    failed++;
                    continue;
                }
                try
                {
                    var reflection = JsonNode.Parse(json)!;
                    var counts = Counts(name, stage, reflection);
                    var (mcode, mslText) = Run(cross, [spv, "--msl", "--msl-version", "20100", "--msl-decoration-binding"]);
                    if (mcode != 0) throw new InvalidOperationException($"{name} (MSL):{Environment.NewLine}{mslText}");
                    File.WriteAllText(msl, MetalBindings(name, stage, mslText, reflection, counts));
                    File.WriteAllText(meta, counts.ToJsonString() + Environment.NewLine);
                }
                catch (InvalidOperationException e)
                {
                    Console.Error.WriteLine($"FAILED {e.Message}");
                    failed++;
                    continue;
                }
                Console.WriteLine($"built {name}");
                built++;
            }
        }
    }
}

// SDL's descriptor set layout: vertex textures set 0 / uniforms set 1, fragment textures set 2 / uniforms set 3.
// Within the texture set, bindings run densely: sampled textures from 0, then storage textures, then storage buffers.
// Uniform buffers are dense from 0 in their own set.
static JsonObject Counts(string name, string stage, JsonNode r)
{
    int texSet = stage == "vert" ? 0 : 2, uboSet = texSet + 1;
    if (r["separate_samplers"] is JsonArray ss && ss.Count > 0)
        throw new InvalidOperationException($"{name}: separate samplers are not supported, use the combined texture macros");
    var samplers = Bindings(name, r["textures"], texSet).Concat(Bindings(name, r["separate_images"], texSet)).ToList();
    var storageTex = Bindings(name, r["images"], texSet);
    var storageBuf = Bindings(name, r["ssbos"], texSet);
    var ubos = Bindings(name, r["ubos"], uboSet);
    Dense(name, "samplers", samplers, 0);
    Dense(name, "storage textures", storageTex, samplers.Count);
    Dense(name, "storage buffers", storageBuf, samplers.Count + storageTex.Count);
    Dense(name, "uniform buffers", ubos, 0);
    return new JsonObject
    {
        ["samplers"] = samplers.Count, ["uniform_buffers"] = ubos.Count, ["storage_textures"] = storageTex.Count, ["storage_buffers"] = storageBuf.Count,
    };
}

// MSL from --msl-decoration-binding takes each SPIR-V binding as its Metal index. Textures and samplers already match
// SDL's Metal layout ([[texture(n)]] / [[sampler(n)]], sampled then storage), and so do uniform buffers
// ([[buffer(n)]] from 0); storage buffers come after the uniform buffers ([[buffer(uniform_buffers + i)]]) instead of
// after the textures, so they are renumbered here (by the names spirv-cross kept), and every index is checked.
static string MetalBindings(string name, string stage, string msl, JsonNode r, JsonObject counts)
{
    int ubos = counts["uniform_buffers"]!.GetValue<int>(), firstSsbo = counts["samplers"]!.GetValue<int>() + counts["storage_textures"]!.GetValue<int>();
    foreach (var ssbo in (r["ssbos"] as JsonArray ?? []).OrderBy(s => s!["binding"]!.GetValue<int>()))
    {
        string var = ssbo!["name"]!.GetValue<string>();
        int index = ubos + ssbo["binding"]!.GetValue<int>() - firstSsbo;
        var pattern = new Regex($@"(&\s*{Regex.Escape(var)}\s*\[\[buffer\()\d+(\)\]\])");
        if (pattern.Matches(msl).Count != 1) throw new InvalidOperationException($"{name}: storage buffer {var} not found once in the MSL");
        msl = pattern.Replace(msl, m => m.Groups[1].Value + index + m.Groups[2].Value);
    }
    var used = Regex.Matches(msl, @"\[\[buffer\((\d+)\)\]\]").Select(m => int.Parse(m.Groups[1].Value)).ToList();
    if (used.Count != used.Distinct().Count()) throw new InvalidOperationException($"{name}: MSL buffer indices collide: {string.Join(",", used)}");
    int buffers = ubos + counts["storage_buffers"]!.GetValue<int>();
    if (used.Any(i => i >= buffers)) throw new InvalidOperationException($"{name}: MSL buffer index past {buffers - 1}: {string.Join(",", used)}");
    string entry = stage == "vert" ? "vertex" : "fragment";
    if (!Regex.IsMatch(msl, $@"\b{entry}\s+\S+\s+{(stage == "vert" ? "VSMain" : "PSMain")}\(")) throw new InvalidOperationException($"{name}: no {entry} entry point in the MSL");
    return msl;
}

static List<int> Bindings(string name, JsonNode? list, int set)
{
    var result = new List<int>();
    if (list is not JsonArray a) return result;
    foreach (var res in a)
    {
        int s = res!["set"]?.GetValue<int>() ?? 0, b = res["binding"]!.GetValue<int>();
        if (s != set) throw new InvalidOperationException($"{name}: {res["name"]} is in set {s}, expected {set}");
        result.Add(b);
    }
    return result;
}

static void Dense(string name, string kind, List<int> bindings, int first)
{
    var sorted = bindings.OrderBy(b => b).ToList();
    for (int i = 0; i < sorted.Count; i++)
        if (sorted[i] != first + i)
            throw new InvalidOperationException($"{name}: {kind} must use bindings {first}..{first + sorted.Count - 1}, got {string.Join(",", sorted)}");
}

static (int code, string output) Run(string exe, IEnumerable<string> arguments)
{
    var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in arguments) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var stdout = p.StandardOutput.ReadToEndAsync();
    var stderr = p.StandardError.ReadToEndAsync();
    p.WaitForExit();
    return (p.ExitCode, stdout.Result + stderr.Result);
}

static string FindEngineShaderDir()
{
    for (var d = new DirectoryInfo(Environment.CurrentDirectory); d != null; d = d.Parent)
    {
        string candidate = Path.Combine(d.FullName, "engine", "content", "shaders");
        if (File.Exists(Path.Combine(candidate, "shaders.json"))) return candidate;
    }
    throw new DirectoryNotFoundException("engine/content/shaders/shaders.json not found above the current directory");
}

/// <summary>The engine's shader folder, then every game's assets/shaders beside the engine folder.</summary>
static List<string> FindShaderDirs(string engineDir)
{
    var root = Path.GetFullPath(Path.Combine(engineDir, "..", "..", ".."));
    var dirs = new List<string> { engineDir };
    foreach (var game in Directory.GetDirectories(root).OrderBy(d => d))
    {
        string candidate = Path.Combine(game, "assets", "shaders");
        if (File.Exists(Path.Combine(candidate, "shaders.json"))) dirs.Add(candidate);
    }
    return dirs;
}

static string FindSdkBin()
{
    var sdk = Environment.GetEnvironmentVariable("VULKAN_SDK");
    if (!string.IsNullOrEmpty(sdk) && Directory.Exists(Path.Combine(sdk, "Bin"))) return Path.Combine(sdk, "Bin");
    if (!string.IsNullOrEmpty(sdk) && Directory.Exists(Path.Combine(sdk, "bin"))) return Path.Combine(sdk, "bin");
    if (OperatingSystem.IsWindows() && Directory.Exists(@"C:\VulkanSDK"))
    {
        var latest = Directory.GetDirectories(@"C:\VulkanSDK").OrderByDescending(d => d).FirstOrDefault();
        if (latest != null) return Path.Combine(latest, "Bin");
    }
    throw new DirectoryNotFoundException("Vulkan SDK not found: set VULKAN_SDK");
}

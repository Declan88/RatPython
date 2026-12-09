using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Rat.Core;
using Rat.Editor;
using Rat.Framework;
using Rat.Graphics;
using Rat.Platform;

// Rat Editor: the engine's level editor. Usage: RatEditor [level.ratlevel] [--game <the game's assets folder>]
// With no level given it opens the one last opened or saved (a new level if there's none, or it's gone).
//
// Development switches (environment variables):
//   RAT_GAME_CONTENT=dir   the game's assets folder (default: found above the executable, like the game)
//   RAT_EDITOR_FRAMES=n    quit after n frames; RAT_EDITOR_SHOT=path.png saves the last one (UI checks)
//   RAT_EDITOR_CAM=x,y,z,yaw,pitch   start view (yaw -90 looks down -Z)
//   RAT_EDITOR_SELECT=name[,name]    select these actors at the start
//   RAT_EDITOR_TOOL=select|move|rotate|scale
//   RAT_EDITOR_INSIDE=building[,storey]   start inside a building (RAT_EDITOR_INSIDE_TOOL=wall|room|door|...)
//   RAT_EDITOR_SIZE=WxH    window size (default: maximised)
string Env(string name) => Environment.GetEnvironmentVariable(name);

// Scripted runs (UI checks) log to their own file, leaving the log of the last real session alone.
Log.Init(Env("RAT_EDITOR_FRAMES") != null ? "log_scripted.txt" : "log.txt");
var level = args.Where((a, i) => !a.StartsWith('-') && (i == 0 || args[i - 1] != "--game")).FirstOrDefault();
bool scripted = Env("RAT_EDITOR_FRAMES") != null;
if (level == null && !scripted) level = EditorApp.LastLevel();
Vfs.Init(gameContent: FindGameContent(args, level));
LoadGameModules();

var size = Env("RAT_EDITOR_SIZE")?.Split('x').Select(int.Parse).ToArray() ?? [1600, 900];
using var window = new Window(size[0], size[1], "Rat Editor", fullscreen: false, icon: "icon/icon.png");
unsafe
{
    if (Env("RAT_EDITOR_SIZE") == null) SDL.SDL3.SDL_MaximizeWindow((SDL.SDL_Window*)window.Handle);
}
using var renderer = new Renderer();
var engine = Engine.Init(new GameInstance());
// Scripted runs (a frame count) get the default layout and leave the user's saved one alone.
using var app = new EditorApp(engine, window, renderer, keepLayout: !scripted);

if (level == null || !app.OpenLevel(level)) app.NewLevel();

if (Env("RAT_EDITOR_CAM") is { } cam)
{
    var v = cam.Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    var view = app.Viewport.Camera.View;
    view.Position = new Vector3(v[0], v[1], v[2]);
    view.Yaw = v[3];
    view.Pitch = v[4];
    view.UpdateVectors();
}
if (Env("RAT_EDITOR_SELECT") is { } names)
    app.Context.Selection.SetMany(names.Split(',').Select(n => app.Context.World.FindActorByName(n.Trim())).Where(a => a != null).ToList());
if (Env("RAT_EDITOR_TOOL") is { } tool && Enum.TryParse<TransformTool>(tool, true, out var t)) app.Context.Settings.Tool = t;
if (Env("RAT_EDITOR_INSIDE") is { } inside && app.Context.World.FindActorByName(inside.Split(',')[0].Trim()) is Rat.Building.BuildingActor building)
{
    app.Context.Interior.Enter(building, inside.Contains(',') ? int.Parse(inside.Split(',')[1]) : 0);
    if (Env("RAT_EDITOR_INSIDE_TOOL") is { } it && Enum.TryParse<InteriorTool>(it, true, out var itool)) app.Context.Interior.Tool = itool;
    if (Env("RAT_EDITOR_INSIDE_PICK") is { } pick)   // x,z in the building's space: select what's there
    {
        var xz = pick.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        app.Context.Interior.Selected = app.Context.Interior.HitTest(new Vector2(xz[0], xz[1]), 0.05f);
    }
}

if (Env("RAT_EDITOR_SCRIPT") is { } script) app.PlayScript(script);
int frames = Env("RAT_EDITOR_FRAMES") is { } f ? int.Parse(f) : -1;
app.Run(frames, Env("RAT_EDITOR_SHOT"));
engine.Shutdown();
Log.Info("editor closed");

// Which game's assets the editor works on: --game <folder>, else RAT_GAME_CONTENT, else the "assets" folder the level
// sits in, else the one used last time. (The game's exe finds its own by looking above itself; the editor lives in
// the engine, so it has to be told.)
static string FindGameContent(string[] args, string level)
{
    string remembered = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RatEditor", "game.txt");
    int at = Array.IndexOf(args, "--game");
    string found = at >= 0 && at + 1 < args.Length ? Path.GetFullPath(args[at + 1]) : Environment.GetEnvironmentVariable("RAT_GAME_CONTENT");
    if (found == null && level != null)
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(level)); dir != null; dir = Path.GetDirectoryName(dir))
            if (string.Equals(Path.GetFileName(dir), "assets", StringComparison.Ordinal)) { found = dir; break; }
    if (found == null && File.Exists(remembered)) found = File.ReadAllText(remembered).Trim();
    if (found == null || !Directory.Exists(found)) return null;
    Directory.CreateDirectory(Path.GetDirectoryName(remembered)!);
    File.WriteAllText(remembered, found);
    return found;
}

// The game's own classes (its actors in the Place palette, its hooks into engine tools) live in its assemblies next to
// the editor: load each one that builds on the engine and run its module initializers, as the game's exe would.
static void LoadGameModules()
{
    var engine = typeof(Engine).Assembly.GetName().Name;
    foreach (var dll in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
    {
        try
        {
            var name = AssemblyName.GetAssemblyName(dll);
            if (name.Name == engine || name.Name == Assembly.GetEntryAssembly()?.GetName().Name ||
                name.Name!.StartsWith("System.") || name.Name.StartsWith("Microsoft.")) continue;
            var asm = Assembly.Load(name);
            if (!asm.GetReferencedAssemblies().Any(r => r.Name == engine)) continue;
            RuntimeHelpers.RunModuleConstructor(asm.ManifestModule.ModuleHandle);
            Log.Info($"[Editor] game module {name.Name}");
        }
        catch (BadImageFormatException) { }   // native libraries
        catch (FileLoadException) { }
    }
}

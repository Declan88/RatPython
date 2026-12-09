using System.Numerics;
using Rat.Audio;
using Rat.Core;
using Rat.Framework;
using Rat.Game;
using Rat.Graphics;
using Rat.Net;
using Rat.Platform;

// RatWar launcher: boots the engine with RatWar's game instance and opens the main menu.
//
// Development switches (environment variables):
//   RAT_WINDOWED          start windowed instead of fullscreen
//   RAT_GPU=vulkan|d3d12  GPU backend (default D3D12 on Windows, falling back to Vulkan; Metal on macOS); players
//                         use the -vulkan / -d3d12 launch options. RAT_GPU_DEBUG turns on the backend's validation
//   RAT_MSAA=n            MSAA samples; RAT_NOBLOOM / RAT_NOSHADOW / RAT_NOSSR turn features off
//   RAT_PROFILE           log per-pass CPU times
//   RAT_NOAUDIO           no sound device
//   RAT_NOBAKE            skip the lightmap bake (fast iteration)
//   RAT_LEVEL=path        level to open (default levels/mainmap.ratlevel)
//   RAT_SPECTATOR         fly as a spectator instead of walking as the rat (implied by RAT_VIEWER_CAM / RAT_BENCH)
//   RAT_VIEWER_CAM=x,y,z,yaw,pitch   start view (yaw -90 looks down -Z, as in the Python camera)
//   RAT_VIEWER_FRAMES=n   quit after n drawn frames; RAT_VIEWER_SHOT=path saves the last one
//   RAT_BENCH=WxH         offscreen GPU benchmark (RAT_VIEWER_FRAMES frames, default 2000), then quit
//   RAT_HOLD_KEYS=W,LShift  hold these keys or mouse buttons (MouseLeft) from the start (scripted checks)
//   RAT_FIRE=seconds      the rat fires its weapon this often (muzzle flash / impact checks); RAT_PITCH=deg looks up/down
//   RAT_SHOT_AT=s1,s2,..  with RAT_VIEWER_SHOT=path.png: shots at those game times (path_s1.png ...), then quit
//   RAT_DIE=zap|smite|bullet  the rat is killed that way 1.5 s in (death effect checks, seen in third person)
//   RAT_CMDS=/adddummy;hi;/k...   chat lines (commands or not) sent one a second from 1 s in, through the chat
//                         box; one ending in "..." is left typed in the open box (chat and command checks)
//   RAT_WHEEL=slot        the emote wheel opens at 1.5 s pointing at that slot and lets go at 3 s (wheel checks)
//   RAT_PLAY=1            straight into a match (the main map, Deathmatch) instead of the main menu; RAT_LEVEL or
//                         RAT_MODE do too
//   RAT_FAKE_ONLINE=1     a pretend online service (lobbies to join, a friend who joins yours) to try the menus
//   RAT_NOSTEAM           don't log in to Steam (online play off; otherwise Steam is used when it's running)
//   RAT_MENU=a,b          menu steps from 1 s, one a second: colors, settings, hat, host, join, start, and controller
//                         presses pad_up/down/left/right/a/b (menu checks; your settings file is left alone)
//   RAT_LOADING_SHOT=path  save a picture of the loading screen before loading (loading screen checks)
//   RAT_MODE=cheesewar    play that mode instead of the level's own (deathmatch)
//   RAT_GIBS=seconds      a body bursts into gibs a few metres ahead this often (gib look checks)
//   RAT_SWITCH=seconds    the rat takes out its next weapon this often (switch / priming checks)
//   RAT_TRACER_DEMO       keep a fan of every tracer style in front of the view (tracer look checks)
//   RAT_UNCAPPED          ignore the frame-rate setting (fps measurements)
//   RAT_HITCH_MS=ms       log frames longer than this with where the time went, and pipelines compiled in play
//                         (off by default: the timing and logging cost a little every frame)
//   RAT_NET=host[:port[:bind]]  host the match over the LAN transport (TCP; default port 27015, every interface)
//   RAT_NET=join[:address[:port]]  join such a host (default 127.0.0.1); both sides open the same RAT_LEVEL/RAT_MODE
//   RAT_NAME=name         the player's name in a RAT_NET match (default Host, or Rat and a number)
string Env(string name) => Environment.GetEnvironmentVariable(name);

Log.Init();
// A shipped build's assets are packed with the key built into the exe (see RatWar.csproj).
byte[] assetKey = null;
using (var keyStream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("asset_key"))
    if (keyStream != null)
    {
        assetKey = new byte[keyStream.Length];
        keyStream.ReadExactly(assetKey);
    }
Vfs.Init(assetKey);
if (Env("RAT_MENU") != null) RatSettings.FilePath = Path.Combine(Path.GetTempPath(), "ratwar_menu_script_settings.json");
using var window = new Window(1600, 900, "Rat C#", fullscreen: Env("RAT_WINDOWED") == null, icon: "icon/icon.png");
using var renderer = new Renderer();
using var audio = Env("RAT_NOAUDIO") == null ? AudioDevice.Open() : null;
if (Env("RAT_MSAA") is { } msaa) renderer.Settings.MsaaSamples = int.Parse(msaa);
if (Env("RAT_NOSHADOW") != null) renderer.Settings.Shadows = false;
renderer.Profiler.Enabled = Env("RAT_PROFILE") != null;

var gameInstance = new RatGameInstance
{
    SpectatorOnly = Env("RAT_SPECTATOR") != null || Env("RAT_VIEWER_CAM") != null || Env("RAT_BENCH") != null,
};
if (Env("RAT_MODE") is { } modeName)
    gameInstance.GameModeOverride = modeName.ToLowerInvariant() switch
    {
        "cheesewar" or "cheese_war" => CheeseWarGameMode.StaticClass,
        _ => DeathmatchGameMode.StaticClass,
    };
if (Env("RAT_FAKE_ONLINE") != null) gameInstance.Online = new FakeOnlineSession();
else if (Env("RAT_NOSTEAM") == null && Env("RAT_NET") == null && Env("RAT_BENCH") == null)
    gameInstance.Online = new Rat.Online.SteamOnlineSession(RatGameInstance.Steam);
// Online play without Steam (development): the LAN transport, straight into the match.
var netMode = NetMode.Standalone;
if (Env("RAT_NET") is { } net)
{
    var parts = net.Split(':');
    int PortAt(int i) => parts.Length > i && parts[i].Length > 0 ? int.Parse(parts[i]) : LanTransport.DefaultPort;
    if (parts[0] == "host")
    {
        var bind = parts.Length > 2 ? System.Net.IPAddress.Parse(parts[2]) : System.Net.IPAddress.Any;
        gameInstance.NetTransport = LanTransport.Host(PortAt(1), bind);
        netMode = NetMode.ListenServer;
    }
    else if (parts[0] == "join")
    {
        gameInstance.NetTransport = LanTransport.Join(parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "127.0.0.1", PortAt(2));
        gameInstance.NetHost = LanTransport.HostId;
        netMode = NetMode.Client;
    }
    else throw new ArgumentException($"RAT_NET={net}: host[:port[:bind]] or join[:address[:port]]");
    Log.Info($"RAT_NET: {netMode} as peer {gameInstance.NetTransport.LocalId}");
}
var engine = Engine.Init(gameInstance);
if (netMode != NetMode.Standalone && gameInstance.LocalPlayers.FirstOrDefault() is { } netPlayer)
    netPlayer.Nickname = Env("RAT_NAME") ?? (netMode == NetMode.ListenServer ? "Host" : $"Rat {gameInstance.NetTransport.LocalId % 1000}");
var clock = System.Diagnostics.Stopwatch.StartNew();
var viewport = new GameViewport(engine, window, renderer) { EscapeQuits = false };   // Escape opens the pause menu
if (Env("RAT_HITCH_MS") is { } hitchMs) viewport.HitchMs = double.Parse(hitchMs, System.Globalization.CultureInfo.InvariantCulture);
if (Env("RAT_LOADING_SHOT") is { } loadingShot)
{
    using var screen = LoadingScreen.Show(viewport, "Loading...", RatGameInstance.LoadingRat);
    for (int i = 0; i < 10; i++, Thread.Sleep(30)) screen.Pulse();
    screen.SaveScreenshot(loadingShot);
}
// The main menu, unless a scripted run asks to go straight into a match.
bool play = Env("RAT_PLAY") != null || Env("RAT_LEVEL") != null || Env("RAT_MODE") != null || netMode != NetMode.Standalone;
var world = engine.GameInstance.OpenLevel(play ? Env("RAT_LEVEL") ?? "levels/mainmap.ratlevel" : RatGameInstance.MenuLevel, netMode, configure: w =>
{
    if (Env("RAT_NOBAKE") != null) w.WorldSettings.BuildLightingOnLoad = false;
});
Log.Info($"level loaded and started in {clock.Elapsed.TotalSeconds:F2}s");
RatSettings.Current.Apply();
if (Env("RAT_UNCAPPED") != null) window.SetFrameRate(-1);
if (Env("RAT_NOBLOOM") != null) renderer.Settings.Bloom = false;
if (Env("RAT_NOSSR") != null) renderer.Settings.Ssr = false;
var pc = viewport.Player?.PlayerController;
if (Env("RAT_VIEWER_CAM") is { } camArg && pc != null)
{
    // The Python camera's yaw/pitch: yaw -90 looks down -Z; the engine's yaw 0 looks down -Z and grows to the left.
    var v = camArg.Split(',').Select(float.Parse).ToArray();
    if (pc.Pawn != null) pc.Pawn.ActorLocation = new Vector3(v[0], v[1], v[2]);
    pc.ControlRotation = new Rotator(v[4], -v[3] - 90f, 0);
    pc.Pawn?.FaceRotation(pc.ControlRotation);
    pc.PlayerCameraManager?.UpdateCamera(0);
}

if (Env("RAT_HOLD_KEYS") is { } held)
    foreach (var name in held.Split(','))
        if (InputKey.Parse(name) is { Type: InputKey.Kind.Keyboard } key)
            viewport.Player?.Input.HandleEvent(new InputEvent { Type = InputEventType.KeyDown, Key = (Key)key.Code });
        else if (InputKey.Parse(name) is { Type: InputKey.Kind.MouseButton } button)
            viewport.Player?.Input.HandleEvent(new InputEvent { Type = InputEventType.MouseDown, Button = button.Code });

if (Env("RAT_PITCH") is { } pitch && pc != null)
    pc.ControlRotation = pc.ControlRotation with { Pitch = float.Parse(pitch) };
if (Env("RAT_FIRE") is { } fireEvery && pc?.PlayerCameraManager is { } firePcm)
    world.TimerManager.SetTimer(() =>
    {
        if (pc.Pawn is RatCharacter { Weapon: { } weapon } && !weapon.IsDrawing && !weapon.IsReloading)
            weapon.Fire(firePcm.CameraCache.Location, firePcm.CameraCache.Forward);
    }, float.Parse(fireEvery), loop: true);
if (Env("RAT_SWITCH") is { } switchEvery)
    world.TimerManager.SetTimer(() => (pc?.Pawn as RatCharacter)?.SwitchWeapon(1), float.Parse(switchEvery), loop: true);
if (Env("RAT_GIBS") is { } gibEvery && pc?.PlayerCameraManager is { } gibPcm && Gibs.Of(world) is { } gibs)
    world.TimerManager.SetTimer(() =>
    {
        var view = gibPcm.CameraCache;
        var ahead = Vector3.Normalize(view.Forward with { Y = 0 });
        var feet = view.Location + ahead * 4f;
        if (PhysicsScene.Of(world)?.LineTrace(feet, feet - new Vector3(0, 10, 0), out var floor, CollisionChannels.WorldStatic) == true)
            feet = floor.Position;
        gibs.Spawn(feet, push: ahead * 2f);
    }, float.Parse(gibEvery), loop: true);

if (Env("RAT_TRACER_DEMO") != null && pc?.PlayerCameraManager is { } pcm && TracerSystem.Of(world) is { } tracers)
{
    // Three fans of tracers ahead of the view, one per style, re-fired often enough that each stays visible.
    TracerStyle[] styles = [(TracerStyle)StreakTracer.StaticClass.Default, (TracerStyle)LaserTracer.StaticClass.Default,
        (TracerStyle)LightningTracer.StaticClass.Default];
    world.TimerManager.SetTimer(() =>
    {
        var view = pcm.CameraCache;
        var forward = Vector3.Transform(-Vector3.UnitZ, view.Rotation);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var muzzle = view.Location + forward * 0.6f + right * 0.14f - Vector3.UnitY * 0.12f;
        for (int s = 0; s < styles.Length; s++)
            for (int i = 0; i < 3; i++)
                tracers.Add(muzzle, view.Location + forward * 30f + right * ((s - 1) * 6f + (i - 1) * 1.2f) + Vector3.UnitY * (i - 1) * 1.5f, styles[s]);
    }, 0.1f, loop: true);
}

if (Env("RAT_DIE") is { } dieBy && pc != null)
    world.TimerManager.SetTimer(() =>
    {
        if (pc.Pawn is not RatCharacter victim) return;
        var type = dieBy switch { "zap" => ZapDamage.StaticClass, "smite" => SmiteDamage.StaticClass, _ => BulletDamage.StaticClass };
        GameplayStatics.ApplyDamage(victim, 1000f, new DamageEvent(type), null, null);
    }, 1.5f);

if (Env("RAT_CMDS") is { } commands && pc != null)
{
    var lines = commands.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    for (int i = 0; i < lines.Length; i++)
    {
        var line = lines[i];
        world.TimerManager.SetTimer(() =>
        {
            if ((pc.MyHUD as RatHUD)?.Chat is not { } chat) return;
            chat.Close();
            chat.Open();
            chat.Type(line.EndsWith("...") ? line[..^3] : line);
            if (line.EndsWith("...")) return;
            chat.Submit();
            Log.Info($"[Chat] {line}: {(chat.Lines.Count > 0 ? chat.Lines[^1] : "")}");
        }, 1f + i);
    }
}

if (Env("RAT_WHEEL") is { } wheelSlot && pc != null)
{
    int slot = int.Parse(wheelSlot);
    void Point()   // again before each check: the real mouse, freed, points it too
    {
        if (pc.MyHUD is not RatHUD hud) return;
        float angle = slot * MathF.Tau / Math.Max(1, hud.EmoteWheel.Slots.Count);
        hud.EmoteWheel.Point(new System.Numerics.Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * 100f);
    }
    world.TimerManager.SetTimer(() => (pc.MyHUD as RatHUD)?.OpenEmoteWheel(), 1.5f);
    foreach (var t in new[] { 1.6f, 2.4f, 2.95f }) world.TimerManager.SetTimer(Point, t);
    world.TimerManager.SetTimer(() => (pc.MyHUD as RatHUD)?.ReleaseEmoteWheel(), 3f);
}

if (Env("RAT_MENU") is { } menuSteps)
{
    var steps = menuSteps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    for (int i = 0; i < steps.Length; i++)
    {
        var step = steps[i];
        world.TimerManager.SetTimer(() =>
        {
            if (pc?.MyHUD is not MainMenuHUD hud) return;
            switch (step)
            {
                case "colors": hud.Menu.PickColor(0.08f, 0.7f, 0.6f); hud.Menu.OpenColorCard(true); break;
                case "settings": hud.Menu.OpenSettingsCard(true); break;
                case "hat": hud.Menu.PickHat(3); break;
                case "host": hud.Menu.Host(); break;
                case "join": hud.Menu.ToggleJoin(); break;
                case "start":
                    // The lobby may still be waiting for its second player (the fake friend joins 2 s after hosting):
                    // keep pressing, as a person would, for up to 10 s.
                    int tries = 0;
                    void Press()
                    {
                        if (gameInstance.Online is { CanStartGame: false } && ++tries < 20) world.TimerManager.SetTimer(Press, 0.5f);
                        else hud.Lobby.PressStart();
                    }
                    Press();
                    break;
                default:
                    if (step.StartsWith("pad_") && Enum.TryParse<GamepadButton>(step[4..] switch
                        {
                            "up" => "DpadUp", "down" => "DpadDown", "left" => "DpadLeft", "right" => "DpadRight", var b => b.ToUpperInvariant(),
                        }, out var button))
                    {
                        gameInstance.SyncUINavigation();
                        foreach (var type in new[] { InputEventType.GamepadButtonDown, InputEventType.GamepadButtonUp })
                            gameInstance.UI.HandleEvent(new InputEvent { Type = type, Button = (int)button });
                    }
                    break;
            }
        }, 1f + i);
    }
}

if (Env("RAT_SHOT_AT") is { } shotTimes && Env("RAT_VIEWER_SHOT") is { } shotPath)
{
    var times = shotTimes.Split(',').Select(t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    foreach (var t in times)
        world.TimerManager.SetTimer(() => viewport.RequestScreenshot(Path.ChangeExtension(shotPath, null) + $"_{t:0.##}.png"), t);
    world.TimerManager.SetTimer(viewport.RequestQuit, times.Max() + 0.25f);
}

int frames = Env("RAT_VIEWER_FRAMES") is { } f ? int.Parse(f) : -1;
if (Env("RAT_BENCH") is { } bench)
{
    var size = bench.Split('x').Select(int.Parse).ToArray();
    viewport.Benchmark(size[0], size[1], frames > 0 ? frames : 2000);
}
else
{
    if (frames > 0 || Env("RAT_MENU") != null) viewport.EventFilter = e => e.Type == InputEventType.MouseMove;   // scripted runs keep their view
    viewport.Run(Env("RAT_VIEWER_SHOT") != null && frames > 0 ? frames - 1 : frames);
    if (Env("RAT_VIEWER_SHOT") is { } shot && Env("RAT_SHOT_AT") == null) viewport.SaveScreenshot(shot);
}
if (pc?.Pawn is Character ch)
    Log.Info($"{ch.Name} at {ch.ActorLocation} grounded {ch.CharacterMovement.IsGrounded} velocity {ch.CharacterMovement.Velocity}" +
        (ch is RatCharacter rat ? $" health {rat.Health} third person {rat.ThirdPerson}" : "") +
        (pc.PlayerState is RatPlayerState ps ? $" kills {ps.Kills} deaths {ps.Deaths}" : ""));
engine.Shutdown();
Log.Info("exit");

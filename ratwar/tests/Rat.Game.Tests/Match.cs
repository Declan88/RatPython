using System.Numerics;
using Rat.Framework;
using Rat.Game;
using Xunit;

namespace Rat.Game.Tests;

/// <summary>Tests that boot the engine (a process-wide singleton) share this collection so they never run at once.</summary>
[CollectionDefinition("Engine")]
public class EngineCollection { }

/// <summary>A Deathmatch on a flat floor with the given player starts and one local player (physics only).</summary>
public sealed class Match : IDisposable
{
    public const float Dt = 1f / 60f;

    public Rat.Framework.Engine Engine;
    public World World;
    public RatGameInstance Instance;
    public DeathmatchGameMode Mode => (DeathmatchGameMode)World.AuthGameMode;
    public RatGameState State => (RatGameState)World.GameState;
    public PlayerController Local => Instance.LocalPlayers[0].PlayerController;
    public RatCharacter LocalRat => (RatCharacter)Local.Pawn;
    public readonly List<KillInfo> Kills = new();

    public static Match Start(params Vector3[] starts) => StartWith(null, starts);

    /// <summary><paramref name="build"/> adds level geometry before play starts.</summary>
    public static Match StartWith(Action<PhysicsScene> build, params Vector3[] starts) => StartMode(null, w => build?.Invoke(PhysicsScene.Of(w)), starts);

    /// <summary>A match of <paramref name="mode"/> (null: Deathmatch); <paramref name="setup"/> adds to the world
    /// (geometry, actors) before play starts.</summary>
    public static Match StartMode(Rat.Objects.RatClass mode, Action<World> setup, params Vector3[] starts)
    {
        var gi = new RatGameInstance();
        if (mode != null) gi.GameModeOverride = mode;
        var m = new Match { Instance = gi, Engine = Rat.Framework.Engine.Init(gi) };
        var w = World.CreateEmpty(WorldType.Game, gi);
        var physics = PhysicsScene.Of(w);
        physics.AddStaticBox(new(0, -0.5f, 0), Quaternion.Identity, new(100, 0.5f, 100));
        setup?.Invoke(w);
        foreach (var s in starts.Length > 0 ? starts : [new Vector3(0, 0.9f, 0)])
            w.SpawnActor<PlayerStart>(new Transform(s));
        w.WorldSettings.KillZ = -20;
        gi.StartWorld(w);
        m.World = w;
        m.State.KillOccurred += k => m.Kills.Add(k);
        return m;
    }

    public void Run(float seconds)
    {
        for (int i = 0, n = (int)MathF.Round(seconds / Dt); i < n; i++)
        {
            Engine.Tick(Dt);
            Instance.SyncUINavigation();
            Instance.UI.Tick(Dt);   // as the viewport does
        }
    }

    /// <summary>A second (non-local) player, as the net code will add them.</summary>
    public PlayerController AddPlayer(string name)
    {
        var pc = Mode.SpawnPlayerController(name);
        Mode.PostLogin(pc);
        return pc;
    }

    /// <summary>A key as the viewport routes it: to the focused widget, else to the game.</summary>
    public void Key(Rat.Platform.Key key, bool down = true) =>
        Route(new Rat.Platform.InputEvent { Type = down ? Rat.Platform.InputEventType.KeyDown : Rat.Platform.InputEventType.KeyUp, Key = key });

    /// <summary>Typed text as the viewport routes it.</summary>
    public void Text(string text) => Route(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.Text, Text = text });

    readonly Rat.UI.Canvas _canvas = new();

    /// <summary>Lays the UI out on a 1920x1080 screen (no drawing: controller navigation needs the widgets' places).</summary>
    public void Layout()
    {
        _canvas.Begin(1920, 1080);
        Instance.UI.Root.Arrange(_canvas, new Rat.UI.UIRect(0, 0, 1920, 1080));
    }

    /// <summary>A controller button pressed and let go, a frame, and the UI laid out again.</summary>
    public void Tap(Rat.Platform.GamepadButton button)
    {
        Pad(button);
        Pad(button, false);
        Run(Dt);
        Layout();
    }

    /// <summary>A controller button as the viewport routes it.</summary>
    public void Pad(Rat.Platform.GamepadButton button, bool down = true) => Route(new Rat.Platform.InputEvent
    {
        Type = down ? Rat.Platform.InputEventType.GamepadButtonDown : Rat.Platform.InputEventType.GamepadButtonUp,
        Button = (int)button,
    });

    void Route(in Rat.Platform.InputEvent e)
    {
        Instance.SyncUINavigation();
        if (!Instance.UI.HandleEvent(e)) Local.PlayerInput.HandleEvent(e);
    }

    public void Dispose() => Engine.Shutdown();
}

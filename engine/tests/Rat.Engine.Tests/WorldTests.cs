using System.Numerics;
using Rat.Framework;
using Rat.Objects;
using Xunit;

namespace Rat.Engine.Tests;

// ---- test actors ----

public partial class LogActor : Actor
{
    public static readonly List<string> Events = new();
    [Property] public string Tag = "";
    public int Ticks;
    public float LastDelta;

    public LogActor()
    {
        PrimaryActorTick.CanEverTick = true;
    }

    void Add(string e) => Events.Add($"{Name}:{e}");
    public override void OnConstruction(Transform t) => Add("construct");
    public override void PostInitializeComponents() => Add("init");
    public override void BeginPlay() => Add("begin");
    public override void Tick(float dt) { Ticks++; LastDelta = dt; }
    public override void EndPlay(EndPlayReason r) => Add($"end:{r}");
    public override void Destroyed() => Add("destroyed");
}

public partial class LogComponent : ActorComponent
{
    public override void OnRegister() => LogActor.Events.Add($"{Owner.Name}.{Name}:register");
    public override void BeginPlay() => LogActor.Events.Add($"{Owner.Name}.{Name}:begin");
    public override void EndPlay(EndPlayReason r) => LogActor.Events.Add($"{Owner.Name}.{Name}:end");
    public override void OnUnregister() => LogActor.Events.Add($"{Owner.Name}.{Name}:unregister");
}

public partial class LoggedActor : LogActor
{
    public LogComponent Logic { get; }
    public LoggedActor() { Logic = CreateDefaultSubobject<LogComponent>("Logic"); }
}

public partial class OrderActor : Actor
{
    public static readonly List<string> Order = new();
    [Property] public TickGroup Group;

    public OrderActor() { PrimaryActorTick.CanEverTick = true; }
    public override void BeginPlay() => PrimaryActorTick.Group = Group;   // too late: group is fixed at registration
    public override void Tick(float dt) => Order.Add(Name);
}

public partial class GroupedActor : Actor
{
    public static readonly List<string> Order = new();
    public GroupedActor() { PrimaryActorTick.CanEverTick = true; PrimaryActorTick.Group = TickGroup.PostPhysics; }
    public override void Tick(float dt) => Order.Add("post:" + Name);
}

public partial class EarlyActor : Actor
{
    public EarlyActor() { PrimaryActorTick.CanEverTick = true; PrimaryActorTick.Group = TickGroup.PrePhysics; }
    public override void Tick(float dt) => GroupedActor.Order.Add("pre:" + Name);
}

/// <summary>A builder-style actor: OnConstruction makes one box per step.</summary>
public partial class StepsActor : Actor
{
    [Property] public int Steps = 3;
    public override void OnConstruction(Transform t)
    {
        for (int i = 0; i < Steps; i++)
            AddComponent<BoxComponent>($"Step{i}").RelativeLocation = new Vector3(0, i * 0.2f, -i * 0.3f);
    }
}

public partial class LinkActor : Actor
{
    [Property] public Actor Target;
}

public partial class HealthActor : Actor
{
    public float Health = 100;
    public DamageEvent LastEvent;
    public override float TakeDamage(float amount, DamageEvent e, Controller instigator, Actor causer)
    {
        amount = base.TakeDamage(amount, e, instigator, causer);
        Health -= amount;
        LastEvent = e;
        if (Health <= 0) Destroy();
        return amount;
    }
}

public partial class TestBulletDamage : DamageType { }

public partial class TestPawn : Pawn
{
    public CapsuleComponent Capsule { get; }
    public FloatingPawnMovement Movement { get; }
    public TestPawn()
    {
        Capsule = CreateDefaultSubobject<CapsuleComponent>("Capsule");
        Movement = CreateDefaultSubobject<FloatingPawnMovement>("Movement");
    }
}

public partial class TestGameMode : GameMode
{
    public TestGameMode() { DefaultPawnClass = TestPawn.StaticClass; }
}

public partial class TestGameInstance : GameInstance
{
    public TestGameInstance() { DefaultGameMode = TestGameMode.StaticClass; }
}

public class WorldTests
{
    const float Dt = 1f / 60f;

    static World GameWorld()
    {
        var w = World.CreateEmpty(WorldType.Game);
        return w;
    }

    [Fact]
    public void SpawnLifecycleOrder()
    {
        LogActor.Events.Clear();
        var w = GameWorld();
        var a = w.SpawnActor<LoggedActor>(Transform.Identity, new SpawnParameters { Name = "A" });
        Assert.Equal(["A.Logic:register", "A:construct", "A:init"], LogActor.Events);
        w.BeginPlay();
        Assert.Equal(["A.Logic:register", "A:construct", "A:init", "A.Logic:begin", "A:begin"], LogActor.Events);

        LogActor.Events.Clear();
        var b = w.SpawnActor<LogActor>(Transform.Identity, new SpawnParameters { Name = "B" });
        Assert.Equal(["B:construct", "B:init", "B:begin"], LogActor.Events);   // spawned during play: begins at once
        Assert.True(b.IsTransient);

        LogActor.Events.Clear();
        a.Destroy();
        Assert.Equal(["A:end:Destroyed", "A.Logic:end", "A.Logic:unregister", "A:destroyed"], LogActor.Events);
        Assert.True(a.IsPendingKill);
        Assert.DoesNotContain(a, w.Actors);
        Assert.Null(w.FindActor(a.Id));
    }

    [Fact]
    public void EditorWorldsConstructButDontPlay()
    {
        LogActor.Events.Clear();
        var w = World.CreateEmpty(WorldType.Editor);
        var a = w.SpawnActor<LogActor>(Transform.Identity, new SpawnParameters { Name = "E" });
        w.BeginPlay();
        w.Tick(Dt);
        Assert.Equal(["E:construct"], LogActor.Events);
        Assert.False(a.IsTransient);
        Assert.Equal(0, a.Ticks);
    }

    [Fact]
    public void DeferredSpawnSetsPropertiesBeforeConstruction()
    {
        LogActor.Events.Clear();
        var w = GameWorld();
        w.BeginPlay();
        var a = w.SpawnActor<StepsActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        a.Steps = 5;
        Assert.Empty(a.GetComponents<BoxComponent>());
        w.FinishSpawning(a);
        Assert.Equal(5, a.GetComponents<BoxComponent>().Count());
    }

    [Fact]
    public void TickGroupsAndIntervals()
    {
        GroupedActor.Order.Clear();
        var w = GameWorld();
        w.SpawnActor<GroupedActor>(Transform.Identity, new SpawnParameters { Name = "G" });
        w.SpawnActor<EarlyActor>(Transform.Identity, new SpawnParameters { Name = "E" });
        var slow = w.SpawnActor<LogActor>(Transform.Identity);
        slow.PrimaryActorTick.Interval = 0.1f;   // set before BeginPlay registers it
        w.Tick(Dt);
        Assert.Empty(GroupedActor.Order);        // nothing ticks before play
        w.BeginPlay();
        w.Tick(Dt);
        Assert.Equal(["pre:E", "post:G"], GroupedActor.Order);
        for (int i = 0; i < 8; i++) w.Tick(Dt);    // 9 ticks = 0.15 s
        Assert.Equal(1, slow.Ticks);
        Assert.True(slow.LastDelta >= 0.1f);
    }

    [Fact]
    public void TickPrerequisitesOrderWithinAGroup()
    {
        OrderActor.Order.Clear();
        var w = GameWorld();
        var a = w.SpawnActor<OrderActor>(Transform.Identity, new SpawnParameters { Name = "A" });
        var b = w.SpawnActor<OrderActor>(Transform.Identity, new SpawnParameters { Name = "B" });
        a.PrimaryActorTick.AddPrerequisite(b.PrimaryActorTick);
        w.BeginPlay();
        w.Tick(Dt);
        Assert.Equal(["B", "A"], OrderActor.Order);
    }

    [Fact]
    public void PausingStopsTicksTimersAndGameTime()
    {
        var w = GameWorld();
        var a = w.SpawnActor<LogActor>(Transform.Identity);
        w.BeginPlay();
        int fired = 0;
        w.TimerManager.SetTimer(() => fired++, 0.05f, loop: true);
        w.IsPaused = true;
        for (int i = 0; i < 10; i++) w.Tick(Dt);
        Assert.Equal(0, a.Ticks);
        Assert.Equal(0, fired);
        Assert.Equal(0, w.TimeSeconds);
        w.IsPaused = false;
        for (int i = 0; i < 10; i++) w.Tick(Dt);   // 1/6 s → 3 firings at 0.05 s
        Assert.Equal(10, a.Ticks);
        Assert.Equal(3, fired);
    }

    [Fact]
    public void TimersOneShotLoopClearAndOwner()
    {
        var w = GameWorld();
        w.BeginPlay();
        var owner = w.SpawnActor<LogActor>(Transform.Identity);
        int once = 0, loop = 0, owned = 0, next = 0;
        w.TimerManager.SetTimer(() => once++, 0.1f);
        var h = w.TimerManager.SetTimer(() => loop++, 0.1f, loop: true);
        w.TimerManager.SetTimer(() => owned++, 0.1f, owner: owner);
        w.TimerManager.SetTimerForNextTick(() => next++);
        w.Tick(Dt);
        Assert.Equal(1, next);
        owner.Destroy();
        for (int i = 0; i < 20; i++) w.Tick(Dt);   // ~0.35 s
        Assert.Equal(1, once);
        Assert.Equal(3, loop);
        Assert.Equal(0, owned);
        w.TimerManager.ClearTimer(ref h);
        for (int i = 0; i < 20; i++) w.Tick(Dt);
        Assert.Equal(3, loop);
        Assert.False(h.IsValid);
    }

    [Fact]
    public void LifeSpanDestroysActor()
    {
        var w = GameWorld();
        w.BeginPlay();
        var a = w.SpawnActor<LogActor>(Transform.Identity, new SpawnParameters { Deferred = true });
        a.InitialLifeSpan = 0.5f;
        w.FinishSpawning(a);
        for (int i = 0; i < 25; i++) w.Tick(Dt);
        Assert.False(a.IsPendingKill);
        for (int i = 0; i < 10; i++) w.Tick(Dt);
        Assert.True(a.IsPendingKill);
    }

    [Fact]
    public void AttachmentTransforms()
    {
        var w = GameWorld();
        var parent = w.SpawnActor<Actor>(new Transform(new Vector3(10, 0, 0), Rot(0, 90, 0)));
        var child = w.SpawnActor<Actor>(new Transform(new Vector3(10, 0, -2)));

        child.AttachToActor(parent, AttachmentRule.KeepWorld);
        Assert.True(child.ActorTransform.NearlyEquals(new Transform(new Vector3(10, 0, -2))));
        // parent yaw 90 maps parent-forward (-Z) to world -X: the child (2 m in front in world -Z) sits to the parent's right
        Assert.True(Vector3.Distance(child.RootComponent.RelativeLocation, new Vector3(2, 0, 0)) < 1e-4f);

        parent.ActorLocation = new Vector3(0, 5, 0);
        Assert.True(Vector3.Distance(child.ActorLocation, new Vector3(0, 5, -2)) < 1e-4f);

        child.DetachFromActor();
        parent.ActorLocation = Vector3.Zero;
        Assert.True(Vector3.Distance(child.ActorLocation, new Vector3(0, 5, -2)) < 1e-4f);

        Assert.False(parent.RootComponent.AttachToComponent(parent.RootComponent));   // no cycles
    }

    [Fact]
    public void TransformMathRoundTrips()
    {
        var a = new Transform(new Vector3(1, 2, 3), Rot(10, 30, 5), new Vector3(2));
        var b = new Transform(new Vector3(-4, 0, 1), Rot(0, -60, 0), new Vector3(0.5f));
        var world = a * b;
        Assert.True(world.GetRelativeTo(b).NearlyEquals(a));
        var p = new Vector3(0.3f, -1, 2);
        Assert.True(Vector3.Distance(world.TransformPosition(p), b.TransformPosition(a.TransformPosition(p))) < 1e-4f);
        Assert.True(Vector3.Distance(a.InverseTransformPosition(a.TransformPosition(p)), p) < 1e-4f);
        Assert.True(Vector3.Distance(a.Inverse().TransformPosition(a.TransformPosition(p)), p) < 1e-4f);
    }

    [Fact]
    public void RotatorQuaternionRoundTrip()
    {
        var r = new Rotator(20, 135, -10);
        var back = Rotator.FromQuaternion(r.ToQuaternion());
        Assert.Equal(r.Pitch, back.Pitch, 3);
        Assert.Equal(r.Yaw, back.Yaw, 3);
        Assert.Equal(r.Roll, back.Roll, 3);
        Assert.True(Vector3.Distance(new Rotator(0, 90, 0).Forward, -Vector3.UnitX) < 1e-5f);
        Assert.True(Vector3.Distance(new Rotator(90, 0, 0).Forward, Vector3.UnitY) < 1e-5f);
    }

    [Fact]
    public void ConstructionRerunReplacesGeneratedComponents()
    {
        var w = World.CreateEmpty(WorldType.Editor);
        var a = w.SpawnActor<StepsActor>(Transform.Identity);
        Assert.Equal(3, a.GetComponents<BoxComponent>().Count());
        a.Steps = 6;
        a.PostEditChange(StepsActor.StaticClass.FindProperty("Steps"));
        Assert.Equal(6, a.GetComponents<BoxComponent>().Count());
        Assert.All(a.GetComponents<BoxComponent>(), b => Assert.Equal(ComponentCreationMethod.Construction, b.CreationMethod));
    }

    [Fact]
    public void LevelSaveLoadRoundTrip()
    {
        var w = World.CreateEmpty(WorldType.Editor, name: "Test");
        w.WorldSettings.KillZ = -42;
        var start = w.SpawnActor<PlayerStart>(new Transform(new Vector3(3, 0.9f, -4), Rot(0, 45, 0)), new SpawnParameters { Name = "Spawn" });
        start.PlayerStartTag = "red";
        var steps = w.SpawnActor<StepsActor>(new Transform(new Vector3(12, 0, 4)));
        steps.Steps = 4;
        steps.RerunConstruction();
        var link = w.SpawnActor<LinkActor>(Transform.Identity);
        link.Target = start;
        var extra = link.AddComponent<BoxComponent>("Trigger");
        extra.BoxExtent = new Vector3(2, 1, 2);
        var nested = link.AddComponent<SphereComponent>("Nested", attachTo: extra);
        nested.RelativeLocation = new Vector3(0, 1, 0);
        var generated = w.SpawnActor<LogActor>(Transform.Identity);
        generated.IsTransient = true;

        string json = LevelSerializer.SaveToString(w.PersistentLevel);
        Assert.DoesNotContain("Step0", json);              // construction components are rebuilt, not saved
        Assert.DoesNotContain("LogActor", json);           // transient actors are not saved
        Assert.DoesNotContain("CapsuleRadius", json);      // unchanged defaults are not saved

        var loaded = World.CreateFromLevel(json, WorldType.Editor, source: "test.ratlevel");
        Assert.Equal(-42, loaded.WorldSettings.KillZ);
        Assert.Single(loaded.GetActors<WorldSettings>());
        var start2 = (PlayerStart)loaded.FindActorByName("Spawn");
        Assert.Equal(start.Id, start2.Id);
        Assert.Equal("red", start2.PlayerStartTag);
        Assert.True(start2.ActorTransform.NearlyEquals(start.ActorTransform));
        var steps2 = loaded.GetActor<StepsActor>();
        Assert.Equal(4, steps2.GetComponents<BoxComponent>().Count());
        var link2 = loaded.GetActor<LinkActor>();
        Assert.Same(start2, link2.Target);
        var trigger = (BoxComponent)link2.FindComponent("Trigger");
        Assert.Equal(new Vector3(2, 1, 2), trigger.BoxExtent);
        var nested2 = (SphereComponent)link2.FindComponent("Nested");
        Assert.Same(trigger, nested2.AttachParent);
        Assert.Equal(ComponentCreationMethod.Instance, nested2.CreationMethod);

        Assert.Equal(json, LevelSerializer.SaveToString(loaded.PersistentLevel));   // stable
    }

    [Fact]
    public void LevelLoadToleratesUnknownContent()
    {
        string json = """
        { "format": 1, "actors": [
            { "class": "NoSuchActor", "name": "X" },
            { "class": "PlayerStart", "name": "S", "props": { "Bogus": 1 }, "components": { "Gone": {} },
              "addedComponents": [ { "class": "Nope" }, { "class": "BoxComponent", "name": "B", "attachTo": "Missing" } ] },
        ] }
        """;
        var w = World.CreateFromLevel(json, WorldType.Editor, source: "bad.ratlevel");
        var s = (PlayerStart)w.FindActorByName("S");
        Assert.NotNull(s);
        Assert.Same(s.RootComponent, ((BoxComponent)s.FindComponent("B")).AttachParent);
        Assert.NotNull(w.WorldSettings);   // created when the file has none
    }

    [Fact]
    public void SpectatorFliesFromPlayerInput()
    {
        var gi = new GameInstance();   // default GameMode: spectator pawns
        var engine = Rat.Framework.Engine.Init(gi);
        try
        {
            var w = World.CreateEmpty(WorldType.Game, gi);
            gi.StartWorld(w);
            var pc = gi.LocalPlayers[0].PlayerController;
            var pawn = Assert.IsType<SpectatorPawn>(pc.Pawn);
            var input = gi.LocalPlayers[0].Input;
            Assert.True(input.HasAxis("SpectatorMoveForward"));   // defaults added on possession

            // Mouse right turns right (yaw decreases), mouse up looks up.
            input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.MouseMove, DX = 100, DY = -50 });
            engine.Tick(Dt);
            Assert.Equal(-10, pc.ControlRotation.Yaw, 3);
            Assert.Equal(5, pc.ControlRotation.Pitch, 3);
            engine.Tick(Dt);
            Assert.Equal(-10, pc.ControlRotation.Yaw, 3);   // mouse motion is consumed once

            // Holding W flies along the view; releasing stops.
            pc.ControlRotation = Rotator.Zero;
            var start = pawn.ActorLocation;
            input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.KeyDown, Key = Rat.Platform.Key.W });
            for (int i = 0; i < 30; i++) engine.Tick(Dt);
            Assert.True(pawn.ActorLocation.Z < start.Z - 1f);
            Assert.True(MathF.Abs(pawn.ActorLocation.X - start.X) < 1e-3f);
            input.HandleEvent(new Rat.Platform.InputEvent { Type = Rat.Platform.InputEventType.KeyUp, Key = Rat.Platform.Key.W });
            for (int i = 0; i < 30; i++) engine.Tick(Dt);
            Assert.Equal(Vector3.Zero, pawn.Movement.Velocity);
        }
        finally
        {
            engine.Shutdown();
        }
    }

    [Fact]
    public void GameModeSpawnsAndPossessesPlayerPawn()
    {
        var gi = new TestGameInstance();
        var engine = Rat.Framework.Engine.Init(gi);
        try
        {
            var w = World.CreateEmpty(WorldType.Game, gi);
            var s = w.SpawnActor<PlayerStart>(new Transform(new Vector3(5, 1, 5), Rot(0, 90, 0)));
            gi.StartWorld(w);

            Assert.IsType<TestGameMode>(w.AuthGameMode);
            Assert.NotNull(w.GameState);
            Assert.Equal(MatchState.InProgress, w.GameState.MatchState);
            var pc = gi.LocalPlayers[0].PlayerController;
            Assert.NotNull(pc);
            Assert.Same(pc, w.FirstPlayerController);
            var pawn = Assert.IsType<TestPawn>(pc.Pawn);
            Assert.Same(pc, pawn.Controller);
            Assert.Same(pc.PlayerState, pawn.PlayerState);
            Assert.Single(w.GameState.PlayerArray);
            Assert.True(Vector3.Distance(pawn.ActorLocation, s.ActorLocation) < 1e-4f);
            Assert.Equal(90, pc.ControlRotation.Yaw, 3);
            Assert.NotNull(pc.MyHUD);
            Assert.Same(pawn, pc.ViewTarget);

            // Input → movement → camera.
            pc.AddYawInput(90);   // now facing +Z... (yaw 180)
            pawn.AddMovementInput(new Vector3(1, 0, 0));
            engine.Tick(Dt);
            Assert.Equal(180, MathF.Abs(pc.ControlRotation.Yaw), 3);
            Assert.True(pawn.ActorLocation.X > 5);
            Assert.True(Vector3.Distance(pc.PlayerCameraManager.CameraCache.Location, pawn.ActorLocation + new Vector3(0, pawn.BaseEyeHeight, 0)) < 1e-4f);

            // Death and respawn are up to the game mode; destroying the pawn unpossesses it.
            pawn.Destroy();
            Assert.Null(pc.Pawn);
            w.AuthGameMode.RestartPlayer(pc);
            Assert.NotNull(pc.Pawn);
            Assert.NotSame(pawn, pc.Pawn);
        }
        finally
        {
            engine.Shutdown();
        }
    }

    [Fact]
    public void DamageReachesTakeDamageWithType()
    {
        var w = GameWorld();
        w.BeginPlay();
        var victim = w.SpawnActor<HealthActor>(Transform.Identity);
        float seen = 0;
        victim.OnTakeAnyDamage += (_, amount, _, _, _) => seen += amount;
        var e = new DamageEvent(TestBulletDamage.StaticClass) { HitLocation = Vector3.One };
        Assert.Equal(30, GameplayStatics.ApplyDamage(victim, 30, e, null, null));
        Assert.Equal(70, victim.Health);
        Assert.True(victim.LastEvent.Is<TestBulletDamage>());
        Assert.Equal(30, seen);
        GameplayStatics.ApplyDamage(victim, 80, e, null, null);
        Assert.True(victim.IsPendingKill);
        victim.CanBeDamaged = false;
        Assert.Equal(0, GameplayStatics.ApplyDamage(victim, 10, e, null, null));
    }

    [Fact]
    public void KillZDestroysFallingActors()
    {
        var w = GameWorld();
        w.WorldSettings.KillZ = -10;
        w.BeginPlay();
        var a = w.SpawnActor<Actor>(new Vector3(0, -5, 0));
        w.Tick(Dt);
        Assert.False(a.IsPendingKill);
        a.ActorLocation = new Vector3(0, -11, 0);
        w.Tick(Dt);
        Assert.True(a.IsPendingKill);
    }

    [Fact]
    public void PlayInEditorDuplicatesTheEditorWorld()
    {
        var editor = World.CreateEmpty(WorldType.Editor, name: "Map");
        var s = editor.SpawnActor<PlayerStart>(new Vector3(1, 0, 1));
        var gi = new TestGameInstance();
        var engine = Rat.Framework.Engine.Init(gi);
        try
        {
            var pie = editor.DuplicateForPIE(gi);
            gi.StartWorld(pie);
            Assert.Equal(WorldType.PIE, pie.WorldType);
            Assert.NotNull(gi.LocalPlayers[0].PlayerController.Pawn);
            Assert.Null(editor.AuthGameMode);                  // the editor world is untouched
            Assert.Equal(2, editor.Actors.Count);              // WorldSettings + PlayerStart
            Assert.NotSame(s, pie.FindActor(s.Id));
        }
        finally
        {
            engine.Shutdown();
        }
    }

    [Fact]
    public void ActorNamesAreUnique()
    {
        var w = World.CreateEmpty(WorldType.Editor);
        var a = w.SpawnActor<PlayerStart>(Transform.Identity);
        var b = w.SpawnActor<PlayerStart>(Transform.Identity);
        var c = w.SpawnActor<PlayerStart>(Transform.Identity, new SpawnParameters { Name = a.Name });
        Assert.Equal("PlayerStart", a.Name);
        Assert.Equal("PlayerStart_1", b.Name);
        Assert.Equal("PlayerStart_2", c.Name);
    }

    static Quaternion Rot(float pitch, float yaw, float roll) => new Rotator(pitch, yaw, roll).ToQuaternion();
}

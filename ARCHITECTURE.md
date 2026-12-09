# Rat C# — Engine & Game Architecture

The structure follows Unreal Engine's. If you know Unreal, the names map directly (drop the `U`/`A`/`F` prefixes:
`AActor` → `Actor`, `UActorComponent` → `ActorComponent`, `FScene` → `RenderScene`). The rule throughout: the
engine knows nothing about rats, or even about shooters. Everything game-specific lives in `Rat.Game` and subclasses
engine types.

Status: design, agreed before the SDL3 GPU rewrite. Sections marked **Decision** need sign-off.

---

## 1. Principles

1. **Engine / game split.** `Rat.Engine` holds only what would exist whatever game was built on it: a racing game,
   a puzzle game or a shooter would all use it unchanged (world, actors, rendering, physics, audio, net, UI
   framework, level building, the base `DamageType`). If a class only makes sense for some genres (weapons,
   inventory, health, ammo, ladders, aim assist, tracers, gibs, scores), it belongs in the game. `Rat.Game` is RatWar:
   `RatCharacter : Character`, `DeathmatchGameMode : GameMode`, the weapons, the HUD. The editor loads both, so
   game classes can be placed in levels.
2. **Levels are data, not code.** A level is a `.ratlevel` asset listing actors and their properties. There are no
   `MainMapScene` classes full of `add_static(...)` calls; per-map behaviour comes from placed actors
   (lights, fog, player starts, volumes, CheesePiles) and the level's `WorldSettings` (which GameMode, kill Z).
3. **Everything placeable is an Actor made of Components.** Behaviour is composed from components (mesh,
   collision, movement, audio, light) rather than deep inheritance.
4. **Properties are declared once and used everywhere.** A `[Property]` on a field drives saving/loading,
   the editor's Details panel, undo/redo, copy/paste, prefabs and network replication.
5. **Non-destructive building.** Level geometry made in the editor (walls, rooms, buildings, stairs, ladders,
   terrain) is parametric actors that regenerate their mesh from their properties. Nothing is "baked away"
   until a build step that can always be re-run.
6. **NativeAOT-safe.** No runtime reflection or code generation: a source generator produces type metadata at
   compile time (Unreal's UHT, in C#).

---

## 2. Projects

```
RatCSharp.sln, Directory.Build.props, env.sh
├─ engine/                      the engine: nothing RatWar-specific lives here
│ ├─ src/Rat.Engine/            engine runtime (library)
│ │   ├─ Core/                    math, logging, VFS/pack, jobs, timers
│ │   ├─ Objects/                 RatObject, RatClass, properties, codecs, serialization, AssetRef/ClassRef
│ │   ├─ Assets/                  asset types + importers (glTF, images, audio) + AssetManager
│ │   ├─ World/                   Engine, GameInstance, LocalPlayer, World, Level + LevelSerializer, Actor,
│ │   │                           Transform/Rotator, tick groups, TimerManager   (namespace Rat.Framework)
│ │   ├─ Components/              SceneComponent, Primitive/StaticMesh/SkeletalMesh/Shape/Light/Audio/Camera...
│ │   ├─ GameFramework/           Pawn, Character, Controller, PlayerController, GameMode, GameState,
│ │   │                           PlayerState, HUD, PlayerStart, generic volumes, DamageType base,
│ │   │                           CharacterMovementComponent
│ │   ├─ Building/                parametric builder actors + MeshBuilder geometry library (runtime part)
│ │   ├─ Rendering/               RenderScene + proxies, Renderer passes, lightmap atlas/baker
│ │   ├─ RHI/                     thin layer over SDL3 GPU (device, buffers, textures, pipelines, passes)
│ │   ├─ Physics/                 PhysicsScene (BepuPhysics), collision channels/profiles, queries
│ │   ├─ Animation/               Skeleton, AnimSequence, AnimInstance (state machine, blend spaces, layers)
│ │   ├─ Audio/                   SDL3 audio mixer, sound assets, attenuation
│ │   ├─ Input/                   input actions + mapping contexts (Unreal Enhanced Input), gamepad, rumble
│ │   ├─ UI/                      widget tree (UMG-like), text, theme, focus/gamepad navigation
│ │   ├─ Net/                     replication, RPCs, NetDriver over Steam networking, sessions/lobbies
│ │   ├─ Platform/                SDL3 window, events, Steam bootstrap
│ │   └─ Legacy/                  (removed in build step 4)
│ ├─ src/Rat.Engine.Generators/ Roslyn source generator: [Property]/[Replicated]/[Rpc] → TypeInfo
│ ├─ src/Rat.Editor/            editor app (ImGui): viewport, outliner, details, content browser, tools
│ │                             (references Rat.Game for now; will load the game module instead)
│ ├─ content/                   engine content (shaders + compiled shaders/bin), searched after the game's
│ ├─ tools/                     Rat.Packer, Rat.ShaderCompiler
│ ├─ tests/Rat.Engine.Tests/    engine tests (no game code)
│ └─ native/                    Steam redistributables
└─ ratwar/                      the game
  ├─ src/Rat.Game/              RatWar gameplay (library): characters, weapons, inventory, damage types,
  │                             ladders, modes, HUD, actors
  ├─ src/RatWar/                game launcher (tiny exe: boots Engine with RatGameInstance)
  ├─ tests/Rat.Game.Tests/      gameplay tests
  ├─ assets/                    the game's content; every file and folder name is lowercase
  └─ steam_appid.txt
```

World, components and the gameplay framework share one namespace, `Rat.Framework`, so game code needs a single
`using`. Conventions: meters, right-handed, +Y up, actors face -Z, +X is right.

Dependency direction: `Rat.Game → Rat.Engine`, `Rat.Editor → Rat.Game + Rat.Engine`. The engine never references
the game. The game registers its classes with the engine at startup (generated `GameModule.Register()`).

---

## 3. Object model

### RatObject (UObject)
Base of everything that has an identity, properties and can be saved: actors, components, assets, game modes.

```csharp
public abstract partial class RatObject
{
    public string Name;
    public RatObject Outer;            // owner in the object tree (component → actor → level)
    public Guid Id;                    // stable across saves (editor selection, undo, prefab links)
    public TypeInfo Type { get; }      // generated metadata (UClass)
    public bool IsPendingKill { get; }
    public virtual void PostLoad() {}               // after properties were loaded
    public virtual void PostEditChange(PropertyInfo p) {}   // editor changed a property (builders rebuild here)
}
```

### Properties (UPROPERTY)
```csharp
public partial class StairsActor : BuilderActor
{
    [Property(Category = "Shape", Min = 1)]          public int Steps = 12;
    [Property(Category = "Shape", Min = 0.05f)]      public float StepHeight = 0.18f;
    [Property(Category = "Shape")]                   public float Width = 1.2f;
    [Property(Category = "Rendering")]               public AssetRef<Material> Material;
}
```
The generator emits a `TypeInfo` per class: property list with getters/setters, defaults, categories, ranges,
flags (`EditAnywhere`, `Transient`, `Replicated`, `SaveGame`), the factory (spawn by class name), and RPC stubs.
This one table drives:
- **Serialization**: `.ratlevel`, prefabs, save games (only values that differ from the class default are written).
- **Editor**: Details panel, multi-select editing, copy/paste, reset to default.
- **Undo/redo**: a transaction snapshots changed properties.
- **Networking**: `[Replicated]` properties are diffed and sent; `[Rpc]` methods get send/receive code.

### Assets and references
- Asset types: `StaticMesh`, `SkeletalMesh`, `Skeleton`, `AnimSequence`, `Texture`, `Material`,
  `MaterialInstance`, `Sound`, `ParticleEffect`, `LevelAsset`, `Prefab`, `DataTable` (rows of any game-defined
  struct, e.g. RatWar's weapon stats).
- `AssetRef<T>` (TSoftObjectPtr): a lowercase content path such as `models/map/mainmap.glb`, loaded on demand through the
  `AssetManager` (cached, ref-counted, reads loose files in development or the encrypted pack when shipped).
- Content paths are relative to a content root: the game's `assets/` first, then `engine/content/` (Vfs). Names on
  disk are lowercase and lookups are lowercased, so loose files and the pack behave alike on every platform.
- Importers turn source files into assets: `.glb` → static/skeletal meshes, materials, skeleton, animations.
  Imported data is cached in `assets/_cache` (the pack ships the cache), so loading never re-parses a glb.

---

## 4. World structure

```
Engine (GEngine)                       one per process: window, RHI, renderer, audio, input, physics, net, assets
└─ GameInstance (RatGameInstance)      survives map changes: settings, Steam session/lobby, player profile
   └─ World                            the running game: one per map (PIE creates a second one)
      ├─ PersistentLevel : Level       actors loaded from the .ratlevel
      │   ├─ WorldSettings             default GameMode, kill Z, gravity, lightmap settings
      │   └─ Actors...                 each with its component tree
      ├─ (streaming sublevels later)
      ├─ GameMode       (server only)  rules: spawning, scoring, rounds, respawn (game subclass)
      ├─ GameState      (replicated)   match state; RatWar's subclass adds scores and round timer
      ├─ PlayerStates   (replicated)   per player: name, net ID; RatWar's subclass adds kills, colour, hat
      ├─ RenderScene                   what the renderer draws (proxies registered by components)
      ├─ PhysicsScene                  Bepu simulation (bodies registered by components)
      ├─ AudioScene                    3D voices and listener
      ├─ TimerManager                  SetTimer(seconds, callback, loop)
      └─ NetDriver                     replication for this world (null offline)
```

### Actor (AActor)
```csharp
public partial class Actor : RatObject
{
    public SceneComponent RootComponent;
    public IReadOnlyList<ActorComponent> Components { get; }
    public World World { get; }
    public Actor Owner; public Pawn Instigator;
    [Property] public List<string> Tags;
    public bool CanTick; public TickGroup TickGroup = TickGroup.PrePhysics;
    [Property] public bool Replicates;
    public NetRole Role { get; }                   // Authority / AutonomousProxy / SimulatedProxy
    public bool HasAuthority => Role == NetRole.Authority;

    protected virtual void OnConstruction(Transform t) {}  // build components from properties (editor + runtime)
    protected virtual void BeginPlay() {}
    public virtual void Tick(float dt) {}
    protected virtual void EndPlay(EndPlayReason reason) {}
    public virtual float TakeDamage(float amount, DamageEvent e, Controller instigator, Actor causer) => amount;
    public void Destroy(); public void SetLifeSpan(float seconds);
    public T AddComponent<T>(string name) where T : ActorComponent;
    public Transform ActorTransform { get; set; }  // forwards to RootComponent
}
```
Spawning: `world.Spawn<T>(transform, owner)` (deferred variant lets you set properties before `BeginPlay`).
Lifecycle: construct → load/set properties → `OnConstruction` → register components → `BeginPlay` → `Tick`... →
`EndPlay` → unregister → destroyed.

### Components
```
ActorComponent                         logic only (game-defined, e.g. RatWar's InventoryComponent)
└─ SceneComponent                      transform + attachment (parent, children, sockets)
   ├─ PrimitiveComponent               renderable and/or collidable: collision profile, overlap/hit events
   │   ├─ StaticMeshComponent          StaticMesh + material overrides + lightmap density scale
   │   ├─ SkeletalMeshComponent        SkeletalMesh + AnimInstance, bone sockets, attached parts
   │   ├─ BuilderMeshComponent         mesh generated by a builder actor (walls, stairs, terrain...)
   │   ├─ BoxComponent / SphereComponent / CapsuleComponent   collision and trigger shapes
   │   ├─ ParticleSystemComponent
   │   └─ DecalComponent
   ├─ LightComponent → PointLightComponent, DirectionalLightComponent, SpotLightComponent (later)
   ├─ CameraComponent, SpringArmComponent (third-person boom)
   └─ AudioComponent
MovementComponent → CharacterMovementComponent (walk/fall/crouch/swim/fly + custom modes), ProjectileMovementComponent
```
**Mobility** (as in Unreal) on every SceneComponent:
- `Static`: never moves. Lightmapped, merged into static batches, baked into the static shadow map.
- `Stationary` (lights only): position fixed, contribution baked, still casts mover shadows in real time.
- `Movable`: lit in real time (nearest lights + light probes), real-time shadow cascades.

---

## 5. Gameplay framework

| Engine class | Role | RatWar subclass |
|---|---|---|
| `GameInstance` | lifetime of the app; travel between maps | `RatGameInstance` (Steam lobby, settings, profile) |
| `GameMode` | server-only rules | `DeathmatchGameMode`, `CheeseWarGameMode`, `MainMenuGameMode` |
| `GameState` | replicated match state | `RatGameState` (round timer, scores, cheese counts) |
| `PlayerState` | replicated per-player state | `RatPlayerState` (kills, deaths, colour, hat, Steam ID) |
| `Pawn` | anything a controller possesses | (spectator pawn) |
| `Character` | capsule + skeletal mesh + CharacterMovement | `RatCharacter` |
| `PlayerController` | input, camera, HUD; one per local player | `RatPlayerController` (bindings, chat, emotes) |
| `AIController` | bots (later) | `RatBotController` |
| `PlayerCameraManager` | view target, FOV, camera shakes and modifiers | `RatCameraManager` (recoil kick, scope zoom) |
| `HUD` | owns the in-game widgets | `RatHUD` (crosshair, killfeed, scoreboard...) |
| `DamageType` + `DamageEvent` | base class only: identifies what kind of damage hit an actor; passed to `Actor.TakeDamage` | `BulletDamage`, `ZapDamage`, `SmiteDamage`, `ExplosionDamage` |
| `PlayerStart` | spawn point | (placed in levels) |
| Volumes | `TriggerVolume`, `KillVolume`, `BlockingVolume`, `PhysicsVolume` (water, gravity) | `LadderVolume` |

**Game-only classes** (no engine base beyond `Actor` / `ActorComponent`), all in `Rat.Game`:

| Class | Role |
|---|---|
| `RatWeapon : Actor` | weapon base: fire modes, alt-fire, fire stats, first/third-person meshes → `UspWeapon`, `GoudaGun`, `Pencil`, `Corroder : UspWeapon`, `FarmSweeper` |
| `InventoryComponent` | holds weapons, switching |
| `HealthComponent` (or fields on `RatCharacter`) | health, death, gibs |
| `LadderVolume` + `RatCharacterMovement` | ladder climbing as a custom movement mode; RatWar's movement tuning |
| `Explosion`, `TracerComponent`, `AimAssist` input modifier, `Gibs` | shooter-specific effects and helpers |

Flow for one shot: `RatPlayerController` input action `Fire` → `RatCharacter.Inventory.Current.StartFire()` →
`RatWeapon` traces through `World.LineTrace` (engine) → server applies `victim.TakeDamage(amount, new DamageEvent(BulletDamage), ...)`
(engine call, game classes) → `RatCharacter` lowers health, on death tells `RatGameMode.OnPlayerKilled(...)` →
`RatGameState` updates scores (replicated) → `RatHUD` killfeed.

---

## 6. Frame

```
Engine.Tick(dt)
  Platform events → Input (actions fire on PlayerControllers)
  Net: receive packets (replicated properties, RPCs)
  World.Tick(dt) in tick groups:
     PrePhysics      controllers, pawns, CharacterMovement (moves are applied to physics)
     Physics         PhysicsScene.Step (fixed 1/60 s sub-steps, interpolated)
     DuringPhysics   most actors and components
     PostPhysics     animation (AnimInstances → bone palettes), attachments, camera managers
     PostUpdateWork  timers, latent actions, destroyed actors removed
  Net: send (property diffs, queued RPCs)
  Renderer.Render(world.RenderScene, view from the local PlayerCameraManager)
  UI: HUD/menus drawn over the frame
  Present
```

---

## 7. Levels as data

### .ratlevel
JSON (compact, diff-friendly; can move to binary later). Only properties that differ from class defaults are stored.

```json
{
  "format": 1,
  "worldSettings": { "GameMode": "Rat.Game.DeathmatchGameMode", "KillZ": -20, "Lightmap": { "TexelsPerMeter": 8 } },
  "actors": [
    { "class": "DirectionalLight", "name": "Sun", "rotation": [-38, 32, 0],
      "props": { "Color": [0.6, 0.8, 1.0], "Intensity": 0.12, "Mobility": "Stationary" } },
    { "class": "SkyLight", "name": "Sky",
      "props": { "Sky": "Textures/Skybox/borealis.png", "Exposure": 1.0, "AmbientIntensity": 2.5 } },
    { "class": "DistanceFog", "props": { "Color": [13, 26, 25], "Start": 40, "End": 380, "SkyDensity": 0.35 } },
    { "class": "ImportedSceneActor", "name": "MainMap",
      "props": {
        "Source": "Models/Map/mainmap.glb",
        "IgnoreSourceDoubleSided": true,
        "LightRadiusScale": 3,
        "Materials": {
          "Treemat":  { "AlphaMode": "Mask" },
          "Watermat": { "AlphaMode": "Blend", "BaseAlpha": 0.8, "SpecularStrength": 5, "Ssr": true,
                        "Pan1": [0.03, 0.015], "Pan2": [-0.02, 0.025], "UvScale": 0.4, "Uv2Scale": 2.3,
                        "NormalScale": 2, "LightmapScale": 0.2 } },
        "Collision": { "Water": null, "CenterFloor": "wade", "vending_machine": "metal" },
        "Bloom": { "bloom_light_shop2": { "Intensity": 0.8, "Radius": 2.0 } } } },
    { "class": "AmbientSound", "location": [0, 3, 0],
      "props": { "Sound": "Audio/crucial_urban_rooftop_ambloop01.wav", "Volume": 0.2, "Universal": true } },
    { "class": "StairsActor", "name": "BackStairs", "location": [12, 0, 4], "props": { "Steps": 14, "Width": 1.4 } }
  ]
}
```

### Imported scenes (the Datasmith pattern)
Artist-made maps stay `.glb` files. An `ImportedSceneActor` references the glb and owns everything that came from
it, so a re-export from Blender just re-imports (non-destructive):
- meshes → static mesh components (merged per material, split into cells, lightmapped)
- KHR lights → `PointLight` child actors
- marker nodes → actors through a rule table: the engine's rules cover generic things (`character_spawn*` →
  `PlayerStart`, `collision_*` / `nocollision_*` / `bloom_*`, `actor_<id>` → the class registered for `<id>`);
  the game registers its own (`ladder*` → `Rat.Game.LadderVolume`, `actor_cheesepile` → `Rat.Game.CheesePile`)
- per-material and per-object overrides are properties on the actor (above), replacing `add_static(...)` arguments

As built: all render pieces live in one `ImportedSceneComponent` (hundreds of components would cost more than they
give), and generated actors (lights, player starts) are transient and rebuilt on every construction.

The editor can **Convert to Level Actors** (Unreal's "break apart") when you want to move or delete individual
pieces; until then the glb stays the source of truth.

### Python scenes → levels
| Python | C# |
|---|---|
| `MainMapScene` | `Levels/MainMap.ratlevel` (above) |
| `SewerScene`, `TorusScene` | `Levels/Sewer.ratlevel`, `Levels/Torus.ratlevel` |
| `MainMenuScene` | `Levels/MainMenu.ratlevel` + `MainMenuGameMode` (camera path, menu widgets) |
| `Scene.bake_static_lighting(...)` | **Build Lighting** (editor) → `MainMap.lightmap` beside the level; rebuilt at load if missing or stale |
| `scene.min_height` | `WorldSettings.KillZ` |

---

## 8. Level building tools (designed in now, built in Phase 8)

All builders are actors in `Rat.Engine.Building`, so levels made with them load in the game without the editor:

```
BuilderActor : Actor              [Property] shape parameters → Rebuild() → BuilderMeshComponent + collision
├─ BrushActor                     box/cylinder/wedge blockout; Additive or Subtractive (CSG, like Unreal BSP)
├─ WallActor                      spline path, height, thickness; OpeningComponents cut doors/windows
├─ RoomActor                      floor outline → floor, walls, ceiling; openings per wall
├─ BuildingActor                  floors × rooms, roof style, facade trim
├─ StairsActor                    straight / L / U / spiral; steps, rise, run, width, rails
├─ LadderActor                    rails + rungs geometry only (RatWar's `RatLadder` subclass adds the LadderVolume)
└─ TerrainActor                   heightfield (sculpt), material layers (paint), LOD chunks
```
- **Non-destructive**: the actor stores only parameters; geometry is regenerated (`OnConstruction`) whenever a
  property changes. Undo is just restoring properties.
- **Poly budget**: `MeshBuilder` emits only visible faces, welds vertices, merges coplanar faces and drops faces
  hidden by CSG or by touching neighbours; terrain uses chunked LOD.
- **Grid & snapping**: every builder exposes handles (stair length, wall endpoints, room corners) for the editor's
  gizmos; values snap to the grid.
- **Lighting**: builder geometry is `Static`, so it joins the lightmap atlas and static batching automatically.
- **Prefabs** (`Prefab` asset, like Unreal Level Instances): a saved group of actors placed as one, with
  per-instance overrides.

Editor (Phase 8): viewport with gizmos, World Outliner, Details panel (from TypeInfo), Content Browser, Place
panel (all spawnable classes, including game classes such as `CheesePile`), modes (Select, Build, Terrain),
transactions for undo/redo, **Play In Editor** (duplicates the World and runs it with the game's GameMode).

---

## 9. Rendering (SDL3 GPU)

```
Components ──register──▶ RenderScene (proxies) ──▶ Renderer (passes) ──▶ RHI (SDL3 GPU) ──▶ D3D12 / Vulkan / Metal
```
- **RHI**: thin wrapper over SDL3 GPU: `GpuDevice`, `GpuBuffer`, `GpuTexture`, `Sampler`, `GraphicsPipeline`,
  `ComputePipeline`, `CommandList`, render/copy/compute passes, uniform pushes. Backends: Direct3D 12 on Windows (Vulkan
  as the fallback, or with -vulkan), Metal on macOS, Vulkan on Linux and Steam Deck; chosen before the window.
- **Shaders**: written once in HLSL in `engine/content/shaders`, compiled offline by `engine/tools/Rat.ShaderCompiler`
  (DXC → SPIR-V and DXIL, spirv-cross → MSL; the compiled files are committed) and packed with the assets. No shader compiler ships with the game.
- **RenderScene** (FScene): `PrimitiveProxy` (mesh, material, transform, bounds, mobility, lightmap slot),
  `LightProxy`, sky, fog, environment. Components create and update proxies; game code never touches the GPU.
  This keeps the door open for a separate render thread later.
- **Passes** (as now): static shadow map, mover shadow cascades, opaque (front to back), sky, SSR grab, transparent,
  bloom (half-res, scissored), foreground layer (used by RatWar for first-person arms), resolve. MSAA resolve uses SDL GPU's built-in resolve store op.
- **Lighting**: lightmap atlas + baker (kept from the current code), light probes for movers, nearest-16 real-time
  lights for movers. Compute shaders become available on every platform (GPU particles, light culling later).

---

## 10. Other systems

- **Physics**: one `PhysicsScene` per World (BepuPhysics). Collision **channels** (WorldStatic, WorldDynamic, Pawn,
  Visibility, Camera, PhysicsBody; the game registers extra ones such as Projectile, Hitbox, Ladder) and **profiles**
  (BlockAll, OverlapAll, Pawn, Trigger...) on every PrimitiveComponent, as in Unreal. Queries: `World.LineTrace`,
  `World.Sweep`, `World.Overlap`. Physical materials (surface type: metal, wood, water...) on collision faces; the
  game maps surface types to footstep and impact sounds.
- **Animation**: `AnimInstance` per skeletal mesh (state machine, blend spaces, upper-body layer, montages for
  shoot/reload/emote). Replaces `PlayerModel`'s hand-written blending; `ViewModel` becomes the first-person arms
  `SkeletalMeshComponent` on `RatCharacter`.
- **Input**: input actions and mapping contexts (keyboard/mouse, gamepad, menu), rebindable; the actions themselves
  (`Fire`, `Jump`, `Move`...) and modifiers such as aim assist are defined by the game.
- **Audio**: `Sound` assets, `AudioComponent`, attenuation settings, sound classes (master/effects/music/voice).
- **UI**: retained widget tree (UMG-like): `Widget`, panels, text, buttons, lists; themes; focus navigation for
  gamepad. HUD and menus are widget trees owned by `HUD` / the menu GameMode.
- **Particles**: `ParticleEffect` assets (the existing PCF/VTF effects imported), `ParticleSystemComponent`.

---

## 11. Networking

Unreal's model: one authority per actor, replicated properties, RPCs (`Server`, `Client`, `Multicast`), relevancy.
Transport: Steam Networking Messages; Steam lobbies for discovery, passwords and map/mode data (same lobby keys as
the Python build).

**Decided — authority: listen server, client-authoritative movement and hit claims.**
- The lobby host runs the World with authority: `GameMode`, damage, deaths, kill credit, scores, round timer.
- Each client owns its own pawn's movement (sends position/rotation/velocity; no prediction or correction), so
  movement feels exactly like the Python build. Other players are interpolated `SimulatedProxy` characters.
- Shots: the shooter's client traces against hitboxes as it sees them and sends a `ServerClaimHit` RPC (victim,
  weapon, hit point, headshot). The host validates (weapon owned, fire rate, range, line of sight from the
  shooter's reported position, victim alive) and then calls `TakeDamage` with authority; results replicate.
- Upgrade path: server-authoritative movement with client prediction (Unreal CharacterMovement style) can replace
  the movement part later without changing the actor/replication structure.
- If the host leaves, the lobby's new owner becomes host and the match restarts on its machine (host migration
  of a running match is out of scope).

---

## 12. Python → C# mapping

| Python | C# |
|---|---|
| `app.py` main loop | `Engine` + `RatGameInstance` |
| `Scene` / `scene_base.py` | `World` + `Level` + `RenderScene` + `PhysicsScene` |
| `*_scene.py` | `.ratlevel` files (+ `MainMenuGameMode`) |
| `Actors/actor_base.py`, `registry.py` | `Actor` + generated class registry |
| `Actors/cheesepile.py` | `Rat.Game.CheesePile : Actor` |
| `Player/player_model.py` | `RatCharacter` + `RatAnimInstance` |
| `Player/viewmodel.py` | first-person arms component on `RatCharacter` |
| `Player/hats.py`, `rat_colors.py` | hat attachment component, `RatPlayerState` colour |
| `Physics/character_controller.py` | `CharacterMovementComponent` (engine, generic) → `RatCharacterMovement` (game: Source-style tuning) |
| `Physics/ladders.py` | `LadderVolume` + ladder custom mode in `RatCharacterMovement` (game) |
| `Physics/physics_world.py` | `PhysicsScene` |
| `Camera/camera.py`, `camera_boom_arm.py` | `CameraComponent`, `SpringArmComponent`, `PlayerCameraManager` |
| `Weapons/weapons_base.py`, `usp.py`... | `RatWeapon : Actor` (game) → `UspWeapon`, `GoudaGun`, `Pencil`, `Corroder`, `FarmSweeper` |
| `Weapons/inventory.py`, `recoil.py` | `InventoryComponent` (game), recoil in `RatCameraManager` (game) |
| `Weapons/damage_classes.py`, `explosion.py` | `DamageType` (engine base) → `BulletDamage`, `ZapDamage`, `SmiteDamage`, `Explosion` (game) |
| `GameModes/game_mode.py`, `deathmatch.py`, `cheese_war.py` | `GameMode` → `DeathmatchGameMode` → `CheeseWarGameMode` (+ GameStates) |
| `Networking/network_manager.py`, `remote_player.py` | `NetDriver` + `RatGameInstance` session code; remote players are replicated `RatCharacter`s |
| `Input/*` | input actions/mapping contexts (engine); RatWar's actions and aim assist modifier (game) |
| `UI/*` | widgets; `RatHUD`; menus as widget trees |
| `Audio/*` | audio engine + physical materials (engine); footstep/impact sound tables (game) |
| `Particles/*`, `Gore/gibs.py` | particle assets/components (engine); blood, lightning, tracers, gibs (game) |
| `Chat/commands.py` | console commands (Unreal `Exec` functions) |

---

## 13. What happens to the current C# code

| Current | Becomes |
|---|---|
| `Core/` (math, log, VFS, pack) | kept as is |
| `Platform/Window`, input events, gamepads | kept; window drops the GL context and hosts the SDL GPU swapchain |
| `Assets/GltfLoader` | kept as the glTF importer behind `StaticMesh` / `SkeletalMesh` assets |
| `Animation/Skeleton` | kept under `AnimInstance` |
| `Graphics/*` (OpenGL) | rewritten on `RHI` (SDL3 GPU); pass structure and optimisations carried over |
| `RenderWorld`, `MeshRenderer` | `RenderScene`, `PrimitiveProxy` |
| `World/Level.cs` | split into `ImportedSceneActor`, `SkyLight`, `DistanceFog`, `DirectionalLight` actors |
| `Lighting/LightmapAtlas` | kept (pure CPU) |
| `Lighting/LightmapBaker` | ported to RHI |
| `Rat.Game/Maps/MainMap.cs` | `Levels/MainMap.ratlevel` |
| `Rat.Game/Program.cs` viewer | `RatWar` launcher; free-fly becomes a `SpectatorPawn` |

## 14. Build order

1. Object model + source generator + serialization (TypeInfo, `[Property]`, `.ratlevel` load/save).
2. World / Level / Actor / components / tick groups; `Engine` and `GameInstance` loop.
3. RHI on SDL3 GPU + shader compiler tool; Renderer ported onto RenderScene proxies (parity with today's images and
   benchmarks).
4. `ImportedSceneActor`, `MainMap.ratlevel`, lightmap build data; free-fly `SpectatorPawn` (parity with the viewer).
5. PhysicsScene, CharacterMovementComponent, `RatCharacter`, `RatPlayerController`, camera.
6. Weapons, damage, GameModes, HUD; then networking, then the editor and builders (as in PLAN.md).

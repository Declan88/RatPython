# Rat C# — port plan and progress tracker

Port of `C:\RatPython\RatPython` (Python: pygame + moderngl + Panda3D-Bullet + py_steam_net, ~38k lines in
`app.py` + `Modules/`; `Frontend/` is an unused copy and is NOT ported) to C#, plus a new level editor.

Folder is `RatCSharp` (product name "Rat C#") because `#` in a path breaks parts of MSBuild/NuGet.

## Stack (and why)

| Concern | Python | C# choice | Why |
|---|---|---|---|
| Runtime | CPython + Nuitka | .NET 10 LTS, NativeAOT publish | No JIT warm-up, no GC freeze hacks, single native exe per platform |
| Window/input/audio device | pygame (SDL2) | SDL3 (`ppy.SDL3-CS`) | Same SDL heritage → same gamepad DB, rumble, IME text input, hi-DPI; ships native libs for win/mac/linux |
| Graphics | moderngl (GL 3.3/4.1) | SDL3 GPU API (D3D12 + Vulkan on Windows, Metal on macOS); HLSL compiled offline by tools/Rat.ShaderCompiler (DXC → SPIR-V/DXIL, spirv-cross → MSL) | Modern backends on every platform (no deprecated GL on macOS, D3D12 present path on Windows), compute everywhere, same SDL dependency. The first renderer was OpenGL 4.1 (Silk.NET); it has been replaced |
| Physics | Panda3D Bullet | BepuPhysics 2 | Pure C#, SIMD, fastest .NET physics, AOT-safe, sweeps + rays for the Source-style controller |
| glTF | pygltflib + trimesh | SharpGLTF.Core | Full glTF 2.0: skins, morphs, KHR_lights_punctual, extras |
| Images / fonts | Pillow / pygame.font | StbImageSharp / StbTrueTypeSharp | Pure C#, AOT-safe |
| Steam | py_steam_net (Rust) | Steamworks.NET | 1:1 Steamworks API (Matchmaking lobbies, NetworkingMessages, Friends avatars) |
| Editor UI | — | Dear ImGui (`ImGui.NET`) | Docking-style tool UI with minimal code |
| Net protocol | JSON per packet | Compact binary (`BitWriter`) | ~10x smaller packets, no allocations |

## Solution layout

**Superseded by [ARCHITECTURE.md](ARCHITECTURE.md) §2** (Unreal-style engine/game split, World/Level/Actor/Component,
levels as data). Since 2026-12-06 the tree is `engine/` (src, content/shaders, tools, tests, native) and `ratwar/`
(src, tests, lowercase `assets/`). The layout below is the original sketch.

```
RatCSharp/
  RatCSharp.sln
  src/Rat.Engine/     engine library: Core, Platform(SDL), Graphics(GL), Assets(glTF), Animation, Physics(Bepu),
                      Audio(mixer), UI(widgets), Particles(PCF), Levels(level format + procedural builders)
  src/Rat.Game/       the game exe (RatWar): scenes, player, weapons, networking (Steam), game modes, HUD/menus
  src/Rat.Editor/     level editor exe: non-destructive parametric building, terrain, play-in-editor
  tools/Rat.Packer/   encrypted asset packer (delta-friendly per-file blobs, same idea as pack_format.py)
  build/              Build.ps1 / Build.cmd (version bump, publish, pack, mirror, steamcmd), Steam VDF templates
  .github/workflows/  macOS build (osx-arm64 NativeAOT .app)
  Assets/             copied from RatPython minus Python-only caches (*.npz, *.bam, EXR lightmaps)
```

## Phases (check off as done; keep notes on deviations)

### Phase A — Unreal-style restructure + SDL3 GPU (do before continuing Phase 3+)
See ARCHITECTURE.md §14.
- [x] Architecture design (ARCHITECTURE.md)
- [x] Object model: RatObject, RatClass, `[Property]`/`[RatStruct]`/`[RatClass]`, source generator (src/Rat.Engine.Generators), JSON property serialization with default diffing, AssetRef, tests (tests/Rat.Engine.Tests)
- [x] World / Level / Actor / components / tick groups; Engine + GameInstance loop; Rat.Game as library + RatWar launcher
      (Character + CharacterMovement wait for physics; input actions arrive with the SpectatorPawn viewer port)
- [x] RHI on SDL3 GPU (src/Rat.Engine/Rhi) + tools/Rat.ShaderCompiler (HLSL → SPIR-V via DXC); renderer + lightmap baker ported (image parity with GL)
- [x] RenderScene world subsystem (wraps Graphics/RenderWorld; components register MeshRenderer proxies and lights)
- [x] ImportedSceneActor + DirectionalLight/PointLight/SkyLight/DistanceFog actors; Assets/Levels/MainMap.ratlevel replaces Maps/MainMap.cs; SpectatorPawn + PlayerInput replace the viewer
- [x] (done in Phase 9) DXIL + MSL shader outputs. GPU currently ~85-90% of GL speed on Vulkan

### Phase 0 — scaffolding
- [ ] .NET 10 SDK (installed user-local at %LOCALAPPDATA%\Microsoft\dotnet)
- [ ] Solution + projects + package refs; restore + build green
- [ ] Copy assets

### Phase 1 — engine core
- [ ] VFS (loose files + encrypted pack), logging, crash log (~/.ratwar/crash_log.txt), settings JSON
- [ ] SDL3 window + GL context, vsync/frame limiter (display rate vs loop headroom), fullscreen, icon
- [ ] Input manager: keyboard/mouse/gamepad actions (bindings.py), rumble, nav repeat
- [ ] Camera, frustum

### Phase 2 — rendering
- [ ] GL helpers: shader program w/ #include + defines, textures, buffers, VAOs, framebuffers, UBO
- [ ] glTF static model loader (materials, tangents, vertex colors, UV1, collision-only nodes, bloom nodes)
- [ ] PBR shader (port of pbr_shader.py): metallic/roughness, normal maps, point lights, hemisphere+SH ambient, fog
- [ ] Cascaded shadow map (sun) + static baked shadow; point shadows
- [ ] Skybox (6-face + equirect HDR), MSAA scene target, bloom, frustum culling, early-Z
- [ ] Lightmaps: UV generator + GPU baker + cache (replaces EXR caches) + light probes

### Phase 3 — physics
- [x] PhysicsScene on Bepu: static meshes (per material/object, two-sided), boxes, ray/sweep, collision channels
- [~] Dynamic bodies, hitboxes, triggers (with weapons / gibs / pickups)
      (done: convex-hull dynamic bodies with bounce/friction/damping/rolling resistance + Debris channel; hitboxes)
- [x] CharacterMovementComponent (Source-style step/slide, crouch, footsteps) + RatCharacterMovement ladders
- [ ] Camera boom arm

### Phase 4 — animation & characters
- [x] Skinned glTF loader, clips, sampling, crossfades, upper/lower layering, component-space overrides, aim pitch
- [~] PlayerModel (locomotion blend space, crouch, jump, emotes, weapon hold pose, aim bend, spawn effect, world
      model in the hand, dissolve done; hats/tint have API but nothing picks them until the lobby)
- [~] ViewModel (arms + weapon, sway, one-shots, muzzle bone, scope zoom) done; paper doll later

### Phase 5 — gameplay
- [x] Weapons base + USP, Gouda, Pencil, Corroder, FarmSweeper; inventory, recoil, explosions, damage classes
      (done: muzzle flashes, impacts, the Gouda's tracer spiral; fire rumble waits for input rumble)
- [x] Tracers + styles; particles (PCF reader, sheets, operators) + blood/lightning/dissolve/impacts
- [x] Gibs, audio mixer (3D pan/falloff, muffle lowpass, pitch, gain, channels), footsteps & impact sound tables
- [x] Health/damage/death (RatCharacter), damage types (Bullet/Zap/Smite/OutOfWorld), RatPlayerState kills/deaths,
      RatGameState standings + round clock + kill events, RatGameMode (respawn 3 s, far-third spawn pick, round end
      + restart), DeathmatchGameMode (15 min, kill limit); SpringArmComponent death/third-person camera
- [x] Actors (CheesePile), CheeseWar mode, chat commands (/kill, /smite, /adddummy, /give), test dummy
      (the commands' chat box itself is Phase 6)

### Phase 6 — UI
- [x] Widget tree (anchor/pivot/layout), text rendering, renderer; Label/Image/Button/Panel/ProgressBar/Slider/
      Checkbox/ScrollBox/ColorWheel/TextInput/Dropdown
- [x] HUD: crosshair, hitmarker, damage indicator/numbers, killfeed, weapon HUD, nametags, scoreboard, scope,
      death screen, emote wheel, chatbox, pause menu, settings panel, loading screen
      (done: crosshair, hitmarker, damage indicator + numbers, kill feed, weapon HUD, health, round timer, scoreboard,
      death screen, pause menu, settings panel, scope overlay, chatbox, emote wheel, nametags, loading screen)
- [x] Main menu scene, lobby menu, lobby room, gamepad navigation

### Phase 7 — networking
- [x] Engine replication (Rat.Engine/Net): NetDriver (listen server), actor channels (open/state/close), [Replicated]
      property diffs + custom state (NetSerializeState) + OnRep, RPCs (Rpc<...>: Server/Client/Multicast), client
      join/welcome/refuse (version gate), ping, timeouts, replicated character movement + interpolation;
      LoopbackTransport (tests) and LanTransport (TCP dev play: RAT_NET); 6 NetTests
- [x] Game over the network: rats (health, death, weapons in hand, shots with host-validated hit claims, effects),
      kill feed, chat + commands (admin: host / ADMIN_STEAM_ID), emotes, look (hat/fur), round timer, join/leave
      lines, test dummy (NameTag), menu on disconnect with the reason; 9 NetGameTests; LAN two-process run joined
- [x] Client's first view: a joining client keeps the loading screen up until it has its pawn (GameInstance.WaitForHost,
      up to 15 s), then precaches what the host sent. The LAN run's "43 draws vs 240" was only the view: the host's own
      count swings 56-724 with where it looks (2026-12-07 Steam session log); the published build's LAN run
      (2026-12-07) drew the full scene on the client's first frame
- [x] Steam: SteamOnlineSession (init via SteamAppId / steam_appid.txt, lobbies: create/list/join/data/password/
      version gate/owner, admin may start alone) + SteamTransport (ISteamNetworkingMessages, lobby members only);
      lobby START travels host + clients; steam_api64.dll copied to the output; RAT_NOSTEAM; 3 LobbyDataTests
- [ ] Steam checked for real: logging in, hosting and playing as host (the admin alone) work (2026-12-07). Still to
      see: a second account on another machine listing, joining (password), START together, playing, leaving
- [x] Footstep sounds (FootstepSounds: surface sets from audio/footsteps, Source's walk/run volumes, crouch 0.65,
      heard to 12 m; other players' steps come through their replicated movement); 2 SoundTests

### Phase 8 — level editor (`Rat.Editor`)
- Approved design (2026-12-07): https://claude.ai/artifact/4gGenUJewxm5MLyTiTpRdL — editor screen (Build mode,
  inside-a-building view), how each build tool works, and the main map broken down by tool. Summary:
  - Layout: title bar, toolbar (Select/Build/Terrain/Paint modes, move/rotate/scale, grid/angle/wall snapping,
    Bake lighting, Play + game-mode picker), Build/Place actors palette (left), viewport with the active tool's
    options over its top (centre), Content browser (bottom), Outliner + Details (right), status bar with hints.
    Look: dark graphite with depth (lit-top gradients, inset highlights, soft shadows), amber = selected/active,
    cyan = handles. No emoji; line icons.
  - Every tool: pick, draw (click points / drag box), shape with handles (square = point, round = bend/radius,
    arrow = height, diamond = thickness), tune in Details. Undo for every step.
  - Tools (engine only): Wall, Opening, Room, Building (footprint polygon/rect/circle/ring with arc edges, storeys,
    facade module, roof), Roof, Arch & tunnel (profile swept along a path), Floor slab (holes, raise, edge trims:
    kerb/step/hazard), Stairs, Ladder, Railing & fence (gates), Along path (model repeated/bent along a path),
    Brush (box/cylinder/wedge/sphere, add/subtract), Terrain & water, Props & prefabs (scatter brush),
    Light & volume (lights, player starts, kill/audio/post volumes).
  - Game-specific things are the game's own actors in Place actors (RatWar: cheese pile, cheese cage), never tools.
  - Inside a building: double-click to go inside; per-storey plan view with storey tabs; interior walls snap to the
    outline and each other; every closed area becomes a room (name, area, floor/wall/ceiling materials); deleting a
    wall merges rooms; openings in interior walls; stairs cut the floor above. Interior belongs to the building.
  - mainmap.glb is rebuilt with these tools; props split into separate models; the cliff becomes terrain made from
    its mesh; lights/spawns carry over.
- [ ] Level document (`.ratlevel` JSON): elements with parameters, transform, material; undo/redo command stack
- [ ] Procedural builders (shared with the game, regenerate on every edit = non-destructive):
      box/brush, wall runs (thickness, height, auto-mitred corners), openings (door/window: rectangle-split, no CSG),
      floors/slabs (polygon), rooms, buildings (footprint, storeys, windows, doors, flat/gable/hip roofs),
      stairs (straight/L/U/spiral, auto step count, smooth collision ramp), ladders (mesh + ladder volume),
      terrain (chunked heightmap, sculpt raise/lower/smooth/flatten/noise, paint layers, LOD)
  - [x] Done (engine/src/Rat.Engine/Building, `Rat.Building`): BuilderActor base; Wall (path with bent edges, closed
        rings, openings rect/arch/round in rows); Floor slab (outline + holes); Building (footprint with bent edges,
        storeys, facade window bays, doors, parapet, flat roof, interior walls per storey, rooms found from them with
        per-room materials, floor holes for stairwells); Stairs (straight, ramp collision). Saved/loaded in
        `.ratlevel`, shown in the game.
  - [x] Done (2026-12-07, second batch): Brush (box/cylinder/wedge/sphere), Roof (flat/shed/gable/hip, overhang,
        gable walls) and sloped roofs on rectangular buildings, Arch & tunnel (rectangle/arch/round shell swept along
        a path), Railing & fence (posts, rails, panels, gaps), Ladder (climb volume from the game through
        LadderActor.MakeClimbVolume), Along path (a .glb repeated upright or bent along a path), L/U/spiral stairs,
        slab kerbs and edge stripes, Terrain (height grid in chunks from a .ratheight file plus noise), Water.
        Materials: ratwar/assets/materials/{water,chainlink,hazard_yellow}.ratmat.
  - [ ] Still to do: Brush subtract (needs CSG), hip/gable roofs over non-rectangular footprints (straight
        skeleton), terrain paint layers (needs a blend shader), the editor's sculpting writing .ratheight files.
- [ ] Poly budget: coplanar/hidden-face culling, quad merging, shared vertices, per-material batching on compile
- [x] Editor shell (step 2, 2026-12-07; engine/src/Rat.Editor, `RatEditor [level] [--game <assets>]`): Dear ImGui
      (docking) drawn by our renderer; menu bar, toolbar (new/open/save, undo/redo, select/move/rotate/scale, world/local,
      grid and angle snap steps, Bake lighting, Play placeholder), Place palette (placeable classes by category, Build
      first; click drops one where the view looks), viewport (level rendered into a panel-sized texture, grid, icons for
      lights/starts, amber selection boxes, move/rotate/scale gizmo with snapping, click/Ctrl/Shift/box selection,
      right-drag fly + WASDQE, middle pan, wheel dolly, Alt orbit, F frame), Outliner (search, multi-select), Details
      (name, transform, every property by category: numbers, vectors, colours, enums, classes, actor refs, structs,
      lists with add/remove), Content panel (asset folders, browse only), status bar (hints, messages, bake state, fps).
      Undo/redo for every edit; Ctrl+D duplicate, Delete, Ctrl+A; save/open/new with SDL file dialogs and an
      unsaved-changes prompt; lighting rebakes 1 s after edits stop. Tests: engine/tests/Rat.Editor.Tests (undo).
- [x] Inside a building (step 3, first part, 2026-12-07; InteriorEditor, InteriorView): double-click a building (or
      Details > Edit inside, Build menu, Enter) to go in; the building is rebuilt cut away above the storey and the
      camera looks straight down at it; storey tabs in a bar over the viewport (Page Up/Down), Plan, Leave (Esc puts
      the camera back). The plan is drawn over the model: walls, rooms with name and area, doors with their swing,
      windows, floor holes, the footprint with corner (square) and bend (round) handles. Tools in the left panel:
      Select (click walls, rooms, doors, holes, corners; drag walls square to themselves with joined walls following,
      wall ends, doors along their wall, holes, corners; drag a round handle to bend an outside wall, Ctrl+click it to
      add a corner; Delete), Interior wall (click a run of corners, snapping to wall ends, onto walls and the outside
      walls, to the grid and to the angle step; ending on a wall finishes it), Room (drag a rectangle: walls only where
      there aren't any), Door and Window (click any wall, inside or outside), Floor hole (drag a rectangle). Details
      shows the picked room (name, floor/wall/ceiling materials, lights; saved on the first edit), wall, opening,
      hole or corner; the Outliner lists storeys and rooms under the building. Every edit is one undo step.
- [x] Rooms are lit: ceiling lights per room (RoomInfo.Lights: -1 by size, 0 none; building RoomLights, colour,
      intensity, spacing), baked with wall shadows so they stay in their room. Builders with no material show a 1 m
      blockout grid (engine/content/textures/builder_grid.png) instead of flat grey.
- [x] Build palette (the mockup's): the Place panel has Build / Place actors tabs. Build is a grid of raised tiles
      with line icons (Structure, Ground, Access & edges, Utility) that are dragged into the viewport: they land on the
      surface under the mouse (else the ground), centred and on the grid, one undo step. Room and Opening dropped on a
      building go inside it with that tool; Room in the open adds a one-room building. Clicking a tile still adds it
      where the view looks. Place actors lists every placeable class, also draggable.
- [x] New buildings are one storey with no facade windows (BuildingActor.BayWindows, off by default).
- [x] Height inside buildings: RoomInfo.FloorHeight raises or sinks a room's floor (step faces at its edge show
      through doorways); FloorRamp (Ramps list: storey, start, end, width, end heights, Steps) is a slope or steps.
      Inside tools: Ramp (7; drag from the low floor to the high one, end heights from the rooms) and [ / ] to lower or
      raise the picked (or hovered) room by 0.25 m, carrying ramp ends that sit on it. The plan shows floor heights
      in room labels and ramps with uphill chevrons and end heights; Details shows the slope.
- [x] Heights by dragging: up/down handles on the picked room (floor), inside wall (its top: InteriorWall.Height, 0 =
      to the ceiling) and ramp ends; Shift unsnapped. T (or the cube button in the bar) tilts the inside view so
      heights show. Buildings can have no roof (Roof = None: open top, no parapet, no top ceiling or its lights).
- [x] Lighting: edits get the quick preview bake (direct light, sky added evenly at runtime); Build lighting (button,
      Build menu, Ctrl+B) is the full bake: sky light and three bounces traced on the CPU (Lighting/RayScene BVH +
      LightmapGi) over the GPU's direct light; lit.hlsl then adds no ambient on those surfaces. Status bar says which.
- [x] One space, many heights: open walls (InteriorWall.Open; New walls Solid/Open in the inside tools, O) divide
      rooms without building anything, so rooms side by side share a space but keep their own heights; where they
      differ the step shows by itself. RoomInfo.FloorSlope tilts a room's floor (a whole room as a ramp) and
      RoomInfo.CeilingHeight lowers its ceiling (bulkhead faces towards the taller room; its lights hang under it).
      A picked room has floor and ceiling handles on its label and a slope handle on each edge (drag an edge: the
      far side stays put; back level, the room is flat again). Labels stack area, floor/slope and ceiling.
- [x] Zones: a room's floor divided without new rooms. ZoneBorder (Borders: a cut line or a closed loop) splits the
      floors of the rooms it lies in; FloorZone (Zones: seed, floor height, slope, Steps, ceiling height) holds each
      zone's heights (moved off RoomInfo, which keeps name/materials/lights). Steps builds a slope as treads of at
      most 19 cm. Inside tools: Loop cut (C; square to the nearest edge, + / - for several, evenly spread), Inset
      (I; drag in from a zone), Zone (Z; a box). The pieces of a divided zone (or a room split by walls) inherit its
      heights. Picking: Shift+click adds/toggles, dragging across the plan picks everything in the box; picked walls,
      borders, ramps and holes move together, Delete removes them all, height handles and [ ] move every picked
      zone. Zone tags show each zone's heights; Details shows the zone's rows, a border's, or a summary of many.
- [x] Pits and handles: FloorZone.Taper slopes a zone from its outer edge (its own height) down or up to the zones
      inset in it, corners joined like Blender's inset (Inset, lower the middle, tick Taper on the ring). Zone edges
      now face their neighbours: only the higher floor (or lower ceiling) builds the face between two zones. Square
      handles pick and move together: footprint corners, inside-wall ends (PartKind.WallEnd) and border points
      (PartKind.BorderPoint), by box or Shift+click; a box half over a wall picks the end inside it.
- [x] TaperCeiling: a zone's ceiling slopes from its own height to the ceilings of the zones inset in it (coffers,
      a funnel to a soffit). Inside a building the cutaway follows the camera: from above the storey (over its
      ceiling) the storeys above and the roof are hidden, anywhere else the building shows whole; looking straight
      down from there the view is orthographic (Camera.OrthoHeight, sized to the perspective view at the plan, so the
      wheel still zooms; picking, panning and shadow cascades follow it).
- [x] Sloping ceilings: FloorZone.CeilingSlope (a plane from the seed, like the floor's). Each zone edge has a pair of
      handles, ceiling over floor: drag one to tilt that surface, the far side staying put; level again at the top,
      the ceiling is the storey's own. A sloped corridor is both edges of one end dragged the same amount.
- [x] Rooms between storeys: a zone's ceiling (and floor) can rise past its storey, up to the top storey's ceiling.
      The storeys above divide along its outline (and where a sloping ceiling crosses their slab and ceiling): over it
      they're "open to the room below" (no floor, its ceiling) or "over the room below" (the floor is the top of its
      ceiling). Double-height halls, galleries, a corridor climbing to the next floor. Those zones' floors can't be
      set from above (the room below owns them). Walls on the upper storey still have to be drawn there.
- [ ] Editor, still to do: handles on the other build tools outside buildings (wall and slab points, stairs, heights);
      a Stairs tool inside (stairs plus the hole above); content browser with thumbnails/drag-and-drop, prop placement,
      Play In Editor (step 4); multi-actor Details; components list
- [ ] Compile level → baked mesh + collision cache; play-in-editor; game loads `.ratlevel` maps
- [ ] Asset registry (scan assets/, which levels/assets reference which files) + content browser move/rename that
      rewrites every reference (Unreal's fix-up; optional redirector stub), find references, safe delete.
      Until then, moving assets means editing paths in .ratlevel files/code by hand (user agreed 2026-12-06)
- [ ] Project settings file for game defaults now in code (default map, window icon, game mode), like DefaultGame.ini

### Phase 9 — shipping
- [x] Rat.Packer (engine/tools): game content + engine content → <out>/pack.idx + pk/*.dat, AES-GCM per-file blobs,
      deterministic (an unchanged asset is byte-identical, so Steam re-sends nothing for it; only changed blobs are
      written, stale ones deleted), --verify; makes the key on the first run; key file git-ignored, built into the exe
      (RatWar.csproj AssetKeyFile → manifest resource "asset_key")
- [x] ratwar/build/Build.ps1: version (raised only by an upload), pack, NativeAOT publish (win-x64, x86-64-v3), checks
      (exe, DLLs, pack, no steam_appid.txt / loose assets / pdbs, GPU exports via dumpbin), -SteamContent mirror,
      -Upload via steamcmd with ratwar/build/steam/app_build.vdf filled in (version, folders; -SteamMacContent adds
      the macOS depot; -Preview checks without uploading). Run end to end into a scratch folder; the published exe
      runs (D3D12 and Vulkan, packed assets, Steam login + lobby list, LAN host/join). Mirror/upload not run yet
- [ ] macOS: .github/workflows/build-macos.yml (osx-arm64 NativeAOT, Metal compile check of every .msl, pack with
      the ASSET_KEY_B64 secret, RatWar.app with icon/Info.plist, ad-hoc signed, zipped artifact) and Steamworks.NET's
      macOS build swapped in (RatWar.csproj). Written, not run: needs the port in a GitHub repo, then a Mac to try it
- [x] Steam VDF template (ratwar/build/steam/app_build.vdf: Playtest app 5436340, Windows depot 5436341, macOS
      5436342; no SetLive)
- [x] GPU preference exports (NvOptimusEnablement / AmdPowerXpressRequestHighPerformance) in the exe
      (native/gpu_preference.c, compiled with cl.exe and linked by the GpuPreference target; Build.ps1 checks them)
- [x] D3D12 + Metal: Rat.ShaderCompiler emits .spv, .dxil (DXC signs it) and .msl (spirv-cross) per stage; GpuDevice
      picks the backend before the window (D3D12 default on Windows, Vulkan fallback, Metal on macOS; -vulkan /
      -d3d12 launch options, RAT_GPU) and loads the matching files. D3D12 checked: same pictures as Vulkan (static,
      skinned, UI), same speed. Metal: shaders made and wired, not run (no Mac here)
- [x] D3D12 crash (fixed 2026-12-07; confirm in the user's next sessions): real sessions died a few seconds into play
      in a lit draw. NativeCrashLog caught it: the NVIDIA driver writing one descriptor past a page end, called from
      SDL's descriptor copy. SDL's D3D12 backend (3.5.0, still so upstream) switches to fresh GPU descriptor heaps only
      when a heap is already full, so a table write that starts just below the end runs past it (seen here: "samplers
      2038 + 12 of 2048"); it happens every session, and crashes when the memory after the heap isn't mapped. Fixed
      in our own SDL3.dll (engine/native/sdl3: patch + build.ps1): each draw reserves room for all its tables first,
      moving to new heaps and rewriting every table when they won't fit. Checked with 64/256-entry heaps (heap
      switches all the time): same picture as normal, no crash. D3D12 stays the default (user's call)
- [ ] Try on an Intel iGPU / older drivers (D3D12 and Vulkan), and on a Mac

## Decisions
Choices made without asking (the user asked for the best option to be picked and recorded, 2026-12-06). Newest last.
- 2026-12-06 Fonts: StbTrueTypeSharp (pure C#, already referenced) rasterises glyphs into a runtime atlas, rather than
  SDL3_ttf (a native library to ship per platform) or baked bitmap fonts (fixed sizes). Typefaces come from the OS
  font folders like Python (Segoe UI Semibold, then Arial Bold); a game can put .ttf files in assets/fonts to ship its own.
- 2026-12-06 UI: an immediate-mode Canvas (Unreal's UCanvas: rects, textures, text, clipping, in logical units scaled
  to a 1080-high reference) drawn in its own pass after the 3D frame, with Python's retained widget tree (anchor/
  pivot/offset/size layout, stacking panels) built on it. HUD = an Actor per local player (Unreal's AHUD) drawing
  every frame. Not Unreal's full Slate/UMG: Python's simpler model covers every RatWar screen.
- 2026-12-06 The widget layer (UIManager) lives on the GameInstance, not the viewport: HUD actors are spawned when the
  world starts, before a viewport exists, and the layer outlives map changes. The viewport only connects it to the
  window (cursor, text input) and draws it. Alternative: Unreal's per-viewport widget list (needs the viewport first).
- 2026-12-06 Draw order: the HUD's canvas drawing (crosshair, hitmarker, damage numbers) goes under the widget layer,
  as Unreal draws UMG over AHUD, so the pause menu and death screen cover the crosshair.
- 2026-12-06 Menus take input through PlayerController.SetUIOnlyInput (Unreal's UI-only input mode): the pawn's
  bindings stop, held keys are released (the pawn still gets those releases), the controller's own bindings (Pause,
  Scoreboard) keep working. The cursor is freed by UIManager.RequestCursor(owner, bool), free while any owner wants
  it (pause and chat can overlap). Python toggled one global flag.
- 2026-12-06 Settings: RatSettings reads/writes the Python game's ~/.ratwar/settings.json with the same snake_case
  names (source-generated System.Text.Json; reflection JSON is off), so both versions share one file. The frame-rate
  default is Python's "match the monitor" (0), which now caps the shown frame rate (the loop runs 60 above it);
  RAT_UNCAPPED ignores the setting for fps measurements. Before this the C# build never applied a cap.

- 2026-12-06 Animation: one AnimationController per skeletal mesh (Unreal's AnimInstance role) with a base track, an
  optional upper track, an override track (local or component space, per-joint weights) and component-space rotation
  offsets, and transitions that fade from a snapshot of the last on-screen pose (the Python Scene's pose_snap) instead
  of per-track crossfades. The rat's state machine (RatPlayerModel) is a SkeletalMeshComponent subclass that sets the
  tracks each tick. Python's separate upper-body locomotion track is dropped: it always mirrored the lower body, so
  only the weapon pose needs a layer (override, HL2 weightlist, component space).
- 2026-12-06 Weapons drive their models by state, not events: RatWeapon.Action + ActionCount (draw, shot state,
  reload, rack, idle). The viewmodel and the body poll it, which restarts a repeated shot and will work the same for
  replicated remote weapons.
- 2026-12-06 The viewmodel is posed from PlayerCameraManager.CameraUpdated (the final view of the frame), not from a
  tick, so it never trails the camera; its parts' own ticks are off. The world FOV is now Python's 58.7; viewmodels
  keep the 45 they were posed at (RenderWorld.ViewmodelFov).
- 2026-12-06 First-person models are drawn as Python draws them: specular 0 (flat) and no mover shadows (your own body
  sits right behind the gun); the map's static shadows still fall on them.
- 2026-12-06 Skinned meshes (arms, rat body, hats) apply their normal map at reduced strength:
  ModelAsset.SkinnedNormalScale = 0.35 of the authored scale (0 turns it off). The Python skeletal shader never
  applied one, so the art was tuned without it, and rat_n at full strength made dark blotches on the arms. Static
  meshes keep full strength.
- 2026-12-06 Sockets drop the joint's scale (rat.glb's rig is scaled 0.024), as Python's attach_skeletal does.
- 2026-12-06 Render fixes found with the first skinned models in the game: Mesh's "already bound this pass" cache now
  keys on GpuDevice.PassSerial (SDL reuses one pass pointer for every pass of a command buffer, so the first mover
  shadow pass left the map's buffers unbound and the map vanished), and skinned/morph meshes get dedicated geometry
  buffers (the draw's base vertex also offsets the skin stream, so pooled skinned meshes read the wrong weights).
- 2026-12-06 Weapons beyond the USP subclass UspWeapon, as in Python: they share its arms (pistol.glb skin 0), world
  model placement and, for the Pencil and Corroder, its reload handling sounds. The Pencil and Corroder playing the
  USP's clip sounds is Python's behaviour, so it is kept; the scout_* sound files are unused there too.
- 2026-12-06 C# draws a skinned model with several materials, so Python's one-object-per-node/per-material splits (the
  Gouda gun, CorroderWM's materials) become one component; ViewmodelGunNodes only picks the gun's meshes out of the
  file. Alpha overrides are engine-level: ModelComponent.MaterialAlphaModes / NodeAlphaModes (null keeps authored).
- 2026-12-06 Explosions are projectile data (WeaponProjectile.Explosion), set off on authority where a pellet lands.
  Each victim gets one ShotHit carrying Damage (direct) and Splash; the HUD shows one number or two per the
  CombineExplosionDamage setting. Your own splash hurts you but is no hit.
- 2026-12-06 Scope: RatWeapon.UpdateScope eases while RatCharacter.WantsToAim (alt button, weapon without alt fire,
  first person, alive); a ScopeZoomModifier camera modifier narrows the FOV; look input scales by FOV / default
  (Python's sensitivity); the viewmodel slides its scope bone to the eye and stops drawing once scoped; the HUD
  swaps the crosshair for the reticle (fitted, black bars). Unlike Python the blend resets when the weapon is put
  away or its owner dies, so switching back never resumes half scoped.
- 2026-12-06 The crosshair adds a load's pellet spread to the shot spread (app.py's set_spread).
- 2026-12-06 Particles live in the engine (Rat.Particles): ParticleLibrary (shared definitions + materials, read once),
  ParticleWorld (a world subsystem simulating at most 60 times a second, collision via physics traces) and
  ParticleRenderer (a render feature: storage buffer read by SV_VertexID, every material's sheet frames in one rects
  buffer, BlendMode.Premultiplied added for translucent sprites). Overlay effects (the first-person flash) draw at
  BeforeViewmodels with the viewmodel projection, so the muzzle point needs no remapping (Python remapped it into
  the world projection); the flash is slightly larger on screen for it (45 vs 58.7 degree FOV), accepted.
- 2026-12-06 Which particle files load is one game-side list (RatParticles), not each weapon's particle_files: every
  weapon's effects load at startup anyway in Python. Muzzle settings live on RatWeapon (MuzzleParticle/Colors/Size/
  OffsetScale), impact particle/colours and the tracer spiral on WeaponProjectile. ShotEffects (a world subsystem on
  ShotEvents) spawns them, as TracerSystem does tracers.
- 2026-12-06 Four materials have no exported image (vgui/white, the hd2 flare, ins_muzzleflash_split, physg_glow1)
  and draw as the soft round sprite, exactly as in Python; not aliased to look-alikes, to keep the look the same.
- 2026-12-06 Gib physics: Bepu has no restitution (its contacts are springs; soft springs exploded or sank), so
  contacts stay rigid and a bounce is explicit: the narrow phase notes each closing contact's approach speed (over
  0.6 m/s), and after the step the body's speed along the normal is raised to approach x bounce. Bodies carry
  Bullet-style per-second damping, applied in the integrator.
- 2026-12-06 Bepu 2.4 caps a convex manifold's friction at mu x the contacts' average normal push rather than their
  sum (a box on its face slid 4x too far; measured). The pair friction is multiplied by the contact count for convex
  manifolds (nonconvex ones are per contact already); tests pin v^2 / 2 mu g.
- 2026-12-06 Rolling resistance (RollingDamping: extra angular damping only while a body actually touches something)
  added beyond Python, whose Bullet gibs had none: the arms and head rolled 20+ m like logs. Gibs use 0.9; spin in
  the air is untouched.
- 2026-12-06 Gibs are pooled actors (one StaticMeshComponent filtered to its node, offset so the body origin is the
  hull centre) on one dynamic body each, all six from gibs.glb's nodes, hulls built once per world. The Debris
  channel collides only with the level and other debris, so characters and traces ignore gibs. Character deaths
  reach effects through RatEvents.Died (a world subsystem) rather than the effects watching characters.
- 2026-12-06 The dissolve (Zap/Smite deaths) is a world subsystem, Dissolves, on RatEvents.Died, like Gibs: it drives
  the model's Dissolve, a new RatPlayerModel.Lift (the body's rise; the model re-places itself every tick, so an
  offset from outside would be overwritten) and the spark/glow/arc bursts, then hides the body. Unlike Python, your
  own body dissolves too: the C# death view is third person, so you watch it go (Python hid it at once).
- 2026-12-06 The smite strike (lightning + the crack and thunder) lives in Dissolves.Strike, keyed on SmiteDamage, and
  a smite kill plays no kill sound (Python's play_sound=False), so /smite only needs to deal the damage.
- 2026-12-06 Cheese War: CheeseWarPlayerState.Cheese (replicated) and CheeseWarGameState derive the pile as total
  minus everyone's cheese (cheese_war.py's trick: nothing extra to sync, a leaver's cheese goes back). The CheesePile
  actor is placed by the map's "actor_cheesepile" marker (a game marker rule), removes itself under any other game
  state, and finds who's in it by distance (6 m) instead of Python's ghost-sphere detector. Its wedge collides on
  TraceOnly (shots) through a new engine option, ModelComponent.MeshCollision (a static triangle body from the
  model, at the current MorphWeight, also new), and its hidden cylinder on PlayerClip (walking), as Python split
  them.
- 2026-12-06 GameInstance.GameModeOverride (Unreal's ?game=) beats the level's default mode: the lobby's mode pick
  will set it; RAT_MODE=cheesewar does today.
- 2026-12-06 Chat commands are a game-side registry (ChatCommands: name, help, arg hint, completions, handler
  returning the chat reply) with no UI, run with authority; IsAdmin is everyone until Steam (then host/admin id).
  /give takes snake-case weapon ids from the class names (gouda_gun). A command kill is credited to whoever typed
  it when it isn't themselves (the dummy's kill feed line), with no weapon name.
- 2026-12-06 The test dummy is a real RatCharacter possessed by a TestDummyController (an AIController): hitboxes,
  gibs, dissolve and the kill feed come for free. It scores nothing, respawns at its spot after 1.5 s, and is put
  down 3 m from whoever asked (ahead, else right/left/behind: the first on level floor in view), facing them,
  rather than at Python's fixed offset from a fixed spawn (C# spawns are spread over the map).
- 2026-12-06 Chat goes player controller -> RatGameState.BroadcastChat -> ChatReceived (ChatLine: sender's
  PlayerState, name, text) -> each HUD's ChatBox, so Phase 7 only has to relay ChatLines through the host. The box
  shows and collects; RatHUD supplies Send/RunCommand. Enter opens it, "/" opens it with the slash typed (its text
  echo, which arrives the frame after, is swallowed). While open: cursor freed, UI-only input (the opening releases
  held keys), Escape closes it without pausing, pausing closes it. While suggestions show, the log moves above them
  rather than being covered (Python let them overlap).
- 2026-12-06 The emote wheel (hold B / D-pad down) doesn't use UI-only input: that lets go of every held key, which
  would release B and close it at once. It frees the cursor and sets the engine's IgnoreMoveInput/IgnoreLookInput
  (now honoured by Pawn.AddMovementInput/AddController*Input, as in Unreal); the controller's bindings and held
  keys carry on. The mouse points through hover, the right stick through PlayerInput.GetValue. The emote's
  third-person view is the character's (TryEmote/EmoteEnded), not the HUD's.
- 2026-12-06 Loading stays synchronous on the main thread (GPU uploads stay there) with Python's pump design as an
  engine feature: loading loops call LoadingPump.Pulse() and the one long CPU-only step (SharpGLTF's ReadGLB) goes
  through LoadingPump.Run, which runs it on a worker while the main thread keeps drawing. Not a fully async load:
  that would need the asset/actor/physics setup made thread-safe, for a 2.7 s load. The game instance owns the
  screen, as in Unreal: GameInstance.OpenLevel shows ShowLoadingScreen(...) (RatGameInstance: the running rat).
- 2026-12-06 The main menu is a level (levels/mainmenu.ratlevel) with its own game mode (MainMenuGameMode: no pawn,
  the view on a MenuStage actor holding the camera and the preview rat; MainMenuHUD builds the menu and the lobby
  room), not a special scene outside the world as in Python. Going between it and a match is the engine's
  GameInstance.Travel (Unreal's travel: deferred to the start of the next frame, so a menu button can start a match
  without pulling its own world out from under itself). The game starts in the menu; RAT_PLAY (or RAT_LEVEL /
  RAT_MODE) goes straight into a match for scripted runs.
- 2026-12-06 Online services sit behind the engine's OnlineSession (Unreal's online subsystem): hosting, finding,
  joining and leaving lobbies, lobby settings, members, start. The base class is "offline" (the menu shows
  singleplayer and a Reconnect); FakeOnlineSession (RAT_FAKE_ONLINE=1, and the tests) pretends to be Steam with four
  listed lobbies and a friend who joins what you host. Phase 7 adds a Steam OnlineSession; the menus don't change.
- 2026-12-06 Lobbies only match the same game version: the C# port is 0.2.0 (its own protocol, so not the Python
  game's numbers). The wardrobe's hat and fur colour live in the settings file (hat, fur_color), as Python's did,
  and reach other players through the replicated RatPlayerState (SetLook).
- 2026-12-06 Controller menu navigation lives in the engine's UI (GamepadNavigator, owned by UIManager), imitating
  gamepad_nav.py's rules (nearest control in the pressed direction, straight ahead preferred 2.5:1, covered controls
  skipped, sliders step 5%, dropdown rows, colour wheel on the left stick, held directions repeat 0.35 s then
  0.09 s) but moving the UI's own pointer instead of warping the hidden OS cursor. It is on while the first local
  player's controller has UI-only input (GameInstance.SyncUINavigation): the pause menu, the main menu, chat; then
  A, B and the D-pad are the menus' and never reach the game (B resuming from pause must not also be a game
  press), while the sticks are only watched. B is a widget-tree "back" (Widget.OnBack, top-most first: a card, then
  the menu), like CommonUI's back handler, instead of Python's hard-coded "close the dropdown, then unpause". A
  frame marks the selection while the controller is in use; moving the mouse brings the cursor back. Rows scrolled
  out of a list are reachable (the list scrolls to them), which Python's skipped.
- 2026-12-06 Load-in primes what a first switch or first death would load (app.py's prime_weapon/prime_effects),
  split the Unreal way: the game loads (the controller, on possessing its rat, has it load every carried weapon's
  viewmodel and world model hidden; /give loads the new one at once; Gibs pools one body's chunks and reads the gore
  sounds), and the engine compiles: PSO precaching. Every MeshRenderer added to a RenderWorld is queued and the
  renderer creates the pipelines it can be drawn with (shadow depth, lit with/without linear depth, viewmodel, glow),
  plus the frame's fixed passes and each render feature's own (IRenderFeature.Precache: particle blends and
  textures, every BeamStyle made), under the loading screen (GameInstance.OpenLevel) and before each frame for
  anything added since. It works from the formats alone, so it runs even before the first frame. Python instead
  drew a hidden frame of everything; precaching needs no camera or visibility tricks. After a level's precache
  GpuDevice logs any pipeline compiled in play ("not precached"): a stutter precaching missed.
- 2026-12-06 The physics warms up once per process under the first game world's loading screen
  (PhysicsScene.WarmUp: a throwaway scene with the same callbacks drops continuous and discrete convex hulls onto
  each static shape kind and each other, and steps). The level's statics never step on their own, so the first
  death's gibs were the simulation's first step ever and the runtime compiled Bepu's generic pipeline (shape pairs,
  continuous sweeps, solver) in that frame: 146 ms. Gibs.Prime also does one real burst out of sight and clears it,
  as gibs.py's prime did, so the spawn path's own code is ready. A first death now costs ~3 ms.
- 2026-12-06 Stutters are diagnosed in place, on request only: RAT_HITCH_MS=ms sets GameViewport.HitchMs, which logs
  any frame over it split into events / tick / UI / render, with the world's slow steps (Core/SlowSteps: any subsystem
  tick group, tick function or the timers over 5 ms, by name), and has GpuDevice log pipelines compiled in play. Off by
  default (HitchMs 0): then nothing is timed or logged per frame (the user notices hitches; always-on timing costs
  every frame). Only the once-per-load "precached N pipelines" and "physics warmed up" lines are unconditional.

- 2026-12-07 Replication is Unreal-shaped but small (Rat.Engine/Net): one NetDriver per world over an INetTransport
  (Steam messages, the LAN TCP one, or loopback). Actors with Replicates get a guid on the host; each client gets an
  Open (class, name, transform; level actors matched by name instead), then State. [Replicated] properties and a
  custom state (NetSerializeState: references, lists) are compared as bytes against what was last sent, 30 times a
  second, and only changes go out, reliably; all of a batch's opens come before its states so references resolve.
  Codecs got a binary NetWrite/NetRead (JSON text as the fallback). RPCs are typed static fields
  (Rpc<TActor, args...>) identified by an FNV hash of "Class.Name" - no generator work, AOT-safe. Movement is its own
  unreliable stream (IReplicatedMovement on CharacterMovementComponent): the driver of a pawn (a client's own, the
  host's for its players and bots) sends it, everyone else interpolates 0.1 s behind by arrival time
  (remote_player.py's scheme) and replays jump/footstep counters. Clients join by sending version + name until
  welcomed; the host opens everything for them first, then logs them in through GameMode.LoginRemote/PostLogin, so
  the HUD (ClientSetHUD is now a client RPC) and pawn arrive like a local player's. 10 s of silence ends a
  connection; Leave/Goodbye end it at once.
- 2026-12-07 A LAN transport (TCP, RAT_NET=host / RAT_NET=join[:addr]) lets two copies of the game play on one
  machine without Steam or a second account: the way the netcode is developed and checked. Steam stays the only
  transport in shipped builds' menus.
- 2026-12-07 Shots online: the shooter's machine traces and shows everything at once (tracers, impacts, predicted
  hitmarkers and damage numbers, never damage); a client's shot goes to the host as a claim (origin, aim, each
  pellet's end/surface/victim/headshot). The host checks it (weapon out and owner alive, fire rate >= half the
  interval, origin within 3 m of the eyes, each pellet within range + 0.5 m and not through WorldStatic, victim a
  living rat within 2.5 m of the end), recomputes damage from its own data, applies it, and multicasts the shot to
  everyone else. No lag compensation (the Python game had none); the tolerances absorb the 0.1 s interpolation.
- 2026-12-07 Clients have no GameMode: GameState.GameModeClass replicates and clients read settings (scoreboard
  columns, respawn delay) from its class defaults, as Unreal does. Deaths, kills and chat are multicasts from the
  host (the rat's IsDead also travels in its state, for late joiners); damage reaches the victim as a client RPC
  carrying the source point the host worked out (clients don't have other players' controllers).
- 2026-12-07 Steam lives in the engine (Rat.Online.SteamOnlineSession, Rat.Net.SteamTransport); the game only
  passes SteamOptions (app 5436290, "Rat King", its version, the admin). The C# port's lobbies share the Python
  game's app and GameIdentity and tell themselves apart by version: C# is 0.2.x, Python stays 0.1.x (its builds
  only raise the last number), so each lists the other's lobbies greyed out and neither can join the other's.
  steam_api64.dll / libsteam_api.dylib must be the ones from the Steamworks.NET release matching the package
  (2024.8.0 = SDK 1.60, Valve-signed, file version 08.97.99.70): the Rust binding's older DLL (from the Python game)
  exported every call but lacked newer interface versions (UGC 020, Video 007, Timeline 001), so SteamAPI init
  failed with "Failed to initialize CSteamAPIContext". Upgrading Steamworks.NET means upgrading these with it.
- 2026-12-07 GPU backends: one HLSL source per shader, compiled offline to SPIR-V (Vulkan), DXIL (D3D12; DXC 1.9
  signs it, no dxil.dll needed) and MSL source (Metal; spirv-cross --msl-decoration-binding, then storage buffers
  renumbered to follow the uniform buffers as SDL's Metal layout wants, every index checked). Rules this brings:
  vertex inputs use the semantic TEXCOORD{location} (SDL's D3D12 input layout); the lit shader's draw-table index
  comes from an instance-rate stream of 0, 1, 2... read at the draw's first instance, not SV_InstanceID (0-based on
  D3D12); a pipeline's vertex streams sit in gap-free slots (SDL's D3D12 backend reads every slot below the highest
  bound one: a gap crashed it). The device is made before the window, which gets SDL_WINDOW_VULKAN only for Vulkan.
  Default on Windows: D3D12, then Vulkan, as decided on 2026-12-06; changed back the same day to Vulkan, then
  D3D12, after an unexplained D3D12 crash in a real session (Phase 9 item); the user had it switched back to D3D12
  with logging of the bad draw instead. The bench: 1920x1080 MSAA 4 from a
  fixed view, Vulkan 1168-1205 fps, D3D12 1151-1196 fps (same draws); Vulkan compiles pipelines faster (about 280
  vs 480 ms per level), D3D12 is on every Windows 10/11 machine. Players switch with the -vulkan / -d3d12 launch
  options (Steam can't set environment variables on Windows).
- 2026-12-07 NativeAOT: BepuPhysics (Activator.CreateInstance on its solver type processors) and Steamworks.NET are
  TrimmerRootAssembly; Steamworks.NET's callbacks need their structs named for marshalling
  (SteamOnlineSession.KeepCallbackMarshalling: add one with every new Callback/CallResult); Packsize.Test runs at
  Steam start. Steamworks.NET's package has no osx-arm64 build, so RatWar.csproj swaps in its osx-x64 one (plain
  managed code, Mac struct packing) for macOS builds. Always run the published exe, not only check its files: the
  first publish built cleanly and crashed on level load.
- 2026-12-07 Steam uploads go to the Playtest app (5436340) through a VDF template Build.ps1 fills in, so the repo
  names no machine's folders; going live stays a click on the Steamworks site. The C# build is never mirrored
  into C:\Steambuilds\Content (the Python game's live upload folder) while that game ships from it.
- 2026-12-07 Native crashes report themselves: Platform.NativeCrashLog (a vectored exception handler, Windows x64)
  logs an access violation in native code (module+offset, registers, the last draw) before .NET's own crash, and
  SDL's log goes to log.txt. Always on, unlike the opt-in timing logs: it costs nothing until a fault, and the
  per-draw breadcrumb is six field stores. Players' crash logs are then useful without a debugger or a rerun.
  The handler Windows calls is a machine-code stub, not C#: it passes on everything but an access violation inside
  SDL3.dll or the graphics stack (d3d12, dxgi, vulkan-1, the vendor driver), then jumps to C#. The first version
  entered C# for every exception and killed the runtime (0x80131506) on a managed fault during a real load.
- 2026-12-07 RatWar ships its own SDL3.dll on Windows: SDL at the commit ppy.SDL3-CS packages, plus patches for bugs
  upstream hasn't fixed (engine/native/sdl3/*.patch, built by build.ps1 with the VS Build Tools, RelWithDebInfo with
  its PDB kept); Directory.Build.targets swaps it in for the package's in every build and win-x64 publish. Chosen
  over switching Windows to Vulkan (the user wants D3D12) and over working around it in the renderer (keeping a
  frame's descriptor writes under SDL's 2048-sampler heap isn't possible at ~600 draws). On an SDL3-CS update:
  set build.ps1's commit to the new SDL and drop patches fixed upstream.
- 2026-12-07 Editor tools are engine-only: anything one game needs (RatWar's cheese cage, cheese pile) is that game's
  actor class, listed in Place actors under the game's name (user's call). Rooms inside a building come from its
  interior walls (closed areas detected per storey) rather than being placed as separate Room actors, so walls stay
  shared and moving one reshapes both rooms.
- 2026-12-07 Builders keep only their settings; their mesh and collision are rebuilt in OnConstruction (world space,
  static, lightmapped like imported geometry, through the StaticGeometryComponent that imported scenes use too), so a
  level saves numbers, never triangles. Openings are cut without CSG: the wall is sliced into vertical strips at
  every opening edge (and along curved tops) and each strip keeps its solid parts. One method covers bent walls,
  arches, round windows and rows of windows, and stays watertight.
- 2026-12-07 Builder materials are string references: empty = plain grey; `file.glb#Name` = a material from a model
  (textures and all), so the main map's materials can be reused as they are; `x.ratmat` = a small JSON material
  (optional "From" plus overrides, TileSize in metres). Builder UVs are in metres, divided by the TileSize
  (2 m for model materials).
- 2026-12-07 Rooms are found on the inside walls' centre lines, as a planar graph: lines are split where they cross
  or touch, loose ends are trimmed (a half wall makes no room), and the faces are walked. A room's floor is then
  inset to the wall faces. Inside-wall ends within max(wall thickness, 0.3 m) snap onto the outside wall's inner
  face or another inside wall; anything further stays a free-standing wall (the editor will snap while drawing).
  Room settings match a room by a seed point inside it, so they survive edits that move walls.
- 2026-12-07 Editor UI is Dear ImGui (ImGui.NET's docking build), drawn by our own GPU layer (imgui.hlsl), not the
  game's Canvas widgets: tools need dense panels, docking, tables and text fields, which ImGui has and our game UI
  doesn't; the game's menus stay on Canvas. The look comes from a theme plus hand-drawn raised buttons and line icons
  (no icon font). The 3D view renders into a texture sized to its panel; the gizmo, icons and selection boxes are a 2D
  overlay (always on top, like Unreal's), the grid is a depth-tested render feature so geometry hides it.
- 2026-12-07 Editor undo keeps each touched actor's level JSON before and after an edit and puts it back in place
  (LevelSerializer.ApplyJson: saved properties reset to defaults, then read; construction reruns), so other actors'
  references to it survive; deleted actors are spawned back with their ids. One mechanism covers every edit type, and
  it is the same format the level file uses, so anything that saves also undoes.
- 2026-12-07 The editor works out the game's assets folder from --game, RAT_GAME_CONTENT, the level's own "assets"
  folder, or the last one used (%LOCALAPPDATA%/RatEditor/game.txt); it loads the game's code by scanning its folder for
  assemblies built on the engine and running their module initializers. No RatWar type is named in Rat.Editor.
- 2026-12-07 The editor rebakes lighting by itself a second after edits stop (Build > Bake automatically, on by
  default): the test level bakes in 0.1 s, the main map in about 0.6 s, so a short pause after an edit beats looking at
  unbaked lighting. It runs at the monitor's refresh rate rather than uncapped.
- 2026-12-07 Second batch of build tools. Sloped roofs only over rectangles for now (a building with any other
  footprint keeps its flat roof and parapet, with a warning); general hip roofs need a straight skeleton, left until
  the main map needs one. Brush is additive only; subtracting needs CSG, also left until needed (openings, tunnels and
  floor holes already cover the cuts the main map has). Ladders: the engine builds the mesh and asks the game for its
  climbing volume through a static hook (RatWar sets it to spawn its LadderVolume), so the tool stays engine-only.
  Terrain heights live in a .ratheight file next to the level (numbers in the level file would bloat it); noise
  gives quick ground without one. Builder materials from models are single-sided unless see-through (the main
  map's Source materials come marked double-sided). Offset lines drop any stretch that would run backwards on the
  inside of a tight bend (thick walls and wide tunnels on sharp curves no longer fold over themselves).
- 2026-12-07 Inside a building (editor): the building rebuilds itself cut away above the storey being edited
  (BuildingActor.CutawayStorey, a plain field, so it is never saved or undone) and the camera looks straight down in
  perspective; the plan (walls, rooms, handles) is a 2D overlay drawn at the cut height, where the walls' tops are,
  and the mouse is picked on that plane. No orthographic camera: the renderer's shadows, culling and SSR assume a
  perspective view, and a near-vertical one reads as a plan while keeping the walls' depth. Rooms stay found from the
  walls: the Room tool only adds walls (the parts of its rectangle not already walled), and a room's settings are
  saved (by a point inside it) only when one is edited. A dragged wall moves square to itself; its ends slide along
  whatever they rest on, and walls joined to it (corners and T's) stretch to follow, so rooms keep closed.
- 2026-12-07 Every room gets ceiling lights by default (transient point lights the building spawns, baked with
  static shadows so walls keep them in their room): an interior with no lights was black, and placing lights by hand
  in every room is busywork. Builder faces with no material show a blockout grid (1 m lines, faint 25 cm ones) so
  sizes read at a glance; a material that fails to load stays plain grey so it stands out.
- 2026-12-07 Scripted editor runs (RAT_EDITOR_FRAMES) use the default panel layout and never save it: a 1600x900 test
  window had squeezed the user's saved layout (the viewport shrank to a strip). View > Reset layout rebuilds it. The
  Details panel's + on a list now copies the last item deeply (IElementCodec.CloneElement): it used to add the same
  object twice, so editing a new interior wall changed the one before it too.
- 2026-12-07 Inside a building, wall textures start at each storey's floor (skirting boards painted into a texture,
  like plaster/offwllb, sit on every floor); outside faces run on unbroken so brick courses line up across storeys.
  Wall tops, ends and the insides of openings use the building's trim material.
- 2026-12-08 Build palette: tiles are dragged into the view (ImGui drag and drop; the dragged item is a static,
  the payload only marks the drag) and land on the first surface under the mouse, else the ground plane; builders
  are shifted so their shape (not their corner) is centred there. Room/Opening are tools rather than actors: on a
  building they go inside it with that tool. Volume from the mockup is left out (no engine volume class yet); Light
  is a point light. Icons are the mockup's SVG drawn by a small path reader (Gui/SvgIcon: lines, curves, arcs,
  circles, rounded boxes, dashes) rather than hand-coded shapes, so new ones can be pasted in. The default panel
  layout gives the left panel 20% (two tile columns at 1600 wide, three when wider).
- 2026-12-08 New buildings default to one storey and no bay windows (BayWindows, a new bool, rather than WindowWidth
  0, so turning windows on keeps the sizes). Levels saved before rely on the old defaults, so the one building in
  ratwar/assets/levels/tesmap.ratlevel got "Storeys": 2 and "BayWindows": true written in (backup in the scratchpad)
  and keeps its look.
- 2026-12-08 Room heights are a per-room floor offset plus separate ramp parts, not a height field: rooms already
  have settings, and ramps are what joins them. Floors stay at least 1 m under the ceiling; upper storeys can only
  sink into the floor's thickness (deeper would cut the room below). Ramps fill down to their lower end only and use
  the render triangles as collision (character step-up handles the steps). A ramp's end heights are its own
  numbers: raising a room carries ends that sat on the old height, so they stay joined.
- 2026-12-08 Full lighting bake on the CPU, not the GPU: a BVH (binned SAH) and Parallel.For gather over lightmap
  texels (cosine-weighted Hammersley rays, 96 per texel, fewer on big levels to stay under ~400M rays, every other
  texel past 4M texels), albedo per piece from its material (texture averaged, kept under 0.9), the sky from the same
  SH/sky-ground term the shader uses, a 5x5 same-surface smooth per bounce, texels mostly seeing backfaces left dark.
  No GPU ray tracing in SDL GPU, and the CPU path is simple, testable and a few seconds on building-sized levels.
  Characters and other unbaked things still get the even sky ambient (no light probes yet). Game worlds still bake
  the preview when a level loads (until baked lighting is saved with the level).
- 2026-12-08 No roof is RoofShape.None (the Roof list is where people look) rather than a separate switch; a Roof
  actor set to None builds nothing. Height handles are screen up/down drags (following the vertical line when the
  view is tilted), snapped to 5 cm, rather than a 3D gizmo: the inside view is mostly top-down.
- 2026-12-08 Split levels are rooms divided by open walls, each with a floor offset, an optional plane slope and an
  optional ceiling height, rather than a free height field or sculpted floor: rooms already carry settings, the
  plan already finds them, and every step, slope and bulkhead face comes from comparing a room with its base (the
  storey's floor or ceiling) along its own outline, so no room needs to know its neighbours. The faces that end up
  hidden (under a higher neighbour's floor, inside walls) are left in; they cost a few lightmap texels. Slope is
  edited by edge (lift one edge, the opposite side stays) since that's how a ramp between two levels is thought of.
- 2026-12-08 Heights belong to zones, not rooms: rooms come from walls and carry identity (name, materials,
  lights); zones come from borders inside a room and carry only heights. That removes the open-walls-as-rooms
  workaround (six rooms and labels for one slope in ramptest). Zones are found with the same RoomFinder as rooms,
  on the room outline plus border lines (cut ends extended 2 cm so edge-to-edge cuts always close), and matched to
  settings by seed point like rooms. Rather than making seeds robust, every edit that divides space copies the
  parent zone's settings onto the new pieces (same plane for slopes), so a cut never drops heights. Open walls stay
  for genuinely separate rooms without a wall. Steps are a flag on a sloping zone, cut along the slope into strips,
  not a separate stairs object. RoomInfo's height fields (a day old) were dropped rather than migrated in code;
  ramptest and the terrace demo were converted by hand. Box select picks in screen space (works tilted).
- 2026-12-08 A pit's sloping sides are a Taper flag on the ring zone, not a new object: the ring's hole vertices
  take the inner zone's height, and the ring is built as corner-matched quads (falling back to triangulation), so
  any inset depth or shape works and the inner zone stays an ordinary zone (flat, sloped or stepped). Tapered zones
  are never stepped. Zone edge faces are decided per edge piece by sampling 1 cm outside: a neighbour zone means
  only the higher side builds the face, no neighbour means the face runs to the storey floor; that replaced the
  old per-zone skirts, which doubled faces between zones. Moving several handles is points as parts (corners, wall
  ends, border points) sharing the Many drag; Delete ignores points and only deletes corners picked on their own,
  so a box over the building's side can't delete its corners by accident.
- 2026-12-08 The cutaway is a view, not a build: a building is always built (and baked) whole, its mesh sorted
  into pieces by storey (faces built whole, then split per triangle by height at each storey's ceiling line;
  floors, ceilings and ramps placed in their storey's piece directly), and the editor hides the pieces above the
  storey. That way moving the camera between "from above" and "in the room" costs nothing and never throws away a
  bake (a rebuild resets lighting). Hidden pieces still cast shadows and are still baked, so the plan view shows
  the lighting the game will have. The outside walls get a cap at each storey's cut, shown only then; it's sealed
  inside the wall when baked, so it reads dark, like the filled walls of an architect's plan. "From above" is the
  camera over the storey's ceiling line; orthographic only when also looking straight down (pitch -88 or
  steeper), so tilted views keep perspective. Generated room lights above the cut now stay (they're baked).
- 2026-12-08 A ceiling is a plane like a floor (CeilingHeight at the seed + CeilingSlope), not a "follows the floor"
  flag: the user asked to set floor and ceiling edges separately, and a parallel corridor is just the same drag on
  both. Kept a metre over the floor at each point (over the highest point for flat ceilings, as before) and never
  above the storey's ceiling, so a corridor can't climb more than the storey's free height (a stair between
  storeys is still the Stairs tool's job). Divided zones inherit the ceiling plane like the floor's.
- 2026-12-08 Rooms between storeys are zones whose ceiling goes past their storey, not a new object or a per-room
  storey count: dragging the ceiling handle up is the whole interface, and floors, slopes and tapers all keep
  working. The storeys above are derived each build (FoundZone.Below/Open from automatic borders), so there's
  nothing to keep in sync and undo just works. A derived zone over a room is a raised floor (the top of its
  ceiling plus the slab), its edges built as the roof's edge over that room plus the slab's edge seen from inside;
  an open one builds nothing and its neighbours build the slab edge round it. Ceilings above a storey's own are
  sorted into the cutaway piece of the storey they reach. (Walls: see the next-but-one entry; they now follow.)
- 2026-12-08 New inside walls take the building's WallThickness (0.4 m by default) instead of a separate 0.15 m editor
  default; the New walls thickness box overrides it until "Match building" (asked for: walls didn't match).
- 2026-12-08 Inside walls follow a room rising into the storeys above (asked for: raising a ceiling left the walls
  at the storey). Only walls "up to the ceiling" (Height 0) follow; one with its own height keeps it. A wall goes up
  to the highest rising ceiling on either side plus the slab, so its top is flush with the floor over that room
  (or to the roof's underside), following a sloping ceiling (WallSpec.TopAt, bends found by sampling); it stops at
  the floor of a wall drawn along the same line on a storey above, so drawing both doesn't double up. Still one
  wall object on its own storey: nothing to keep in sync. Edge faces lying on a wall's face (the slab edge round an
  open room, the over-room slab edge, a sunken floor's edge against the outside wall on an upper storey) are now
  cut where the wall stands, but only those facing out of the wall: one facing into it stays for doors/windows.
  Known, not fixed: a sloped roof's edge lies on the outside walls' outer face at the eaves (found by the new
  overlap check; separate from rooms).
- 2026-12-08 The cutaway follows the bar's views, not just the camera's height (asked for: roofs back as soon as the
  camera leaves the view from above). Plan = over the storey looking straight down (pitch -88 or steeper; panning
  and zooming stay in it); Tilted = the T view, kept until the camera turns (0.5 deg) or drops below the cut line.
  Anything else is free: neither button lit, nothing hidden, perspective. Looking straight down from over the
  storey again is the plan view without pressing anything.
- 2026-12-08 A room drawn outside a building grows the building (asked for: a second room drawn outside came out
  as loose walls, gaps at the corners, no roof). The footprint takes the rectangle in (spliced into the straight
  outside wall it sits against; sides within a wall's thickness of an outside wall's line snap onto it), and that
  stretch of the old outside wall becomes an inside wall on every storey, so the rooms stay apart until it's
  deleted or ticked Open. Outside doors/windows keep their places (remapped along the new outline; ones in that
  stretch move into the new inside wall). Refused with a message when it sticks out through the wall or doesn't
  sit against a straight stretch, rather than building junk. Inside walls meeting end to end at an L: the first
  carries on through the corner, the second (at right angles) stops against its face, so there's no notch and no
  face over another; T junctions, crossings and straight runs are left as they were.
- 2026-12-08 A room can rise through a flat roof (asked for: a one-storey room's ceiling couldn't go up). Its ceiling
  goes up to 10 m over the roof's underside (CeilingTop; floors still stop under the roof, RoofUnderside); the roof
  is split like a storey over it (roof zones from the same RisingBorders/MarkRising) and steps up to sit on that
  ceiling plus the slab, the outside walls rise round it, inside walls along it rise with it (as with storeys), and
  elsewhere a wall closes the step off, standing on the lower roof. A sloped roof sits on the top storey, so it
  keeps the limit (a message says to set Roof to Flat); an open top has no roof to raise.
- 2026-12-08 Height handles sit on what they set (asked for): a zone's ceiling handle at its ceiling and floor
  handle at its floor (still in the column by its label, with a faint line to the spot they set), edge pairs on the
  floor and ceiling edge, ramp ends at their heights. Looking straight down they'd meet, so a pair is kept a handle
  apart, which is the old plan layout.
- 2026-12-08 A doorway goes straight through its wall (asked for: doors came out slanted). A point on a wall face
  across from u on a straight piece is square across from the path, not the same fraction along; the piece's ends
  stay the mitred corners, and only curves (smoothed points) keep the fraction, where the faces fan out with the
  normals. It showed near outside corners, where one face is a wall's thickness longer than the path.
- 2026-12-08 New doors take a width set for them (asked for). The Door tool shows it under "New doors"; until it's
  set, doors keep their usual widths (0.9 m inside, 1.1 m in the outside wall), and once set every new door, inside
  or out, takes it ("Usual" goes back). Windows keep their own. Width only: heights weren't asked for.
- 2026-12-08 A solid room drawn against an open wall shuts itself off (asked for: "can't make rooms isolated"). The
  Room tool used to leave any side that already had a wall alone, open ones included, so a room drawn against the
  open divider stayed open to the next. Now, with new walls solid, an open wall along its sides is made solid along
  the room (split where it runs on, doors kept in their piece); with new walls open it's left as it is. The wall
  tool's hint says when new walls are open (the Solid/Open choice stays put between draws, and only the room tool
  said so before).
- 2026-12-08 The editor opens the level last opened or saved (asked for), remembered in
  %LOCALAPPDATA%/RatEditor/last-level.txt beside layout.ini and game.txt. A level on the command line wins; if the
  remembered one is gone it's a new level as before. Scripted runs (RAT_EDITOR_FRAMES) neither read nor write it.
- 2026-12-08 Seen at an angle (tilted or free view) the plan is drawn and picked on the storey's floor, not at the
  cut under the ceiling (asked for: "can't make rooms separate"; the log showed every room refused as "outside the
  building"). The mouse ray met the cut plane 3.25 m up, short of the floor the user aimed at, so rooms landed
  towards the camera, near walls outside the building, where the add-a-room-on check turned them away. Looking
  straight down (orthographic) it's still the cut, on top of the walls; the cutaway itself stays at the cut
  (CutHeight). The floor used is the storey's own level, so a raised zone is still off by its rise.
- 2026-12-08 (replaces the same day's "a room drawn clear of the building is a building of its own", which the user
  turned down: "make it part of the same building, I want to make 2 rooms and connect them eventually") A building
  is blocks: the footprint (storeys 0 to FootprintTop; FootprintStoreys, 0 = all) and BuildingParts, each its own
  outline, first storey, storey count and outside openings (Position along its outline, Bottom from the ground).
  Each block is built like the old whole building (outside walls, inside walls on its storeys whose middle is in
  it, rooms, rising rooms, roof); a block something stands on keeps its roof but round the walls standing on it
  (faces from RoomFinder over its inner face and their outer faces), can't have rooms rising through it, and loses
  its parapet under those walls. Nothing is copied up a storey unless asked (asked for: ground-floor-only rooms, and
  a new storey not copying the rooms beneath). In the editor, on any storey: a room clear of the building is a part
  on that storey only (upstairs it must be over the storey below); one against a block joins this storey's outline,
  on this storey only: the blocks it touches are cut down to this storey first (what's above and below stays, as
  parts), their outlines joined with the room's (straight edges running back over each other cancel; bends kept),
  inside walls where they met, doors and windows moved over (into those walls where they were on them). So two rooms
  apart join up when a room is drawn between them. A new storey (the panel's Add storey, or raising Storeys in the
  details) starts empty; Copy up raises the blocks reaching the top, with its inside walls, doors and windows. Blocks
  on one storey that touch are always joined by the editor, so the engine never has to join them. Parapet now
  defaults to 0: the roof sits on the walls; a parapet is the option (asked for: "ceilings on top of the walls").
- 2026-12-08 Rooms are dragged whole (asked for). A drag on a room moves it (Shift+drag box-selects, as a plain drag
  did before). What moves: a room that fills its block (the only room on each of its storeys) moves the whole block,
  all its storeys, with the inside walls, zone and room settings, borders, holes and ramps in it; its edges snap onto
  other blocks' edge lines within a wall's thickness, and on letting go it joins any it's against on this storey
  (as drawing does) or, put over one, goes back with a message. A room standing free inside another moves its own
  walls and what's in it. A room sharing walls, or against the outside walls of a block with other rooms, doesn't
  move alone (a message says to drag its walls or corners): moving it would tear the rooms round it.
- 2026-12-08 Walls are drawn on the grid and rooms share walls (asked for: "wall points are never grid aligned",
  "can rooms share walls", "a lot of wall clipping"). Drawing snapped to the outside walls' inner face, half a wall
  off the grid, and anywhere along a line it snapped to; and walls drawn on the grid near an outside wall stood
  inside it. Now: the outside walls' snap line is their middle line (on the grid with the outline; an inside wall
  ending there is still built to the face, by the engine's end snapping), a point snapped onto a line slides to the
  grid along it, a room's side within a wall's thickness of a wall's line goes onto it (one wall, not two), and a
  wall drawn along one that's there only adds what's missing (nothing inside an outside wall). In the engine: where
  two blocks' outside walls lie on the same line on storeys both stand on, the later one leaves a full-height gap
  (on through a corner where the other wall carries on), so one wall stands between their rooms, its face there in
  the room's material; and an inside wall drawn along an outside wall isn't built (it would stand inside it), its
  doors and windows cut in the outside wall instead. Found from the user's saved level: a part against the
  footprint unjoined (two walls on one line) and a leftover inside wall on the outside wall's line.
- 2026-12-08 Rooms can be deleted (asked for; the user's log showed tries refused). Delete on picked rooms (or the
  room's Delete button) takes each, on its storey, with what's in it (zone and room settings, borders, holes, ramps,
  inside walls in it, and the stretches of inside wall along it: the rest of a longer wall stays). By the room: one
  filling its block takes that block (cut down to this storey first); one against the outside walls with rooms beside
  it cuts this storey's outline back round it (its outline on the walls' middle lines, taken away by the same
  edge-cancelling join run backwards), outside doors and windows in the walls that went going too; one standing
  free inside another (a hole in it) takes its walls, its floor joining that room's. Refused with why: the whole
  ground floor of the footprint (delete the building), a room with rooms all round it (delete a wall to merge it),
  or one whose going would split the outline or leave it touching at a corner.
- 2026-12-08 Doorways have a floor, and walls drawn twice are one wall (asked for: "doors making holes in the
  ground", "the door between room 3 and 4 isn't appearing"). Floors stop at the wall faces, so under a door there
  was a gap the wall's thickness wide: every hole in a wall now gets its bottom face (a threshold for a door, as
  windows had a sill). In the user's level two inside walls lay on the same line, one with the door and one without
  (a join had added a divider where one already stood): a solid wall lying wholly on an earlier one on its storey
  isn't built, its doors and windows cut in that one; and joining now adds dividers only where there's no wall
  already, putting the doors into whichever wall stands there. Walls overlapping only partly are still both built.
- 2026-12-08 Rooms walled off outside the building become part of it, and each room can be open to the sky (asked
  for: Room 2, drawn with walls after deleting it, had no roof; "a button to add or remove roof per room"). An area
  closed off by inside walls outside every block on a storey is taken in as if drawn with the room tool (a part, or
  joined on, its walls now outside walls): when a run of walls ends, after walls are dragged, and on going in (which
  fixes older levels, one undo step). RoomInfo.Roof (default on, shown only on the top storey of the room's block):
  off, the room has no ceiling and the flat roof has a hole over it (roof faces from RoomFinder round it, as round
  blocks standing on it), its edge closed down to the wall tops except against outside walls; not under a sloped
  roof, an open top, rooms rising through the roof, or a block standing on it there. Also: an inside wall's end is
  no longer held by a wall lying along it right there (a copy drawn over it): that had left the user's Room 3/4 wall
  short of the new divider, merging the rooms.
- 2026-12-08 Middle-drag pans the plan (asked for: panning in the view from above; the user then turned down
  right-drag for it: "make it middle mouse / 3 finger scroll on laptop"). The right button looks and flies as
  everywhere; the middle button (what a three-finger drag gives on many touchpads) pans, and looking down at a
  building's plan (straight down or tilted) that pan slides the camera across the ground, keeping its height and
  direction, so the plan and tilted views stay.
- 2026-12-08 Three frames in flight, not SDL's default two (asked for: "the framerate in the editor is pretty low",
  "it should just run better", no upscaling). Measured (RAT_EDITOR_PROFILE) at the user's real size (3200x1877 on a
  200%-scaled 3200x2000 165 Hz laptop screen, RTX 4060 drawing, the Intel GPU driving the screen): 110-117 fps
  uncapped whatever was drawn (an empty level the same; MSAA, shadows, bloom and SSR each made no difference), with
  the CPU's own work about 1 ms, the NVIDIA GPU at 29% and a low clock, and ~7 ms a frame waiting in
  SDL_WaitAndAcquireGPUSwapchainTexture. Not the lighting bakes either (0 ms a frame; they run once after edits).
  With three frames allowed in flight: 160 fps uncapped, and the full 165 with the usual cap. Applies to the game
  too (same GpuDevice); one more frame queued is a little more latency when the GPU is the limit.
- 2026-12-08 RAT_EDITOR_PROFILE=1 (uncapped) or =capped logs the editor's frame rate and per-part CPU times every
  2 s (and the renderer's breakdown); off by default.
- 2026-12-08 Pan and zoom buttons at the viewport's top right, dragged like Blender's (asked for: a pan control for
  laptops with no middle button). Two round buttons: drag the arrows to pan (as middle-drag: across the ground when
  looking down at a building's plan, so that view stays), drag the magnifier up to zoom in, down to zoom out (by a
  share of the distance to the pivot, so it works close and far, and in the plan view). While the mouse is on one,
  or one is held, the view underneath doesn't take the mouse. Pan and zoom only (no orbit ball): that's what was
  asked for, and Alt+left orbits.
- 2026-12-08 Shift+G puts whatever's picked on the grid (asked for: "a shortcut to snap anything selected to the
  grid"; G alone still shows/hides the grid; also Edit > Snap to grid). At the grid's size even with grid snapping
  off. In the level: picked actors' positions (all three axes). Inside a building, one undo step: walls by both ends,
  wall ends, outline corners, border points, ramps by their points; floor holes, zone borders and whole rooms (as a
  room drag moves them) shifted so their first corner lands on it, keeping their shape; doors and windows slid along
  their wall so their middle is on a grid line across it.
- 2026-12-08 Scripted editor runs (RAT_EDITOR_FRAMES) log to log_scripted.txt, so UI checks don't overwrite the log of
  the last real session (they had been, which is how the user's log got lost between checks).
- 2026-12-08 (Superseded the same day by the Delete menu below: the user meant empty space, not a merge.) A room with rooms all round it is deleted by merging it into the room next door it shares the most wall
  with (asked for: Room 4 of demo.ratlevel couldn't be deleted). A building's outline can't have holes, so it can't
  just vanish; the choices were merging into one neighbour, leaving it an open void (walls kept, no floor/ceiling/roof:
  a new per-room flag) or merging into all of them. One neighbour is the smallest change and what the old refusal
  already told the user to do by hand. Only the wall stretches between the two go, cut right at the junctions (the
  rest of a longer wall stays, still meeting the walls across it); its contents and settings go as before, the
  neighbour keeps its name and settings. Same fallback where cutting a room against the outside walls out would split
  the outline (that was refused too). Still refused: a room sharing no wall with another (not reachable in practice).
- 2026-12-08 Doors and windows go on the level's grid, and can be drawn (asked for: "make sure doors align with the
  grid. Also allow them to be drawn on"). Placing and dragging had snapped the middle to whole grid steps from the
  wall's start, so on a wall starting off the grid they never lined up; now the middle goes onto a grid line across
  the wall, the rule Shift+G already used (InteriorEditor.OnGridAlong, shared by all three), whole steps from the
  stretch's start only on a slanting wall. Read "drawn" as drawn like walls: press on a wall and drag along it, and
  the door or window spans that, both ends on the grid (one past the end comes back a step), kept to the straight
  stretch it was started on (an outside wall's side, in from the corners by half the wall); let go where it was
  pressed (under 0.3 m) and it's a click, at the usual width. A drawn width doesn't change the remembered new-door
  width. Doors already in levels aren't moved (Shift+G puts them on).
- 2026-12-08 Delete on rooms asks how, in a menu at the mouse (asked for: "what I meant by deleting room 4 is to make
  that area into blank space while keeping the walls. Maybe when pressing delete have a context popup to delete or
  merge a room"). Make it empty space (RoomInfo.Empty, so it's undoable and has a switch in Details); Merge into each
  room next door it shares wall with, most shared first, with the length; Remove it from the building (the old
  deletion: its part, a free-standing room's walls, or the outline cut round it), greyed out with why where it can't
  go. An empty room keeps its walls and is still a room (picked, labelled "empty space", turned back): no lights, no
  floor on the ground storey, and on the top storey under a flat roof open to the sky (the Roof-off path: no ceiling,
  the roof's edge closed round it). On an upper storey its floor stays: it's the ceiling of what's under it, and a
  floor hole is the tool for a drop (cutting the ceiling below to an arbitrary outline isn't worth the risk).
  Several rooms picked: empty or remove them all; merging is one room at a time.
- 2026-12-08 A tapering ceiling up to a raised one rises through the roof with it (asked for, from a screenshot of the
  demo's coffer: "ceiling taper looks weird when the middle section goes up"). What rises went by CeilingAt, the
  flat ceiling plane, which for a taper is its outer edge's height: the roof stayed flat over the ring and cut the
  slope off at its height, and the raised middle's roof side hung down as a skirt. Now CeilingSurfaceAt (the height
  on the taper's faces, exact on the quads TaperFaces builds) decides what rises, how high the floor or roof over it
  is, and how tall inside walls go; the roof or floor over a tapering ceiling is built from the same quads
  (OverRising), so it can't cut into it; a raised roof's side is only built where it stands above the roof next door.
- 2026-12-08 Built geometry's lightmap charts sit on the texel grid, and Build Lighting runs alongside the editor
  (asked for: "the UVs should never go between texels... auto raise it until it does", "dont freeze when we ctrl b
  build lights, add a progress bar at the bottom and let the camera still move around"). A building's chart is laid
  out along its own main edge direction (edge length bucketed by angle mod 90), its corners' coordinates clustered
  into lines, and every line snapped to a whole texel, strictly past the one before, so no texel is split between two
  surfaces. Where lines are closer than a texel the chart's own density is raised (up to LightmapSettings.MaxAlignRaise,
  4x, and what fits a page) rather than the whole level's: one thin trim shouldn't quadruple every wall. Past that the
  lines are pushed a texel apart; a chart that would fold over or not fit keeps the free layout. Only built geometry
  (BuilderActor, StaticGeometryComponent.GridAlignedLightmaps) asks for it: imported meshes have curved and organic
  charts the grid would distort. The full build is a RenderScene.LightingJob stepped between frames (8 ms a frame):
  charts and bounced light on worker threads, the GPU's share a light at a time (each waits for the GPU, so the budget
  holds), the new meshes made up front but only swapped in at the end, so what's lit stays lit until it's done. A
  change to static pieces, baked lights or the sun drops it (a version count; the preview catches up), Cancel in the
  status line stops it. The preview and game load stay synchronous over the same steps (BuildLighting).

## Session log
- (newest last)
- 2026-12-04: Renderer (static sun map + mover cascades, opaque/sky/SSR/transparent/bloom/viewmodel/resolve), EquirectSky
  (hemisphere + SH ambient), Level (AddStatic with per-material overrides, cell-split merging, colliders, lights,
  spawns/ladders/actors), Maps/MainMap, temporary free-fly viewer (Program.cs). mainmap loads in ~1.3s, 450-590 fps
  Release on RTX 4060 @1600x900. Fixed: sky triangle at depth 0.5 overdrew the world (now FarPlaneVertex at depth 1);
  bloom blits scene depth instead of redrawing occluders; material/bone bind caching.
  Known: no lightmaps yet (realtime 16 nearest point lights per cell piece); viewer is `dotnet run/viewer/RatWar.dll`.
- 2026-12-04 (later): GPU profiler (RAT_PROFILE=1: per-pass GPU/CPU ms). Front-to-back opaque sort. Lightmaps:
  Lighting/LightmapAtlas (welded planar charts, longest-edge rotation, shelf packing into shared 4096-wide pages,
  per-material LightmapScale, last page trimmed) + Lighting/LightmapBaker (UV-space raster, sun via 8192 shadow map,
  point lights via R32F cube distance maps, additive RGBA16F, dilation, split into R11G11B10F + R8 sun share).
  mainmap: 52.7k charts, 2 pages, 93 MB at 8 texels/m, bake 0.12-0.2 s (no disk cache needed yet).
  Street view: 2.0 ms -> 1.4 ms/frame. Remaining frame time is mostly Optimus present (~0.5-1 ms).
  TODO lighting: light probes for movers (Python light_probes.py), optional bounce/indirect, bake cache if maps grow.

### 2026-12-05 — architecture + object model
- ARCHITECTURE.md written: Unreal-style engine/game split (engine holds only genre-independent classes; weapons,
  inventory, ladders, damage subclasses live in Rat.Game), levels as data, builder actors, SDL3 GPU layering.
- Networking decided: listen server, client-authoritative movement, host-validated hit claims (ARCHITECTURE.md §11).
- Object model in `src/Rat.Engine/Objects`: generator emits `StaticClass`/`Class` per RatObject subclass, `StaticStruct`
  per [RatStruct], and a module initializer registering classes (short class names must be unique). Saving writes
  only values that differ from the class default object; unknown/bad values warn and are skipped. 18 tests green.

### 2026-12-05 — world/actor framework (build step 2)
- `Rat.Framework` (src/Rat.Engine/World, Components, GameFramework): Engine, GameInstance, LocalPlayer, World
  (spawn/deferred spawn/destroy, tick groups with prerequisites, TimerManager, KillZ, pause, time dilation,
  WorldSubsystems discovered from the class registry, PIE duplication), Level + LevelSerializer (.ratlevel: native
  component diffs, added components, actor references, tolerant loading), Actor (default/instance/construction
  components, OnConstruction rerun for builders), SceneComponent (eager transforms, sockets, attach rules, mobility),
  Primitive/Box/Sphere/Capsule/Camera components, Pawn/SpectatorPawn/FloatingPawnMovement, Controller/
  PlayerController/AIController, PlayerCameraManager + CameraModifier, GameMode/GameState/PlayerState/HUD,
  PlayerStart, WorldSettings, DamageType/DamageEvent/GameplayStatics.ApplyDamage.
- Object model: ClassRef<T> (TSubclassOf); quaternions also read as [pitch, yaw, roll] degrees.
- Old `Rat.World.Level` moved to `Rat.Legacy` (viewer only). Rat.Game is now a library; src/RatWar is the exe.
- 37 tests green; viewer still runs from the RatWar launcher.


### 2026-12-05/06 — SDL3 GPU renderer (build step 3)
- `Rat.Rhi` (src/Rat.Engine/Rhi): GpuDevice (Vulkan, claimed window, vsync modes, samplers, default textures,
  offscreen frames with a 2-fence ring, uniform pushes, pass helpers, shader + pipeline caches keyed by PipelineDesc,
  batched uploads through a 32 MB staging ring with mip generation, readback), GpuTexture/GpuBuffer/GpuShader.
- tools/Rat.ShaderCompiler: Assets/Shaders/shaders.json lists variants; DXC → SPIR-V, spirv-cross reflection,
  validates SDL's dense binding layout, writes bin/*.spv + index.json; incremental (`--force` rebuilds all).
- Renderer: reversed-Z, static sun map + mover cascades, MSAA resolved straight into the output, linear-depth MRT for
  SSR/bloom, bloom with scissored add, viewmodel pass. Per-frame draw table + light table (storage buffers indexed by
  instance id), meshes suballocated from a shared GeometryPool so draws rarely rebind buffers. Bone palettes are
  storage buffers. CPU-only FrameProfiler (SDL GPU has no timestamps). Lightmap baker rewritten as offscreen frames.
- GL removed (Silk.NET.OpenGL, Gfx.cs, Shaders.cs, GpuProfiler.cs).
- Parity: `bloom_on` view mean abs diff 0.62/255 vs the GL screenshot; baked lighting matches.
- Bench (RAT_BENCH=WxH, MSAA 4, RTX 4060 laptop): ~1200-1300 fps @1600x900, ~540-585 fps @3200x2000, both GPU-bound
  (GL: 1628 / 648). Numbers swing ~10% with machine load; an apparent 2x "regression" was background load.
  Material sort halved sampler binds but cost 25% GPU at 3200x2000, so opaque stays front-to-back.
- Known: SSR on the canal water looks grainy (dithered ray-march hits); not checked against GL.

### 2026-12-06 — levels as data (build step 4)
- Input (src/Rat.Engine/Input): PlayerInput per LocalPlayer (raw key/mouse/gamepad state, named axis/action
  mappings by key name, e.g. "W", "MouseX", "Gamepad_LeftY"), InputComponent bindings; PlayerController runs the
  pawn's + its own bindings each tick. SpectatorPawn binds Spectator* axes and adds default mappings if missing.
- RenderScene (src/Rat.Engine/Rendering): WorldSubsystem owning the RenderWorld; static pieces registered with CPU mesh
  data are lightmapped by BuildLighting (runs at BeginPlay when WorldSettings.BuildLightingOnLoad); bake swaps meshes
  in place (pieces split across pages get extra renderers). Not created without a GPU (tests).
- Environment components/actors: DirectionalLight (rotation = sun direction), PointLight, SkyLight (equirect sky +
  SH ambient), DistanceFog. WorldSettings gained ScreenSpaceReflections, BloomIntensity, LightmapTexelsPerMeter.
- ImportedSceneActor (src/Rat.Engine/Import): re-imports its glb on construction; ImportedMaterialOverride and
  ImportedBloom structs; one ImportedSceneComponent holds all render pieces (deviation from "a component per piece":
  667 pieces on mainmap); KHR lights and marker nodes become transient generated actors (PointLight, PlayerStart via
  MarkerRules; games add rules for ladders/actor_ markers). Colliders are kept for the physics scene.
- GameViewport (engine): event routing, tick, render from the camera manager, Benchmark, SaveScreenshot.
- Rat.Game: RatGameInstance/RatGameMode/RatPlayerController/RatCameraManager (45 degree FOV). RatWar launcher opens
  Levels/MainMap.ratlevel (RAT_LEVEL overrides). Legacy Level and Maps/MainMap removed.
- Parity: bloom_on view 0.62/255 mean diff vs GL (unchanged). Load + bake 1.7 s. 38 tests green.
- Next: physics (PhysicsScene on Bepu from ImportedSceneActor.Colliders), CharacterMovement, RatCharacter.

### 2026-12-06 — physics + character (build step 5)
- PhysicsScene (src/Rat.Engine/Physics): WorldSubsystem over a Bepu Simulation. Static meshes are made two-sided
  (Bepu triangles are one-sided; Bullet's weren't). Collision channels are bit masks (WorldStatic, WorldDynamic, Pawn,
  PlayerClip, TraceOnly; game bits from 16). LineTrace / LineOfSight / SweepBox; PhysicsHit carries owner + physical
  material. Fixed 120 Hz step with an accumulator (max 10 substeps); IPhysicsTickable gets substeps and an
  interpolation alpha, so actor positions are interpolated between substeps.
- CharacterMovementComponent: port of character_controller.py (CategorizePosition, TryMove, StepMove, friction /
  accelerate / air accelerate, crouch, footstep cadence, eye smoothing). Deviations: a 4 mm skin is kept from surfaces
  (Bepu sweeps starting in contact report no normal); ground and step probes sweep the full hull, with a downward ray
  fallback for edges of steep faces (instead of the narrow probe); categorize snaps onto ground it finds; Unstick
  nudges out of geometry. Character / RatCharacter (Python hull, speeds, 47 degree slope) with input bindings.
- Ladders (Rat.Game): LadderVolume actors (the import marker rule "ladder*"), LadderSubsystem, RatCharacterMovement
  with ladders.py's logic. Fix found by the tests: rising on a ladder does not snap to the ground below (Source's rule,
  CharacterMovementComponent.IsClimbing). A ladder must reach above its ledge to be grabbed from the top (as in the
  Python game).
- RatWar: walks as the rat by default; RAT_SPECTATOR flies; RAT_HOLD_KEYS=W,LShift holds keys for scripted checks.
  On mainmap the rat grounds at y 0.787, walks 4 m/s, sprints 8 m/s; 3 ladders spawn from markers.
- Tests: physics queries + channels, movement (fall/land, walk/stop, steps vs walls, jump height, crouch under a
  ceiling, slope limit, frame-rate independence), ladders (climb over the top, hang + jump off, climb down). 50 green.
  The test project now also references Rat.Game.
- Next: build step 6 (weapons, damage, game modes, HUD); needs dynamic bodies/hitboxes and audio along the way.

### 2026-12-06 — engine/game folder split
- Moved to `engine/` (Rat.Engine, generators, editor, tools, engine tests, native libs, `content/shaders`) and
  `ratwar/` (Rat.Game, RatWar launcher, Rat.Game.Tests, `assets/`, steam_appid.txt). Solution regenerated with
  engine/ratwar solution folders. Backup of the old tree: scratchpad `ratcsharp-before-reorg.tar` (temporary).
- Every asset file and folder renamed to lowercase. Vfs now has two content roots (game `assets/` then
  `engine/content/`, found by walking up from the exe; RAT_GAME_CONTENT overrides) and lowercases every lookup, so
  old "Assets/Models/..." spellings still resolve. The engine no longer names game files (window icon is passed in).
- Ladder tests moved to ratwar/tests/Rat.Game.Tests; engine tests no longer reference the game. 47 + 3 tests green.

### 2026-12-06 — health, damage, Deathmatch (build step 6, part 1)
- Engine: PhysicsScene.SweepSphere (box and sphere share one sweep), SpringArmComponent (camera_boom_arm.py: arm
  behind a pivot raised 0.3 m, pulled in by a 0.2 m probe against WorldStatic/WorldDynamic).
- Rat.Game: RatDamageType (DeathEffect gibs/dissolve, dissolve colour) with BulletDamage, ZapDamage, SmiteDamage,
  OutOfWorldDamage (CausedByWorld). RatCharacter: MaxHealth/Health, TakeDamage/Heal, HealthChanged/Died events,
  Die freezes the hull, ignores move input, sinks the view (app.py: 0.5 s smoothstep to 0.25 above the hull center)
  and turns on third person; FellOutOfWorld is a death credited to nobody. Dev keys from app.py: H hurt 10, J heal
  10, V third person.
- Rules (game_mode.py/deathmatch.py, Unreal-shaped): RatGameMode.Killed scores (death for the victim, kill for anyone
  else), raises RatGameState.KillOccurred (KillInfo: names, weapon, headshot = HitBone "head", damage type) and
  respawns after RespawnDelay 3 s; ChoosePlayerStart keeps the best third of starts by distance to the nearest other
  living player. Deviation: the Python mode never ended a round (is_match_over was not polled); here the round ends
  on the clock or kill limit, shows standings for PostMatchDuration 10 s, then restarts with scores cleared.
  DeathmatchGameMode is the RatGameInstance default and mainmap's mode.
- Damage is applied on the authority (GameplayStatics.ApplyDamage → TakeDamage), so host-validated hits slot in with
  networking; the Python victim applied its own damage.
- Tests: 6 game-mode tests (damage/death/respawn, kill credit + standings, falling out, kill limit + new round, round
  clock, spawn pick) + spring arm test. 48 engine + 9 game tests green.
- Next: weapons (base + USP), hit traces against the hull, then audio and HUD text.

### 2026-12-06 — weapon base + USP (build step 6, part 2)
- Weapons are data plus shared logic, so a new gun is mostly settings: RatWeapon (weapons_base.py) holds a Primary and
  optional AltFire WeaponFireMode (trigger Semi/Auto/Custom, fire interval, ammo per shot, spread cone, recoil, self
  knockback, animation state, sound) whose Projectiles list (WeaponProjectile: damage, headshot multiplier, pellets +
  pellet spread, range, damage type, tracer style, gib push) is fired together. Virtuals for unusual guns: Fire,
  TracePellet, ApplyHits, ShotsThisFrame, UpdateHandling, StartReload.
- ShotEvents (world subsystem) announces ShotFired / Hit / Equipped / ReloadStarted: tracers, sound, HUD and net code
  listen there instead of the weapon calling them.
- WeaponInventoryComponent (add once per class, select/step wrapping, equip/unequip), RecoilComponent on the player
  controller (target drains, applied offset chases it at kick speed), RatGameMode.DefaultLoadout gives the USP.
- Hitboxes: game channels Hitbox (bit 16) and Head (bit 17) with profiles RatHitbox/RatHead; body box feet-to-eyes, head
  box from player_model.py; ShapeComponents now make query bodies from their collision profile. A headshot is a body hit
  whose line also crosses that rat's head box; damage is summed per victim per shot; the dead's boxes turn off.
- Timings come from the viewmodel clips (GltfLoader.FindClip), ending where the motion ends (Python's
  effective_duration: the USP shoot clip is 3.83 s long but moves for 1.03 s); draw is divided by DrawSpeed.
- Vfs initialises itself on first use (tests/tools no longer read from a wrong root and silently get nothing);
  FindClip warns about a missing file.
- Input: mouse wheel as buttons, gamepad triggers as buttons past 0.35.
- Tests: 7 weapon tests (clip timings, body/head damage, kill credit + shots through the dead, auto reload, recoil,
  mouse through bindings, inventory). 48 engine + 16 game tests green.
- Next: modular tracers (engine beam renderer + game TracerStyle classes), then audio, HUD text, other weapons.

### 2026-12-06 — tracers (build step 6, part 3)
- Engine: IRenderFeature (RenderWorld.Features; RenderScene.Feature<T>() creates one per world): Prepare before the
  passes (uploads), Draw at RenderStage.AfterTransparent / BeforeViewmodels, renderer state restored after. Replaces
  the old AfterTransparent/BeforeViewmodels delegates.
- Engine: BeamRenderer, tracers.py's ribbon made genre-free: segments in a storage buffer read by SV_VertexID (no
  vertex buffers, so mesh binding caches stay valid), screen-constant width, near-plane trim, additive, depth test
  without writes, one draw per BeamStyle. IBeamSource owners are asked for their beams as each frame is drawn (so
  screenshots and paused worlds show them); Submit() for one-offs. A style is a fragment shader defining
  Shade(BeamPixel) on top of beam.hlsli; beam_solid.hlsl is the engine's plain one. Deviation: the Python ribbon's
  head end flipped its across-normal (its quad twisted); here both ends use the tail→head direction.
- Shader compiler: compiles every content root (engine/content/shaders, then each <game>/assets/shaders, which can
  include engine headers); one bin/{name}.json of SDL counts per stage instead of a shared index.json, so the game's
  bin folder never shadows the engine's. GpuDevice.Shader reads it through the Vfs.
- Rat.Game: TracerStyle (RatObject, settings on the CDO; timing in Segment(), look in its shader): StreakTracer
  (320 m/s, 9 m), FadingBeamTracer → LaserTracer (1.7 wide, 0.45 s) and LightningTracer (8 wide, 0.22 s), shaders in
  ratwar/assets/shaders (tracer.hlsli adds the distance brightness boost). WeaponProjectile.TracerStyle is a
  ClassRef. TracerSystem (world subsystem): one tracer per pellet from Shot.Muzzle (RatWeapon.MuzzleLocation: off
  the eye until guns have models), max 96, none under 0.5 m.
- Dev switches: RAT_HOLD_KEYS takes mouse buttons; RAT_TRACER_DEMO keeps a fan of all three styles in view.
- Tests: 4 tracer tests. 48 engine + 20 game tests green; screenshot checked (all three styles draw).

### 2026-12-06 — audio (build step 6, part 4)
- Engine Audio/: SoundWave (own RIFF reader: 8/16/24/32-bit PCM and float, mono/stereo, cached by path; every RatWar
  file is 8/16-bit PCM at 22.05/44.1/48 kHz), AudioMixer (software mixer, 64 voices), AudioDevice (SDL3 audio stream,
  48 kHz stereo float, 512-frame buffers, mixed on SDL's audio thread). sound_manager.py's behaviour, minus pygame's
  limits: pitch, the distance low-pass (two biquads, retuned live as the distance tier changes instead of a cached
  FFT copy per tier) and soft-clipped gain all happen while mixing, so nothing is pre-rendered. Falloffs Smooth
  (the point-light curve) and Inverse; left/right pan from the listener's right vector; gains ramp per buffer.
  Concurrency keys replace Python's channel/slot reuse; at the limit the oldest one-shot (keyed first) is stolen,
  never a loop.
- Unreal-shaped API: GameplayStatics.PlaySoundAtLocation / PlaySound2D / StopSound with SoundParams (volume, gain,
  pitch, loop, SoundAttenuation, Follow component, Concurrency) on AudioMixer.Current (null: silent; tests install
  one), AudioComponent + AmbientSound actor. The viewport moves the listener to the camera each frame.
- Rat.Game: CombatSounds (world subsystem on ShotEvents + KillOccurred): gunshot at the muzzle following the shooter,
  inverse + muffled, one voice per weapon; handling sounds (RatWeapon.HandlingSounds: state, frame at HandlingFps,
  sound; USP reload clip out/in/slide) on timers, dropped when put away (new ShotEvents.Unequipped); hitmarker (gain
  10, headshot pitch 1.45) once per shot and kill sound (gain 4) for the local player, 2D. RatCharacter plays the
  spawn sound at its feet. mainmap has an AmbientSound with the rooftop loop (2D, volume 0.2).
- RAT_NOAUDIO skips the device.
- Tests: 6 mixer tests (decode, flat/one-shot end, pan + inverse falloff, muffling, pitch/gain/loop, concurrency +
  stealing) and 2 game sound tests. 54 engine + 22 game tests green. Real launch: device opens, firing logs nothing.
- Not yet: footsteps and bullet impact sounds (footstep_materials.py / bullet_impact_sounds.py) with the impact
  effects; gib and smite sounds with their effects.


### 2026-12-06 — UI (Phase 6, part 1)
- Engine UI/: Font (StbTrueTypeSharp, shared glyph atlas), Canvas (immediate drawing in 1080-reference logical
  units: rects, frames, textures incl. rotated, lines, text with shadow/alignment, nested clips, deferred overlay
  draws, world-to-screen Project), Graphics/UIRenderer (one pass after the 3D frame, storage-buffer quads, a draw per
  texture/clip run), Widgets (Widget/Panel/Label/Image/Button, anchor/pivot/offset/size-fraction layout, vertical/
  horizontal stacking with fit-to-content), Controls (ProgressBar, Slider, Checkbox, ScrollBox, ColorWheel, TextInput
  with selection + clipboard, Dropdown with a popup), UIManager (hover/press/drag/release capture, wheel, focus, popup,
  cursor requests). GameInstance.UI; HUD.DrawHUD(Canvas); GameViewport draws HUD then widgets, ticks the UI, routes
  events to the UI first; EscapeQuits switch (RatWar turns it off). PlayerController.SetUIOnlyInput.
  Window.SetFrameRate(setting). PlayerInput handles events added by handlers in the same pass (crash fix: a menu
  opening from a key handler released keys mid-iteration).
- Rat.Game UI/: Theme, RatHUD (HUDClass of RatGameMode): health bar (red when low), round timer, WeaponHud (icon,
  name, ammo/RELOADING, slot strip), KillFeed (5 rows, 5 s + 0.6 s fade, headshot icon, our names in accent),
  DeathScreen (red fade, YOU DIED, countdown bar from the mode's RespawnDelay), Scoreboard (hold Tab, fixed stat
  columns, mode StatColumns/GetStat hooks), PauseMenu (Escape / Start: resume, settings, disconnect, quit) with
  SettingsPanel (Video/HUD/Controller tabs), and canvas overlays Crosshair (gap = spread cone), Hitmarker (code-made
  X texture, red + bigger on headshots), DamageIndicator (world-direction glow, yaw-tracked), DamageNumbers.
  RatCharacter.Damaged event (amount, damage, instigator). RatSettings (see Decisions). RatGameInstance.Disconnect
  quits until there is a main menu.
- Tests: 10 UI tests (layout, stacking, click capture, captured mouse, cursor owners, slider drag + step, text input
  editing/focus, dropdown, scroll box, text measuring) and 5 HUD tests (HUD in the layer and removed, damage numbers +
  kill feed + expiry, pause input mode, crosshair gap, settings file). 64 engine + 27 game tests green. Screenshots
  checked: HUD, scoreboard, pause menu.

### 2026-12-06 — animation (Phase 4)
- Engine: AnimTrack/AnimationController (see Decisions), AnimationClip.MotionEnd, GltfLoadOptions.SkinIndex/Nodes,
  Components/MeshComponents.cs (ModelAsset cache, ModelComponent with tint/specular/layer/spawn/dissolve,
  StaticMeshComponent, SkeletalMeshComponent with hats, clip merging, joint sockets), PlayerCameraManager.CameraUpdated,
  GpuDevice.PassSerial, dedicated geometry for skinned meshes.
- Game: RatWeapon model fields (WeaponModels.cs: viewmodel, sway, world model, player pose), Action/ActionCount,
  muzzle from the viewmodel bone or the world model's. RatViewModel (arms + gun per weapon, primed once, one-shots,
  sway, FOV), RatPlayerModel (locomotion/crouch blend spaces, jump, emotes, weapon hold pose + corrections, aim bend
  with head levelling, root offsets, spawn effect, world model in the hand, shadow-only in first person).
  RatCameraManager FOV 58.7. RunRatWar.cmd builds and runs the game. F12 saves a screenshot to screenshots (GameViewport).
- Tests: 5 AnimationController tests, 7 animation gameplay tests (draw/idle/shoot + muzzle, third person swap,
  walk/crouch/jump clips, hold pose + aim, emote cancel, other players, sway/FOV). 69 engine + 34 game green.
  Screenshots checked: first-person arms + USP, third-person rat in the pistol pose with gun and shadow.

### 2026-12-06 — the rest of the loadout (Phase 5)
- Skinned meshes apply their normal map at 0.35 strength (ModelAsset.SkinnedNormalScale); the full map made blotches.
- Weapons: GoudaGunWeapon (exploding laser shots, cut-out body and glass dome), PencilWeapon (bolt-action sniper,
  scope), CorroderWeapon (automatic, Zap damage, lightning tracer), FarmSweeperWeapon (9-pellet loads, two-barrel alt
  fire with launch and gib push). Default loadout is app.py's five. WeaponExplosion, ImpactSize, PelletSpread.
- Scope: WeaponScope.cs (UpdateScope, ScopeAmount, IsScoped, ScopeZoomModifier), viewmodel scope shift and hide,
  ScopeOverlay HUD, FOV-scaled look speed.
- Tests: LoadoutTests (files/clips/bones of every weapon, Gouda splash + self damage, Farm Sweeper alt fire + fallback
  + launch, Pencil scope/FOV/rack kick-out, Corroder auto fire). 69 engine + 39 game green. Screenshots checked: each
  weapon in first person, the scope overlay, the Gouda's glass, the rifle pose in third person.

### 2026-12-06 — particles (Phase 5)
- Engine Rat.Particles: PcfReader (DMX binary 2/5) → ParticleSystemDef; ParticleModules (the Python emitter,
  initializer, operator and collision tables, games add their own); ParticleEffect (parallel arrays, follow/anchors,
  children, compaction); ParticleLibrary (aliases, radius/lifetime scales, frame filter, .sheet.json/.sheet sheets,
  premultiplied images, soft fallback sprite, LockToControlPoint); ParticleWorld (spawn, surface spawn, group caps,
  beam spiral, 60 Hz steps, overlay follower sync); ParticleRenderer + particle.hlsl (sprites and trails, near fade,
  far-to-near sort of translucent batches, world batches repacked only when the simulation steps).
- Game: RatParticles (files, aliases, smoke scales, impact table, blood definitions with the pulsing spurt emitter),
  ShotEffects (muzzle flash per shot, impact + sound per pellet that hits the level, tracer spirals), weapon data
  (Gouda yellow raygun flash/impact/spiral, Corroder blue flash). RatWar: RAT_FIRE=seconds / RAT_PITCH=deg.
- Tests: ParticleTests (files parse, materials resolve, impact emits/stays above the floor/finishes, impact cap, a USP
  shot's flash + impact, the Gouda's spiral and yellow blast, impact sounds by surface). 69 engine + 46 game green.
  Screenshots checked: USP flash + concrete impact smoke/debris, Gouda flash ring + spiral + blast.

### 2026-12-06 — gibs (Phase 5)
- Engine physics: CollisionChannels.Debris; PhysicsShape (convex hulls, CreateConvexHull/RemoveShape);
  AddDynamic with DynamicBodySettings (bounce, friction, linear/angular/rolling damping, CCD); body velocity/pose
  get/set; mutual channel filtering in the narrow phase; explicit restitution; convex friction fix; per-body
  damping in the integrator. GltfLoader's root cache made thread-safe (the game thread and the asset loader's
  thread raced on it: an intermittent test failure).
- Engine components: ModelComponent.Nodes (any model, not just skeletal), TintMaterials (tint only those materials),
  MaterialSpecular (per-material specular override).
- Game: RatEvents (Died), GibActor + Gibs (gibs.py: six chunks thrown with the body's momentum and the shot's push,
  bounce, bleed from each chunk, shrink away after 6 s, pool of actors, cap 25 live, gore sound, blood burst and
  cloud; RatSettings.Gibs off = only blood); RatCharacter.DeathVelocity, the body hidden on a gib death.
  RatWar: RAT_GIBS=seconds bursts a body ahead of the view.
- Tests: PhysicsTests (debris falls/bounces/settles, mask filtering, sliding stops per friction, rolling
  resistance), GibTests (burst/push/bleed/land/settle/shrink, pooling + cap, zapped bodies stay whole).
  74 engine + 49 game green, 10 game runs in a row. Screenshot checked: chunks, blood trails and spray on a roof.

### 2026-12-06 — Zap dissolve + smite (Phase 5)
- Game: RatParticles.Dissolve (dissolve_spark/glow/arc) and RatParticles.Lightning (smite flash, bolt, bolt_sky,
  crackle) built in code from dissolve_sparks.py / lightning.py; Dissolves subsystem (1.2 s blacken + dither,
  0.4 m/s rise, sparks every 0.025 s from 4 points, arcs on Source's 0.4 -> 0.03 s ramp from 3 points, hide);
  RatPlayerModel.Lift; no kill sound for a smite.
- Engine: GameViewport.RequestScreenshot(path). RatWar: RAT_SHOT_AT=s1,s2.. (shots at game times, then quit),
  RAT_DIE=zap|smite|bullet (killed 1.5 s in).
- Tests: DissolveTests (blacken/rise/crackle/gone, smite bolt reaches the feet, a destroyed body ends it).
  74 engine + 52 game green. Screenshots checked: dissolving body in its glow, the smite strike and crackle.

### 2026-12-06 — Cheese War, chat commands, test dummy (Phase 5 done)
- Engine: ModelComponent.MorphWeight + MeshCollision/PhysicalMaterial (static triangle body following the
  component); GameInstance.GameModeOverride.
- Game: CheeseWar.cs (CheeseWarPlayerState, CheeseWarGameState, CheeseWarGameMode: 500 cheese, 3/s, spawn facing
  the nearest pile, cheese scoreboard column; CheesePile actor + "actor_cheesepile" marker rule);
  ChatCommands (adddummy, give, kill, smite); TestDummyController; RatGameMode: the dummy scores nothing and
  respawns at its spot; RatPlayerState.ResetScore virtual. RatWar: RAT_MODE=cheesewar, RAT_CMDS=/a;/b (one a
  second from 1 s).
- Tests: CheeseWarTests (facing, draining 3/s into your cheese and the morph, empty pile, shots hit the wedge and
  walking the proxy, other modes drop piles), ChatCommandTests (registry/completions, dummy placement/death/no
  score/respawn/replacement, kill + smite on you/dummy/others, give). GibTests seeded. 74 engine + 60 game green.
  Screenshots checked: the pile in its cage at the map centre, the dummy materialising in front, gibbed, smitten.

### 2026-12-06 — chatbox (Phase 6)
- Game: UI/ChatBox.cs (ChatInput: Tab/Up/Down/swallow; ChatBox: open/close, 8-line log fading after 8 s over 1 s,
  command suggestions card, Tab cycling with a single match moving on to its argument, history with the draft
  restored); RatGameState.ChatReceived/ChatLine; RatPlayerController.Say + Chat (Return/KpEnter) and ChatCommand
  (Slash/KpDivide) bindings; RatHUD.Chat/OpenChat. RAT_CMDS now types each line into the chat box ("..." at the end
  leaves it open, typed).
- Engine: Panel.FitContent counts a child's cross-axis offset (indented help lines overflowed the card).
- Tests: ChatTests (Enter/say/fade/input handed back, Escape vs pause, slash suggestions + Tab + command reply,
  history). Match.Run ticks the UI like the viewport; Match.Key/Text route events like it. 74 engine + 64 game
  green. Screenshots checked: log lines, the /k card, the full command list with the log lifted above it.

### 2026-12-06 — emote wheel (Phase 6)
- Engine: Controller.IgnoreMoveInput/IgnoreLookInput work (they were declared only); PlayerInput.GetValue(key).
- Game: UI/EmoteWheel.cs (5 slots a page clockwise from the top, dead zone, hover push, one eased open/close
  progress, mouse-wheel pages, code-made ring texture, dimmed backdrop); RatHUD.OpenEmoteWheel/ReleaseEmoteWheel
  (closed by pausing, chat, death; hides the crosshair); RatCharacter.CanEmote/TryEmote (still on the ground) with
  the view back to first person when RatPlayerModel.EmoteEnded fires; EmoteWheel mappings (B, Gamepad_DpadDown).
  RatWar: RAT_WHEEL=slot.
- Tests: EmoteWheelTests (slot angles + pages, hold B/stick/let go plays from behind and walking ends it, nothing
  picked or moving plays nothing, pause/chat/death put it away). 74 engine + 68 game green.
  Screenshots checked: the ring with the five emotes and Griddy highlighted; the rat dancing, seen from behind.

### 2026-12-06 — name tags (Phase 6)
- Game: UI/NameTags.cs, drawn on the canvas by RatHUD (Python kept a widget per player; projecting at draw time
  needs none): everyone but the viewer's pawn, alive, in front, within 40 m and in sight (a WorldStatic|WorldDynamic
  trace from the camera to 1.85 m above the feet); the dummy wears "Test Dummy". Which tags show is decided in
  Tick, so tests see it without drawing.
- Tests: NameTagTests (ahead / behind a wall / behind you / far / dead; the dummy). 74 engine + 70 game green.
  Screenshot checked: the dummy's tag over its head. (Git Bash rewrites a lone "/adddummy" env value into a path:
  MSYS_NO_PATHCONV=1 for RAT_CMDS runs.)

### 2026-12-06 — loading screen (Phase 6)
- Engine: Core/LoadingPump (Pulse, Run on a worker with exceptions unwrapped); World/LoadingScreen (text + sprite
  sheet cropped to its content box, clock-driven frames, redraws at most 30/s, logs frames drawn) with
  LoadingSprite; GameViewport.DrawLoadingFrame (polls the window, a close quits after the load; optional offscreen
  target); UIRenderer.Render(clear:); GameInstance.OpenLevel(path, netMode, configure) behind
  ShowLoadingScreen. Pulses in GltfLoader's node loops, ImportedSceneActor's pieces/markers, the lightmap atlas.
- Game: RatGameInstance.LoadingRat (textures/icons/loadingsheet.png 4x5, 18 frames at 18 fps) and "Loading...".
  RatWar now makes the viewport first and opens the map through OpenLevel; RAT_LOADING_SHOT=path.
- Tests: LoadingPumpTests. 76 engine + 70 game green. Main map: ~41 loading frames over 2.7 s, load time
  unchanged (2.69 s before). Screenshot checked: "Loading..." centred, the rat in the corner.

### 2026-12-06 — main menu, lobby room, gamepad navigation (Phase 6 done)
- Engine: GameInstance.Travel/TravelDestination, OpenLevel behind the loading screen; Online/OnlineSession (+
  LobbyInfo/LobbyMember/LobbySettings); sky.hlsl's flat mode now Python's mapping (the menu panorama was zoomed in);
  UI/GamepadNavigator + UIManager pointer refactor (PointerDown/Up shared by mouse and controller, Back,
  NavigationEnabled, ApplyCursor, the selection frame); Widget.Navigable/OnBack; ScrollBox.ScrollIntoView; Checkbox
  border (an empty box was invisible on dark cards). Fix: the viewport's loop captured the mouse at start even when
  the UI had freed it (the menu had no cursor).
- Game: Menu/MatchCatalog (maps, modes from the RatGameMode classes), MainMenuMode (game mode, controller, MenuStage,
  MenuPreviewRat, MainMenuHUD), UI/MainMenu (sidebar, profile/Reconnect, HOST/JOIN/START SINGLEPLAYER, wardrobe, fur
  colour and settings cards, searchable lobby list with password prompt), UI/LobbyRoom (host controls / read-only
  view, players, START when enough have joined), Menu/FakeOnlineSession, RatGameInstance StartMatch/Disconnect/
  OpenMenu, RatSettings Hat/FurColor/Reset. OnBack on the pause menu (settings card, then resume), main menu
  (password, list, card) and chat. RAT_MENU steps (incl. pad_up/down/left/right/a/b; scripted runs use a scratch
  settings file and ignore the real mouse), RAT_FAKE_ONLINE.
- Tests: MainMenuTests (offline, wardrobe, singleplayer + disconnect, hosting, joining; match levels need a GPU, so
  starts are checked at the travel request), GamepadNavigationTests (7), the controller pause menu in HudTests; test
  runs use a scratch settings file (module initializer). 83 engine + 76 game green.
  Screenshots checked: colour and settings cards, join list, lobby room, the selection frame, the hat list. A hosted
  START loads the main map (log; ~90-100 fps windowed).
- Fix: the fur colour tinted hats too (they share the body's material, so they picked up its tint mask). Hats now
  go through ModelComponent.AddRenderer(tinted: false), as Python drew them untinted. Screenshot checked: the
  cowboy hat is the same over natural and custom fur.

### 2026-12-06 — priming at load-in (viewmodels, gibs, pipelines)
- Game: RatCharacter.PrimeLoadout (on possession, local) / OnWeaponAdded (WeaponInventoryComponent.WeaponAdded);
  RatViewModel.PrimeWeapon/IsPrimed; RatPlayerModel.PrimeWorldModel (world models made hidden on demand); Gibs.Prime
  (pool of one body, gore sounds; PooledCount); TracerSystem makes every tracer style's beam at begin play.
  RAT_SWITCH=seconds (cycle weapons).
- Engine: Renderer.PrecachePipelines (Depth/LitPipeline shared with drawing), RenderWorld.PendingPrecache,
  IRenderFeature.Precache (+PipelinePrecacheContext), ParticleRenderer/BeamRenderer precache, BeamStyle.All,
  ParticleLibrary.AllMaterials (replacing the unused Prime), GpuDevice.PipelineCount/ReportNewPipelines,
  GameViewport.PrecachePipelines called from GameInstance.OpenLevel.
- Tests: PrimingTests (loadout primed, /give primes, a body of gibs pooled). 83 engine + 79 game green.
  Checked (RAT_PLAY + RAT_SWITCH 1.2 + RAT_FIRE 0.7 + RAT_GIBS 2.5, 9 s, all five weapons): 33 pipelines precached
  in 277 ms under the loading screen, none compiled in play (before: ~26, from the first frame on: shadows, lit
  variants, sky, bloom, particles, each tracer at its first shot).

### 2026-12-06 — the first-death stutter
- Measured (dummy /kill, RAT_PLAY): first death 143-160 ms of tick, later deaths ~0; the slow step was
  PhysicsScene.StartPhysics 146 ms (Die itself 12 ms). Fix: PhysicsScene.WarmUp (~190 ms under the loading screen),
  Gibs.Prime's hidden real burst (+ particles cleared). After: Die ~3 ms on the first death, no frame over 14 ms
  around a first death by /kill, bullet or zap.
- Engine: Core/SlowSteps; World/TickManager record slow steps; GameViewport hitch log + HitchMs; RAT_HITCH_MS.
- Tests: PrimingTests (+ warm-up harmless and repeatable, the priming burst leaves no effects). 83 engine + 80 game.
- Seen, not fixed: an 11 ms physics step when a second body's gibs land among the first's (hull-hull contacts); an
  11 ms first spawn of the test dummy (a remote player joining will cost the same: Phase 7).

### 2026-12-06 Diagnostics opt-in; UI tests serialized
- The hitch log, per-step timing (SlowSteps.Enabled) and the not-precached pipeline log are off unless RAT_HITCH_MS is
  set; with it off, Run takes no timestamps and World/TickManager skip their Stopwatch calls.
- Flaky engine tests (UITests/GamepadNavigationTests, 1 run in ~3): both lay out text through the static
  GlyphAtlas.Shared from parallel test classes. The game's UI is single-threaded, so the tests share a "UI" collection
  rather than the atlas taking a lock. 8/8 clean runs after.

### 2026-12-07 — networking (Phase 7: engine replication + the game over it)
- Engine (Rat.Engine/Net): NetBuffer, transports (loopback, LAN TCP), Rpc<...>, NetDriver, replicated character
  movement; GameState.GameModeClass/GameModeDefaults; OnlineSession.CreateTransport; GameInstance net hooks.
- Game: RatCharacter (authority-only health/death, MulticastDied + NetDeath, ClientDamaged with the source point,
  emotes, SelectWeapon + ServerSelectWeapon, weapons and IsDead in net state), WeaponInventoryComponent.Replace,
  RatWeapon.Net.cs (claims, validation, remote shots and reloads), RatGameState (MulticastKill/MulticastChat),
  RatPlayerState.SetLook via the host, RatPlayerController (ServerSay, RunCommand + reply), ChatCommands.IsAdmin,
  join/leave lines, HUD and CombatSounds follow a late GameState, RatGameInstance (lobby START plays online,
  network errors back to the menu with the reason), RAT_NET / RAT_NAME launch switches.
- Tests: 6 engine NetTests, 9 NetGameTests (host + client RatGameInstances over loopback). 89 engine + 89 game green.
- LAN run (host + join on 127.0.0.1): joined, the host's quit sent the client to the menu with "the host left the
  game". Open: the client's view drew far less than the host's (see the Phase 7 item).

### 2026-12-07 — Steam and footsteps (Phase 7)
- Engine: Online/LobbyData (keys, salted password hash = Python's, ForNewLobby/Read/VersionMismatch),
  Online/SteamOnlineSession (InitEx with SteamAppId, lobbies via CallResults, cached lobby reads refreshed on
  LobbyDataUpdate/LobbyChatUpdate or every second, callbacks pumped at <= 60 Hz, avatars, Shutdown),
  Net/SteamTransport (networking messages, channel 0, reliable = reliable|auto-restart, unreliable = no Nagle,
  sessions accepted from lobby members only); OnlineSession.Shutdown; GameInstance.Shutdown closes the transport and
  logs out; Rat.Engine.csproj copies steam_api64.dll / libsteam_api.dylib.
- Game: RatGameInstance.Steam options; Program uses Steam unless RAT_FAKE_ONLINE / RAT_NOSTEAM / RAT_NET / RAT_BENCH;
  FootstepSounds played from every rat's movement.
- Tests: 92 engine + 91 game green. Nothing run against Steam itself yet (the game wasn't to be started).

### 2026-12-07 — shipping (Phase 9)
- Rat.Packer done; Build.ps1 (pack, publish, checks, mirror, steamcmd upload with a filled-in VDF; -Preview,
  -SteamMacContent); GPU preference exports linked from native/gpu_preference.c; publish fixes (IlcInstructionSet
  x86-64-v3, VS Installer on PATH for vswhere, trimmer roots, Steam callback marshalling).
- D3D12 + Metal: shader compiler emits .dxil/.msl; vertex semantics renamed TEXCOORD{n}; DrawId vertex stream;
  gap-free vertex slots; GpuDevice.CreateDevice / RequestedDriver; Window makes a Vulkan window only for Vulkan.
- macOS workflow and Steamworks.NET mac swap (checked with an osx-arm64 build here; the workflow itself not run).
- Checks: 92 engine + 91 game tests; screenshots D3D12 = Vulkan (map, skinned dummy, viewmodel, HUD); bench equal;
  published exe: packed assets, D3D12 default, -vulkan, Steam login + lobby list (CallResult) after the marshalling
  fix, LAN host + client (joined in 0.95 s, join/leave lines).
- Later: the user's own run (menu → Steam host → START, Cheese War) crashed in a D3D12 lit draw; not reproduced, so
  Vulkan is the Windows default again (-d3d12 to test). RAT_MENU's "start" step now waits (up to 10 s) for the
  lobby to be startable: the fake friend joins 2 s after hosting, so it used to be refused and needed a click.
- D3D12 is the default again (user's call), with a guard: every indexed draw checks its buffers and every vertex
  slot SDL will read; a bad one is logged ("draw skipped") and the draw skipped. Mesh's bound-buffer cache now holds
  GpuBuffer objects, so a released buffer's null handle can't pass as "already bound" (it could before, which would
  leave slot 0 empty on D3D12). Bench unchanged (1143-1181 fps).
- The user's sessions still crash a few seconds into play (offline or online). My earlier repro runs were too short
  (RAT_VIEWER_FRAMES=900 ends 1.5 s after loading at ~600 fps); 30-40 s runs still don't crash. Added: SDL log
  output routed into log.txt (GPU category from WARN; each message at most 3 times: D3D12 here warns on every
  unaligned texture upload, and reports no UnrestrictedBufferTextureCopyPitchSupported); NativeCrashLog, a vectored
  exception handler that writes a native access violation's details and the last draw to the log before .NET's
  crash (checked by forcing an AV inside SDL3.dll); scissors clamped to their targets.
- The crash report from the user's next session named it: SDL's D3D12 descriptor heap overflow (see Phase 9). Fixed
  in a patched SDL3.dll built from source here (engine/native/sdl3); the patch logs once per run when it moves to new
  heaps mid-frame (it does in ordinary play). The first NativeCrashLog entered C# for every exception and killed
  the runtime on a managed fault; it now goes through a machine-code filter (SDL and the graphics stack only).
- Gibs sometimes missing on death: the world's KillZ check destroyed pooled gib chunks (the spares are parked at
  y = -10000, and a live chunk can fall off the map), and the pool kept reusing the dead actors, whose meshes no
  longer followed them (drawn under the map). GibActor ignores KillZ now; Gibs retires a live chunk below KillZ and
  never reuses a destroyed actor. Test: GibTests.PooledGibsSurviveTheKillZAndStillShow; 10 dummy deaths in a row
  all burst on screen (before: deaths 1, 4 and 8 showed only blood).
- Editor design (Phase 8): drew the editor and its build tools on a design canvas for feedback
  (https://claude.ai/artifact/4gGenUJewxm5MLyTiTpRdL), including a plan of mainmap.glb coloured by the tool that
  would build each piece. User feedback applied (no game-specific tools; depth instead of flat panels; rooms inside
  buildings) and the design approved; summary under Phase 8.
- Builders (Phase 8 step 1): Rat.Building in the engine. PathPoint/FlatPath/PathMath (bent edges as arcs, mitred
  offsets), Triangulator (ear clipping with holes), MeshBuilder (faces by facing, UVs in metres, sections per
  material, custom collision), BuilderMaterials, WallGeometry, RoomFinder; actors WallActor, FloorSlabActor,
  BuildingActor, StairsActor. StaticGeometryComponent moved out of ImportedSceneActor and shared.
  GltfLoader.LoadMaterial/MaterialNames.
- Tests: BuilderTests (15): arcs, wall box, opening areas per shape, collision through a door and after a move,
  ring wall, slab holes, room finding (split, T, half wall, crossing, free-standing room as a hole), rooms per
  storey with per-room materials, facade windows skipping doors and junctions, floors and stairwell, rooms on a
  bent footprint, storey-relative wall textures, stair ramp, save/load round trip. 107 engine + 92 game green.
- In game: a test level (house with a bent front, 3 storeys, rooms, kitchen tiles, stairwell; curved garden wall
  with an arch; stairs to a platform; a ring wall with round windows) using mainmap.glb materials. Checked from
  outside, in the kitchen, upstairs and around the ring. A dark stripe 0.5 m up the first-floor walls was the
  plaster texture's own skirting board, landing at 4 m because wall textures started at the ground; fixed by the
  storey-relative wall textures above.
- Editor shell (Phase 8 step 2): Rat.Editor (EditorApp, ViewportPanel, Gizmo, EditorCamera, GridFeature, DetailsPanel,
  Panels: Outliner/Place/Content, UndoStack, EditorContext, Gui/: ImGuiLayer, ImGuiRenderer, EditorTheme, Widgets);
  shaders imgui.hlsl and editor_grid.hlsl; engine: LevelSerializer.ActorToJson/SpawnFromJson/ApplyJson, LoadInto
  returns the actors, codec interfaces for editors (IStructCodec, IElementCodec, IClassRefCodec, IObjectRefCodec).
  Checked from screenshots (RAT_EDITOR_SHOT): the test level with the cottage selected (move and rotate gizmos), a new
  level with the scale gizmo. Fixed on the way: the grid shader multiplied its matrix the wrong way round; Vfs's
  default search found engine/src/Rat.Engine/Assets (source code) as "the game's assets" from the editor's folder.
  Tests: 129 engine + 92 game + 8 editor green.
- Build tools, second batch (Phase 8 step 1 done): BrushActor, RoofActor + RoofGeometry (and BuildingActor.Roof),
  TunnelActor, RailingActor, LadderActor (+ RatWar's LadderVolume.ForLadderActor), AlongPathActor, StairsActor
  shapes, FloorSlabActor kerb/stripe, TerrainActor + TerrainHeights, WaterActor. Shared: Shapes (box, beam,
  cylinder, ellipsoid, profile sweep), MeshBuilder.Local (placement) / Piece (separately drawn pieces) / AddMesh
  (model meshes keep their UVs), BuilderActor helper actors (SpawnGenerated, AfterBuild), PathMath.Sample /
  SampleWithLeft, WallSpec.Offset, .ratmat water/shine keys.
- Tests: BuilderToolTests (22 cases incl. a hand-written .glb for Along path). 129 engine + 92 game green.
- In game: the test level gained a gable-roofed cottage, a hip-roofed gazebo on brush pillars, an archway, a bent
  round underpass, chain-link railing and a ladder on the platform, L and spiral stairs, a loading dock with a hazard
  stripe, a kerbed planter with a bent edge, noise hills with a pond, and a row of models along a curve. Checked from
  above and close up. Found and fixed: bent model pieces flipped normals on the inside of curves (the sideways
  direction jumped at path joints; now blended), and a wide tunnel on a tight bend folded over itself (offset folds).
- Inside a building (Phase 8 step 3, first part): Rat.Editor InteriorEditor (state and edits: enter/leave/storey,
  hit testing, rooms as rectangles of missing walls, doors/windows inside and out, floor holes, corners, delete) and
  InteriorView (camera, snapping, tools, drags, the plan overlay, the bar over the viewport); Place panel shows the
  inside tools, Details the picked part, Outliner the storeys and rooms. Engine: BuildingActor.CutawayStorey, room
  ceiling lights (AfterBuild), RoomInfo.Lights, BuildingActor.RoomMiddle; builder_grid.png default material;
  IElementCodec.CloneElement. Editor scripting for checks: RAT_EDITOR_INSIDE=building[,storey],
  RAT_EDITOR_INSIDE_TOOL, RAT_EDITOR_INSIDE_PICK=x,z, RAT_EDITOR_SCRIPT (clicks/drags on the plan, keys, tools).
  Checked from screenshots: the test house's ground and first floors (rooms, doors, stairwell hole), a picked room
  and wall; a scripted run that draws a wall across a building, walls off a corner room, puts a door in the wall and
  drags the wall 1 m (door and joined ends followed); a corner dragged out and the back wall bent; Esc back out.
  Fixed on the way: the plan was framed under the bar (clicks near the top hit the bar), the default building was
  black inside. Tests: InteriorTests (10). 129 engine + 92 game + 18 editor green.
- Build palette and room heights (Phase 8 step 3, second part): Place panel tabs and the Build tile grid with drag and
  drop into the viewport (Placing.cs: PlaceItem, Drop, Spawn; ViewportPanel drop target with a ring-and-pin marker
  and what will happen), Gui/SvgIcon.cs with the mockup's icons. BuildingActor: Storeys 1 and BayWindows off by
  default, RoomInfo.FloorHeight with edge step faces, FloorRamp/Ramps (slope or steps), FloorLift. Inside: Ramp tool,
  [ ] raise/lower, ramp select/move/end drag/delete, plan drawing, Details rows. Scripting: "tile:Name>fx,fy" drags
  a Build tile to a point of the view, "cam:x,y,z,yaw,pitch". Fixed on the way: Esc during a corner or bend drag left
  its undo step open. Checked from screenshots: the palette, a Building dragged in (one storey, no windows, centred
  on the drop), a raised room with a ramp up to it and the step at its doorway. Tests: BuilderTests (one-storey
  default; raised/sunk floors, ramp, steps, doorway step, clamp), PlacingTests (4). 131 engine + 92 game + 22 editor
  green.
- Heights, no roof, full lighting: RoofShape.None (open buildings), InteriorWall.Height + BuildingActor.WallHeight /
  ClampFloorHeight; InteriorView up/down handles (room floor, wall top, ramp ends), tilt (T, bar button);
  InteriorEditor.SetRoomFloor. Lighting: LightmapSettings.Bounces/RaysPerTexel/Full, BakeItem.Data, RayScene,
  LightmapGi, MeshRenderer.LightmapIncludesSky (draw flag w, lit.hlsl skips ambient), RenderScene.FullLighting;
  editor Build lighting = full (button, menu, Ctrl+B), auto-bake = preview; scripting steps "bake"/"preview".
  Checked from screenshots: preview vs full inside and outside a building (bounce off the ground onto walls, the
  wall foot darker), the tilted inside view with a raised room's handle and a ramp through the door. Full bake of
  the default building: 68k texels x 96 rays x 3 bounces in 1.3 s. Tests: open roof + low wall, ray scene.
  133 engine + 92 game + 22 editor green.
- Open walls, sloped floors, ceiling heights: InteriorWall.Open (no geometry, no inset, no junction breaks; Door tool
  skips them; drawn dashed), RoomInfo.FloorSlope/CeilingHeight, BuildingActor.FloorHeightAt/FloorRange/CeilingAt,
  MeshBuilder.HorizontalPolygon with a height function, Skirt generalised (height functions, split where a sloping
  edge crosses its base, ceiling facing). InteriorEditor: OpenWalls, EdgeFrame, SetEdgeHeight, SetRoomCeiling,
  SetRoomShape (carries ramp ends), FloorAt follows slopes. InteriorView: Lift.Ceiling/Edge handles (label column,
  edge handles slid clear), stacked labels, O key; Panels Solid/Open toggle. Checked from screenshots: a 16 m
  terrace like the user's reference (level, full-width slope, landing a step up, ceilings stepping down) inside
  after a full bake, and the tilted plan with the slope room picked. Tests: open walls with slope, step, bulkhead,
  ceiling clamp and lights; edge drag slope/level, ceiling set/clear/undo. 134 engine + 92 game + 23 editor green.
- Zones and multi-pick: ZoneBorder/FloorZone, FoundZone (FoundRoom.Zones), BuildingActor.ZoneAt/FloorSurfaceAt/
  StepsOf (StepPlan)/BuildSteps/ClipHalf/LineSpans/SplitAtSteps/FindZones; Skirt flatEdges for treads. Editor:
  InteriorTool Cut/Inset/Zone, PartKind.Border, Selection list (Selected = last), IsSelected/Same/AddToSelection,
  ZoneOf/ZonePoint, CutLines/LoopCut, InsetLoop/Inset, AddZoneBox, ZoneSnapshot/InheritZones (also after walls and
  rooms), SetSteps, multi DeleteSelected, Positions/MoveSelected; Edit(after:, inherit:). View: marquee, Many drag,
  zone washes and tags, dashed borders, cut/inset previews, C/I/Z and +/- keys; icons Cut/Inset/Zone; Details zone
  rows, border rows, many-picked summary. ramptest converted (backup in scratchpad). Checked from screenshots: box
  select in ramptest (one room, six zones), the terrace with its slope as seven steps after a full bake (165 fps
  settled). Tests: zones with steps, riser, inset box ceiling; cut/inset/inherit/edge/steps/multi move+delete/
  toggle. 135 engine + 92 game + 24 editor green.
- Taper and point handles: FloorZone.Taper, BuildingActor.EdgeFloorAt/InnerZone/BuildTaper/MatchCorners,
  EdgeFaces/EdgePiece (replace Skirt/SplitAtSteps), MeshBuilder.HorizontalPolygon with per-vertex heights. Editor:
  PartKind.WallEnd/BorderPoint, PointOf, Positions.Footprint, SetTaper, marquee picks corners/ends/points,
  PointHandles (picked ends, points of picked borders), Shift+click a picked wall's end; zone tag "taper a to b";
  Details rows for ends/points. Checked from a screenshot: a copy of Inset Demo with the ring tapered 1.4 to 0.5
  (scratchpad pit.ratlevel) after a full bake. Tests: tapered inset pit (heights and a knee trace), editor taper
  and undo, corners + wall end + border point moves, delete keeps corners. 136 engine + 92 game + 26 editor green.
- Ceiling taper, cutaway as a view, orthographic plan: FloorZone.TaperCeiling, EdgeCeilingAt/CeilingLow, BuildTaper
  for floors or ceilings; BuildingActor.CutawayStorey now a property (PieceShown/PieceAt, CapPiece/AutoPiece),
  BuilderActor.PieceShown/ShowPieces, MeshBuilder.SplitPiece, BuildResult.PieceOf, StaticGeometryComponent.
  SetPieceHidden, RenderScene.SetVisible (bake extras follow). Camera.OrthoHeight/PerspectiveProjection,
  MathUtil.OrthoReversed, EditorCamera.Ray/MetresPerPixel ortho, cascade fit and sky in ortho. InteriorEditor.CutAway,
  InteriorView.FollowCamera; zone tag "ceiling taper". Checked from screenshots (copies of Inset Demo): top view
  orthographic and cut, eye level with the ceiling on, tilted cut, a click and edge hover in ortho, a funnel
  ceiling. Tests: tapered ceiling (heights, no bulkhead), cutaway shows to the ceiling line while built whole,
  lights stay. 137 engine + 92 game + 26 editor green.
- Sloping ceilings: FloorZone.CeilingSlope, BuildingActor.CeilingAt(zone, p)/CeilingPlane/CeilingRange (replaces
  CeilingLow); InteriorEditor.SetCeilingEdge, SetRoomCeiling keeps a slope, InheritZones carries the plane; view:
  Lift.CeilingEdge paired with Lift.Edge (glyph bars mark ceiling/floor), zone tag "ceiling slope a to b m".
  Checked from screenshots: a corridor rising 1.2 m with its ceiling (scratchpad corridor.ratlevel) at eye level,
  tilted, and picked with its handles. Tests: corridor floor and ceiling heights and traces; ceiling edge drag,
  floor edge independent, cut keeps the plane, level resets. 138 engine + 92 game + 27 editor green.
- Rooms between storeys: FoundZone.Below/Open, BuildingActor.RisingBorders/MarkRising/RisesAbove/CeilingTop,
  CeilingAt/FloorHeightAt for derived zones, ClampFloorHeight up to the top storey, EdgeFaces "over a room" pieces
  and ceiling faces clamped to the storey, CeilingPiece routing; lights skip open zones. Editor: FromBelow guards,
  lift handles hidden for derived heights, ceiling hover text, zone tags ("open to the room below", "over the room
  below", "up through the storey above"); script step storey:N. Checked from screenshots (scratchpad tall.ratlevel,
  a double-height hall and a corridor climbing to the 1st floor): the hall looking up, up the corridor, the 1st
  floor plan with its derived zones, looking down into the hall and down the corridor from the 1st floor. Tests:
  double-height hall (traces through, slab edge), climbing corridor, ceiling drag opens/closes the storey above.
  140 engine + 92 game + 28 editor green.
- New walls follow the building's thickness: InteriorEditor.WallThickness (building's unless set), Panels "(the
  building's)" + Match building. Test: new walls as thick as the building's unless set. 29 editor green.
- Walls follow rising rooms: WallSpec.TopAt (strip tops, per-strip top face, jambs/caps at the local top);
  BuildingActor.RisingWallTop/TopAlong/TallWallParts (floor and cut-line YBreaks, cut caps in CapPiece), TallWall
  list, WallAlong/WallSpan/WallCover cutting EdgePiece faces under a wall (outside walls too); RoomWall takes the
  rising room's material above it. Checked from screenshots (scratchpad tallwall.ratlevel: a hall up to the roof
  beside a dividing wall, a room with a sloping ceiling walled off from the next): the 1st floor with the walls
  coming up through it. Tests: walls beside a rising room (traces across the hall at both levels, the sloping
  wall's top at three points, stops under the floor past the crease, own-height wall stays) plus a new
  AssertNoUprightFacesOverlap check, which failed before the edge-face cut. 141 engine + 92 game + 29 editor green.
- Views follow the camera: InteriorView.CameraView (Plan/Tilted/Free), Follow() (public, for tests), InPlanView/
  InTiltedView; bar buttons lit from it; T from a free view goes to the tilted one. Checked from a screenshot (a
  free view of tallwall.ratlevel: roof and parapet shown, neither button lit). Test: plan, pan stays, orbit frees,
  T cuts, turn frees, straight down is the plan again. 141 engine + 92 game + 30 editor green.
- Rooms outside grow the building: InteriorEditor.AddWing/Grow/Tidy/Simple (area + self-touch check), dividers per
  storey, outside openings remapped; BuildingActor.CornerJoins (built extents only; rooms still found on the drawn
  lines; openings and tall-wall tops shifted with the start). Fixed the user's demo.ratlevel to the same result
  (L footprint, one divider; original in the scratchpad as demo.ratlevel.orig). Checked from screenshots: outside
  (one L, roof and parapet round both) and the plan (two rooms). Tests: free-standing room's corners filled with no
  overlapping faces; room drawn outside grows the footprint (dividers, door moved in, window and east opening
  kept, undo); one sticking through is refused. 142 engine + 92 game + 32 editor green.
- Rooms through the roof: BuildingActor.RoofUnderside/RoofRises/MaxAboveRoof, _roofZones (FindRooms), RaisedRoofNear,
  RaisedRoofSides, stepped roof top, outside wall TopAt round raised parts, RisingWallTop past the roof, Profile
  (shared sampling). Editor: ceiling wording "up through the roof", sloped/open roof message. Handles: LiftHandle.
  Foot, S3, Apart. Checked from screenshots (a copy of the user's demo with Room 1 at 5.5 m: outside, and picked in
  a free view with handles on floor and ceiling). Tests: rising through a flat roof with an open and a solid
  divider (ceiling, raised roof, rest of the roof, outside wall, the step's wall from both sides, nothing above,
  no overlapping faces); a sloped roof keeps the limit; the open-walls test now raises through the roof.
  145 engine + 92 game + 32 editor green.
- Doors and isolating rooms: WallGeometry Across (square across on straight pieces); InteriorEditor.DoorWidth/
  DoorWidthSet/DefaultDoorWidth (OpeningDefaults), Panels "New doors" with the Door tool; AddRoom OpenStretches +
  Piece (splits an open wall, keeps its openings), wall-tool hint for open walls. The user's demo checked in a test
  copy: storey 0 does split into two rooms with its divider solid, so the trouble was the room tool, not finding.
  Checked from a screenshot (Door tool with the new control). Tests: a doorway 1 m from a corner traced at both
  faces and the middle; door width set/usual, windows unchanged; a solid room against an open wall (half made
  solid, rest open, undo, open room leaves it). 146 engine + 92 game + 34 editor green.
- Last level: EditorApp.LastLevelFile/LastLevel/RememberLevel (SetWorld and Save), Program opens it when no level is
  given and the run isn't scripted. Not run unscripted here (it would overwrite the user's layout and last level).
- Plan on the floor: InteriorEditor.CutHeight/OnFloor/PlanHeight (cut straight down, floor otherwise), set by
  InteriorView.FollowCamera. Found from the user's log (three rooms refused as outside). Checked from screenshots of
  the user's level copy: rooms drawn in the tilted view where dragged, lines at the walls' feet. Test: the camera
  view test checks the free and tilted views pick the floor point aimed at, and the plan view doesn't.
  34 editor green.
- Rooms on their own: InteriorEditor.Elsewhere/Touches/NewBuilding/KeepView (InteriorView.FollowState skips the
  framing). Found from the user's log (rooms drawn away from the building refused). Checked from a screenshot of
  the user's level copy (tilted view: a room drawn away is a new building; one drawn against it grows it). Test: a
  room away is a new building made like the first, one drawn back over the first goes into it, undo. 35 editor green.
- Blocks: BuildingPart, BuildingBlock, FootprintStoreys, Parts, StoreyCount (public), FootprintTop, Blocks/BlocksOn/
  BlockAt, MakeBlocks/Overlap/BuildBlock (BuildWhole per block; _block for build-time helpers), RoofUnderside/
  CeilingTop/ClampFloorHeight/RoofRisesOver per zone, PostEditChange (Storeys from the details), Parapet 0.
  Editor: OutlineOf/OpeningsOf/OutsidePathOf/StoreyBlocks/OutsideWall/OutsidePart, Part.Sub = block for corners and
  outside openings, AddOutside/JoinOn/Isolate/JoinOutlines/Wound/MergeRuns/SharedLength/Overlaps (replacing AddWing,
  Grow, Elsewhere, NewBuilding, KeepView), AddStorey(copy), panel buttons, view handles/openings/door target per
  block. Checked from screenshots (the user's level copy: a room away is a part of the same building, a corridor
  joins it). Tests: engine parts on their own storeys (a part beside, one on the roof, the empty storey, a door a
  storey up, no overlapping faces); editor add-on on one storey only (split, window to the part above, divider and
  door), a room away then joined by a corridor (12 corners, two inside walls, undo), new storey empty or copied, and
  from the details. 147 engine + 92 game + 36 editor green.
- Room drag: InteriorEditor.RoomMove/MoveOf/Contents/SnapRoomMove/MoveRoom/SettleRoom, Positions with zone and room
  seeds, SharedLength/Overlaps on any outline (with a well-inside point for outlines on top of each other);
  InteriorView Drag.Room. Checked from a screenshot (the user's level copy: a room drawn apart, dragged against the
  building, joined). Test: a part moved with its zone setting, put over the building (back), against it (joined);
  a free room's walls moved; a room against the outside walls refused. 37 editor green.
- Grid and shared walls: InteriorEditor.Segments (middle lines), InOutsideWall, AddRoom side snapping; InteriorView
  AlongOnGrid, wall chain through Uncovered; BuildingBlock.InOutsideWall, BuildingActor.SharedWithEarlier, NextDoor
  face material, openings of walls in the outside wall; Program log file. Checked from screenshots (rooms drawn from
  the building's corners on the user's level; the user's saved level as it is). Tests: rooms drawn on the grid share
  their walls (one wall on the grid, built to the faces; a side drawn 0.3 off goes onto it); blocks meeting share
  one wall and a door on a wall drawn along the outside wall is a doorway in it (traces, no overlapping faces).
  148 engine + 92 game + 38 editor green.
- Deleting rooms: InteriorEditor.DeleteRoom/RoomLine/OffLine, JoinOutlines(subtract)/Reversed, DeleteSelected for
  rooms, Details "Delete room". Checked from a screenshot (the user's level copy: their room on its own deleted with
  the Delete key). Test: the whole building refused; a part deleted and undone; a free room's walls gone; a room
  against the outside walls cut out (outline 40 m², the shared wall and its door gone, the window kept in place,
  undo). 39 editor green.
- Doors: WallGeometry hole bottoms always built; BuildingActor.PlacedWall.Borrowed (walls on top of others merged at
  placement, their openings cut in the one built); JoinOn dividers through Uncovered with doors to the wall standing
  there. Checked from screenshots of the user's level (four rooms, the Room 3/4 wall built once). Test: a door with
  the same wall drawn again on top stays open, its threshold under it, no overlapping faces. 149 engine + 92 game +
  39 editor green.
- Roofs per room: RoomInfo.Roof, BuildingActor.OpenToSky (ceilings, roof faces and edge, lights); InteriorEditor.
  TakeInWalledAreas/TakeIn (run from EndChain, wall/many drags, Enter); Details hides Roof off the top storey;
  PlaceInteriorWalls end snapping skips walls lying along the end. Checked from screenshots (the user's level: Room 2
  taken in and roofed, four rooms, Room 2's details). Tests: a room open to the sky (down to its floor, next door's
  roof kept, the edge at its wall face, no overlapping faces); an area walled off outside taken in on going in
  (footprint 8 corners, area, one divider, two rooms, undo). 150 engine + 92 game + 40 editor green.
- Plan panning: ViewportPanel.PanAcross (middle button in the plan and tilted views; right-drag panning taken out
  again), select-tool hint. Not driven by a test (mouse input in the
  viewport); the camera-view test already keeps the plan view through a move without turning. 40 editor green.
- Snap to grid: EditorApp.SnapSelectionToGrid (Shift+G, Edit menu), InteriorEditor.SnapSelectionToGrid, select-tool
  hint. Test: a wall, a corner, a door and a room on its own put on the 0.5 m grid with snapping off, in one undo
  step. 41 editor green.
- View buttons: ViewportPanel.NavButtons/NavAt/DrawNavButtons/PanView (middle-drag shares it), _navDrag; Icon.Pan and
  Icon.Zoom. Checked from a screenshot (the two buttons at the top right inside a building). Not driven by a test
  (mouse on the viewport). 41 editor green.
- Frame rate: GpuDevice SDL_SetGPUAllowedFramesInFlight(3); EditorApp RAT_EDITOR_PROFILE (FrameProfiler marks, the
  renderer's profiler), ViewportPanel.ViewSize. Measured as in the decision; A/B switches used for it taken out.
  150 engine + 92 game + 41 editor green.
- Room with rooms all round deleted: InteriorEditor.DeleteRoom merges it (Merge, SharedStretches between its RoomLine
  and each neighbour's; OffStretches, which OffLine now wraps, with no run-on past the ends). Checked on the user's
  demo.ratlevel in a throwaway test (removed): Room 4 (30.6 m2 now, the level had changed since it was reported) merges
  into Room 3, Room 3 into Room 2, 7 rooms to 6 each, undo restores. Test: a middle room between two side rooms, two
  rooms behind it and a strip in front merges into the strip, the front wall left either side of it, undo.
  150 engine + 92 game + 42 editor green.
- Doors on the grid and drawn: InteriorEditor.OnGridAlong/StretchOf/OnGrid/DrawnOpening/MinOpening, AddOpening
  width; InteriorView _drawOpening (press, drag, release), its preview with the width, DragOpening and placing through
  OnGrid; tool hints. Checked from a screenshot of a scripted run on demo.ratlevel (a drag along the Room 4/6 wall:
  a 3 m door, its middle at 2, its ends on grid lines; the level file untouched). Test: a wall starting off the grid
  (middle on a grid line, drawn either way, a click isn't, kept off the wall's end), the outside wall (ends on the
  grid, kept in from the corner), snapping off. 150 engine + 92 game + 43 editor green.
- Delete menu and empty rooms: RoomInfo.Empty (BuildingActor: floorless on the ground storey, OpenToSky, no lights);
  InteriorEditor RoomsToDelete/CancelRoomDelete/AllEmpty/EmptyRooms/MergeTargets/MergeRoom/WhyNotRemove/RemoveRoom
  (DeleteRoom split up; ClearRoom shared), DeleteSelected on rooms asks; EditorApp.RoomDeleteMenu (shortcuts held off
  while it's up, Esc closes it); room label "empty space"; Details' Delete room tooltip. Checked from screenshots of
  scripted runs on demo.ratlevel: the menu over Room 4 (empty, merge into Rooms 3/6/2/7 with lengths, remove greyed),
  then chosen: its floor gone, its walls standing, in the plan and tilted views. Tests: an empty room (no floor or
  roof down through it, its walls and the roof's edge there, next door's roof kept); Delete asks and changes nothing,
  merge targets, empty and back, merged into a room of its choosing and the default. 151 engine + 92 game + 43 editor.
- Coffer: BuildingActor.CeilingSurfaceAt/TaperAt/TaperFaces/OverRising/Barycentric/ClosestOnLoop; used in
  MarkRising, FloorHeightAt and CeilingAt over rising rooms, rising inside walls; RaisedRoofSides against the flat
  roof too. Probed the user's demo room rebuilt in a test before and after (the slope had stopped flat at 3.5 from
  x 2.45 to 3.2 and stepped to 3.75; now 3.25 to 3.75 all the way), then from a screenshot inside it. Test: the
  slope from below, the roof over it a slab higher, the flat roof round it, windings, no overlapping walls.
  152 engine + 92 game + 43 editor green.
- Texel-grid lightmaps and the background build: LightmapAtlas (Chart.Aligned/Xs/Ys/Xi/Yi/MinGap/Texels,
  AxisDirection, Lines, AlignToGrid, Snap, the gridAligned list on Build; the log says how many charts are on the grid
  and raised); RenderScene.LightingJob/StartLighting/StepLighting/CancelLighting/LightingOutcome (BuildLighting runs
  the same steps on the spot); LightmapBaker Begin/StepDirect/DownloadLight/UploadLight/Finish; LightmapGi
  Prepare/Compute with progress and cancelling; EditorApp StepLighting, the status line's bar (stage, percent,
  Cancel; the left text clipped short of it), scripted bake waits for it and bakebg doesn't. Checked from screenshots
  of scripted runs on demo.ratlevel: the bar at 24% and 41% in bounced light at 46-60 fps, the build done in 3.5 s,
  the inside lit with clean corners. Tests: a 5 cm slab's corners all on texel lines, its thin sides raised to a
  texel at least and none folded (the free layout isn't on the grid); a two-storey house, 1502 of 1502 corners on the
  grid. 154 engine + 92 game + 43 editor green.
- Repo and Steam notes (2026-12-08, asked for): the Python version retired. Its last state committed (5db1393), the
  .git moved into RatCSharp, which is now the whole repo (github.com/Declan88/RatPython, master), and
  C:\RatPython\RatPython deleted from disk (the Python code is only in history now). .gitignore gained bin/ obj/ .vs/
  *.user TestResults/, with the compiled shaders (engine/content/shaders/bin, ratwar/assets/shaders/bin) kept in:
  the first push left them out by mistake, which the Mac workflow and a fresh clone need. steam_info/ (README,
  new_computer, publishing): what git doesn't carry (asset_key.bin: no C# key made yet; the ASSET_KEY_B64 secret;
  the Steam login), the app/depot IDs, setting up a computer, and a release step by step (Mac workflow with the next
  version, -Preview, upload, set live by hand, commit the raised version).
- Secrets folder (asked for): steam_info/secrets/ (git-ignored but for its README) holds asset_key.bin (made
  2026-12-08, 32 random bytes) and steam_user.txt; Build.ps1's -Key and RatWar.csproj's AssetKeyFile default to it,
  Build.ps1 reads the Steam login name from it when STEAM_BUILD_USER isn't set. The Mac workflow still decodes the
  ASSET_KEY_B64 secret on the runner (not set yet). Checked: git check-ignore on both files, Build.ps1 end to end
  without -Upload used the key (pack verified, 144 MB), and the published exe read the 549 packed files.

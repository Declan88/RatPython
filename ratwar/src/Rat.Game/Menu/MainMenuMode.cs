using System.Numerics;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// The title screen's rules (main_menu_scene.py): nobody gets a pawn; each player looks through the level's
/// <see cref="MenuStage"/> and gets the <see cref="MainMenuHUD"/> (the menu and the lobby room).
/// </summary>
public partial class MainMenuGameMode : GameMode
{
    public MainMenuGameMode()
    {
        DefaultPawnClass = default;
        PlayerControllerClass = MainMenuPlayerController.StaticClass;
        HUDClass = MainMenuHUD.StaticClass;
    }

    /// <summary>No pawn: the view goes to the stage (put one up if the level has none).</summary>
    public override void RestartPlayer(Controller controller)
    {
        if (controller is not PlayerController pc) return;
        var stage = MenuStage.Find(World) ?? World.SpawnActor<MenuStage>(Transform.Identity, new SpawnParameters { Name = "Stage", Transient = true });
        pc.SetViewTarget(stage);
    }
}

/// <summary>The menu's player: the cursor is free and everything goes to the widgets.</summary>
public partial class MainMenuPlayerController : PlayerController
{
    public override void BeginPlay()
    {
        base.BeginPlay();
        if (IsLocalController) SetUIOnlyInput(true);
    }
}

/// <summary>
/// What the menu shows behind its widgets (main_menu_scene.py): a camera with a slow sway at the game's 45 degree
/// lens, and a standing, idling copy of the player's rat wearing the wardrobe's picks, kept centred in the space
/// right of the menu's sidebar at any window shape. (The turning skybox is the level's sky light.)
/// </summary>
public partial class MenuStage : Actor
{
    public const float PreviewDistance = 3.7f, FeetDrop = 0.9f, EyeHeight = 0.9f, FieldOfView = 45f;

    public CameraComponent Camera { get; }
    public MenuPreviewRat Preview { get; }
    float _time;

    public MenuStage()
    {
        PrimaryActorTick.CanEverTick = true;
        var root = CreateDefaultSubobject<SceneComponent>("Root");
        RootComponent = root;
        Camera = CreateDefaultSubobject<CameraComponent>("Camera");
        Camera.SetupAttachment(root);
        Camera.FieldOfView = FieldOfView;
        Camera.RelativeLocation = new Vector3(0, EyeHeight, 0);
        Preview = CreateDefaultSubobject<MenuPreviewRat>("Preview");
        Preview.SetupAttachment(root);
    }

    public static MenuStage Find(World world) => world?.GetActors<MenuStage>().FirstOrDefault(s => !s.IsPendingKill);

    /// <summary>The screen's shape (the viewport's; 16:9 without one).</summary>
    static float Aspect => Engine.Instance?.Viewport?.Window is { Width: > 0, Height: > 0 } w ? w.Width / (float)w.Height : 16f / 9f;

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        _time += deltaSeconds;
        Camera.RelativeRotation = new Rotator(0, -1.5f * MathF.Sin(_time * 0.25f), 0).ToQuaternion();
        // The middle of the space right of the sidebar is at ndc x = sidebar / screen width (both in the UI's
        // 1080-high units); the view's half-width at the rat's distance is tan(fov / 2) * aspect * distance.
        float aspect = Aspect;
        float ndcX = Theme.SidebarWidth / (1080f * aspect);
        float halfWidth = PreviewDistance * MathF.Tan(FieldOfView * MathF.PI / 360f) * aspect;
        Preview.RelativeLocation = new Vector3(halfWidth * ndcX, EyeHeight - FeetDrop, -PreviewDistance);
        // Facing the camera (the rig faces +Z), turned a little toward the menu, with a slow sway.
        Preview.RelativeRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (18f - 14f * MathF.Sin(_time * 0.6f)) * MathF.PI / 180f);
        Preview.Wear(RatSettings.Current.Hat, RatSettings.Current.Fur);
    }
}

/// <summary>The menu's rat: the player model standing in the rifle idle pose, flat shaded, wearing the wardrobe.</summary>
public partial class MenuPreviewRat : SkeletalMeshComponent
{
    string _hat;
    Vector3? _fur;
    bool _worn;

    public MenuPreviewRat()
    {
        Model = RatPlayerModel.RatModel;
        TintMask = RatPlayerModel.TintMaskPath;
        SpecularOverride = 0f;
        CastShadow = false;
    }

    protected override void OnModelLoaded()
    {
        base.OnModelLoaded();
        if (Animation == null) return;
        LoadClips("animations/poses/rifle/rifleidle.glb", new Dictionary<string, string> { ["New"] = "rifle_idle" }, RatPlayerModel.AnimTimeScale);
        if (Animation.Clip("idle") is { } idle) Animation.Play(idle, 0f);
        if (Animation.Clip("rifle_idle") is { } hold)
        {
            Animation.Override.Play(hold, loop: true);
            Animation.OverrideWeights = Skeleton.SubtreeWeights(RatPlayerModel.WeaponPoseWeights);
            Animation.OverrideInComponentSpace = true;
        }
    }

    /// <summary>Puts on a hat ("" or null: none) and fur colour (null: natural), if they changed.</summary>
    public void Wear(string hat, Vector3? fur)
    {
        hat = string.IsNullOrEmpty(hat) ? null : hat;
        if (_worn && hat == _hat && fur == _fur) return;
        EnsureLoaded();
        (_worn, _hat, _fur) = (true, hat, fur);
        SetHat(hat);
        Tint = fur;
    }

    /// <summary>The hats the rat model has.</summary>
    public IReadOnlyList<string> Hats
    {
        get
        {
            EnsureLoaded();
            return HatNames.ToList();
        }
    }
}

/// <summary>
/// The menu level's HUD: the main menu (host, join, singleplayer, wardrobe, settings) and the lobby room, with the
/// cursor free. Starting a match (singleplayer, or the host's START seen by everyone) asks the game instance to
/// travel to it.
/// </summary>
public partial class MainMenuHUD : HUD
{
    public MainMenu Menu { get; private set; }
    public LobbyRoom Lobby { get; private set; }

    public MainMenuHUD()
    {
        PrimaryActorTick.CanEverTick = true;
    }

    RatGameInstance Game => World?.GameInstance as RatGameInstance;

    public override void BeginPlay()
    {
        base.BeginPlay();
        var online = World.GameInstance?.Online ?? new Rat.Online.OnlineSession();
        var hats = MenuStage.Find(World)?.Preview.Hats ?? [];
        Lobby = new LobbyRoom(online, StartMatch, onLeave: () => Menu.Visible = true);
        Menu = new MainMenu(online, hats, StartMatch, onLobbyReady: () =>
        {
            Menu.Visible = false;
            Lobby.Show();
        });
        UI?.Root.Add(Menu);
        UI?.Root.Add(Lobby);
        UI?.RequestCursor(this, true);
        // Back from a match still in its lobby (the host's game over, a disconnect): the lobby room again.
        if (online.InLobby) Menu.ShowLobby();
        // Thrown out of an online match: say why, once.
        if (Game is { LastNetworkError: { } error } game)
        {
            Menu.Status = $"Disconnected: {error}";
            game.LastNetworkError = null;
        }
    }

    void StartMatch(string map, string mode) => Game?.StartMatch(map, mode);

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        Menu?.Update(deltaSeconds);
        Lobby?.Update(deltaSeconds);
    }

    public override void EndPlay(EndPlayReason reason)
    {
        if (UI is { } ui)
        {
            ui.RequestCursor(this, false);
            ui.Root.Remove(Menu);
            ui.Root.Remove(Lobby);
        }
        base.EndPlay(reason);
    }
}

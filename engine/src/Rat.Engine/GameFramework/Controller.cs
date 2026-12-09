using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// Possesses a pawn and decides what it does (Unreal's AController). Holds the control rotation (where the player
/// or AI is looking), which the pawn and camera follow.
/// </summary>
public partial class Controller : Actor
{
    float _yawInput, _pitchInput;

    public Pawn Pawn { get; private set; }
    public PlayerState PlayerState { get; internal set; }
    public Rotator ControlRotation { get; set; }

    public event Action<Controller, Pawn> PawnChanged;

    public Controller()
    {
        PrimaryActorTick.CanEverTick = true;
        PrimaryActorTick.Group = TickGroup.PrePhysics;
    }

    public virtual bool IsLocalController => false;
    public bool IsPlayerController => this is PlayerController;

    public virtual void Possess(Pawn pawn)
    {
        if (pawn == null || pawn == Pawn) return;
        if (!HasAuthority)
        {
            Rat.Core.Log.Warn($"{this}: Possess called without authority");
            return;
        }
        pawn.Controller?.UnPossess();
        if (Pawn != null) UnPossess();
        Pawn = pawn;
        pawn.Controller = this;
        pawn.PlayerState = PlayerState;
        ControlRotation = Rotator.FromQuaternion(pawn.ActorRotation).YawOnly;
        pawn.PossessedBy(this);
        OnPossess(pawn);
        PawnChanged?.Invoke(this, pawn);
    }

    public virtual void UnPossess()
    {
        var pawn = Pawn;
        if (pawn == null) return;
        Pawn = null;
        if (pawn.Controller == this)
        {
            pawn.Controller = null;
            pawn.PlayerState = null;
            pawn.UnPossessed();
        }
        OnUnPossess(pawn);
        PawnChanged?.Invoke(this, null);
    }

    protected virtual void OnPossess(Pawn pawn) { }
    protected virtual void OnUnPossess(Pawn pawn) { }

    /// <summary>A client's copy of its controller learns it possesses <paramref name="pawn"/> (the host did the
    /// possessing): the same links and <see cref="OnPossess"/> as <see cref="Possess"/>, without authority.</summary>
    void PossessFromNet(Pawn pawn)
    {
        if (pawn == Pawn) return;
        if (Pawn != null) UnPossess();
        if (pawn == null) return;
        Pawn = pawn;
        pawn.Controller = this;
        pawn.PlayerState = PlayerState;
        OnPossess(pawn);
        PawnChanged?.Invoke(this, pawn);
    }

    public override void NetSerializeState(Rat.Net.NetWriter w)
    {
        base.NetSerializeState(w);
        w.WriteActor(PlayerState);
        w.WriteActor(Pawn);
    }

    public override void NetReceiveState(Rat.Net.NetReader r)
    {
        base.NetReceiveState(r);
        if (r.TryReadActor(out var ps)) PlayerState = ps as PlayerState;
        if (r.TryReadActor(out var pawn)) PossessFromNet(pawn as Pawn);
    }

    public void AddYawInput(float degrees) => _yawInput += degrees;
    public void AddPitchInput(float degrees) => _pitchInput += degrees;

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        UpdateRotation(deltaSeconds);
    }

    /// <summary>Applies this frame's look input to the control rotation and turns the pawn.</summary>
    protected virtual void UpdateRotation(float deltaSeconds)
    {
        if (_yawInput != 0 || _pitchInput != 0)
        {
            var r = ControlRotation;
            r.Yaw = Rotator.NormalizeAxis(r.Yaw + _yawInput);
            r.Pitch = ClampPitch(r.Pitch + _pitchInput);
            ControlRotation = r;
            _yawInput = _pitchInput = 0;
        }
        Pawn?.FaceRotation(ControlRotation);
    }

    protected virtual float ClampPitch(float pitch) => Math.Clamp(pitch, -89f, 89f);

    public override void GetActorEyesViewPoint(out Vector3 location, out Quaternion rotation)
    {
        if (Pawn != null)
        {
            Pawn.GetActorEyesViewPoint(out location, out _);
        }
        else
        {
            location = ActorLocation;
        }
        rotation = ControlRotation.ToQuaternion();
    }

    public override void EndPlay(EndPlayReason reason)
    {
        if (reason == EndPlayReason.Destroyed) UnPossess();
        base.EndPlay(reason);
    }
}

/// <summary>
/// The controller for a human player (Unreal's APlayerController): owns the camera manager and HUD, receives
/// input (the input system is wired in with the SpectatorPawn port), and on clients replicates its pawn's moves.
/// </summary>
public partial class PlayerController : Controller
{
    [Property(Category = "Camera")] public ClassRef<PlayerCameraManager> PlayerCameraManagerClass = PlayerCameraManager.StaticClass;
    [Property(Category = "Camera")] public float MinPitch = -89f;
    [Property(Category = "Camera")] public float MaxPitch = 89f;

    public LocalPlayer Player { get; internal set; }
    /// <summary>On the server, the client this controller belongs to (null for the host's own players).</summary>
    public Rat.Net.NetConnection Connection { get; internal set; }
    public PlayerCameraManager PlayerCameraManager { get; private set; }
    public HUD MyHUD { get; private set; }
    /// <summary>The controller's own bindings (menus, chat...), below the pawn's in priority.</summary>
    public InputComponent InputComponent { get; } = new();
    public PlayerInput PlayerInput => Player?.Input;
    /// <summary>The pawn ignores look / move input (a radial menu open over the game, cutscenes): its
    /// AddControllerYaw/PitchInput and AddMovementInput do nothing. Unlike <see cref="UIOnlyInput"/>, every binding
    /// still runs and held keys stay held.</summary>
    public bool IgnoreLookInput, IgnoreMoveInput;

    public override bool IsLocalController => Player != null;
    /// <summary>A menu or the chat box has the input (Unreal's UI-only input mode): only the controller's own
    /// bindings run, the pawn gets nothing. See <see cref="SetUIOnlyInput"/>.</summary>
    public bool UIOnlyInput { get; private set; }

    readonly List<InputComponent> _inputStack = new();
    bool _releaseToPawn;

    public PlayerController()
    {
        Replicates = true;
        OnlyRelevantToOwner = true;
    }

    /// <summary>Gives the input to menus (true) or back to the game. Anything held when a menu opens is let go of,
    /// and the pawn still sees those releases (it stops sprinting, stops firing).</summary>
    public void SetUIOnlyInput(bool on)
    {
        if (on == UIOnlyInput) return;
        UIOnlyInput = on;
        if (on)
        {
            PlayerInput?.ReleaseAll();
            _releaseToPawn = true;
        }
    }

    public override void BeginPlay()
    {
        base.BeginPlay();
        SetupInputComponent(InputComponent);
    }

    /// <summary>Bind the controller's own actions here.</summary>
    protected virtual void SetupInputComponent(InputComponent input) { }

    public override void Tick(float deltaSeconds)
    {
        ProcessPlayerInput(deltaSeconds);
        base.Tick(deltaSeconds);   // applies the look input to the control rotation
    }

    /// <summary>Runs the pawn's and the controller's input bindings for this frame.</summary>
    protected virtual void ProcessPlayerInput(float deltaSeconds)
    {
        var input = PlayerInput;
        if (input == null) return;
        _inputStack.Clear();
        _inputStack.Add(InputComponent);
        if ((!UIOnlyInput || _releaseToPawn) && Pawn?.InputComponent is { } pawnInput) _inputStack.Add(pawnInput);
        _releaseToPawn = false;
        input.ProcessInputStack(_inputStack);
    }

    public override void PostInitializeComponents()
    {
        base.PostInitializeComponents();
        World.AddPlayerController(this);
    }

    /// <summary>Creates this player's camera manager (local players only).</summary>
    internal void SpawnPlayerCameraManager()
    {
        if (PlayerCameraManager != null || !IsLocalController) return;
        var cls = PlayerCameraManagerClass.Class ?? PlayerCameraManager.StaticClass;
        PlayerCameraManager = (PlayerCameraManager)World.SpawnActor(cls, Transform.Identity,
            new SpawnParameters { Owner = this, Name = $"{Name}_Camera", Transient = true });
        PlayerCameraManager.Initialize(this);
        PlayerCameraManager.SetViewTarget(Pawn ?? (Actor)this);
    }

    public void SetViewTarget(Actor target) => PlayerCameraManager?.SetViewTarget(target ?? this);
    public Actor ViewTarget => PlayerCameraManager?.ViewTarget;

    static readonly Rat.Net.Rpc<PlayerController, string> ClientSetHUDRpc =
        new(nameof(ClientSetHUD), Rat.Net.RpcKind.Client, (pc, cls) => pc.SetHUD(RatClasses.Find(cls)));

    /// <summary>Replaces this player's HUD with an instance of <paramref name="hudClass"/> (on its own machine).</summary>
    public void ClientSetHUD(RatClass hudClass) => ClientSetHUDRpc.Call(this, hudClass?.Name ?? "");

    protected virtual void SetHUD(RatClass hudClass)
    {
        if (!IsLocalController) return;
        MyHUD?.Destroy();
        MyHUD = null;
        if (hudClass == null) return;
        MyHUD = (HUD)World.SpawnActor(hudClass, Transform.Identity, new SpawnParameters { Owner = this, Name = $"{Name}_HUD", Transient = true });
        MyHUD.PlayerOwner = this;
    }

    protected override void OnPossess(Pawn pawn)
    {
        base.OnPossess(pawn);
        if (IsLocalController)
        {
            pawn.InputComponent = new InputComponent();
            pawn.SetupPlayerInputComponent(pawn.InputComponent, PlayerInput);
        }
        SetViewTarget(pawn);
    }

    protected override void OnUnPossess(Pawn pawn)
    {
        base.OnUnPossess(pawn);
        pawn.InputComponent = null;
        if (ViewTarget == pawn) SetViewTarget(this);
    }

    protected override float ClampPitch(float pitch) => Math.Clamp(pitch, MinPitch, MaxPitch);

    public override void EndPlay(EndPlayReason reason)
    {
        if (reason == EndPlayReason.Destroyed)
        {
            PlayerCameraManager?.Destroy();
            MyHUD?.Destroy();
        }
        base.EndPlay(reason);
    }
}

/// <summary>A controller run by game code (Unreal's AAIController). Games subclass it for bots.</summary>
public partial class AIController : Controller
{
}

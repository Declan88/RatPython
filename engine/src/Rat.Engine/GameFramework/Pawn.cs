using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

public enum AutoPossess
{
    Disabled,
    Player0,
    Player1,
    Player2,
    Player3,
}

/// <summary>
/// An actor a Controller can possess (Unreal's APawn). Input arrives as movement requests
/// (<see cref="AddMovementInput"/>) consumed by its movement component, and as control rotation on the controller.
/// </summary>
public partial class Pawn : Actor
{
    Vector3 _pendingInput;
    Vector3 _lastInput;

    [Property(Category = "Camera")] public float BaseEyeHeight = 0.64f;
    [Property(Category = "Pawn")] public bool UseControllerRotationYaw = true;
    [Property(Category = "Pawn")] public bool UseControllerRotationPitch;
    [Property(Category = "Pawn")] public bool UseControllerRotationRoll;
    /// <summary>Placed pawns possessed by a local player when play starts.</summary>
    [Property(Category = "Pawn")] public AutoPossess AutoPossessPlayer;

    public Controller Controller { get; internal set; }
    public PlayerState PlayerState { get; internal set; }
    /// <summary>Where a pawn without a controller here (someone else's, on a client) is looking up or down, from its
    /// replicated movement (Unreal's RemoteViewPitch).</summary>
    public float RemoteViewPitch;

    public Pawn()
    {
        Replicates = true;
    }

    /// <summary>This machine moves the pawn (and sends its movement): offline always; online the client controlling
    /// it, or the server for pawns no client controls (its own players', bots). Elsewhere it follows what arrives.</summary>
    public bool IsMovementAuthority => World == null || World.NetMode == NetMode.Standalone || Role == NetRole.AutonomousProxy
        || (Role == NetRole.Authority && NetConnection == null);

    public override void NetSerializeState(Rat.Net.NetWriter w)
    {
        base.NetSerializeState(w);
        w.WriteActor(PlayerState);
    }

    public override void NetReceiveState(Rat.Net.NetReader r)
    {
        base.NetReceiveState(r);
        if (r.TryReadActor(out var ps)) PlayerState = ps as PlayerState;
    }
    public PawnMovementComponent MovementComponent => GetComponent<PawnMovementComponent>();

    public bool IsPlayerControlled => Controller is PlayerController;
    public bool IsLocallyControlled => Controller is PlayerController { IsLocalController: true };

    public virtual void PossessedBy(Controller controller) { }
    public virtual void UnPossessed() { }

    /// <summary>Input bindings while a local player controls this pawn (null otherwise).</summary>
    public InputComponent InputComponent { get; internal set; }

    /// <summary>Bind axes and actions when a local player possesses this pawn. <paramref name="mappings"/> is that
    /// player's key mappings, so engine pawns can add defaults for their own axes.</summary>
    public virtual void SetupPlayerInputComponent(InputComponent input, PlayerInput mappings) { }

    /// <summary>Requests movement this frame (world direction × scale); the movement component consumes it.</summary>
    public void AddMovementInput(Vector3 worldDirection, float scale = 1f)
    {
        if (Controller is PlayerController { IgnoreMoveInput: true }) return;
        if (scale != 0 && worldDirection != Vector3.Zero) _pendingInput += worldDirection * scale;
    }

    public Vector3 PendingMovementInput => _pendingInput;
    public Vector3 LastMovementInput => _lastInput;

    public Vector3 ConsumeMovementInputVector()
    {
        _lastInput = _pendingInput;
        _pendingInput = Vector3.Zero;
        return _lastInput;
    }

    public void AddControllerYawInput(float degrees)
    {
        if (Controller is not PlayerController { IgnoreLookInput: true }) Controller?.AddYawInput(degrees);
    }

    public void AddControllerPitchInput(float degrees)
    {
        if (Controller is not PlayerController { IgnoreLookInput: true }) Controller?.AddPitchInput(degrees);
    }

    public Rotator ControlRotation => Controller?.ControlRotation
        ?? Rotator.FromQuaternion(ActorRotation) with { Pitch = RemoteViewPitch };

    /// <summary>Turns the pawn to follow the control rotation, per the UseControllerRotation flags.</summary>
    public virtual void FaceRotation(Rotator control)
    {
        if (!UseControllerRotationYaw && !UseControllerRotationPitch && !UseControllerRotationRoll) return;
        var current = Rotator.FromQuaternion(ActorRotation);
        var target = new Rotator(
            UseControllerRotationPitch ? control.Pitch : current.Pitch,
            UseControllerRotationYaw ? control.Yaw : current.Yaw,
            UseControllerRotationRoll ? control.Roll : current.Roll);
        ActorRotation = target.ToQuaternion();
    }

    public override void GetActorEyesViewPoint(out Vector3 location, out Quaternion rotation)
    {
        location = ActorLocation + new Vector3(0, BaseEyeHeight, 0);
        rotation = ControlRotation.ToQuaternion();
    }

    public override void EndPlay(EndPlayReason reason)
    {
        // A destroyed pawn leaves its controller without a pawn (the GameMode decides when to respawn).
        if (reason == EndPlayReason.Destroyed) Controller?.UnPossess();
        base.EndPlay(reason);
    }
}

/// <summary>Base for components that move their owner (Unreal's UMovementComponent).</summary>
public abstract partial class MovementComponent : ActorComponent
{
    [Property(Category = "Movement")] public Vector3 Velocity;

    /// <summary>The component moved; defaults to the owner's root.</summary>
    public SceneComponent UpdatedComponent { get; set; }

    protected MovementComponent()
    {
        PrimaryComponentTick.CanEverTick = true;
        PrimaryComponentTick.Group = TickGroup.PrePhysics;
    }

    public override void InitializeComponent()
    {
        base.InitializeComponent();
        UpdatedComponent ??= Owner?.RootComponent;
    }

    public virtual float MaxSpeed => 0f;
}

/// <summary>Movement driven by a pawn's movement input (Unreal's UPawnMovementComponent).</summary>
public abstract partial class PawnMovementComponent : MovementComponent
{
    public Pawn PawnOwner => Owner as Pawn;

    public override void BeginPlay()
    {
        base.BeginPlay();
        // Move after the controller has updated rotation and input this frame.
        if (PawnOwner?.Controller != null) PrimaryComponentTick.AddPrerequisite(PawnOwner.Controller.PrimaryActorTick);
        if (Owner != null) PrimaryComponentTick.AddPrerequisite(Owner.PrimaryActorTick);
    }

    public Vector3 ConsumeInputVector() => PawnOwner?.ConsumeMovementInputVector() ?? Vector3.Zero;
}

/// <summary>Free flying with acceleration and braking, no gravity or collision (spectators, debug cameras).</summary>
public partial class FloatingPawnMovement : PawnMovementComponent
{
    [Property(Category = "Movement", Min = 0)] public float MaxFlySpeed = 12f;
    [Property(Category = "Movement", Min = 0)] public float Acceleration = 40f;
    [Property(Category = "Movement", Min = 0)] public float Deceleration = 60f;

    public override float MaxSpeed => MaxFlySpeed;

    public override void TickComponent(float dt)
    {
        var target = UpdatedComponent;
        if (target == null || dt <= 0) return;
        var input = ConsumeInputVector();
        if (input.LengthSquared() > 1f) input = Vector3.Normalize(input);

        if (input != Vector3.Zero)
        {
            Velocity += input * Acceleration * dt;
            float speed = Velocity.Length();
            float max = MaxFlySpeed * MathF.Max(input.Length(), 0.0001f);
            if (speed > max) Velocity *= max / speed;
        }
        else
        {
            float speed = Velocity.Length();
            float newSpeed = MathF.Max(0, speed - Deceleration * dt);
            Velocity = speed > 0 ? Velocity * (newSpeed / speed) : Vector3.Zero;
        }
        if (Velocity != Vector3.Zero) target.AddWorldOffset(Velocity * dt);
    }
}

/// <summary>A free-flying observer (Unreal's ASpectatorPawn): no collision, looks where the controller looks.</summary>
public partial class SpectatorPawn : Pawn
{
    public SphereComponent Collision { get; }
    public FloatingPawnMovement Movement { get; }

    /// <summary>Speed multiplier while the SpectatorBoost axis is held.</summary>
    [Property(Category = "Movement", Min = 1)] public float BoostSpeedScale = 3.3f;

    float _baseSpeed = -1f;

    public SpectatorPawn()
    {
        Collision = CreateDefaultSubobject<SphereComponent>("Collision");
        Collision.SphereRadius = 0.25f;
        Collision.CollisionProfile = "NoCollision";
        Movement = CreateDefaultSubobject<FloatingPawnMovement>("Movement");
        Movement.MaxFlySpeed = 6f;
        Movement.Acceleration = 60f;
        Movement.Deceleration = 60f;
        UseControllerRotationPitch = true;
        BaseEyeHeight = 0;
        CanBeDamaged = false;
    }

    /// <summary>
    /// Free-fly controls: SpectatorMoveForward / SpectatorMoveRight / SpectatorMoveUp (move along the view),
    /// SpectatorTurn / SpectatorLookUp (degrees; positive = right / up), SpectatorTurnRate / SpectatorLookUpRate
    /// (degrees per second, for sticks) and SpectatorBoost. Mappings the player
    /// does not have yet get the defaults (WASD, Space/Ctrl, mouse, left stick + right stick, Shift).
    /// </summary>
    public override void SetupPlayerInputComponent(InputComponent input, PlayerInput mappings)
    {
        if (mappings != null) AddDefaultMappings(mappings);
        input.BindAxis("SpectatorMoveForward", v => AddMovementInput(ControlRotation.Forward, v));
        input.BindAxis("SpectatorMoveRight", v => AddMovementInput(Vector3.Transform(Vector3.UnitX, ControlRotation.ToQuaternion()), v));
        input.BindAxis("SpectatorMoveUp", v => AddMovementInput(Vector3.UnitY, v));
        input.BindAxis("SpectatorTurn", v => AddControllerYawInput(-v));   // yaw grows to the left
        input.BindAxis("SpectatorLookUp", v => AddControllerPitchInput(v));
        input.BindAxis("SpectatorTurnRate", v => AddControllerYawInput(-v * (World?.DeltaSeconds ?? 0)));
        input.BindAxis("SpectatorLookUpRate", v => AddControllerPitchInput(v * (World?.DeltaSeconds ?? 0)));
        input.BindAxis("SpectatorBoost", v =>
        {
            if (_baseSpeed < 0) _baseSpeed = Movement.MaxFlySpeed;
            Movement.MaxFlySpeed = _baseSpeed * (v > 0.5f ? BoostSpeedScale : 1f);
        });
    }

    static void AddDefaultMappings(PlayerInput m)
    {
        if (!m.HasAxis("SpectatorMoveForward"))
        {
            m.AddAxisMapping("SpectatorMoveForward", "W", 1);
            m.AddAxisMapping("SpectatorMoveForward", "S", -1);
            m.AddAxisMapping("SpectatorMoveForward", "Gamepad_LeftY", -1);
        }
        if (!m.HasAxis("SpectatorMoveRight"))
        {
            m.AddAxisMapping("SpectatorMoveRight", "D", 1);
            m.AddAxisMapping("SpectatorMoveRight", "A", -1);
            m.AddAxisMapping("SpectatorMoveRight", "Gamepad_LeftX", 1);
        }
        if (!m.HasAxis("SpectatorMoveUp"))
        {
            m.AddAxisMapping("SpectatorMoveUp", "Space", 1);
            m.AddAxisMapping("SpectatorMoveUp", "LCtrl", -1);
            m.AddAxisMapping("SpectatorMoveUp", "E", 1);
            m.AddAxisMapping("SpectatorMoveUp", "Q", -1);
        }
        if (!m.HasAxis("SpectatorTurn"))
        {
            m.AddAxisMapping("SpectatorTurn", "MouseX", 0.1f);
            m.AddAxisMapping("SpectatorTurnRate", "Gamepad_RightX", 150f);
        }
        if (!m.HasAxis("SpectatorLookUp"))
        {
            m.AddAxisMapping("SpectatorLookUp", "MouseY", -0.1f);
            m.AddAxisMapping("SpectatorLookUpRate", "Gamepad_RightY", -150f);
        }
        if (!m.HasAxis("SpectatorBoost"))
        {
            m.AddAxisMapping("SpectatorBoost", "LShift", 1);
            m.AddAxisMapping("SpectatorBoost", "Gamepad_LeftShoulder", 1);
        }
    }
}

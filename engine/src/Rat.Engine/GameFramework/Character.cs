using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// A walking pawn (Unreal's ACharacter): a capsule root sizing the movement hull, and a
/// <see cref="CharacterMovementComponent"/>. The camera sits at the movement's eye height (which eases down while
/// crouching). Games subclass it (RatCharacter) and add meshes, weapons and input bindings.
/// </summary>
public partial class Character : Pawn
{
    public CapsuleComponent Capsule { get; }
    public CharacterMovementComponent CharacterMovement { get; }

    public Character()
    {
        Capsule = CreateDefaultSubobject<CapsuleComponent>("Capsule");
        Capsule.SetCapsuleSize(0.4f, 0.9f);
        Capsule.CollisionProfile = "Pawn";
        CharacterMovement = CreateMovementComponent();
        UseControllerRotationPitch = false;
    }

    /// <summary>Subclasses return their own movement class (custom modes such as ladders).</summary>
    protected virtual CharacterMovementComponent CreateMovementComponent() =>
        CreateDefaultSubobject<CharacterMovementComponent>("CharacterMovement");

    public void Jump() => CharacterMovement.WantsToJump = true;
    public void StopJumping() => CharacterMovement.WantsToJump = false;
    public void Crouch(bool crouch) => CharacterMovement.WantsToCrouch = crouch;
    public void Sprint(bool sprint) => CharacterMovement.WantsToSprint = sprint;
    public bool IsCrouched => CharacterMovement.IsCrouched;

    /// <summary>Adds a velocity change (knockback, launch pads).</summary>
    public void LaunchCharacter(Vector3 velocity) => CharacterMovement.AddImpulse(velocity);

    public override void GetActorEyesViewPoint(out Vector3 location, out Quaternion rotation)
    {
        location = ActorLocation + new Vector3(0, CharacterMovement.EyeOffset, 0);
        rotation = ControlRotation.ToQuaternion();
    }

    public override void UnPossessed()
    {
        base.UnPossessed();
        CharacterMovement.WantsToJump = CharacterMovement.WantsToCrouch = CharacterMovement.WantsToSprint = false;
    }
}

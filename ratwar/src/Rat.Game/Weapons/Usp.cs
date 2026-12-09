namespace Rat.Game;

/// <summary>The USP pistol (usp.py): semi-auto, 10 rounds a second at most, 15 damage, a 15-round magazine.</summary>
public partial class UspWeapon : RatWeapon
{
    public const string PoseDir = "models/arms/new folder/pistol";
    /// <summary>The rat's pose holding a pistol (shared by one-handed guns).</summary>
    public const string PistolHoldPose = "animations/poses/pistol/pistolidle.glb";

    public UspWeapon()
    {
        DisplayName = "USP";
        Icon = "textures/icons/pistol/pistol.png";
        MagazineSize = 15;
        DrawSpeed = 3f;
        Primary = new WeaponFireMode
        {
            Trigger = TriggerMode.Semi,
            FireInterval = 0.1f,
            // A steady ~4 shots a second holds the first-shot accuracy; only spamming opens it toward the cap.
            SpreadMin = 0.4f,
            SpreadMax = 3.5f,
            SpreadPerShot = 0.75f,
            SpreadRecovery = 6f,
            SpreadRecoveryDelay = 0.12f,
            // A light kick with a little sideways wander, settled in about a quarter of a second.
            RecoilPitch = 1.6f,
            RecoilYaw = 0.3f,
            RecoilMax = 6f,
            RecoilKickSpeed = 140f,
            RecoilRecovery = 7f,
            FireSound = "audio/guns/usp/usp_unsil-1.wav",
            Projectiles = [new WeaponProjectile { Damage = 15f }],
        };
        // pistol.glb holds the arms (skin 0) and the gun (skin 1); the reload and draw files' gun rig is skin 0.
        ViewmodelAnimations = new()
        {
            ["idle"] = new($"{PoseDir}/pistol_idle.glb"),
            ["shoot"] = new($"{PoseDir}/pistol_shoot.glb"),
            ["reload"] = new($"{PoseDir}/pistol_reload.glb", 0),
            ["draw"] = new($"{PoseDir}/pistol_draw.glb", 0),
        };
        ViewmodelModel = $"{PoseDir}/pistol.glb";
        ViewmodelArmsSkin = 0;
        ViewmodelGunSkin = 1;
        ViewmodelOneShotStates = ["shoot", "reload", "draw"];
        // The first-person gun has no muzzle bone (Source kept it as an attachment): the silencer's bone is at the tip.
        ViewmodelMuzzleBone = "v_weapon.USP_Silencer";
        WorldModel = $"{PoseDir}/pistolwm.glb";
        WorldModelBone = "ValveBiped.Bip01_R_Hand";
        WorldModelPosition = new(0.07f, 0f, 0.02f);
        WorldModelRotation = new(-90f, 0f, -90f);
        WorldModelMuzzleBone = "ValveBiped.flash";
        PlayerAnimations = new() { ["idle"] = new(PistolHoldPose, 0) };
        PlayerUpperRotation = new() { ["ValveBiped.Bip01_Spine4"] = new(18.4f, -22.7f, -2.1f) };
        // By frame of pistol_reload.glb (30 fps).
        HandlingSounds =
        [
            new("reload", 20, "audio/guns/usp/usp_clipout.wav"),
            new("reload", 55, "audio/guns/usp/usp_clipin.wav"),
            new("reload", 87, "audio/guns/usp/usp_sliderelease.wav"),
        ];
    }
}

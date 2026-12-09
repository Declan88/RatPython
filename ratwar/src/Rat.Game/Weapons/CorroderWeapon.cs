
using Rat.Particles;

namespace Rat.Game;

/// <summary>
/// The Corroder (corroder.py): an automatic lightning gun. Low damage at 10 rounds a second from a 30-round battery,
/// accurate in short bursts; its Zap kills dissolve the body instead of gibbing it. The arms still come from
/// pistol.glb; the gun's battery and body come from CorroderReload.glb (its arms node is left out).
/// </summary>
public partial class CorroderWeapon : UspWeapon
{
    public const string Dir = "models/arms/new folder/corroder";

    public CorroderWeapon()
    {
        DisplayName = "The Corroder";
        Icon = "textures/icons/corroder/corroder.png";
        MagazineSize = 30;
        DrawSpeed = 1f;
        Primary.Trigger = TriggerMode.Auto;
        Primary.FireInterval = 0.1f;
        Primary.FireSound = "audio/guns/corroder/corrodershot.wav";
        // The USP's tight first shot, then a sixth of its bloom a shot: about 22 shots of held fire to the cap.
        Primary.SpreadMin = 0.4f;
        Primary.SpreadMax = 3f;
        Primary.SpreadPerShot = 0.12f;
        Primary.SpreadRecovery = 8f;
        Primary.SpreadRecoveryDelay = 0.12f;
        Primary.RecoilPitch = 1.3f;
        Primary.RecoilYaw = 0.25f;
        Primary.RecoilMax = 5f;
        Primary.RecoilKickSpeed = 140f;
        Primary.RecoilRecovery = 7f;
        // 14 body shots (1.3 s of held fire) or 8 headshots to kill.
        Primary.Projectiles =
        [
            new WeaponProjectile
            {
                Damage = 7.5f, HeadshotMultiplier = 1.8f,
                DamageType = ZapDamage.StaticClass, TracerStyle = LightningTracer.StaticClass,
            },
        ];

        MuzzleColors = new(new(60, 140, 255), new(200, 230, 255));

        // No scope bone in the model: the sight point is a first estimate off m4_Parent, kept for when it scopes.
        HasScope = false;
        ViewmodelScopeBone = "v_weapon.m4_Parent";
        ViewmodelScopeOffset = new(0.91f, 10.62f, 2.81f);
        ScopeTime = 0.25f;
        ScopeFov = 10f;
        ScopeAccuracyMultiplier = 0f;

        ViewmodelOffset = new(0f, 0f, -0.06f);
        // No muzzle bone either: from the silencer bone out to the barrel tip.
        ViewmodelMuzzleBone = "v_weapon.m4_Silencer";
        ViewmodelMuzzleOffset = new(-0.16f, -1.5f, -21.71f);
        ViewmodelGunModel = $"{Dir}/corroderreload.glb";
        ViewmodelGunSkin = 0;
        ViewmodelGunNodes = ["Battery", "Body"];
        // The plain actions (not the *_unsil variants), shoot1 of the three shots; no rack clip for this rig.
        ViewmodelAnimations = new()
        {
            ["idle"] = new($"{Dir}/corroder.glb", 0, "idleAction"),
            ["shoot"] = new($"{Dir}/corroder.glb", 0, "shoot1Action"),
            ["reload"] = new($"{Dir}/corroderreload.glb", 0, "reloadAction"),
            ["draw"] = new($"{Dir}/corroder.glb", 0, "drawAction"),
        };
        WorldModel = $"{Dir}/corroderwm.glb";
        PlayerAnimations = new() { ["idle"] = new(PencilWeapon.RifleHoldPose, 0) };
        PlayerUpperRotation = new();
    }
}

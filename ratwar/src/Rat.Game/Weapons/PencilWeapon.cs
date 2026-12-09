namespace Rat.Game;

/// <summary>
/// The Pencil Pusher (pencil.py): a bolt-action sniper on the USP's arms. Wildly inaccurate from the hip, perfectly
/// accurate once scoped (right mouse); 60 damage, one shot a second, and the bolt is worked after every shot (which
/// kicks you out of the scope). Pencil.glb is the scout rig with its own named actions; the rack is a separate file.
/// </summary>
public partial class PencilWeapon : UspWeapon
{
    public const string Dir = "models/arms/new folder/pencil";
    /// <summary>The rat's two-handed pose for a long gun.</summary>
    public const string RifleHoldPose = "animations/poses/rifle/rifleidle.glb";

    public PencilWeapon()
    {
        DisplayName = "Pencil Pusher";
        Icon = "textures/icons/pencil/pencil.png";
        MagazineSize = 5;
        DrawSpeed = 1f;
        Primary.FireInterval = 1f;
        Primary.FireSound = "audio/guns/pencil/sniper-rifle-shot-fx.wav";
        // A sniper's crack: about +7 dB, full volume out to 10 m, heard across the map.
        Primary.FireGain = 4f;
        Primary.FireMinDistance = 10f;
        Primary.FireMaxDistance = 300f;
        // Bad from the hip; the scope (below) takes it to perfect.
        Primary.SpreadMin = 6f;
        Primary.SpreadMax = 15f;
        Primary.SpreadPerShot = 3f;
        Primary.SpreadRecovery = 5f;
        Primary.SpreadRecoveryDelay = 0.15f;
        // A huge, mostly vertical kick that settles slowly, still coming down through the rack.
        Primary.RecoilPitch = 14f;
        Primary.RecoilYaw = 3f;
        Primary.RecoilMax = 20f;
        Primary.RecoilKickSpeed = 220f;
        Primary.RecoilRecovery = 14f;
        Primary.Projectiles = [new WeaponProjectile { Damage = 60f }];

        HasScope = true;
        // Pulled back a little from the eyepiece bone: a scope is looked into, not from its rim.
        ViewmodelScopeBone = "v_weapon.scout_scope";
        ViewmodelScopeOffset = new(0f, 0f, 1.5f);
        ScopeTime = 0.25f;
        ScopeFov = 10f;
        ScopeAccuracyMultiplier = 0f;
        ScopeZoomInSound = "audio/guns/pencil/sniper_zoomin.wav";
        ScopeZoomOutSound = "audio/guns/pencil/sniper_zoomout.wav";

        ViewmodelMuzzleBone = "v_weapon.scout__Muzzle";
        ViewmodelGunModel = $"{Dir}/pencil.glb";
        ViewmodelGunSkin = 0;
        ViewmodelAnimations = new()
        {
            ["idle"] = new($"{Dir}/pencil.glb", 0, "Idle"),
            ["shoot"] = new($"{Dir}/pencil.glb", 0, "Shoot"),
            ["reload"] = new($"{Dir}/pencil.glb", 0, "Reload"),
            ["draw"] = new($"{Dir}/pencil.glb", 0, "DrawAction"),
            ["rack"] = new($"{Dir}/sniperrackanim.glb", 0, "Rack"),
        };
        ViewmodelOneShotStates = ["shoot", "reload", "draw", "rack"];
        WorldModel = $"{Dir}/wm_pencil.glb";
        PlayerAnimations = new() { ["idle"] = new(RifleHoldPose, 0) };
        PlayerUpperRotation = new();
    }
}

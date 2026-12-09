namespace Rat.Game;

/// <summary>
/// The Farm Sweeper (farm_sweeper.py): a double barrel. Nine pellets a shot sharing 100 damage, so a full body hit
/// kills; two shells, then reload. Alt fire lets both barrels go at once: twice the load, a harder kick, an 8 m/s
/// shove back along the aim (a floor shot launches you) and gibs thrown at 14 m/s; with one shell left it fires that
/// one normally. The gun comes from FarmSweeperArms.glb (its leftover Pencil scope meshes left out). No world model
/// of its own yet: others see the USP.
/// </summary>
public partial class FarmSweeperWeapon : UspWeapon
{
    public const string File = "models/arms/new folder/farm sweeper/farmsweeperarms.glb";
    public const string SoundDir = "audio/guns/farmsweeper";

    public FarmSweeperWeapon()
    {
        DisplayName = "Farm Sweeper";
        Icon = "textures/icons/farm/farm.png";
        MagazineSize = 2;
        DrawSpeed = 1f;
        Primary = Barrels(loads: 1);
        // Recoil in step with the 0.4 s Shoot animation: peaks ~25 ms after the shot, level again at pitch / recovery.
        Primary.RecoilPitch = 14f;
        Primary.RecoilYaw = 4f;
        Primary.RecoilMax = 28f;
        Primary.RecoilKickSpeed = 700f;
        Primary.RecoilRecovery = 35f;

        AltFire = Barrels(loads: 2);
        AltFire.AmmoPerShot = 2;
        AltFire.FallbackToPrimary = true;
        AltFire.RecoilPitch = 18f;
        AltFire.RecoilYaw = 5f;
        AltFire.RecoilMax = 36f;
        AltFire.RecoilKickSpeed = 700f;
        AltFire.RecoilRecovery = 45f;
        AltFire.SelfKnockback = 8f;
        // Both barrels: about +4.5 dB, soft-clipped, carrying further.
        AltFire.FireGain = 3f;
        AltFire.FireMaxDistance = 220f;
        foreach (var load in AltFire.Projectiles) load.GibPush = 14f;

        HandlingSounds =
        [
            new("reload", 12, $"{SoundDir}/open.wav"),
            new("reload", 30, $"{SoundDir}/load.wav"),
            new("reload", 45, $"{SoundDir}/load.wav"),
            new("reload", 62, $"{SoundDir}/close.wav"),
        ];

        // Seen through the Blender camera it was animated with (50 mm, 36 mm sensor: 39.6 degrees across), 0.3986 m
        // behind the rig, then 3 cm lower; it sways about the grip, about 0.7 m out.
        ViewmodelFov = 39.5978f;
        ViewmodelOffset = new(0f, -0.03f, -0.3986f);
        SwayPivot = new(0f, -0.08f, -0.70f);
        ViewmodelGunModel = File;
        ViewmodelGunSkin = 0;
        ViewmodelGunNodes = ["Barrel", "GunBody", "Shell1", "Shell2"];
        ViewmodelAnimations = new()
        {
            ["idle"] = new(File, 0, "Idle"),
            ["shoot"] = new(File, 0, "Shoot"),
            ["reload"] = new(File, 0, "Reload"),
            ["draw"] = new(File, 0, "Equip"),
        };
        // From the barrel bone to the middle of the barrels' mouth (estimated from the model).
        ViewmodelMuzzleBone = "v_weapon_barrel";
        ViewmodelMuzzleOffset = new(0f, 0.70f, -8.22f);
        PlayerAnimations = new() { ["idle"] = new(PencilWeapon.RifleHoldPose, 0) };
        PlayerUpperRotation = new();
    }

    /// <summary>A shot of <paramref name="loads"/> 12-gauge loads: 9 pellets each within 4 degrees of the aim, 100
    /// damage a load.</summary>
    static WeaponFireMode Barrels(int loads) => new()
    {
        Trigger = TriggerMode.Semi,
        FireInterval = 0.3f,
        SpreadMin = 0.4f,
        SpreadMax = 3.5f,
        SpreadPerShot = 0.75f,
        SpreadRecovery = 6f,
        SpreadRecoveryDelay = 0.12f,
        FireSound = $"{SoundDir}/shot.wav",
        Projectiles = Enumerable.Range(0, loads)
            .Select(_ => new WeaponProjectile { Damage = 100f, Pellets = 9, PelletSpread = 4f, ImpactSize = 0.5f })
            .ToList(),
    };
}

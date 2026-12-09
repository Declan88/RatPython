using Rat.Assets;
using Rat.Particles;

namespace Rat.Game;

/// <summary>
/// The Gouda Gun (gouda_gun.py): a USP rebuilt as a cheese raygun on the same rig. Slower shots that barely hurt on
/// their own but explode where they land: a torso hit is about 5 direct + 17 splash, five body shots to kill. Laser
/// tracer. The arms still come from pistol.glb; the gun is its own file with body, cheese, glass dome and text.
/// </summary>
public partial class GoudaGunWeapon : UspWeapon
{
    public const string Dir = "models/arms/new folder/gouda";
    /// <summary>Everything this gun does glows this colour.</summary>
    static ParticleColorRange Yellow => new(new(255, 210, 30), new(255, 245, 120));

    public GoudaGunWeapon()
    {
        DisplayName = "Gouda Gun";
        Icon = "textures/icons/gouda/gouda.png";
        Primary.FireInterval = 0.23f;
        Primary.FireSound = "audio/guns/gouda/goudablast.wav";
        // Every landed shot also splashes the rat it hit, measured from the blast to its centre.
        Primary.Projectiles =
        [
            new WeaponProjectile
            {
                Damage = 5f,
                TracerStyle = LaserTracer.StaticClass,
                Explosion = new WeaponExplosion { Radius = 3f, Damage = 19f, SelfDamageFraction = 0.5f, PushSpeed = 10f },
                ImpactParticle = "bo3_raygun_impact",
                ImpactColors = Yellow,
                TracerSpiral = new BeamSpiral { Color = Yellow.From },
            },
        ];
        // The raygun's own flash, the same yellow, half the USP's size.
        MuzzleParticle = "bo3_raygun_muzzleflash";
        MuzzleColors = Yellow;
        MuzzleSize = 0.35f;
        // The barrel tip is about 16 cm ahead of the USP silencer bone.
        ViewmodelMuzzleOffset = new(-0.03f, -1.02f, -7.84f);
        ViewmodelGunModel = $"{Dir}/gouda_anims.glb";
        ViewmodelGunSkin = 0;
        ViewmodelGunNodes = ["GoudaGun_Body", "GoudaGun_Cheese", "GoudaGun_Glass", "GoudaGun_Text"];
        // The body is a hard cut-out and the glass see-through; the text shares the body's material but keeps its own.
        ViewmodelAlphaModes = new() { ["RefBake"] = AlphaModeKind.Mask, ["Glass"] = AlphaModeKind.Blend };
        ViewmodelNodeAlphaModes = new() { ["GoudaGun_Text"] = null };
        // Its own idle and shoot, baked for this rigidly weighted mesh (the USP's swept it sideways); the USP's reload
        // and draw still fit.
        ViewmodelAnimations["idle"] = new($"{Dir}/gouda_idle.glb", 0);
        ViewmodelAnimations["shoot"] = new($"{Dir}/gouda_fire.glb", 0);
        WorldModel = $"{Dir}/wm_gouda.glb";
        WorldModelNodes = ["Gouda_Body", "Gouda_Cheese", "Gouda_Dome", "Gouda_Text"];
        WorldModelAlphaModes = new() { ["RefBake"] = AlphaModeKind.Mask, ["glass/glasswindow007a"] = AlphaModeKind.Blend };
        WorldModelNodeAlphaModes = new() { ["Gouda_Text"] = null };
    }
}

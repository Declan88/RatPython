using Rat.Framework;
using Rat.Particles;
using Rat.Objects;

namespace Rat.Game;

/// <summary>How a fire mode turns the trigger into shots (weapons_base.py's FireMode).</summary>
public enum TriggerMode
{
    /// <summary>One shot per press; holding does nothing more.</summary>
    Semi,
    /// <summary>A shot every frame the trigger is held, paced by the fire interval.</summary>
    Auto,
    /// <summary>The weapon class decides (override <see cref="RatWeapon.ShotsThisFrame"/>): bursts, charge-ups.</summary>
    Custom,
}

/// <summary>
/// One projectile of a shot: a single bullet, or a load of pellets sharing the damage (a shotgun). A fire mode fires
/// one or more of these along the same aim (AltFire.projectiles in the Python game).
/// </summary>
[RatStruct]
public partial class WeaponProjectile
{
    /// <summary>Health a hit takes (a load's pellets share it evenly).</summary>
    [Property] public float Damage = 10f;
    [Property(Min = 0)] public float HeadshotMultiplier = 2f;
    /// <summary>Line traces in one load; more than one spreads them by <see cref="PelletSpread"/>.</summary>
    [Property(Min = 1)] public int Pellets = 1;
    /// <summary>Degrees each pellet strays around the aim.</summary>
    [Property(Min = 0)] public float PelletSpread;
    /// <summary>Meters the trace reaches.</summary>
    [Property(Min = 0)] public float MaxRange = 500f;
    [Property] public ClassRef<DamageType> DamageType = BulletDamage.StaticClass;
    /// <summary>The look of the tracer drawn along each trace.</summary>
    [Property] public ClassRef<TracerStyle> TracerStyle = StreakTracer.StaticClass;
    /// <summary>How hard a killed rat's gibs are thrown away from the shooter (0: they just burst).</summary>
    [Property(Min = 0)] public float GibPush;
    [Property] public float GibPushLift = 0.35f;
    /// <summary>Set off where the trace lands, on top of the direct hit (null: none).</summary>
    [Property] public WeaponExplosion Explosion;
    /// <summary>Scales the impact effect (small pellet holes).</summary>
    [Property(Min = 0)] public float ImpactSize = 1f;
    /// <summary>A particle system played where it lands instead of the surface's bullet impact (null: the usual).</summary>
    [Property] public string ImpactParticle;
    /// <summary>Recolours <see cref="ImpactParticle"/> (null: its own colours).</summary>
    [Property] public ParticleColorRange ImpactColors;
    /// <summary>Sprites wound around the tracer (null: none).</summary>
    [Property] public BeamSpiral TracerSpiral;
}

/// <summary>
/// A blast where a shot lands (explosion.py): damage to every rat inside <see cref="Radius"/>, fading to nothing at
/// the edge, the shooter taking only <see cref="SelfDamageFraction"/> of theirs, and a shove for the gibs of anyone it
/// kills, away from the blast. Walls between the blast and a rat shield it.
/// </summary>
[RatStruct]
public partial class WeaponExplosion
{
    /// <summary>Meters from the blast point.</summary>
    [Property(Min = 0)] public float Radius = 3f;
    /// <summary>Dealt at the centre.</summary>
    [Property(Min = 0)] public float Damage = 10f;
    /// <summary>The share the shooter takes if caught (0: never hurts them, 1: same as anyone).</summary>
    [Property(Min = 0, Max = 1)] public float SelfDamageFraction = 0.5f;
    /// <summary>Damage and push fade linearly to nothing at the edge (false: full strength anywhere inside).</summary>
    [Property] public bool Falloff = true;
    /// <summary>Gib speed (m/s) at the centre, fading the same way, with an upward bias.</summary>
    [Property(Min = 0)] public float PushSpeed = 10f;
    [Property] public float PushLift = 0.35f;
    [Property] public bool BlockedByWalls = true;

    /// <summary>0..1 of the full effect at <paramref name="distance"/> from the centre.</summary>
    public float Strength(float distance) => distance >= Radius ? 0f : Falloff ? 1f - distance / Radius : 1f;
}

/// <summary>
/// One way of firing a weapon: the primary fire, or its alt fire (a second complete mode rather than a list of
/// overrides). Everything a shot reads: trigger, rate, ammo, accuracy, recoil, the projectiles and the sound.
/// </summary>
[RatStruct]
public partial class WeaponFireMode
{
    [Property] public TriggerMode Trigger = TriggerMode.Semi;
    /// <summary>Least seconds between shots (0: as fast as the trigger allows).</summary>
    [Property(Min = 0)] public float FireInterval;
    [Property(Min = 1)] public int AmmoPerShot = 1;
    /// <summary>Short of rounds for this mode: fire a primary shot instead (true) or nothing (false).</summary>
    [Property] public bool FallbackToPrimary = true;

    // Accuracy: shots land in a cone of half-angle "spread" degrees. It rests at SpreadMin, grows by SpreadPerShot
    // each shot (up to SpreadMax) and, once the gun has been quiet for SpreadRecoveryDelay, shrinks back at
    // SpreadRecovery degrees a second.
    [Property(Category = "Accuracy", Min = 0)] public float SpreadMin = 0.4f;
    [Property(Category = "Accuracy", Min = 0)] public float SpreadMax = 4f;
    [Property(Category = "Accuracy", Min = 0)] public float SpreadPerShot = 1f;
    [Property(Category = "Accuracy", Min = 0)] public float SpreadRecovery = 5f;
    [Property(Category = "Accuracy", Min = 0)] public float SpreadRecoveryDelay = 0.15f;

    // Recoil (recoil.py): each shot kicks the view up (and randomly sideways) toward RecoilMax; the kick drains at
    // RecoilRecovery degrees a second and the view chases it at RecoilKickSpeed.
    [Property(Category = "Recoil")] public float RecoilPitch = 1f;
    [Property(Category = "Recoil")] public float RecoilYaw;
    [Property(Category = "Recoil", Min = 0)] public float RecoilMax = 6f;
    [Property(Category = "Recoil", Min = 0)] public float RecoilKickSpeed = 120f;
    [Property(Category = "Recoil", Min = 0)] public float RecoilRecovery = 6f;
    /// <summary>Speed the shooter is thrown back from the aim (rocket jumps).</summary>
    [Property(Category = "Recoil", Min = 0)] public float SelfKnockback;

    /// <summary>The animation state a shot plays ("shoot" when the weapon has no clip for it).</summary>
    [Property(Category = "Presentation")] public string Animation = "shoot";
    [Property(Category = "Presentation")] public string FireSound;
    [Property(Category = "Presentation")] public float FireVolume = 1f;
    [Property(Category = "Presentation")] public float FireMinDistance = 5f;
    [Property(Category = "Presentation")] public float FireMaxDistance = 160f;
    /// <summary>Louder than <see cref="FireVolume"/> can go: the shot's samples amplified, soft-clipped.</summary>
    [Property(Category = "Presentation", Min = 0)] public float FireGain = 1f;

    [Property] public List<WeaponProjectile> Projectiles = [new WeaponProjectile()];
}

/// <summary>An animation a weapon plays: a glb, which of its skins (rigs) the clip animates, or an exact clip name.</summary>
[RatStruct]
public partial class WeaponClip
{
    [Property] public string Path;
    [Property] public int Skin = 1;
    /// <summary>An exact animation name (files holding several actions for one rig); null for the skin's first.</summary>
    [Property] public string Clip;

    public WeaponClip() { }

    public WeaponClip(string path, int skin = 1, string clip = null)
    {
        Path = path;
        Skin = skin;
        Clip = clip;
    }
}

/// <summary>A gun-handling sound (clip out, slide release) played when an animation state reaches a frame.</summary>
[RatStruct]
public partial class HandlingSound
{
    /// <summary>The viewmodel state it belongs to: "reload", "draw", "rack"...</summary>
    [Property] public string State = "reload";
    /// <summary>The frame of that state's clip (at the weapon's HandlingFps) it plays on.</summary>
    [Property(Min = 0)] public float Frame;
    [Property] public string Sound;

    public HandlingSound() { }
    public HandlingSound(string state, float frame, string sound) => (State, Frame, Sound) = (state, frame, sound);
}

using System.Numerics;
using System.Text.RegularExpressions;
using Rat.Audio;
using Rat.Core;
using Rat.Framework;
using Rat.Particles;

namespace Rat.Game;

/// <summary>
/// The particles of shooting, driven by <see cref="ShotEvents"/>: a muzzle flash per shot (drawn over the scene on the
/// local first-person gun, riding it as it moves), and per pellet a tracer spiral if its projectile has one and an
/// impact where it struck the level, the weapon's own or the surface's bullet impact, with a sound for the surface.
/// Hits on characters get no impact (their wounds are the gore's business).
/// </summary>
public partial class ShotEffects : WorldSubsystem
{
    /// <summary>Metres within which an impact is at full volume, and past which it is silent.</summary>
    public float ImpactSoundMin = 3f, ImpactSoundMax = 60f;

    ShotEvents _events;
    ParticleWorld _particles;

    public static ShotEffects Of(World world) => world?.GetSubsystem<ShotEffects>();

    public override void Initialize() => RatParticles.EnsureLoaded();

    public override void OnWorldBeginPlay()
    {
        _particles = ParticleWorld.Of(World);
        if (_particles != null)
        {
            _particles.GroupLimits[RatParticles.ImpactGroup] = RatParticles.MaxImpactEffects;
            _particles.GroupLimits[RatParticles.SpiralGroup] = RatParticles.MaxSpirals;
        }
        _events = ShotEvents.Of(World);
        if (_events != null) _events.ShotFired += OnShot;
    }

    public override void Deinitialize()
    {
        if (_events != null) _events.ShotFired -= OnShot;
        _events = null;
        _particles = null;
    }

    /// <summary>The local player's view, if there is one (for the spiral's near end, and the first-person flash).</summary>
    PlayerCameraManager LocalCamera()
    {
        foreach (var player in World.GameInstance?.LocalPlayers ?? [])
            if (player.PlayerController?.PlayerCameraManager is { } pcm) return pcm;
        return null;
    }

    void OnShot(Shot shot)
    {
        if (_particles == null) return;
        var camera = LocalCamera();
        Vector3? eye = camera?.CameraCache.Location;
        foreach (var pellet in shot.Pellets)
        {
            var projectile = pellet.Projectile;
            if (projectile.TracerSpiral is { } spiral)
                _particles.SpawnBeamSpiral(shot.Muzzle, pellet.End, spiral, RatParticles.SpiralGroup, eye);
            if (pellet.HasHit && pellet.Victim == null) Impact(shot.Weapon, projectile, pellet.Hit);
        }
        MuzzleFlash(shot, camera);
    }

    /// <summary>The weapon's impact effect (or the surface's) and the surface's sound where a trace struck.</summary>
    public void Impact(RatWeapon weapon, WeaponProjectile projectile, in PhysicsHit hit)
    {
        PlayImpactSound(weapon, hit);
        if (projectile?.ImpactParticle is { } own)
        {
            _particles?.SpawnSurface(own, hit.Position, hit.Normal,
                new ParticleSpawnOptions { Colors = projectile.ImpactColors?.Pair, Size = projectile.ImpactSize }, RatParticles.ImpactGroup);
            return;
        }
        if (RatParticles.ImpactFor(hit.PhysicalMaterial) is { } name)
            _particles?.SpawnSurface(name, hit.Position, hit.Normal,
                new ParticleSpawnOptions { Size = RatParticles.ImpactSize * (projectile?.ImpactSize ?? 1f) }, RatParticles.ImpactGroup);
    }

    void PlayImpactSound(RatWeapon weapon, in PhysicsHit hit)
    {
        if (ImpactSounds.Pick(hit.PhysicalMaterial) is not { } sound) return;
        GameplayStatics.PlaySoundAtLocation(World, sound, hit.Position, new SoundParams
        {
            Attenuation = new SoundAttenuation(ImpactSoundMin, ImpactSoundMax, SoundFalloff.Inverse),
            // One impact voice per gun: its next impact takes over the last one's.
            Concurrency = weapon != null ? (weapon, "impact") : null,
        });
    }

    /// <summary>
    /// The weapon's flash at the muzzle, pointed along the shot. On the local player's first-person gun it's an
    /// overlay (drawn just before the gun, with its projection) that follows the muzzle and turns with the view;
    /// otherwise it follows the gun in the rat's hand.
    /// </summary>
    void MuzzleFlash(Shot shot, PlayerCameraManager camera)
    {
        var weapon = shot.Weapon;
        if (string.IsNullOrEmpty(weapon.MuzzleParticle)) return;
        var owner = weapon.OwnerCharacter;
        bool firstPerson = owner != null && camera != null && (owner.Controller as PlayerController)?.PlayerCameraManager == camera && owner.ViewModel.IsShown;
        var options = new ParticleSpawnOptions
        {
            Colors = weapon.MuzzleColors?.Pair,
            Size = weapon.MuzzleSize,
            OffsetScale = weapon.MuzzleOffsetScale,
            Overlay = firstPerson,
        };
        var up = Vector3.UnitY;
        if (firstPerson)
        {
            up = camera.CameraCache.Up;
            options.Follow = () =>
            {
                var view = camera.CameraCache;
                return owner.ViewModel.MuzzleLocation(weapon, view.Location, view.Forward);
            };
            options.FollowFrame = () => (camera.CameraCache.Forward, camera.CameraCache.Up);
        }
        else if (owner != null)
            options.Follow = () => owner.PlayerModel.WeaponMuzzle(weapon);
        _particles.Spawn(weapon.MuzzleParticle, shot.Muzzle, shot.Aim, up, options);
    }

    /// <summary>Bullet impact sounds by surface (bullet_impact_sounds.py): the sets in audio/effects/impacts, found by
    /// file name ("concrete_impact_bullet3.wav"), with the surfaces that have no set of their own mapped to the
    /// nearest-sounding one.</summary>
    public static class ImpactSounds
    {
        public const string Folder = "audio/effects/impacts";
        public const string DefaultSet = "concrete";

        static readonly Dictionary<string, string> SurfaceSets = new(StringComparer.OrdinalIgnoreCase)
        {
            ["concrete"] = "concrete", ["tile"] = "tile", ["sand"] = "sand",
            ["chainlink"] = "metal_sheet", ["duct"] = "metal_sheet", ["metal"] = "metal_sheet", ["metalgrate"] = "metal_sheet",
            ["ladder"] = "metal_solid",
            ["dirt"] = "sand", ["grass"] = "sand", ["gravel"] = "sand", ["mud"] = "sand", ["snow"] = "sand",
            ["wade"] = "underwater", ["slosh"] = "underwater",
            ["wood"] = "wood_solid", ["woodpanel"] = "wood_box",
        };

        static Dictionary<string, List<string>> _sets;

        static Dictionary<string, List<string>> Sets()
        {
            if (_sets != null) return _sets;
            var sets = new Dictionary<string, List<string>>();
            var pattern = new Regex(@"^(.+)_impact_bullet\d+$", RegexOptions.IgnoreCase);
            foreach (var file in Vfs.ListFiles(Folder, ".wav").Order())
                if (pattern.Match(Path.GetFileNameWithoutExtension(file)) is { Success: true } m)
                {
                    var key = m.Groups[1].Value.ToLowerInvariant();
                    if (!sets.TryGetValue(key, out var list)) sets[key] = list = new();
                    list.Add(file);
                }
            return _sets = sets;
        }

        /// <summary>A random sound for the surface (unknown or unset: concrete); null if there are none at all.</summary>
        public static string Pick(string surface, Random random = null)
        {
            var sets = Sets();
            var set = surface != null && SurfaceSets.TryGetValue(surface, out var s) ? s : DefaultSet;
            if (!sets.TryGetValue(set, out var choices) || choices.Count == 0)
                if (!sets.TryGetValue(DefaultSet, out choices) || choices.Count == 0) return null;
            return choices[(random ?? Random.Shared).Next(choices.Count)];
        }
    }
}

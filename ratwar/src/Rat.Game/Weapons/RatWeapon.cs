using System.Numerics;
using Rat.Assets;
using Rat.Audio;
using Rat.Framework;
using Rat.Particles;
using Rat.Objects;

namespace Rat.Game;

/// <summary>
/// Base for RatWar's guns (weapons_base.py), carried in a <see cref="WeaponInventoryComponent"/>. A weapon is data
/// (its <see cref="Primary"/> and optional <see cref="AltFire"/> modes, magazine, clips) plus this shared logic:
///
/// - Trigger: <see cref="ShotsThisFrame"/> turns presses and holding into shots per the mode's trigger.
/// - Firing: <see cref="Fire"/> traces each projectile's pellets from the owner's eye within the current spread,
///   kicks the owner's recoil, applies the damage (authority; a client's shot goes to the host as a claim, see
///   RatWeapon.Net.cs) and announces the shot on <see cref="ShotEvents"/>.
/// - Ammo: a magazine that reloads itself when empty; the draw, reload and bolt rack take as long as their
///   animation clips (read from the glb files), so changing an animation changes the timing with it.
///
/// Subclasses set their stats in the constructor and override the virtuals for unusual behaviour.
/// </summary>
public partial class RatWeapon : Actor
{
    [Property(Category = "Weapon")] public string DisplayName = "Weapon";
    /// <summary>Kill feed and weapon HUD icon.</summary>
    [Property(Category = "Weapon")] public string Icon;
    /// <summary>Rounds per magazine; 0 or less: no ammo (never reloads).</summary>
    [Property(Category = "Ammo")] public int MagazineSize = 12;
    /// <summary>Plays the draw this many times faster (and the weapon is ready that much sooner).</summary>
    [Property(Category = "Handling", Min = 0.01)] public float DrawSpeed = 1f;
    [Property(Category = "Firing")] public WeaponFireMode Primary = new();
    /// <summary>The second fire button's mode; null when the weapon has none.</summary>
    [Property(Category = "Firing")] public WeaponFireMode AltFire;
    /// <summary>First-person animation clips by state: idle, shoot, reload, draw, rack (bolt action)...</summary>
    [Property(Category = "Animation")] public Dictionary<string, WeaponClip> ViewmodelAnimations = new();
    /// <summary>Handling sounds by animation state and frame (played by <see cref="CombatSounds"/>).</summary>
    [Property(Category = "Sound")] public List<HandlingSound> HandlingSounds = new();
    /// <summary>Frames per second the handling sounds' frames are counted in (the clips' export rate).</summary>
    [Property(Category = "Sound", Min = 1)] public float HandlingFps = 30f;
    [Property(Category = "Sound", Min = 0)] public float HandlingVolume = 1f;
    [Property(Category = "Sound")] public SoundAttenuation HandlingAttenuation = new(1f, 6f);
    /// <summary>The particle system flashed at the muzzle on every shot (null: none).</summary>
    [Property(Category = "Effects")] public string MuzzleParticle = "muzzle_pistols";
    /// <summary>Recolours the flash (null: the system's own colours).</summary>
    [Property(Category = "Effects")] public ParticleColorRange MuzzleColors = new(new(255, 180, 0), new(255, 235, 180));
    /// <summary>Scales the whole flash.</summary>
    [Property(Category = "Effects", Min = 0)] public float MuzzleSize = 0.7f;
    /// <summary>Scales the system's own offsets of its particles from the muzzle (0: all on it).</summary>
    [Property(Category = "Effects", Min = 0)] public float MuzzleOffsetScale;

    public int Ammo { get; set; }
    public bool IsReloading { get; private set; }
    public bool IsEquipped { get; private set; }
    public bool IsDrawing => Now < _drawEndsAt;
    /// <summary>Working the bolt after a shot (only weapons with a "rack" clip).</summary>
    public bool IsRacking => _rackPending || Now < _rackEndsAt;
    /// <summary>The animation state the last shot played.</summary>
    public string ShotState { get; private set; } = "shoot";
    public RatCharacter OwnerCharacter => Owner as RatCharacter;
    /// <summary>The handling animation started last (draw, a shot's state, reload, rack), and a count that goes up
    /// each time one starts: the first-person and world models play from these, restarting a repeated shot.</summary>
    public string Action { get; private set; } = "idle";
    public int ActionCount { get; private set; }

    void StartAction(string state)
    {
        Action = state;
        ActionCount++;
    }

    /// <summary>Spread and pellet scatter come from here; tests can make it predictable.</summary>
    public Random Random = Random.Shared;

    double _lastFire = double.NegativeInfinity, _drawEndsAt, _reloadEndsAt, _shotEndsAt, _rackEndsAt;
    float _spreadAtLastShot = -1;
    bool _reloadQueued, _rackPending;
    readonly Dictionary<string, float> _clipTimes = new();

    public RatWeapon()
    {
        PrimaryActorTick.CanEverTick = true;
        PrimaryActorTick.Group = TickGroup.PostPhysics;   // aims from where movement left the owner this frame
        Replicates = true;
    }

    double Now => World?.TimeSeconds ?? 0;

    public override void BeginPlay()
    {
        base.BeginPlay();
        Ammo = MagazineSize;
    }

    // ------------------------------------------------------------------ clips

    public bool HasClip(string state) => ViewmodelAnimations.ContainsKey(state);

    /// <summary>Seconds the state's clip plays for (0 without one); the draw is sped up by <see cref="DrawSpeed"/>.</summary>
    public float ClipTime(string state)
    {
        if (_clipTimes.TryGetValue(state, out var t)) return t;
        t = 0;
        if (ViewmodelAnimations.TryGetValue(state, out var clip) && !string.IsNullOrEmpty(clip.Path))
            t = GltfLoader.FindClip(clip.Path, clip.Skin, clip.Clip)?.Duration ?? 0;
        if (state == "draw") t /= DrawSpeed;
        return _clipTimes[state] = t;
    }

    // ------------------------------------------------------------------ equipping

    /// <summary>Takes the weapon out: the draw plays (no firing or reloading until it ends).</summary>
    public virtual void Equip()
    {
        IsEquipped = true;
        _drawEndsAt = Now + ClipTime("draw");
        StartAction("draw");
        ShotEvents.Of(World)?.RaiseEquipped(this);
    }

    /// <summary>
    /// Puts it away. A reload in progress is lost (the magazine keeps what it had); a bolt still to be worked stays
    /// owed, so it racks again when drawn.
    /// </summary>
    public virtual void Unequip()
    {
        if (IsEquipped) ShotEvents.Of(World)?.RaiseUnequipped(this);
        IsEquipped = false;
        IsReloading = false;
        _reloadQueued = false;
        _rackPending = IsRacking;
        _rackEndsAt = 0;
        _drawEndsAt = 0;
        ResetScope();
    }

    /// <summary>A fresh life: no reload, rack, spread or fire timing carried over.</summary>
    public virtual void ResetState()
    {
        IsReloading = _reloadQueued = _rackPending = false;
        _rackEndsAt = _shotEndsAt = 0;
        _lastFire = double.NegativeInfinity;
        _spreadAtLastShot = -1;
        ShotState = "shoot";
        StartAction("idle");
        ResetScope();
    }

    // ------------------------------------------------------------------ firing

    WeaponFireMode ModeFor(bool alt) => alt && AltFire != null ? AltFire : Primary;

    /// <summary>Which mode a shot asked for as <paramref name="alt"/> fires in: alt, primary, or none (null).</summary>
    bool? FiringAlt(bool alt)
    {
        if (!alt || AltFire == null) return false;
        if (MagazineSize > 0 && Ammo < AltFire.AmmoPerShot) return AltFire.FallbackToPrimary ? false : null;
        return true;
    }

    public virtual bool CanFire(bool alt = false)
    {
        if (IsReloading || IsDrawing || IsRacking) return false;
        if (MagazineSize > 0 && Ammo <= 0) return false;
        if (FiringAlt(alt) is not { } useAlt) return false;
        return Now - _lastFire >= ModeFor(useAlt).FireInterval - 1e-9;
    }

    /// <summary>How many shots to try this frame: Semi fires per press, Auto every frame it's held (the fire interval
    /// paces it). Override for <see cref="TriggerMode.Custom"/>.</summary>
    public virtual int ShotsThisFrame(int presses, bool held, bool alt = false)
    {
        if (alt && AltFire == null) return 0;
        return ModeFor(alt).Trigger switch
        {
            TriggerMode.Auto => held ? 1 : 0,
            TriggerMode.Semi => presses,
            _ => 0,
        };
    }

    /// <summary>How far a primary load's pellets stray around the aim (0 for a single bullet): the crosshair adds it
    /// to the spread.</summary>
    public float PelletSpread => Primary.Projectiles.Where(p => p.Pellets > 1).Select(p => p.PelletSpread).DefaultIfEmpty(0f).Max();

    /// <summary>The cone half-angle (degrees) the next shot would land in.</summary>
    public virtual float SpreadDegrees()
    {
        var p = Primary;
        float last = _spreadAtLastShot < 0 ? p.SpreadMin : _spreadAtLastShot;
        double quiet = Now - _lastFire - p.SpreadRecoveryDelay;
        return MathF.Max(p.SpreadMin, last - p.SpreadRecovery * (float)Math.Max(0, quiet)) * ScopeSpreadScale;
    }

    /// <summary>
    /// Pulls the trigger from <paramref name="origin"/> along <paramref name="aim"/> (a unit vector). Returns the
    /// shot, or null when the weapon wasn't ready (fire rate, reloading, drawing, empty).
    /// </summary>
    public virtual Shot Fire(Vector3 origin, Vector3 aim, bool alt = false)
    {
        if (!CanFire(alt) || FiringAlt(alt) is not { } useAlt) return null;
        var mode = ModeFor(useAlt);
        float spread = SpreadDegrees();
        _lastFire = Now;
        if (MagazineSize > 0) Ammo -= mode.AmmoPerShot;
        _spreadAtLastShot = MathF.Min(mode.SpreadMax, spread + mode.SpreadPerShot);
        ShotState = HasClip(mode.Animation) ? mode.Animation : "shoot";
        _shotEndsAt = Now + ClipTime(ShotState);
        StartAction(ShotState);
        // A bolt action works the bolt once the shot's animation is done, unless the magazine is empty (the
        // reload works it instead).
        _rackPending = HasClip("rack") && (MagazineSize <= 0 || Ammo > 0);

        var shot = new Shot { Weapon = this, Mode = mode, Alt = useAlt, Origin = origin, Aim = aim, Spread = spread, Muzzle = MuzzleLocation(origin, aim) };
        var aimed = SpreadDirection(aim, spread);
        foreach (var projectile in mode.Projectiles)
        {
            int count = Math.Max(1, projectile.Pellets);
            float share = projectile.Damage / count;
            for (int i = 0; i < count; i++)
            {
                var direction = count > 1 ? SpreadDirection(aimed, projectile.PelletSpread) : aimed;
                shot.Pellets.Add(TracePellet(origin, direction, projectile, share));
            }
        }

        // After the traces: the shot went where the eye pointed; the kick moves the view for the next one.
        if (OwnerCharacter?.Controller is RatPlayerController pc) pc.Recoil.Kick(mode, Random);
        if (mode.SelfKnockback > 0) OwnerCharacter?.LaunchCharacter(-aim * mode.SelfKnockback);

        var events = ShotEvents.Of(World);
        events?.RaiseShot(shot);
        ApplyHits(shot, events, apply: HasAuthority);
        SendShot(shot);
        return shot;
    }

    /// <summary>
    /// Where the bullets visibly come out for a shot from <paramref name="eye"/> along <paramref name="aim"/>: the
    /// first-person gun's muzzle while it's on screen, else the world model's in the hand, else a point just off the
    /// eye, down and to the right where a held gun would be (app.py's fallback with no gun posed).
    /// </summary>
    public virtual Vector3 MuzzleLocation(Vector3 eye, Vector3 aim)
    {
        if (OwnerCharacter is { } owner)
        {
            if (owner.ViewModel.MuzzleLocation(this, eye, aim) is { } fp) return fp;
            if (owner.PlayerModel.WeaponMuzzle(this) is { } wm) return wm;
        }
        var right = Vector3.Cross(aim, Vector3.UnitY);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.UnitX;
        var up = Vector3.Cross(right, aim);
        return eye + aim * 0.6f + right * 0.14f - up * 0.12f;
    }

    /// <summary>One bullet or pellet: the first wall, prop or character hitbox along the trace. A character hit is a
    /// headshot if the same line also passes through that character's head box.</summary>
    protected virtual ShotPellet TracePellet(Vector3 origin, Vector3 direction, WeaponProjectile projectile, float damage)
    {
        var end = origin + direction * projectile.MaxRange;
        var pellet = new ShotPellet { Projectile = projectile, Direction = direction, End = end, Damage = damage };
        var physics = PhysicsScene.Of(World);
        if (physics == null || !physics.LineTrace(origin, end, out var hit, RatCollision.WeaponTrace, ignore: Owner)) return pellet;
        pellet.HasHit = true;
        pellet.Hit = hit;
        pellet.End = hit.Position;
        if ((hit.Channel & RatCollision.Hitbox) != 0 && hit.Actor is { } victim)
        {
            pellet.Victim = victim;
            pellet.Headshot = physics.LineTrace(origin, end, out var head, RatCollision.Head, ignore: Owner) && head.Actor == victim;
            if (pellet.Headshot) pellet.Damage *= projectile.HeadshotMultiplier;
        }
        return pellet;
    }

    /// <summary>
    /// Damages everyone the shot hit, once each with all their pellets added up, then sets off the explosions of the
    /// pellets that landed. A kill throws the gibs away from the shooter (the projectile's GibPush) or from the blast
    /// via the damage direction. One hit event per rat, carrying the direct and splash damage. Without
    /// <paramref name="apply"/> (a client's own shot) nothing is damaged: the hit events carry what it probably did.
    /// </summary>
    protected virtual void ApplyHits(Shot shot, ShotEvents events, bool apply = true)
    {
        var instigator = OwnerCharacter?.Controller;
        var results = new Dictionary<Actor, (float Direct, float Splash, bool Headshot, Vector3 Position)>();
        foreach (var (victim, (amount, headshot, first)) in shot.DamageByVictim())
        {
            var projectile = first.Projectile;
            var away = first.End - shot.Origin;
            var push = away.LengthSquared() > 1e-6f ? Vector3.Normalize(Vector3.Normalize(away) + new Vector3(0, projectile.GibPushLift, 0)) : Vector3.Zero;
            var e = new DamageEvent(projectile.DamageType)
            {
                HitLocation = first.End,
                Direction = push * projectile.GibPush,
                HitComponent = first.Hit.Component,
                HitBone = headshot ? "head" : null,
            };
            float dealt = Deal(victim, amount, e, instigator, apply);
            results[victim] = (dealt, 0f, headshot, first.End);
        }
        foreach (var pellet in shot.Pellets)
        {
            if (pellet.Projectile.Explosion is not { } explosion || !pellet.HasHit) continue;
            var origin = pellet.Hit.Position + pellet.Hit.Normal * 0.1f;   // just off the surface
            foreach (var (rat, amount, push) in ExplosionHits(explosion, origin).ToList())
            {
                var e = new DamageEvent(pellet.Projectile.DamageType) { HitLocation = origin, Direction = push };
                float dealt = Deal(rat, amount, e, instigator, apply);
                if (rat == Owner) continue;   // your own splash is no hit
                var r = results.TryGetValue(rat, out var had) ? had : (0f, 0f, false, rat.ActorLocation);
                results[rat] = (r.Item1, r.Item2 + dealt, r.Item3, r.Item4);
            }
        }
        foreach (var (victim, r) in results)
            if (r.Direct + r.Splash > 0) events?.RaiseHit(new ShotHit(shot, victim, r.Direct, r.Headshot, r.Position, r.Splash));
    }

    /// <summary>The rats <paramref name="explosion"/> at <paramref name="origin"/> reaches (alive, in the radius, not
    /// behind a wall), with the damage each takes (the shooter only their share) and the push on their gibs.</summary>
    public IEnumerable<(RatCharacter Rat, float Damage, Vector3 Push)> ExplosionHits(WeaponExplosion explosion, Vector3 origin)
    {
        var physics = PhysicsScene.Of(World);
        foreach (var rat in World?.GetActors<RatCharacter>() ?? [])
        {
            if (rat.IsDead) continue;
            var center = rat.ActorLocation;
            var offset = center - origin;
            float distance = offset.Length();
            float strength = explosion.Strength(distance);
            if (strength <= 0) continue;
            if (explosion.BlockedByWalls && physics != null && physics.LineTrace(origin, center, out _, CollisionChannels.WorldStatic)) continue;
            var direction = distance > 1e-4f ? offset / distance : Vector3.UnitY;
            direction = Vector3.Normalize(direction + new Vector3(0, explosion.PushLift, 0));
            float damage = explosion.Damage * strength * (rat == Owner ? explosion.SelfDamageFraction : 1f);
            yield return (rat, damage, direction * explosion.PushSpeed * strength);
        }
    }

    /// <summary><paramref name="direction"/> turned by a random angle within a cone of half-angle
    /// <paramref name="degrees"/>, uniform over the cone's cross-section.</summary>
    protected Vector3 SpreadDirection(Vector3 direction, float degrees)
    {
        direction = Vector3.Normalize(direction);
        if (degrees <= 0) return direction;
        var up = MathF.Abs(direction.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        var right = Vector3.Normalize(Vector3.Cross(direction, up));
        var trueUp = Vector3.Cross(right, direction);
        float polar = degrees * MathF.PI / 180f * MathF.Sqrt(Random.NextSingle());
        float azimuth = Random.NextSingle() * 2f * MathF.PI;
        var offset = right * MathF.Cos(azimuth) + trueUp * MathF.Sin(azimuth);
        return Vector3.Normalize(direction * MathF.Cos(polar) + offset * MathF.Sin(polar));
    }

    // ------------------------------------------------------------------ reloading

    /// <summary>
    /// Starts a reload if the magazine isn't full and the weapon isn't busy. One asked for while a shot's animation is
    /// still playing waits for it. Returns whether one started.
    /// </summary>
    public virtual bool StartReload()
    {
        if (MagazineSize <= 0 || IsReloading || IsDrawing || Ammo >= MagazineSize) return false;
        if (Now < _shotEndsAt)
        {
            _reloadQueued = true;
            return false;
        }
        _reloadQueued = false;
        _rackPending = false;   // working the bolt to reload re-chambers anyway
        _rackEndsAt = 0;
        IsReloading = true;
        _reloadEndsAt = Now + ClipTime("reload");
        StartAction("reload");
        ShotEvents.Of(World)?.RaiseReload(this);
        SendReload();
        return true;
    }

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (!IsEquipped) return;
        UpdateHandling();
        UpdateScope(OwnerCharacter?.WantsToAim == true, deltaSeconds);
        if (OwnerCharacter is { IsDead: false } owner) FireFromOwner(owner);
    }

    /// <summary>Finishes a reload once its clip ends, starts the owed bolt rack, and reloads an empty magazine.</summary>
    protected virtual void UpdateHandling()
    {
        if (IsReloading)
        {
            if (Now < _reloadEndsAt) return;
            IsReloading = false;
            Ammo = MagazineSize;
        }
        if (_rackPending && Now >= _shotEndsAt && !IsDrawing)
        {
            _rackPending = false;
            _rackEndsAt = Now + ClipTime("rack");
            StartAction("rack");
        }
        if (_reloadQueued || (MagazineSize > 0 && Ammo <= 0)) StartReload();
    }

    /// <summary>Fires this frame's shots for the owner's trigger presses, aimed from their eyes.</summary>
    protected virtual void FireFromOwner(RatCharacter owner)
    {
        var (presses, held) = owner.ConsumeTrigger(alt: false);
        var (altPresses, altHeld) = owner.ConsumeTrigger(alt: true);
        int shots = ShotsThisFrame(presses, held), altShots = ShotsThisFrame(altPresses, altHeld, alt: true);
        for (int i = 0; i < shots + altShots; i++)
        {
            owner.GetActorEyesViewPoint(out var eye, out var rotation);
            Fire(eye, Vector3.Transform(-Vector3.UnitZ, rotation), alt: i >= shots);
        }
    }
}

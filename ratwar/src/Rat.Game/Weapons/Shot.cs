using System.Numerics;
using Rat.Framework;

namespace Rat.Game;

/// <summary>One trace of a shot: a bullet, or one pellet of a load.</summary>
public sealed class ShotPellet
{
    public WeaponProjectile Projectile;
    /// <summary>The direction this trace actually went.</summary>
    public Vector3 Direction;
    public bool HasHit;
    public PhysicsHit Hit;
    /// <summary>Where the trace ended: what it hit, or its full range.</summary>
    public Vector3 End;
    /// <summary>The character it struck (a hitbox), or null for level geometry or nothing.</summary>
    public Actor Victim;
    /// <summary>It also passed through that character's head.</summary>
    public bool Headshot;
    /// <summary>What it does to the victim: its share of the load, the headshot multiplier included.</summary>
    public float Damage;
}

/// <summary>One trigger pull that went off: its pellets in trace order (one for an ordinary gun).</summary>
public sealed class Shot
{
    public RatWeapon Weapon;
    public WeaponFireMode Mode;
    public bool Alt;
    /// <summary>Where the traces started (the shooter's eye) and the aim before spread.</summary>
    public Vector3 Origin, Aim;
    /// <summary>Where the bullets visibly come out (tracers and muzzle flashes start here): see
    /// <see cref="RatWeapon.MuzzleLocation"/>.</summary>
    public Vector3 Muzzle;
    /// <summary>The cone half-angle (degrees) the aim was drawn from.</summary>
    public float Spread;
    public readonly List<ShotPellet> Pellets = new();

    /// <summary>What the whole shot did to each character it hit: total damage, whether any pellet was a headshot,
    /// and the first pellet that struck them (game_mode's damage_by_victim).</summary>
    public Dictionary<Actor, (float Damage, bool Headshot, ShotPellet First)> DamageByVictim()
    {
        var tally = new Dictionary<Actor, (float, bool, ShotPellet)>();
        foreach (var p in Pellets)
        {
            if (p.Victim == null) continue;
            tally[p.Victim] = tally.TryGetValue(p.Victim, out var t) ? (t.Item1 + p.Damage, t.Item2 || p.Headshot, t.Item3) : (p.Damage, p.Headshot, p);
        }
        foreach (var k in tally.Keys.ToList())
        {
            var t = tally[k];
            tally[k] = (MathF.Round(t.Item1 * 1e5f) / 1e5f, t.Item2, t.Item3);   // nine pellet shares of 100 add up to 100
        }
        return tally;
    }
}

/// <summary>A shot that hurt someone: for hitmarkers, hit sounds and damage numbers. <see cref="Damage"/> is the
/// direct hit's, <see cref="Splash"/> what its explosions added (either can be 0).</summary>
public readonly record struct ShotHit(Shot Shot, Actor Victim, float Damage, bool Headshot, Vector3 Position, float Splash = 0f)
{
    public float Total => Damage + Splash;
}

/// <summary>
/// Where weapons announce what they do, so effects plug in without weapons knowing about them: tracers, impacts,
/// muzzle flashes, gunshot and handling sounds, hitmarkers and damage numbers all subscribe here.
/// </summary>
public partial class ShotEvents : WorldSubsystem
{
    /// <summary>A shot went off (every pellet traced). Effects for its tracers, impacts and sound.</summary>
    public event Action<Shot> ShotFired;
    /// <summary>A shot damaged a character (once per victim per shot).</summary>
    public event Action<ShotHit> Hit;
    /// <summary>A weapon came out (draw), started reloading, or was put away: handling animations and sounds.</summary>
    public event Action<RatWeapon> Equipped, ReloadStarted, Unequipped;

    public static ShotEvents Of(World world) => world?.GetSubsystem<ShotEvents>();

    internal void RaiseShot(Shot shot) => ShotFired?.Invoke(shot);
    internal void RaiseHit(in ShotHit hit) => Hit?.Invoke(hit);
    internal void RaiseEquipped(RatWeapon w) => Equipped?.Invoke(w);
    internal void RaiseReload(RatWeapon w) => ReloadStarted?.Invoke(w);
    internal void RaiseUnequipped(RatWeapon w) => Unequipped?.Invoke(w);
}

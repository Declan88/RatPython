using System.Numerics;
using Rat.Framework;
using Rat.Objects;

namespace Rat.Game;

/// <summary>How a killed rat's body goes (damage_classes.py's death_effect).</summary>
public enum DeathEffect
{
    /// <summary>Bursts into gibs (bullets, explosions).</summary>
    Gibs,
    /// <summary>Dissolves away with a glowing edge (electricity).</summary>
    Dissolve,
}

/// <summary>
/// What KIND of damage hit a rat, independent of the weapon that dealt it (damage_classes.py). Today it decides how
/// the killed body reacts. Settings live on the class default object; weapons name a class in their stats.
/// </summary>
public partial class RatDamageType : DamageType
{
    [Property] public DeathEffect DeathEffect = DeathEffect.Gibs;
    /// <summary>The dissolve's glowing edge colour (0..255), for <see cref="DeathEffect.Dissolve"/>.</summary>
    [Property] public Vector3 DissolveColor = new(255, 160, 60);

    /// <summary>The damage type of <paramref name="e"/> as RatWar sees it (plain bullets when it names none).</summary>
    public static RatDamageType Of(in DamageEvent e) => e.DamageType as RatDamageType ?? (RatDamageType)BulletDamage.StaticClass.Default;
}

/// <summary>Ordinary bullet and explosive damage: every weapon's default. Dies in a burst of gibs.</summary>
public partial class BulletDamage : RatDamageType { }

/// <summary>Electrical damage (the Corroder): dies with a cool blue dissolve instead of gibs.</summary>
public partial class ZapDamage : RatDamageType
{
    public ZapDamage()
    {
        DeathEffect = DeathEffect.Dissolve;
        DissolveColor = new(120, 210, 255);
    }
}

/// <summary>The admin /smite: the Zap dissolve plus a lightning strike where the victim stood.</summary>
public partial class SmiteDamage : ZapDamage { }

/// <summary>Falling out of the map (below the level's KillZ): a death with nobody to credit.</summary>
public partial class OutOfWorldDamage : BulletDamage
{
    public OutOfWorldDamage()
    {
        CausedByWorld = true;
    }
}

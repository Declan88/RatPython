using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>
/// Base for kinds of damage (Unreal's UDamageType). Games subclass it (bullets, explosions...) and react by class;
/// settings live on the class default object. The engine itself defines no specific damage kinds.
/// </summary>
public partial class DamageType : RatObject
{
    /// <summary>Damage from the environment rather than another player (falling, kill volumes).</summary>
    [Property] public bool CausedByWorld;
}

/// <summary>Describes one application of damage, passed to <see cref="Actor.TakeDamage"/>.</summary>
public struct DamageEvent
{
    public ClassRef<DamageType> DamageTypeClass;
    /// <summary>Where it hit, if it hit a point.</summary>
    public Vector3? HitLocation;
    /// <summary>Direction the damage travelled (shot direction, blast direction), or zero.</summary>
    public Vector3 Direction;
    public PrimitiveComponent HitComponent;
    /// <summary>Bone/region hit on a skeletal mesh, if any.</summary>
    public string HitBone;

    public DamageEvent(ClassRef<DamageType> type)
    {
        DamageTypeClass = type;
        HitLocation = null;
        Direction = Vector3.Zero;
        HitComponent = null;
        HitBone = null;
    }

    /// <summary>The damage type's class default object (its settings).</summary>
    public readonly DamageType DamageType => (DamageType)(DamageTypeClass.Class ?? DamageType.StaticClass).Default;

    public readonly bool Is<T>() where T : DamageType => DamageType is T;
}

/// <summary>Common gameplay helpers (Unreal's UGameplayStatics).</summary>
public static partial class GameplayStatics
{
    /// <summary>Damages <paramref name="victim"/> if it can be damaged. Call on the authority. Returns damage taken.</summary>
    public static float ApplyDamage(Actor victim, float amount, DamageEvent damageEvent, Controller instigator, Actor causer)
    {
        if (victim == null || victim.IsPendingKill || amount == 0 || !victim.CanBeDamaged) return 0;
        return victim.TakeDamage(amount, damageEvent, instigator, causer);
    }
}

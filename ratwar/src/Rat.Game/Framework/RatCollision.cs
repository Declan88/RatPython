using Rat.Framework;

namespace Rat.Game;

/// <summary>RatWar's collision channels (engine bits are 0-15) and the profiles that use them.</summary>
public static class RatCollision
{
    /// <summary>A character's body box: what shots hit (Python's remote-player hitbox).</summary>
    public const uint Hitbox = 1u << 16;
    /// <summary>A character's head box: a shot that hit the body and also crosses the head is a headshot.</summary>
    public const uint Head = 1u << 17;

    /// <summary>What a bullet stops at: level geometry and props, and character bodies.</summary>
    public const uint WeaponTrace = CollisionChannels.Visibility | Hitbox;

    public const string HitboxProfile = "RatHitbox", HeadProfile = "RatHead";

    internal static void Register()
    {
        CollisionProfiles.Register(HitboxProfile, Hitbox);
        CollisionProfiles.Register(HeadProfile, Head);
    }
}

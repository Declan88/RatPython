namespace Rat.Framework;

/// <summary>
/// Named collision setups for components (Unreal's collision profiles), mapped to the channel a component's body
/// goes on. Built in: BlockAll (WorldStatic, or WorldDynamic for movable components), Pawn, PlayerClip, TraceOnly,
/// and NoCollision / Trigger / OverlapAll (no body yet: overlaps arrive with triggers). Games register their own
/// (hitboxes, projectiles) with <see cref="Register"/>.
/// </summary>
public static class CollisionProfiles
{
    static readonly Dictionary<string, uint> _channels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NoCollision"] = 0,
        ["Trigger"] = 0,
        ["OverlapAll"] = 0,
        ["Pawn"] = CollisionChannels.Pawn,
        ["PlayerClip"] = CollisionChannels.PlayerClip,
        ["TraceOnly"] = CollisionChannels.TraceOnly,
    };
    static readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds or replaces a profile: components using it get a body on <paramref name="channel"/>.</summary>
    public static void Register(string name, uint channel)
    {
        lock (_channels) _channels[name] = channel;
    }

    /// <summary>The channel a component with this profile and mobility collides on (0 = no body).</summary>
    public static uint ChannelFor(string profile, Mobility mobility)
    {
        if (string.IsNullOrEmpty(profile) || string.Equals(profile, "BlockAll", StringComparison.OrdinalIgnoreCase))
            return mobility == Mobility.Static ? CollisionChannels.WorldStatic : CollisionChannels.WorldDynamic;
        lock (_channels)
        {
            if (_channels.TryGetValue(profile, out var channel)) return channel;
            if (_warned.Add(profile)) Rat.Core.Log.Warn($"unknown collision profile '{profile}': no collision");
            return 0;
        }
    }
}

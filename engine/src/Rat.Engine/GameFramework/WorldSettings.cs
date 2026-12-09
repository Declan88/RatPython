using System.Numerics;
using Rat.Objects;

namespace Rat.Framework;

/// <summary>Per-level settings, saved as an actor in the level (Unreal's AWorldSettings). Games may subclass it.</summary>
public partial class WorldSettings : Actor
{
    /// <summary>GameMode for this level; empty uses the GameInstance's default.</summary>
    [Property(Category = "Game")] public ClassRef<GameMode> DefaultGameMode;
    /// <summary>Movable actors below this height fall out of the world.</summary>
    [Property(Category = "World")] public float KillZ = -100f;
    [Property(Category = "World")] public bool EnableWorldBoundsChecks = true;
    [Property(Category = "World")] public Vector3 Gravity = new(0, -9.81f, 0);
    [Property(Category = "World", Min = 0.0001, Max = 20)] public float TimeDilation = 1f;

    /// <summary>Materials flagged for screen-space reflections get them (costs a second scene pass).</summary>
    [Property(Category = "Rendering")] public bool ScreenSpaceReflections;
    [Property(Category = "Rendering", Min = 0)] public float BloomIntensity = 1f;
    /// <summary>Lightmap density target (lowered automatically if the atlas would get too big).</summary>
    [Property(Category = "Lighting", Min = 0.1)] public float LightmapTexelsPerMeter = 8f;
    /// <summary>Bake lightmaps when play begins (there is no saved lighting build yet).</summary>
    [Property(Category = "Lighting")] public bool BuildLightingOnLoad = true;
}

/// <summary>A spawn point (Unreal's APlayerStart). The capsule shows the space a player needs.</summary>
[RatClass(Placeable = true, Category = "Basic")]
public partial class PlayerStart : Actor
{
    /// <summary>Lets game modes pick starts by team or purpose; empty matches any.</summary>
    [Property(Category = "Spawn")] public string PlayerStartTag = "";

    public CapsuleComponent Capsule { get; }

    public PlayerStart()
    {
        Capsule = CreateDefaultSubobject<CapsuleComponent>("Capsule");
        Capsule.CollisionProfile = "NoCollision";
        Capsule.Mobility = Mobility.Static;
    }
}

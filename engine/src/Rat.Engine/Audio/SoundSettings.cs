using Rat.Framework;
using Rat.Objects;

namespace Rat.Audio;

public enum SoundFalloff
{
    /// <summary>Like a point light's range: full volume near, (1 - (d/max)^4)^2 out to nothing at the max distance.</summary>
    Smooth,
    /// <summary>Game-realistic: full volume inside the min distance, then (min/d)^0.7 (about -4 dB per doubling),
    /// faded out over the last quarter of the max distance.</summary>
    Inverse,
}

/// <summary>How a sound fades with distance (Unreal's attenuation settings).</summary>
[RatStruct]
public partial class SoundAttenuation
{
    /// <summary>Metres within which it plays at full volume.</summary>
    [Property(Min = 0)] public float MinDistance = 1f;
    /// <summary>Metres beyond which it is silent.</summary>
    [Property(Min = 0.01)] public float MaxDistance = 20f;
    [Property] public SoundFalloff Falloff = SoundFalloff.Smooth;
    /// <summary>Air soaks up the highs first: farther away, the sound is low-passed harder (a distant gunshot loses
    /// its crack and is left as a dull thump).</summary>
    [Property] public bool Muffle;

    public SoundAttenuation() { }

    public SoundAttenuation(float minDistance, float maxDistance, SoundFalloff falloff = SoundFalloff.Inverse, bool muffle = false)
    {
        MinDistance = minDistance;
        MaxDistance = maxDistance;
        Falloff = falloff;
        Muffle = muffle;
    }
}

/// <summary>How to play one sound.</summary>
public record struct SoundParams()
{
    /// <summary>0..1 (and more, but loud sounds want <see cref="Gain"/>).</summary>
    public float Volume = 1f;
    /// <summary>Amplifies the samples themselves, soft-clipped so peaks round off instead of crackling: for a quiet
    /// file that must be loud.</summary>
    public float Gain = 1f;
    /// <summary>Playback speed (1.5 = a fifth up and a third shorter).</summary>
    public float Pitch = 1f;
    public bool Loop;
    /// <summary>Null: a 2D sound, flat in both ears whatever the listener does (music, UI, hitmarkers).</summary>
    public SoundAttenuation Attenuation;
    /// <summary>A component the sound rides along with while it plays (a gunshot ringing out of a running rat).</summary>
    public SceneComponent Follow;
    /// <summary>At most one sound plays per key: a new one cuts the old off (a fast gun's shots, one hitmarker at a
    /// time), so rapid sounds never pile up voices.</summary>
    public object Concurrency;
}

/// <summary>A playing sound, to stop it or ask whether it is still going.</summary>
public readonly record struct SoundHandle(long Id)
{
    public bool IsValid => Id != 0;
}

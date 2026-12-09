using System.Numerics;
using Rat.Audio;
using Rat.Objects;

namespace Rat.Framework;

public static partial class GameplayStatics
{
    /// <summary>Plays <paramref name="sound"/> (a .wav path) in the world at <paramref name="location"/>; without
    /// <see cref="SoundParams.Attenuation"/> it plays flat, as 2D. A no-op without a mixer (<see cref="AudioMixer.Current"/>).</summary>
    public static SoundHandle PlaySoundAtLocation(World world, string sound, Vector3 location, in SoundParams p)
    {
        var mixer = AudioMixer.Current;
        if (mixer == null || world == null || string.IsNullOrEmpty(sound)) return default;
        return mixer.Play(SoundWave.Load(sound), location, p);
    }

    /// <summary>Plays <paramref name="sound"/> flat in both ears (UI, music, hit feedback).</summary>
    public static SoundHandle PlaySound2D(World world, string sound, in SoundParams p)
    {
        var flat = p with { Attenuation = null, Follow = null };
        return PlaySoundAtLocation(world, sound, Vector3.Zero, flat);
    }

    public static void StopSound(SoundHandle handle) => AudioMixer.Current?.Stop(handle);
}

/// <summary>
/// A sound placed in the world (Unreal's UAudioComponent): plays from where the component is, following it as it
/// moves, from BeginPlay when <see cref="AutoPlay"/> is set, and stops when the component goes away.
/// </summary>
public partial class AudioComponent : SceneComponent
{
    [Property(Category = "Sound")] public string Sound = "";
    [Property(Category = "Sound", Min = 0)] public float Volume = 1f;
    [Property(Category = "Sound", Min = 0)] public float Gain = 1f;
    [Property(Category = "Sound", Min = 0.01)] public float Pitch = 1f;
    [Property(Category = "Sound")] public bool Loop = true;
    [Property(Category = "Sound")] public bool AutoPlay = true;
    /// <summary>Off: heard the same everywhere (an ambience bed).</summary>
    [Property(Category = "Attenuation")] public bool Spatial = true;
    [Property(Category = "Attenuation")] public SoundAttenuation Attenuation = new();

    SoundHandle _playing;

    public bool IsPlaying => AudioMixer.Current?.IsPlaying(_playing) ?? false;

    public override void BeginPlay()
    {
        base.BeginPlay();
        if (AutoPlay) Play();
    }

    public void Play()
    {
        Stop();
        _playing = GameplayStatics.PlaySoundAtLocation(World, Sound, WorldLocation, new SoundParams
        {
            Volume = Volume, Gain = Gain, Pitch = Pitch, Loop = Loop,
            Attenuation = Spatial ? Attenuation : null, Follow = Spatial ? this : null,
        });
    }

    public void Stop()
    {
        if (_playing.IsValid) GameplayStatics.StopSound(_playing);
        _playing = default;
    }

    public override void OnUnregister()
    {
        Stop();
        base.OnUnregister();
    }
}

/// <summary>A sound in the level: an <see cref="AudioComponent"/> as its root (Unreal's AAmbientSound).</summary>
public partial class AmbientSound : Actor
{
    public AudioComponent Audio { get; }
    public AmbientSound() => Audio = CreateDefaultSubobject<AudioComponent>("Audio");
}

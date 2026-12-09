using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Rat.Core;
using SDL;
using static SDL.SDL3;

namespace Rat.Audio;

/// <summary>
/// The sound output (Unreal's FAudioDevice): an SDL audio stream on the default playback device, fed by an
/// <see cref="AudioMixer"/> from SDL's audio thread. One per process; <see cref="Main"/> is null when there is no
/// device (tests, a dedicated server). Sounds play on <see cref="AudioMixer.Current"/>, which opening sets.
/// </summary>
public sealed unsafe class AudioDevice : IDisposable
{
    public const int Rate = 48000;
    /// <summary>Frames per device buffer: about 10 ms, so a shot is heard the frame it is fired.</summary>
    public const int BufferFrames = 512;

    public static AudioDevice Main { get; private set; }
    public AudioMixer Mixer { get; }

    SDL_AudioStream* _stream;
    float[] _scratch = new float[BufferFrames * 2];

    AudioDevice(SDL_AudioStream* stream, AudioMixer mixer)
    {
        _stream = stream;
        Mixer = mixer;
    }

    /// <summary>Opens the default playback device (SDL's audio subsystem must be initialised: the window does it).
    /// Null, logged, if there is none.</summary>
    public static AudioDevice Open()
    {
        if (Main != null) return Main;
        SDL_SetHint(SDL_HINT_AUDIO_DEVICE_SAMPLE_FRAMES, BufferFrames.ToString());
        var spec = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_F32LE, channels = 2, freq = Rate };
        var stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, &Feed, IntPtr.Zero);
        if (stream == null)
        {
            Log.Warn($"[Audio] no playback device: {SDL_GetError()}");
            return null;
        }
        Main = new AudioDevice(stream, new AudioMixer(Rate));
        AudioMixer.Current = Main.Mixer;
        SDL_ResumeAudioStreamDevice(stream);
        Log.Info($"[Audio] {Rate} Hz stereo, {BufferFrames}-frame buffers");
        return Main;
    }

    /// <summary>SDL's audio thread asking for more: mix exactly what it needs.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Feed(IntPtr userdata, SDL_AudioStream* stream, int additional, int total)
    {
        var device = Main;
        if (device == null || additional <= 0) return;
        try
        {
            int floats = additional / sizeof(float);
            floats -= floats % 2;
            if (device._scratch.Length < floats) device._scratch = new float[floats];
            var buffer = device._scratch.AsSpan(0, floats);
            device.Mixer.Mix(buffer);
            fixed (float* p = buffer) SDL_PutAudioStreamData(stream, (IntPtr)p, floats * sizeof(float));
        }
        catch (Exception e)
        {
            Log.Error($"[Audio] mix failed: {e}");
        }
    }

    public void Dispose()
    {
        if (_stream != null)
        {
            SDL_DestroyAudioStream(_stream);
            _stream = null;
        }
        if (AudioMixer.Current == Mixer) AudioMixer.Current = null;
        if (Main == this) Main = null;
    }
}

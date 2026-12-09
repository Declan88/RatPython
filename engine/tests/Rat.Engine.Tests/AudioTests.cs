using System.Numerics;
using Rat.Audio;
using Xunit;

namespace Rat.Engine.Tests;

/// <summary>WAV decoding and the software mixer: panning, falloff, muffling, pitch, gain, concurrency, voice limits.</summary>
public class AudioTests
{
    const int Rate = 48000;

    /// <summary>A 16-bit mono .wav file of <paramref name="samples"/>.</summary>
    static byte[] Wav(short[] samples, int rate = Rate, int channels = 1)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int data = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate);
        w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write("data"u8); w.Write(data);
        foreach (var s in samples) w.Write(s);
        return ms.ToArray();
    }

    /// <summary>A constant tone of <paramref name="frames"/> frames at half scale, or a sine of <paramref name="hz"/>.</summary>
    static SoundWave Tone(int frames, float hz = 0, int rate = Rate)
    {
        var s = new float[frames];
        for (int i = 0; i < frames; i++) s[i] = hz > 0 ? 0.5f * MathF.Sin(2 * MathF.PI * hz * i / rate) : 0.5f;
        return new SoundWave("tone", 1, rate, s);
    }

    static float[] Mix(AudioMixer m, int frames)
    {
        var buf = new float[frames * 2];
        m.Mix(buf);
        return buf;
    }

    static (float L, float R) Energy(float[] stereo)
    {
        float l = 0, r = 0;
        for (int i = 0; i < stereo.Length; i += 2) { l += stereo[i] * stereo[i]; r += stereo[i + 1] * stereo[i + 1]; }
        return (l, r);
    }

    [Fact]
    public void DecodesPcmWav()
    {
        var wave = SoundWave.Decode("t", Wav([0, 16384, -32768, 32767], 22050));
        Assert.Equal((1, 22050, 4), (wave.Channels, wave.SampleRate, wave.Frames));
        Assert.Equal(0.5f, wave.Samples[1], 4);
        Assert.Equal(-1f, wave.Samples[2], 4);
        Assert.Throws<InvalidDataException>(() => SoundWave.Decode("t", new byte[20]));
    }

    [Fact]
    public void FlatSoundsPlayEvenlyAndOneShotsEnd()
    {
        var m = new AudioMixer(Rate);
        var h = m.Play(Tone(100), Vector3.Zero, new SoundParams { Volume = 0.5f });
        var out1 = Mix(m, 64);
        Assert.Equal(0.25f, out1[0], 4);
        Assert.Equal(out1[0], out1[1]);
        Assert.True(m.IsPlaying(h));
        Mix(m, 64);                       // past the end
        Assert.False(m.IsPlaying(h));
        Assert.Equal(0, m.VoiceCount);
    }

    [Fact]
    public void SpatialSoundsPanAndFadeWithDistance()
    {
        var m = new AudioMixer(Rate);
        m.SetListener(Vector3.Zero, Vector3.UnitX);
        var att = new SoundAttenuation(1f, 50f);
        m.Play(Tone(4800), new Vector3(10, 0, 0), new SoundParams { Attenuation = att });   // hard right
        var (l, r) = Energy(Mix(m, 256));
        Assert.Equal(0f, l);
        Assert.True(r > 0);

        m.StopAll();
        m.Play(Tone(4800), new Vector3(0, 0, -2), new SoundParams { Attenuation = att });   // ahead, near
        float near = Mix(m, 1)[0];
        m.StopAll();
        m.Play(Tone(4800), new Vector3(0, 0, -20), new SoundParams { Attenuation = att });  // ahead, far
        float far = Mix(m, 1)[0];
        Assert.Equal(0.5f * MathF.Pow(1f / 2f, AudioMixer.InverseExponent), near, 3);
        Assert.Equal(0.5f * MathF.Pow(1f / 20f, AudioMixer.InverseExponent), far, 3);
        m.StopAll();
        m.Play(Tone(4800), new Vector3(0, 0, -60), new SoundParams { Attenuation = att });  // past the max distance
        Assert.Equal(0f, Mix(m, 1)[0]);
    }

    [Fact]
    public void DistantSoundsAreMuffled()
    {
        Assert.Equal(0f, AudioMixer.MuffleCutoff(10));
        Assert.Equal(2200f, AudioMixer.MuffleCutoff(150));
        float HighEnergy(float distance)
        {
            var m = new AudioMixer(Rate);
            m.SetListener(Vector3.Zero, Vector3.UnitX);
            // Volume scaled back up so only the filter differs.
            var att = new SoundAttenuation(1000f, 2000f, SoundFalloff.Inverse, muffle: true);
            m.Play(Tone(9600, 8000), new Vector3(0, 0, -distance), new SoundParams { Attenuation = att });
            return Energy(Mix(m, 4800)).L;
        }
        Assert.True(HighEnergy(150) < HighEnergy(10) * 0.05f);
    }

    [Fact]
    public void PitchGainAndLooping()
    {
        var m = new AudioMixer(Rate);
        var fast = m.Play(Tone(200), Vector3.Zero, new SoundParams { Pitch = 2f });
        Mix(m, 101);
        Assert.False(m.IsPlaying(fast));                  // twice the speed: half the frames

        var loud = m.Play(Tone(200), Vector3.Zero, new SoundParams { Gain = 10f });
        float s = Mix(m, 1)[0];
        Assert.InRange(s, 0.9f, 1f);                      // amplified, but soft-clipped below full scale
        m.Stop(loud);

        var loop = m.Play(Tone(100), Vector3.Zero, new SoundParams { Loop = true });
        Mix(m, 1000);
        Assert.True(m.IsPlaying(loop));
    }

    [Fact]
    public void ConcurrencyKeysAndTheVoiceLimit()
    {
        var m = new AudioMixer(Rate);
        var key = new object();
        var first = m.Play(Tone(4800), Vector3.Zero, new SoundParams { Concurrency = key });
        var second = m.Play(Tone(4800), Vector3.Zero, new SoundParams { Concurrency = key });
        Assert.False(m.IsPlaying(first));
        Assert.True(m.IsPlaying(second));

        m.StopAll();
        var ambience = m.Play(Tone(4800), Vector3.Zero, new SoundParams { Loop = true });
        var oldest = m.Play(Tone(4800), Vector3.Zero, new SoundParams());
        for (int i = 2; i < AudioMixer.MaxVoices; i++) m.Play(Tone(4800), Vector3.Zero, new SoundParams());
        Assert.Equal(AudioMixer.MaxVoices, m.VoiceCount);
        var newest = m.Play(Tone(4800), Vector3.Zero, new SoundParams());
        Assert.True(m.IsPlaying(newest));
        Assert.True(m.IsPlaying(ambience));               // loops are never stolen
        Assert.False(m.IsPlaying(oldest));
    }
}

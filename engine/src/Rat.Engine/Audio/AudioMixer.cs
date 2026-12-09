using System.Numerics;
using Rat.Framework;

namespace Rat.Audio;

/// <summary>
/// The software mixer behind <see cref="AudioDevice"/> (sound_manager.py, minus pygame's limits): voices with distance
/// attenuation, left/right panning against the listener, live pitch, a live low-pass for distance muffling and
/// soft-clipped gain, mixed to interleaved stereo float. The game thread calls <see cref="Play"/>, <see cref="Stop"/>,
/// <see cref="SetListener"/> and <see cref="Update"/> (once a frame: followers and gains); the audio thread calls
/// <see cref="Mix"/>. Runs without a device too, for tests.
/// </summary>
public sealed class AudioMixer
{
    /// <summary>Voices at once; past it the oldest one-shot is cut off (one with a concurrency key first).</summary>
    public const int MaxVoices = 64;
    public const float InverseExponent = 0.7f;

    /// <summary>(up to this many metres, low-pass cutoff in Hz or 0 for none), nearest first.</summary>
    public static readonly (float Distance, float Cutoff)[] MuffleTiers =
        [(20f, 0f), (40f, 9000f), (70f, 6000f), (110f, 3500f), (160f, 2200f), (float.PositiveInfinity, 1400f)];

    /// <summary>The mixer sounds play on: the open <see cref="AudioDevice"/>'s, or one a test installs. Null: no
    /// sound (every play call is a no-op).</summary>
    public static AudioMixer Current { get; set; }

    public int SampleRate { get; }
    public float MasterVolume = 1f;
    public int VoiceCount
    {
        get { lock (_lock) return _voices.Count; }
    }

    sealed class Voice
    {
        public long Id;
        public SoundWave Wave;
        public double Position;
        public float Volume, Gain, Pitch;
        public bool Loop;
        public SoundAttenuation Attenuation;
        public SceneComponent Follow;
        public Vector3 Location;
        public object Key;
        public float TargetLeft, TargetRight, Left, Right;
        public float Cutoff;
        public Biquad Low1, Low2, Low1R, Low2R;
        public bool Done;
    }

    readonly object _lock = new();
    readonly List<Voice> _voices = new();
    readonly Dictionary<object, Voice> _byKey = new();
    long _nextId;
    Vector3 _listener, _listenerRight = Vector3.UnitX;
    bool _hasListener;

    public AudioMixer(int sampleRate = 48000) => SampleRate = sampleRate;

    /// <summary>Where the ears are: position, and the direction of the right ear.</summary>
    public void SetListener(Vector3 position, Vector3 right)
    {
        lock (_lock)
        {
            _listener = position;
            _listenerRight = right.LengthSquared() > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
            _hasListener = true;
        }
    }

    public SoundHandle Play(SoundWave wave, Vector3 location, in SoundParams p)
    {
        if (wave == null || wave.Frames == 0) return default;
        var v = new Voice
        {
            Wave = wave, Volume = p.Volume, Gain = p.Gain, Pitch = MathF.Max(p.Pitch, 0.01f), Loop = p.Loop,
            Attenuation = p.Attenuation, Follow = p.Follow, Location = p.Follow?.WorldLocation ?? location, Key = p.Concurrency,
        };
        lock (_lock)
        {
            if (v.Key != null && _byKey.Remove(v.Key, out var old)) Remove(old);
            if (_voices.Count >= MaxVoices && !Steal()) return default;
            v.Id = ++_nextId;
            // Attenuated from the start: a sound's first instant is its loudest, so it must not come out at full
            // volume before the next Update.
            Spatialize(v);
            v.Left = v.TargetLeft;
            v.Right = v.TargetRight;
            v.Low1.SetLowPass(v.Cutoff, SampleRate, 0.5412f);
            v.Low2.SetLowPass(v.Cutoff, SampleRate, 1.3066f);
            v.Low1R = v.Low1;
            v.Low2R = v.Low2;
            _voices.Add(v);
            if (v.Key != null) _byKey[v.Key] = v;
            return new SoundHandle(v.Id);
        }
    }

    public void Stop(SoundHandle handle)
    {
        lock (_lock)
            foreach (var v in _voices)
                if (v.Id == handle.Id) { v.Done = true; break; }
    }

    public void StopAll()
    {
        lock (_lock)
        {
            _voices.Clear();
            _byKey.Clear();
        }
    }

    public bool IsPlaying(SoundHandle handle)
    {
        lock (_lock)
            foreach (var v in _voices)
                if (v.Id == handle.Id) return !v.Done;
        return false;
    }

    /// <summary>Once a frame on the game thread: moves followers and recomputes every voice's gains and muffling.</summary>
    public void Update()
    {
        lock (_lock)
            foreach (var v in _voices)
            {
                if (v.Follow != null)
                {
                    if (v.Follow.IsPendingKill || !v.Follow.IsRegistered) v.Follow = null;   // stays where it was
                    else v.Location = v.Follow.WorldLocation;
                }
                float cutoff = v.Cutoff;
                Spatialize(v);
                if (v.Cutoff != cutoff)
                {
                    v.Low1.SetLowPass(v.Cutoff, SampleRate, 0.5412f);
                    v.Low2.SetLowPass(v.Cutoff, SampleRate, 1.3066f);
                    v.Low1R.CopyCoefficients(v.Low1);
                    v.Low2R.CopyCoefficients(v.Low2);
                }
            }
    }

    /// <summary>The voice's target left/right gains and muffling cutoff from where it is relative to the listener.</summary>
    void Spatialize(Voice v)
    {
        var a = v.Attenuation;
        if (a == null || !_hasListener)
        {
            v.TargetLeft = v.TargetRight = v.Volume;
            v.Cutoff = 0;
            return;
        }
        var to = v.Location - _listener;
        float dist = to.Length();
        float radius = MathF.Max(a.MaxDistance, 0.01f);
        float effective = MathF.Max(dist, a.MinDistance);
        float atten;
        if (a.Falloff == SoundFalloff.Inverse)
        {
            atten = MathF.Pow(a.MinDistance / MathF.Max(effective, 1e-4f), InverseExponent);
            atten *= Math.Clamp((radius - dist) / (0.25f * radius), 0f, 1f);
        }
        else
        {
            float falloff = Math.Clamp(1f - MathF.Pow(effective / radius, 4), 0f, 1f);
            atten = falloff * falloff;
        }
        float pan = dist > 1e-4f ? Math.Clamp(Vector3.Dot(to / dist, _listenerRight), -1f, 1f) : 0f;
        float gain = v.Volume * atten;
        v.TargetLeft = gain * (1f - MathF.Max(0f, pan));
        v.TargetRight = gain * (1f + MathF.Min(0f, pan));
        v.Cutoff = a.Muffle ? MuffleCutoff(dist) : 0f;
    }

    public static float MuffleCutoff(float distance)
    {
        foreach (var (limit, cutoff) in MuffleTiers)
            if (distance <= limit) return cutoff;
        return MuffleTiers[^1].Cutoff;
    }

    /// <summary>Cuts off the oldest one-shot to make room (one with a concurrency key first: a footstep or impact is
    /// the least missed). False if every voice loops.</summary>
    bool Steal()
    {
        Voice victim = null;
        foreach (var v in _voices)
        {
            if (v.Loop) continue;
            if (v.Key != null) { victim = v; break; }
            victim ??= v;
        }
        if (victim == null) return false;
        Remove(victim);
        return true;
    }

    void Remove(Voice v)
    {
        _voices.Remove(v);
        if (v.Key != null && _byKey.TryGetValue(v.Key, out var held) && held == v) _byKey.Remove(v.Key);
    }

    /// <summary>Mixes the next <paramref name="output"/>.Length / 2 frames of interleaved stereo (overwriting it).</summary>
    public void Mix(Span<float> output)
    {
        output.Clear();
        int frames = output.Length / 2;
        if (frames == 0) return;
        lock (_lock)
        {
            for (int i = _voices.Count - 1; i >= 0; i--)
            {
                var v = _voices[i];
                if (!v.Done) MixVoice(v, output, frames);
                if (v.Done) Remove(v);
            }
        }
        float master = MasterVolume;
        for (int i = 0; i < output.Length; i++) output[i] = Math.Clamp(output[i] * master, -1f, 1f);
    }

    void MixVoice(Voice v, Span<float> output, int frames)
    {
        var wave = v.Wave;
        var data = wave.Samples;
        int channels = wave.Channels, total = wave.Frames;
        double step = v.Pitch * wave.SampleRate / (double)SampleRate;
        // Gains ramp to their targets over the buffer, so moving sounds don't click.
        float left = v.Left, right = v.Right;
        float dl = (v.TargetLeft - left) / frames, dr = (v.TargetRight - right) / frames;
        bool soft = v.Gain != 1f, filter = v.Cutoff > 0f;
        float gain = v.Gain;
        double pos = v.Position;
        for (int f = 0; f < frames; f++)
        {
            if (pos >= total)
            {
                if (!v.Loop) { v.Done = true; break; }
                pos %= total;
            }
            int i0 = (int)pos;
            int i1 = i0 + 1 < total ? i0 + 1 : v.Loop ? 0 : i0;
            float t = (float)(pos - i0);
            float l = data[i0 * channels] + (data[i1 * channels] - data[i0 * channels]) * t;
            float r = channels == 2 ? data[i0 * 2 + 1] + (data[i1 * 2 + 1] - data[i0 * 2 + 1]) * t : l;
            if (soft)
            {
                l = SoftClip(l * gain);
                r = channels == 2 ? SoftClip(r * gain) : l;
            }
            if (filter)
            {
                l = v.Low2.Process(v.Low1.Process(l));
                r = channels == 2 ? v.Low2R.Process(v.Low1R.Process(r)) : l;
            }
            left += dl;
            right += dr;
            output[f * 2] += l * left;
            output[f * 2 + 1] += r * right;
            pos += step;
        }
        v.Position = pos;
        v.Left = v.TargetLeft;
        v.Right = v.TargetRight;
    }

    /// <summary>tanh, cheaply: soft clipping for amplified samples.</summary>
    static float SoftClip(float x)
    {
        if (x > 3f) return 1f;
        if (x < -3f) return -1f;
        float x2 = x * x;
        return x * (27f + x2) / (27f + 9f * x2);
    }

    /// <summary>A second-order low-pass section (RBJ cookbook); two in a row make the 4th-order distance muffle.</summary>
    struct Biquad
    {
        float _b0, _b1, _b2, _a1, _a2, _z1, _z2;

        public void SetLowPass(float cutoff, int sampleRate, float q)
        {
            if (cutoff <= 0f || cutoff >= sampleRate * 0.45f)
            {
                _b0 = 1f;
                _b1 = _b2 = _a1 = _a2 = 0f;
                return;
            }
            float w = 2f * MathF.PI * cutoff / sampleRate;
            float cos = MathF.Cos(w), alpha = MathF.Sin(w) / (2f * q);
            float a0 = 1f + alpha;
            _b0 = (1f - cos) / 2f / a0;
            _b1 = (1f - cos) / a0;
            _b2 = _b0;
            _a1 = -2f * cos / a0;
            _a2 = (1f - alpha) / a0;
        }

        public void CopyCoefficients(in Biquad other)
        {
            _b0 = other._b0; _b1 = other._b1; _b2 = other._b2; _a1 = other._a1; _a2 = other._a2;
        }

        public float Process(float x)
        {
            float y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            return y;
        }
    }
}

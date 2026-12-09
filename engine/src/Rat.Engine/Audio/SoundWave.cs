using System.Buffers.Binary;
using Rat.Core;

namespace Rat.Audio;

/// <summary>
/// A decoded sound (Unreal's USoundWave): float samples, interleaved when stereo, at the file's own rate (the mixer
/// resamples as it plays). Loaded from PCM .wav files (8/16/24/32-bit integer or 32-bit float) and cached by path.
/// </summary>
public sealed class SoundWave
{
    public string Path { get; }
    public int Channels { get; }
    public int SampleRate { get; }
    /// <summary>Interleaved samples, -1..1.</summary>
    public float[] Samples { get; }
    public int Frames => Samples.Length / Channels;
    public float Duration => Frames / (float)SampleRate;

    public SoundWave(string path, int channels, int sampleRate, float[] samples)
    {
        if (channels is < 1 or > 2) throw new ArgumentException("mono or stereo only", nameof(channels));
        Path = path;
        Channels = channels;
        SampleRate = sampleRate;
        Samples = samples;
    }

    static readonly Dictionary<string, SoundWave> Cache = new();

    /// <summary>The sound at <paramref name="path"/> (cached), or null (logged once) if it can't be read.</summary>
    public static SoundWave Load(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string key = Vfs.Normalize(path);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
            SoundWave wave = null;
            try
            {
                wave = Decode(key, Vfs.ReadAllBytes(key));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.Warn($"[Audio] {path}: {e.Message}");
            }
            Cache[key] = wave;
            return wave;
        }
    }

    /// <summary>Parses a RIFF/WAVE file.</summary>
    public static SoundWave Decode(string path, ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("not a WAVE file");
        int format = 0, channels = 0, rate = 0, bits = 0;
        ReadOnlySpan<byte> data = default;
        for (int i = 12; i + 8 <= file.Length;)
        {
            var id = file.Slice(i, 4);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(i + 4, 4));
            var body = file.Slice(i + 8, Math.Min(size, file.Length - i - 8));
            if (id.SequenceEqual("fmt "u8))
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (format == 0xFFFE && body.Length >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]);   // extensible: the sub-format
            }
            else if (id.SequenceEqual("data"u8)) data = body;
            i += 8 + size + (size & 1);
        }
        if (channels is < 1 or > 2) throw new InvalidDataException($"{channels} channels (mono or stereo only)");
        if (format != 1 && !(format == 3 && bits == 32)) throw new InvalidDataException($"unsupported WAVE format {format} ({bits}-bit)");
        int bytes = bits / 8;
        int count = data.Length / bytes;
        count -= count % channels;
        var samples = new float[count];
        for (int s = 0; s < count; s++)
        {
            var b = data.Slice(s * bytes, bytes);
            samples[s] = (format, bits) switch
            {
                (3, 32) => BinaryPrimitives.ReadSingleLittleEndian(b),
                (_, 8) => (b[0] - 128) / 128f,
                (_, 16) => BinaryPrimitives.ReadInt16LittleEndian(b) / 32768f,
                (_, 24) => ((b[0] << 8 | b[1] << 16 | b[2] << 24) >> 8) / 8388608f,
                (_, 32) => BinaryPrimitives.ReadInt32LittleEndian(b) / 2147483648f,
                _ => throw new InvalidDataException($"unsupported {bits}-bit PCM"),
            };
        }
        return new SoundWave(path, channels, rate, samples);
    }
}

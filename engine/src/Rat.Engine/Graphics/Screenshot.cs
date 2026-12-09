using System.IO.Compression;
using Rat.Rhi;
using SDL;

namespace Rat.Graphics;

/// <summary>Reads a rendered texture back and writes a PNG.</summary>
public static class Screenshot
{
    /// <summary>Saves an 8-bit RGBA/BGRA colour texture (call after the frame that drew it was submitted).</summary>
    public static void Save(string path, GpuTexture tex)
    {
        var px = GpuDevice.Current.Download(tex);
        if (tex.Format is SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_B8G8R8A8_UNORM or SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_B8G8R8A8_UNORM_SRGB)
            for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        for (int i = 3; i < px.Length; i += 4) px[i] = 255;
        WritePng(path, tex.Width, tex.Height, px, flipY: false);
    }

    public static void WritePng(string path, int w, int h, byte[] rgba, bool flipY)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < h; y++)
            {
                int row = flipY ? h - 1 - y : y;
                z.WriteByte(0);
                z.Write(rgba, row * w * 4, w * 4);
            }
        using var f = File.Create(path);
        f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BE(ihdr, 0, (uint)w); BE(ihdr, 4, (uint)h);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk(f, "IHDR", ihdr);
        Chunk(f, "IDAT", raw.ToArray());
        Chunk(f, "IEND", []);
    }

    private static void BE(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var hdr = new byte[8];
        BE(hdr, 0, (uint)data.Length);
        for (int i = 0; i < 4; i++) hdr[4 + i] = (byte)type[i];
        s.Write(hdr);
        s.Write(data);
        uint crc = Crc(hdr.AsSpan(4), 0xFFFFFFFFu);
        crc = Crc(data, crc) ^ 0xFFFFFFFFu;
        var c = new byte[4];
        BE(c, 0, crc);
        s.Write(c);
    }

    private static readonly uint[] Table = MakeTable();
    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
    private static uint Crc(ReadOnlySpan<byte> d, uint c)
    {
        foreach (var b in d) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }
}

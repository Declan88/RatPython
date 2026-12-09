using System.Numerics;
using Rat.Core;
using StbImageSharp;

namespace Rat.Graphics;

/// <summary>An equirectangular sky panorama plus the ambient lighting derived from it (port of skybox.py's
/// load_equirect_texture: hemisphere averages and 9-coefficient irradiance SH, both linear).</summary>
public sealed class EquirectSky
{
    public Texture2D Texture;
    public bool IsHdr;
    public Vector3 SkyColor, GroundColor;
    public Vector3[] Sh = new Vector3[9];

    public static EquirectSky Load(string path)
    {
        var bytes = Vfs.ReadAllBytes(path);
        bool hdr = path.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase);
        int w, h;
        float[] linear;
        Texture2D tex;
        if (hdr)
        {
            var img = ImageResultFloat.FromMemory(bytes, ColorComponents.RedGreenBlue);
            w = img.Width; h = img.Height;
            linear = img.Data;
            tex = Texture2D.FromFloat(w, h, linear, 3, mipmaps: false, repeat: true);
        }
        else
        {
            var img = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
            w = img.Width; h = img.Height;
            tex = Texture2D.FromRgba(w, h, img.Data, mipmaps: false, repeat: true);
            linear = new float[w * h * 3];
            var lut = new float[256];
            for (int i = 0; i < 256; i++) lut[i] = MathF.Pow(i / 255f, 2.2f);
            for (int i = 0, n = w * h; i < n; i++)
            {
                linear[i * 3] = lut[img.Data[i * 4]];
                linear[i * 3 + 1] = lut[img.Data[i * 4 + 1]];
                linear[i * 3 + 2] = lut[img.Data[i * 4 + 2]];
            }
        }
        var sky = new EquirectSky { Texture = tex, IsHdr = hdr };
        sky.ComputeLighting(linear, w, h);
        return sky;
    }

    private void ComputeLighting(float[] px, int width, int height)
    {
        // Downsample to <= 256 wide; lighting is smooth.
        int step = Math.Max(1, width / 256);
        int w = width / step, h = height / step;
        Span<double> basis = stackalloc double[9];
        var coeff = new Vector3[9];
        Vector3 skySum = default, groundSum = default;
        double skyW = 0, groundW = 0;
        for (int y = 0; y < h; y++)
        {
            double lat = (0.5 - (y + 0.5) / h) * Math.PI;
            double rowWeight = Math.Sin(Math.PI * ((y + 0.5) / h));
            double solid = 2.0 * Math.PI / w * (Math.PI / h) * Math.Cos(lat);
            Vector3 rowSum = default;
            for (int x = 0; x < w; x++)
            {
                Vector3 c = default;
                for (int sy = 0; sy < step; sy++)
                    for (int sx = 0; sx < step; sx++)
                    {
                        int i = ((y * step + sy) * width + x * step + sx) * 3;
                        c += new Vector3(px[i], px[i + 1], px[i + 2]);
                    }
                c /= step * step;
                rowSum += c;
                double lon = ((x + 0.5) / w - 0.5) * 2.0 * Math.PI;
                double dx = Math.Cos(lat) * Math.Cos(lon), dy = Math.Sin(lat), dz = Math.Cos(lat) * Math.Sin(lon);
                basis[0] = 0.282095;
                basis[1] = 0.488603 * dy; basis[2] = 0.488603 * dz; basis[3] = 0.488603 * dx;
                basis[4] = 1.092548 * dx * dy; basis[5] = 1.092548 * dy * dz;
                basis[6] = 0.315392 * (3 * dz * dz - 1);
                basis[7] = 1.092548 * dx * dz; basis[8] = 0.546274 * (dx * dx - dy * dy);
                for (int k = 0; k < 9; k++) coeff[k] += c * (float)(basis[k] * solid);
            }
            rowSum /= w;
            if (y < h / 2) { skySum += rowSum * (float)rowWeight; skyW += rowWeight; }
            else { groundSum += rowSum * (float)rowWeight; groundW += rowWeight; }
        }
        float[] convolve = [1f, 2f / 3, 2f / 3, 2f / 3, 0.25f, 0.25f, 0.25f, 0.25f, 0.25f];
        for (int k = 0; k < 9; k++) Sh[k] = coeff[k] * convolve[k];
        SkyColor = skyW > 0 ? skySum / (float)skyW : new Vector3(0.025f);
        GroundColor = groundW > 0 ? groundSum / (float)groundW : new Vector3(0.025f);
    }
}

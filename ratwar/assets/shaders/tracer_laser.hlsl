// A laser (LaserTracer): one static beam from the muzzle to the impact with noise along and across it, faded in at
// both ends, that fades away quickly.
#include "tracer.hlsli"

// Tweak the look here.
static const float3 Hot = float3(1.0, 0.97, 0.72);    // bright core
static const float3 Glow = float3(1.0, 0.72, 0.10);   // outer glow
static const float EndFade = 0.4;                      // metres faded in at each end (just no hard cut)
static const float NoiseScale = 1.4;                   // noise cells per metre along the beam
static const float NoiseAcross = 3.0;                  // noise cells across the beam

float Hash(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float ValueNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x),
                lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
}

float3 ShadeTracer(BeamPixel p)
{
    // Clamped: interpolation can leave |uv.y| a hair over 1 at the edge, and pow() of a negative is NaN.
    float across = saturate(1.0 - abs(p.Uv.y));
    // Faded near both ends, in metres, so a long beam isn't mostly fade.
    float end = min(p.Metres, p.Total - p.Metres);
    float ends = smoothstep(0.0, EndFade, end);
    float2 q = float2(p.Metres * NoiseScale, p.Uv.y * NoiseAcross) + p.Seed * 37.0;
    float n = 0.6 * ValueNoise(q) + 0.4 * ValueNoise(q * 2.7 + 11.0);
    // The cross-section depends only on `across`, so the beam is the same width everywhere; the noise only varies
    // its brightness.
    float core = pow(across, 3.0);
    float halo = across * 0.5;
    float flicker = lerp(0.5, 1.0, n);
    return lerp(Glow, Hot, core) * (core + halo) * flicker * ends * p.Fade * 2.2;
}

// A small lightning bolt (LightningTracer): a jagged electric-blue line from the muzzle to the impact, re-rolling its
// shape a few times as it fades so it crackles. The bolt is a polyline of random kinks drawn INSIDE the ribbon (which
// the style makes wide to leave room), spaced along the ribbon's SCREEN length so the zigzag is the same size from
// the muzzle to the impact. Kink offsets hash the segment index and the shot's seed: every shot is a different bolt
// and nothing is stored per shot.
#include "tracer.hlsli"

// Tweak the look here. Measured in ribbon half-widths (the unit of Uv.y) along the screen length, not in metres:
// perspective squeezes metres hard, which made a metre-spaced zigzag start straight and end as a dense scribble.
static const float3 Hot = float3(0.92, 0.98, 1.0);    // white-hot core
static const float3 Glow = float3(0.30, 0.65, 1.0);   // electric blue halo
static const float KinkLength = 0.95;                  // between kinks, along the bolt
static const float Amplitude = 0.62;                   // how far a kink strays from the straight line
static const float CoreWidth = 0.085;                  // half-width of the bright core
static const float HaloWidth = 0.42;                   // how far the glow reaches
static const float PinLength = 0.25;                   // at each end the bolt is pulled onto the line
static const float JitterSteps = 4.0;                  // how many times the shape re-rolls while it fades

// sin-free hash (sin() of a big argument is imprecise on a lot of GPUs)
float Hash(float n)
{
    n = frac(n * 0.1031 + 0.37);
    n *= n + 33.33;
    n *= n + n;
    return frac(n);
}

// The k-th kink's sideways offset: pinned to 0 at the muzzle and the impact.
float Kink(float k, float seed, float len)
{
    float x = k * KinkLength;
    float pin = smoothstep(0.0, PinLength, min(x, len - x));
    return (Hash(k * 1.37 + seed) * 2.0 - 1.0) * Amplitude * pin;
}

float SegmentDistance(float2 p, float2 a, float2 b)
{
    float2 ab = b - a;
    float t = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-6));
    return length(p - (a + ab * t));
}

// Distance from (x, y) to the bolt, looking at the three nearest segments (their four kinks computed once each).
float BoltDistance(float x, float y, float seed, float len)
{
    float i = floor(x / KinkLength);
    float2 p = float2(x, y);
    float2 k0 = float2((i - 1.0) * KinkLength, Kink(i - 1.0, seed, len));
    float2 k1 = float2(i * KinkLength,         Kink(i,       seed, len));
    float2 k2 = float2((i + 1.0) * KinkLength, Kink(i + 1.0, seed, len));
    float2 k3 = float2((i + 2.0) * KinkLength, Kink(i + 2.0, seed, len));
    return min(SegmentDistance(p, k0, k1), min(SegmentDistance(p, k1, k2), SegmentDistance(p, k2, k3)));
}

float3 ShadeTracer(BeamPixel p)
{
    // Re-roll the shape a few times over the bolt's life (fade falls 1 -> 0) for a crackle.
    float step = floor((1.0 - sqrt(max(p.Fade, 0.0))) * JitterSteps);
    float s = p.Seed * 91.0 + step * 17.0;
    float d = BoltDistance(p.RibbonX, p.RibbonY, s, p.RibbonLength);
    float core = 1.0 - smoothstep(0.0, CoreWidth, d);
    float halo = pow(1.0 - smoothstep(0.0, HaloWidth, d), 2.0);
    float start = smoothstep(0.0, 0.25, p.Metres);   // no hard cut at the very start
    float3 color = lerp(Glow, Hot, core) * (core + halo * 0.6);
    return color * start * p.Fade * 2.4;
}

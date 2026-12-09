// The standard tracer (StreakTracer): a short bright streak, hot at the head and fading along its tail.
#include "tracer.hlsli"

float3 ShadeTracer(BeamPixel p)
{
    float across = saturate(1.0 - abs(p.Uv.y));
    float core = across * across;
    float halo = across * 0.35;
    float along = saturate(p.Uv.x);
    float body = 0.15 + 0.85 * along * along;          // bright head, fading tail
    float nose = 1.0 - smoothstep(0.93, 1.0, along);   // soft tip
    float3 hot = float3(1.0, 0.96, 0.82);
    float3 warm = float3(1.0, 0.55, 0.15);
    return lerp(warm, hot, core) * (core + halo) * body * nose * 1.6 * p.Fade;
}

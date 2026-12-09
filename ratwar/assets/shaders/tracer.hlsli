// Shared by the tracer styles (Rat.Game TracerStyle classes): a style defines
//     float3 ShadeTracer(BeamPixel p)
// and gets it drawn additively, brightened with distance from the camera.
//
// Why the boost (tracers.py): additive light only adds to what is behind it, and far away a beam covers so little
// of each pixel that a bright patch of sky behind it outshines it (a dim tracer over the teal aurora read as teal).
// So its colour grows with distance from the camera, capped well short of a close shot blowing out.

#ifndef RAT_TRACER_HLSLI
#define RAT_TRACER_HLSLI

#include "beam.hlsli"

static const float DistanceBoost = 0.02;     // extra multiplier per metre from the camera
static const float DistanceBoostMax = 4.0;

float3 ShadeTracer(BeamPixel p);

float4 Shade(BeamPixel p)
{
    float boost = min(1.0 + distance(p.WorldPos, p.CameraPos) * DistanceBoost, DistanceBoostMax);
    return float4(ShadeTracer(p) * boost, 1.0);
}

#endif

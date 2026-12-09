// The simplest beam style: BeamStyle.Params as an RGB colour (times its w), bright in the middle and soft at the edges.
#include "beam.hlsli"

float4 Shade(BeamPixel p)
{
    float across = saturate(1.0 - abs(p.Uv.y));
    return float4(p.Params.rgb * p.Params.w * across * p.Fade, 1.0);
}

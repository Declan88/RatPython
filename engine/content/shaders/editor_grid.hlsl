// The editor's ground grid (Rat.Editor GridFeature): one big quad on a horizontal plane, drawn after the scene's
// transparent objects with the depth test on, so geometry hides it. Lines are found per pixel (screen-space width
// from fwidth), every Nth line is brighter, the X and Z axes are coloured, and it fades out with distance.
#include "common.hlsli"

struct VSOut
{
    float4 Pos : SV_Position;
    float3 World : TEXCOORD0;
};

#ifdef STAGE_VERTEX
VERT_CBUFFER(GridVertCB, 0)
{
    float4x4 ViewProj;
    float4 Plane;   // xz: centre, y: height, w: half size
};

static const float2 Corner[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };

VSOut VSMain(uint id : SV_VertexID)
{
    float2 c = Corner[id];
    float3 world = float3(Plane.x + c.x * Plane.w, Plane.y, Plane.z + c.y * Plane.w);
    VSOut o;
    o.Pos = mul(ViewProj, float4(world, 1.0));
    o.Pos.z += 2e-5 * o.Pos.w;   // a hair toward the camera (reversed Z), over a floor at the same height
    o.World = world;
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_CBUFFER(GridFragCB, 0)
{
    float4 Params;      // x: cell size, y: major line every n cells, z: fade distance, w: opacity
    float4 Eye;         // xyz: camera
    float4 Minor;       // rgb
    float4 Major;       // rgb
    float4 AxisX;       // rgb: the line along X (z = 0)
    float4 AxisZ;       // rgb: the line along Z (x = 0)
};

float LineMask(float2 p)
{
    float2 d = max(fwidth(p), 1e-5);
    float2 g = abs(frac(p - 0.5) - 0.5) / d;
    return 1.0 - saturate(min(g.x, g.y));
}

float4 PSMain(VSOut i) : SV_Target0
{
    float2 p = i.World.xz / Params.x;
    float minor = LineMask(p);
    float major = LineMask(p / Params.y);
    // Fine lines fade first when they crowd together far away.
    float crowd = saturate(1.0 - max(fwidth(p.x), fwidth(p.y)) * 1.5);
    float3 rgb = Minor.rgb;
    float a = minor * 0.35 * crowd;
    if (major > a) { rgb = Major.rgb; a = major * 0.6; }
    float ax = 1.0 - saturate(abs(i.World.z) / max(fwidth(i.World.z), 1e-5) * 0.6);
    float az = 1.0 - saturate(abs(i.World.x) / max(fwidth(i.World.x), 1e-5) * 0.6);
    if (ax > 0.01) { rgb = lerp(rgb, AxisX.rgb, ax); a = max(a, ax * 0.9); }
    if (az > 0.01) { rgb = lerp(rgb, AxisZ.rgb, az); a = max(a, az * 0.9); }
    float dist = length(i.World - Eye.xyz);
    a *= saturate(1.0 - dist / Params.z) * Params.w;
    if (a < 0.002) discard;
    return float4(rgb, a);
}
#endif

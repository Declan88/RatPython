// Beams: camera-facing ribbons from one point to another (tracers, lasers, lightning, guide lines), drawn by
// Graphics/BeamRenderer. The ribbon is expanded in screen space, so it is the same thickness along its whole length
// however close to the camera it starts.
//
// A beam STYLE is a fragment-only shader that includes this file and defines
//     float4 Shade(BeamPixel p)
// returning the colour (with additive blending, black is invisible and alpha is ignored). List it in its folder's
// shaders.json with "frag": [[]] and point a BeamStyle at "<file>.frag". beam_solid.hlsl is the smallest example.
//
// Segments come from a storage buffer indexed by SV_VertexID (6 vertices each), so a beam draw binds no vertex
// buffers and never disturbs the mesh draws around it.

#ifndef RAT_BEAM_HLSLI
#define RAT_BEAM_HLSLI

#include "common.hlsli"

// Mirrors BeamRenderer.SegmentGpu.
struct BeamSegment
{
    float4 Tail;     // xyz: the ribbon's tail end, w: metres along the path there
    float4 Head;     // xyz: its head end, w: metres there
    float4 Params;   // u at the tail, u at the head, fade, the whole path's length
    float4 Extra;    // seed
};

struct BeamVaryings
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;                          // x: u (0 tail .. 1 head of the style's choosing), y: -1..1 across
    float Metres : TEXCOORD1;
    nointerpolation float Fade : TEXCOORD2;
    nointerpolation float Total : TEXCOORD3;
    nointerpolation float Seed : TEXCOORD4;
    float3 WorldPos : TEXCOORD5;
    // Screen-linear distance along the ribbon from its tail and across it, in ribbon half-widths (the unit of Uv.y):
    // for patterns that should look the same size all along a beam however perspective squeezes the metres. (Uv.y is
    // perspective-corrected, which skews across a ribbon whose ends are at very different depths.)
    noperspective float RibbonX : TEXCOORD6;
    noperspective float RibbonY : TEXCOORD7;
    nointerpolation float RibbonLength : TEXCOORD8;   // the ribbon's on-screen length, same unit
};

/// What a style's Shade() gets for one pixel.
struct BeamPixel
{
    float2 Uv;           // x: along (the style's u), y: -1..1 across
    float Fade;          // the beam's intensity 0..1
    float Metres;        // distance along the whole path from its start
    float Total;         // the whole path's length in metres
    float Seed;          // random per beam
    float3 WorldPos;
    float RibbonX, RibbonY, RibbonLength;   // see BeamVaryings
    float3 CameraPos;
    float Time;          // world seconds
    float4 Params;       // BeamStyle.Params
};

#ifdef STAGE_VERTEX
VERT_STORAGE_BUFFER(BeamSegment, Segments, 0)
VERT_CBUFFER(BeamVertexCB, 0)
{
    float4x4 ViewProj;
    float4 Ribbon;   // half-width in NDC (of the screen height), aspect, style width, style shrink
    int4 First;      // x: the style's first segment
};

static const uint CornerOf[6] = { 0, 1, 2, 0, 2, 3 };

BeamVaryings VSMain(uint id : SV_VertexID)
{
    BeamSegment s = Segments[First.x + id / 6];
    uint corner = CornerOf[id % 6];
    bool head = corner >= 2;
    float side = (corner == 1 || corner == 2) ? 1.0 : -1.0;

    float4 tail = mul(ViewProj, float4(s.Tail.xyz, 1.0));
    float4 tip = mul(ViewProj, float4(s.Head.xyz, 1.0));
    float4 c = head ? tip : tail;
    float2 aspect = float2(Ribbon.y, 1.0);
    float2 dir = (tip.xy / tip.w - tail.xy / tail.w) * aspect;   // tail → head on screen, in square units
    float len = length(dir);
    float halfWidth = Ribbon.x, width = Ribbon.z;
    float ribbonLength = len / max(width * halfWidth, 1e-6);
    dir = len > 1e-6 ? dir / len : float2(1.0, 0.0);
    float2 normal = float2(-dir.y, dir.x) / aspect;
    float fade = s.Params.z;
    float w = width * lerp(1.0 - Ribbon.w, 1.0, fade);   // a fading beam gets thinner by the style's shrink

    BeamVaryings o;
    o.Pos = c + float4(normal * side * w * halfWidth * c.w, 0.0, 0.0);
    o.Uv = float2(head ? s.Params.y : s.Params.x, side);
    o.Metres = head ? s.Head.w : s.Tail.w;
    o.Fade = fade;
    o.Total = s.Params.w;
    o.Seed = s.Extra.x;
    o.WorldPos = head ? s.Head.xyz : s.Tail.xyz;
    o.RibbonX = head ? ribbonLength : 0.0;
    o.RibbonY = side;
    o.RibbonLength = ribbonLength;
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_CBUFFER(BeamFragmentCB, 0)
{
    float4 CameraPosTime;   // xyz camera, w world seconds
    float4 StyleParams;
};

float4 Shade(BeamPixel p);   // defined by the style

float4 PSMain(BeamVaryings v) : SV_Target0
{
    BeamPixel p;
    p.Uv = v.Uv;
    p.Fade = v.Fade;
    p.Metres = v.Metres;
    p.Total = v.Total;
    p.Seed = v.Seed;
    p.WorldPos = v.WorldPos;
    p.RibbonX = v.RibbonX;
    p.RibbonY = v.RibbonY;
    p.RibbonLength = v.RibbonLength;
    p.CameraPos = CameraPosTime.xyz;
    p.Time = CameraPosTime.w;
    p.Params = StyleParams;
    return Shade(p);
}
#endif

#endif

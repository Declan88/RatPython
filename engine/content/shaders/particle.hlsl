// Particles (Particles/ParticleRenderer): camera-facing sprites, or trails stretched back along their velocity, read
// from a storage buffer by SV_VertexID (6 vertices each). Each sprite's sheet frame is a rectangle in a second buffer
// holding every material's frames. Textures are premultiplied by alpha: additive materials blend ONE, ONE and the
// rest ONE, ONE_MINUS_SRC_ALPHA, and neither picks up colour from transparent texels.
#include "common.hlsli"

// Mirrors ParticleRenderer.ParticleGpu.
struct Particle
{
    float4 CenterRadius;   // xyz centre, w radius (metres)
    float4 Color;          // rgb, alpha
    float4 VelTrail;       // xyz velocity, w trail length (> 0: a trail this many metres long)
    float4 RotCell;        // x rotation (radians), y sheet frame (index into Rects)
};

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;
    float4 Color : TEXCOORD1;
};

#ifdef STAGE_VERTEX
VERT_STORAGE_BUFFER(Particle, Particles, 0)
VERT_STORAGE_BUFFER(float4, Rects, 1)   // left, top, right, bottom (0..1 from the image's top left)
VERT_CBUFFER(ParticleCB, 0)
{
    float4x4 ViewProj;
    float4 RightFade;   // xyz camera right, w near fade (0: off)
    float4 Up;          // xyz camera up
    float4 CamPos;
    int4 First;         // x: the batch's first particle
};

static const float2 Corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };

VSOut VSMain(uint id : SV_VertexID)
{
    Particle p = Particles[First.x + id / 6];
    float2 corner = Corners[id % 6];
    float2 uv = corner * 0.5 + 0.5;
    float3 center = p.CenterRadius.xyz;
    float radius = p.CenterRadius.w;
    float trail = p.VelTrail.w;
    float3 world;
    if (trail > 0.0)
    {
        // A streak from the particle back along its velocity, facing the camera across.
        float speed = length(p.VelTrail.xyz);
        float3 d = speed > 1e-6 ? p.VelTrail.xyz / speed : float3(0, 1, 0);
        float3 side = cross(d, CamPos.xyz - center);
        float sl = length(side);
        side = sl > 1e-6 ? side / sl : RightFade.xyz;
        world = center - d * trail * (1.0 - uv.x) + side * corner.y * radius;
        // Trail textures run along their height: the bright head at the image's bottom.
        uv = float2(corner.y * 0.5 + 0.5, 1.0 - uv.x);
    }
    else
    {
        float c = cos(p.RotCell.x), s = sin(p.RotCell.x);
        float2 q = float2(c * corner.x - s * corner.y, s * corner.x + c * corner.y);
        world = center + (RightFade.xyz * q.x + Up.xyz * q.y) * radius;
    }
    float4 r = Rects[(uint)(p.RotCell.y + 0.5)];
    VSOut o;
    o.Uv = float2(lerp(r.x, r.z, uv.x), lerp(r.w, r.y, uv.y));
    o.Color = p.Color;
    o.Pos = mul(ViewProj, float4(world, 1.0));
    float nearFade = RightFade.w;
    if (nearFade > 0.0)
    {
        // A sprite right in front of the camera would cover the screen, and dozens of them (shots hitting the wall
        // beside you) cost a full screen of blending each: fade them as they get big on screen, drop the ones that
        // would fill it.
        float reach = trail > 0.0 ? max(radius, trail * 0.5) : radius;
        float dist = max(distance(center, CamPos.xyz), 1e-3);
        float fade = saturate((nearFade * 2.0 - reach / dist) / nearFade);
        o.Color.a *= fade;
        if (fade <= 0.0) o.Pos = float4(2, 2, 2, 1);   // off screen: never rasterised
    }
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_TEXTURE(Texture2D, Tex, 0)
float4 PSMain(VSOut i) : SV_Target0
{
    float4 t = Tex.Sample(Tex_s, i.Uv);
    return float4(t.rgb * i.Color.rgb * i.Color.a, t.a * i.Color.a);
}
#endif

// Point light distance map face: stores the distance from the light (R32F). Variant ALPHA_TEST for masked casters.
// Static meshes are drawn in world space.
#include "common.hlsli"

struct VSOut
{
    float4 Pos : SV_Position;
    float3 World : TEXCOORD0;
    float2 Uv : TEXCOORD1;
};

#ifdef STAGE_VERTEX
VERT_CBUFFER(CasterCB, 0) { float4x4 ViewProj; };
struct VSIn
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(2)]] float2 Uv : TEXCOORD2;
};
VSOut VSMain(VSIn i)
{
    VSOut o;
    o.World = i.Position;
    o.Uv = i.Uv;
    o.Pos = mul(ViewProj, float4(i.Position, 1.0));
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_CBUFFER(CasterCB, 0) { float4 LightPos; };   // xyz, w alpha cutoff
#ifdef ALPHA_TEST
FRAG_TEXTURE(Texture2D, AlbedoTex, 0)
#endif
float4 PSMain(VSOut i) : SV_Target0
{
#ifdef ALPHA_TEST
    if (AlbedoTex.Sample(AlbedoTex_s, i.Uv).a < LightPos.w) discard;
#endif
    return length(i.World - LightPos.xyz);
}
#endif

// Depth-only rendering (shadow maps). Variants: SKINNED, MORPH (vertex), ALPHA_TEST (fragment: masked casters).
#include "common.hlsli"

#define MAX_BONES 128

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;
};

#ifdef STAGE_VERTEX
VERT_CBUFFER(DrawCB, 0)
{
    float4x4 Mvp;
    float4 MorphWeight;   // x
};
#ifdef SKINNED
VERT_STORAGE_BUFFER(float4x4, Bones, 0)   // skinning palette, shared by a character's parts
#endif

struct VSIn
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(2)]] float2 Uv : TEXCOORD2;
#ifdef SKINNED
    [[vk::location(6)]] float4 Joints : TEXCOORD6;
    [[vk::location(7)]] float4 Weights : TEXCOORD7;
#endif
#ifdef MORPH
    [[vk::location(8)]] float3 MorphPosition : TEXCOORD8;
#endif
};

VSOut VSMain(VSIn i)
{
    float3 pos = i.Position;
#ifdef MORPH
    pos += i.MorphPosition * MorphWeight.x;
#endif
#ifdef SKINNED
    float4x4 skin = i.Weights.x * Bones[(int)i.Joints.x] + i.Weights.y * Bones[(int)i.Joints.y]
                  + i.Weights.z * Bones[(int)i.Joints.z] + i.Weights.w * Bones[(int)i.Joints.w];
    pos = mul(skin, float4(pos, 1.0)).xyz;
#endif
    VSOut o;
    o.Pos = mul(Mvp, float4(pos, 1.0));
    o.Uv = i.Uv;
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
#ifdef ALPHA_TEST
FRAG_CBUFFER(AlphaCB, 0) { float4 Cutoff; };   // x
FRAG_TEXTURE(Texture2D, AlbedoTex, 0)
void PSMain(VSOut i)
{
    if (AlbedoTex.Sample(AlbedoTex_s, i.Uv).a < Cutoff.x) discard;
}
#else
void PSMain(VSOut i) { }
#endif
#endif

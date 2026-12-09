// Unlit colour x texture x vertex colour (debug drawing, editor gizmos, simple effects).
#include "common.hlsli"

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;
    float4 Color : TEXCOORD1;
};

#ifdef STAGE_VERTEX
VERT_CBUFFER(DrawCB, 0) { float4x4 Mvp; };
struct VSIn
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(2)]] float2 Uv : TEXCOORD2;
    [[vk::location(5)]] float4 Color : TEXCOORD5;
};
VSOut VSMain(VSIn i)
{
    VSOut o;
    o.Pos = mul(Mvp, float4(i.Position, 1.0));
    o.Uv = i.Uv;
    o.Color = i.Color;
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_CBUFFER(UnlitCB, 0) { float4 Color; };
FRAG_TEXTURE(Texture2D, AlbedoTex, 0)
float4 PSMain(VSOut i) : SV_Target0
{
    return AlbedoTex.Sample(AlbedoTex_s, i.Uv) * Color * i.Color;
}
#endif

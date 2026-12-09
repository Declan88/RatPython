// Glow layer for bloom objects, drawn at reduced resolution. Hidden parts are rejected against the opaque scene's
// linear view depth (resolved from the main pass) in the shader.
#include "common.hlsli"

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;
    float ViewDepth : TEXCOORD1;
};

#ifdef STAGE_VERTEX
VERT_CBUFFER(DrawCB, 0)
{
    float4x4 Mvp;
    float4x4 ModelView;
};
struct VSIn
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(2)]] float2 Uv : TEXCOORD2;
};
VSOut VSMain(VSIn i)
{
    VSOut o;
    o.Pos = mul(Mvp, float4(i.Position, 1.0));
    o.Uv = i.Uv;
    o.ViewDepth = -mul(ModelView, float4(i.Position, 1.0)).z;
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_CBUFFER(GlowCB, 0)
{
    float4 Color;
    float4 Scale;   // xy: full-res pixels per glow pixel
};
FRAG_TEXTURE(Texture2D, AlbedoTex, 0)
FRAG_TEXTURE(Texture2D, SceneDepthTex, 1)
float4 PSMain(VSOut i) : SV_Target0
{
    float scene = SceneDepthTex.Load(int3(int2(i.Pos.xy * Scale.xy), 0)).r;
    if (i.ViewDepth > scene + max(0.05, i.ViewDepth * 0.01)) discard;
    return AlbedoTex.Sample(AlbedoTex_s, i.Uv) * Color;
}
#endif

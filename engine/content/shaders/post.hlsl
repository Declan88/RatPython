// Full-screen passes: separable blur (BLUR) and additive composite (ADD).
#include "common.hlsli"

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;
};

#ifdef STAGE_VERTEX
VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    FullscreenTriangle(id, 0.0, o.Pos, o.Uv);
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_CBUFFER(PostCB, 0) { float4 Params; };   // BLUR: xy step in uv; ADD: x intensity
FRAG_TEXTURE(Texture2D, SourceTex, 0)

float4 PSMain(VSOut i) : SV_Target0
{
#ifdef BLUR
    static const float w[5] = { 0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216 };
    float3 c = SourceTex.SampleLevel(SourceTex_s, i.Uv, 0).rgb * w[0];
    [unroll] for (int k = 1; k < 5; k++)
    {
        c += SourceTex.SampleLevel(SourceTex_s, i.Uv + Params.xy * k, 0).rgb * w[k];
        c += SourceTex.SampleLevel(SourceTex_s, i.Uv - Params.xy * k, 0).rgb * w[k];
    }
    return float4(c, 1.0);
#else
    return float4(SourceTex.SampleLevel(SourceTex_s, i.Uv, 0).rgb * Params.x, 1.0);
#endif
}
#endif

// Lightmap page post-processing on a full-screen triangle.
//   DILATE: grow every chart one texel into its padding (light + coverage ping-pong).
//   SPLIT:  write the compact runtime pair: rgb light, and the sun's share.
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
FRAG_TEXTURE(Texture2D, LightTex, 0)

#ifdef DILATE
FRAG_TEXTURE(Texture2D, CoverTex, 1)
struct PSOut
{
    float4 Light : SV_Target0;
    float4 Cover : SV_Target1;
};
PSOut PSMain(VSOut i)
{
    int2 p = int2(i.Pos.xy);
    PSOut o;
    if (CoverTex.Load(int3(p, 0)).r > 0.5)
    {
        o.Light = LightTex.Load(int3(p, 0));
        o.Cover = 1.0;
        return o;
    }
    uint w, h;
    LightTex.GetDimensions(w, h);
    int2 size = int2(w, h);
    float4 sum = 0.0;
    float n = 0.0;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 q = clamp(p + int2(x, y), 0, size - 1);
            if (CoverTex.Load(int3(q, 0)).r > 0.5) { sum += LightTex.Load(int3(q, 0)); n += 1.0; }
        }
    o.Light = n > 0.0 ? sum / n : 0.0;
    o.Cover = n > 0.0 ? 1.0 : 0.0;
    return o;
}
#else
struct PSOut
{
    float4 Color : SV_Target0;
    float4 Sun : SV_Target1;
};
PSOut PSMain(VSOut i)
{
    float4 v = LightTex.Load(int3(int2(i.Pos.xy), 0));
    PSOut o;
    o.Color = float4(v.rgb, 1.0);
    o.Sun = saturate(v.a);
    return o;
}
#endif
#endif

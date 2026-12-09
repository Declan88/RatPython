// Lightmap bake: each receiver is rasterised with its lightmap UV as the screen position, so every covered texel runs
// the fragment shader once with its world position and normal. Additively blended: the sun pass first, then one pass
// per point light. Output 0: rgb direct light, a the sun's share (N.L x visibility). Output 1: coverage.
// Static meshes are baked in world space (no model matrix).
#include "common.hlsli"

struct VSOut
{
    float4 Pos : SV_Position;
    float3 World : TEXCOORD0;
    float3 Normal : TEXCOORD1;
};

#ifdef STAGE_VERTEX
struct VSIn
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(1)]] float3 Normal : TEXCOORD1;
    [[vk::location(3)]] float2 LightmapUv : TEXCOORD3;
};
VSOut VSMain(VSIn i)
{
    VSOut o;
    o.World = i.Position;
    o.Normal = i.Normal;
    // uv (0,0) → texel row 0: clip y up maps to the top row.
    o.Pos = float4(i.LightmapUv.x * 2.0 - 1.0, 1.0 - i.LightmapUv.y * 2.0, 0.0, 1.0);
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_CBUFFER(BakeCB, 0)
{
    float4x4 SunViewProj;
    float4x4 FaceViewProj[6];   // point light distance map faces: +X -X +Y -Y +Z -Z
    float4 LightColor;          // rgb colour x intensity
    float4 SunDir;              // xyz towards the sun, w shadow texel
    float4 PointPos;            // xyz, w radius
    int4 Flags;                 // x mode (0 sun, 1 point), y two-sided, z point shadows on
};
FRAG_SHADOW(Texture2D, SunShadow, 0)
FRAG_TEXTURE(Texture2DArray, PointShadow, 1)

struct PSOut
{
    float4 Light : SV_Target0;
    float4 Cover : SV_Target1;
};

float SunVisibility(float3 p, float3 n)
{
    float4 ls = mul(SunViewProj, float4(p + n * 0.05, 1.0));
    float3 c = float3(ClipToUv(ls.xy / ls.w), ls.z / ls.w);
    if (any(c < 0.0) || any(c > 1.0)) return 1.0;
    float v = 0.0;
    [unroll] for (int x = -2; x <= 2; x++)
        [unroll] for (int y = -2; y <= 2; y++)
            v += SunShadow.SampleCmpLevelZero(SunShadow_s, c.xy + float2(x, y) * SunDir.w, c.z - 0.0005);
    return v / 25.0;
}

static const float3 DISK[20] = {
    float3(1, 1, 1), float3(1, -1, 1), float3(-1, -1, 1), float3(-1, 1, 1),
    float3(1, 1, -1), float3(1, -1, -1), float3(-1, -1, -1), float3(-1, 1, -1),
    float3(1, 1, 0), float3(1, -1, 0), float3(-1, -1, 0), float3(-1, 1, 0),
    float3(1, 0, 1), float3(-1, 0, 1), float3(1, 0, -1), float3(-1, 0, -1),
    float3(0, 1, 1), float3(0, -1, 1), float3(0, -1, -1), float3(0, 1, -1) };

// Distance stored along direction d from the light: the face is chosen by d's major axis.
float StoredDistance(float3 d)
{
    float3 a = abs(d);
    int face = a.x >= a.y && a.x >= a.z ? (d.x > 0 ? 0 : 1) : a.y >= a.z ? (d.y > 0 ? 2 : 3) : (d.z > 0 ? 4 : 5);
    float4 c = mul(FaceViewProj[face], float4(PointPos.xyz + d, 1.0));
    float2 uv = saturate(ClipToUv(c.xy / c.w));
    return PointShadow.SampleLevel(PointShadow_s, float3(uv, face), 0).r;
}

float PointVisibility(float3 p, float3 n)
{
    if (Flags.z == 0) return 1.0;
    float3 d = p + n * 0.03 - PointPos.xyz;
    float dist = length(d);
    float spread = 0.015 + dist * 0.012;
    float v = 0.0;
    for (int i = 0; i < 20; i++)
        v += dist - 0.03 > StoredDistance(d + DISK[i] * spread) ? 0.0 : 1.0;
    return v / 20.0;
}

PSOut PSMain(VSOut i)
{
    float3 N = normalize(i.Normal);
    PSOut o;
    o.Cover = 1.0;
    if (Flags.x == 0)
    {
        float nl = dot(N, normalize(SunDir.xyz));
        if (Flags.y == 1 && nl < 0.0) { N = -N; nl = -nl; }
        nl = max(nl, 0.0);
        float vis = nl > 0.0 ? SunVisibility(i.World, N) : 0.0;
        o.Light = float4(LightColor.rgb * nl * vis, nl * vis);
        return o;
    }
    float3 lv = PointPos.xyz - i.World;
    float dist = length(lv);
    float nl = dot(N, lv / max(dist, 1e-4));
    if (Flags.y == 1 && nl < 0.0) { N = -N; nl = -nl; }
    nl = max(nl, 0.0);
    float falloff = saturate(1.0 - pow(dist / max(PointPos.w, 0.01), 4.0));
    float atten = falloff * falloff / (dist * dist + 1.0);
    float vis = nl * atten > 0.0 ? PointVisibility(i.World, N) : 0.0;
    o.Light = float4(LightColor.rgb * nl * atten * vis, 0.0);
    return o;
}
#endif

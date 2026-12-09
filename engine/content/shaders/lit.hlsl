// The lit surface shader (port of the Python pbr_shader.py model): Source-style Blinn-Phong with a specular tint
// derived from metallic/roughness. Variants: SKINNED, MORPH (vertex), DEPTH_OUT (also writes linear view depth to a
// second target, for SSR and bloom occlusion).
//
// Lighting: lightmapped static geometry reads its baked light (the sun only adds specular there, and a moving object's
// real-time shadow subtracts the sun's baked share). Everything else gets the sun with cascaded + static shadows, the
// nearest point lights and hemisphere / SH ambient.
#include "common.hlsli"

#define MAX_POINT_LIGHTS 16
#define MAX_BONES 128

struct VSOut
{
    float4 Pos : SV_Position;
    float3 World : TEXCOORD0;
    float3 Normal : TEXCOORD1;
    float4 Color : TEXCOORD2;
    float2 Uv : TEXCOORD3;
    float2 LightmapUv : TEXCOORD4;
    float4 Tangent : TEXCOORD5;
    nointerpolation uint DrawId : TEXCOORD6;
};

// One entry per lit draw in the frame's draw table, selected by the draw's first instance. Must match DrawData in
// Graphics/Renderer.cs.
struct DrawData
{
    float4x4 Model;
    float4x4 NormalMatrix;
    float4 DrawParams;      // specular override (<0 = material), dissolve, alpha scale, spawn amount
    float4 SpawnParams;     // base y, height, morph weight
    float4 SpawnColor;
    int4 Flags;             // has lightmap, point light count, receive mover shadows, lightmap includes sky + bounces
    uint4 LightIndex[4];    // up to 16 indices into the frame's light table
};

struct PointLightData
{
    float4 PositionRadius;
    float4 Color;           // rgb colour x intensity
};

#ifdef STAGE_VERTEX

VERT_CBUFFER(FrameCB, 0) { FrameData F; };
VERT_STORAGE_BUFFER(DrawData, Draws, 0)
#ifdef SKINNED
VERT_STORAGE_BUFFER(float4x4, Bones, 1)   // skinning palette, shared by a character's parts
#endif

struct VSIn
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(1)]] float3 Normal : TEXCOORD1;
    [[vk::location(2)]] float2 Uv : TEXCOORD2;
    [[vk::location(3)]] float2 Uv1 : TEXCOORD3;
    [[vk::location(4)]] float4 Tangent : TEXCOORD4;
    [[vk::location(5)]] float4 Color : TEXCOORD5;
#ifdef SKINNED
    [[vk::location(6)]] float4 Joints : TEXCOORD6;
    [[vk::location(7)]] float4 Weights : TEXCOORD7;
#endif
#ifdef MORPH
    [[vk::location(8)]] float3 MorphPosition : TEXCOORD8;
    [[vk::location(9)]] float3 MorphNormal : TEXCOORD9;
#endif
    // The draw's entry in the draw table: an instance-rate stream of 0, 1, 2... read at the draw's first instance
    // (SV_InstanceID would be the same on Vulkan and Metal but starts at 0 on D3D12).
    [[vk::location(10)]] uint DrawId : TEXCOORD10;
};

VSOut VSMain(VSIn i)
{
    DrawData d = Draws[i.DrawId];
    float3 pos = i.Position;
    float3 nrm = i.Normal;
    float3 tan = i.Tangent.xyz;
#ifdef MORPH
    pos += i.MorphPosition * d.SpawnParams.z;
    nrm = normalize(nrm + i.MorphNormal * max(d.SpawnParams.z, 0.0));
#endif
#ifdef SKINNED
    float4x4 skin = i.Weights.x * Bones[(int)i.Joints.x] + i.Weights.y * Bones[(int)i.Joints.y]
                  + i.Weights.z * Bones[(int)i.Joints.z] + i.Weights.w * Bones[(int)i.Joints.w];
    pos = mul(skin, float4(pos, 1.0)).xyz;
    nrm = mul((float3x3)skin, nrm);
    tan = mul((float3x3)skin, tan);
#endif
    VSOut o;
    float4 world = mul(d.Model, float4(pos, 1.0));
    o.World = world.xyz;
    o.Normal = mul((float3x3)d.NormalMatrix, nrm);
    o.Tangent = float4(mul((float3x3)d.NormalMatrix, tan), i.Tangent.w);
    o.Color = i.Color;
    o.Uv = i.Uv;
    o.LightmapUv = i.Uv1;
    o.Pos = mul(F.ViewProj, world);
    o.DrawId = i.DrawId;
    return o;
}

#endif // STAGE_VERTEX

#ifdef STAGE_FRAGMENT

FRAG_CBUFFER(FrameCB, 0) { FrameData F; };
FRAG_CBUFFER(MaterialCB, 1)
{
    float4 BaseColor;
    float4 EmissiveColor;      // xyz
    float4 MatParams0;         // metallic, roughness, specular strength, base alpha
    float4 MatParams1;         // alpha cutoff, normal scale, normal uv scale, normal uv2 scale
    float4 NormalPan;          // pan1.xy, pan2.xy (uv per second)
    float4 TintColor;          // rgb, w has tint
    int4 MatFlags0;            // has albedo, has metallic-roughness, alpha mode (0 opaque 1 mask 2 blend), has normal
    int4 MatFlags1;            // reflection mode (1 = SSR), has emissive texture, self illum
};

FRAG_TEXTURE(Texture2D, AlbedoTex, 0)
FRAG_TEXTURE(Texture2D, MetalRoughTex, 1)
FRAG_TEXTURE(Texture2D, NormalTex, 2)
FRAG_TEXTURE(Texture2D, EmissiveTex, 3)
FRAG_TEXTURE(Texture2D, TintMaskTex, 4)
FRAG_TEXTURE(Texture2D, LightmapTex, 5)
FRAG_TEXTURE(Texture2D, SunLightmapTex, 6)
FRAG_SHADOW(Texture2D, StaticShadowTex, 7)
FRAG_TEXTURE(Texture2D, ReflectionEnvTex, 8)
FRAG_TEXTURE(Texture2D, SceneColorTex, 9)
FRAG_TEXTURE(Texture2D, SceneDepthTex, 10)
FRAG_SHADOW(Texture2DArray, CascadeTex, 11)
FRAG_STORAGE_BUFFER(DrawData, Draws, 12)
FRAG_STORAGE_BUFFER(PointLightData, Lights, 13)

float3 EnvShAmbient(float3 n)
{
    float c = cos(F.GroundColor.w), s = sin(F.GroundColor.w);
    n = float3(c * n.x + s * n.z, n.y, -s * n.x + c * n.z);
    float3 e = F.EnvSh[0].rgb * 0.282095
        + F.EnvSh[1].rgb * (0.488603 * n.y) + F.EnvSh[2].rgb * (0.488603 * n.z) + F.EnvSh[3].rgb * (0.488603 * n.x)
        + F.EnvSh[4].rgb * (1.092548 * n.x * n.y) + F.EnvSh[5].rgb * (1.092548 * n.y * n.z)
        + F.EnvSh[6].rgb * (0.315392 * (3.0 * n.z * n.z - 1.0))
        + F.EnvSh[7].rgb * (1.092548 * n.x * n.z) + F.EnvSh[8].rgb * (0.546274 * (n.x * n.x - n.y * n.y));
    return max(e, 0.0);
}

// Fraction in shadow: 3x3 taps of hardware-filtered comparisons.
float StaticShadow(float3 p, float3 n)
{
    if (F.Misc.w < 0.5) return 0.0;
    float4 ls = mul(F.StaticShadow, float4(p + n * 0.05, 1.0));
    float3 c = ls.xyz / ls.w;
    float2 uv = ClipToUv(c.xy);
    if (any(uv < 0.0) || any(uv > 1.0) || c.z < 0.0 || c.z > 1.0) return 0.0;
    float lit = 0.0;
    [unroll] for (int x = -1; x <= 1; x++)
        [unroll] for (int y = -1; y <= 1; y++)
            lit += StaticShadowTex.SampleCmpLevelZero(StaticShadowTex_s, uv + float2(x, y) * F.Misc.z, c.z);
    return 1.0 - lit / 9.0;
}

float CascadeShadow(float3 p, float depth, float3 n)
{
    if (F.LightColor.w < 0.5 || depth <= 0.0) return 0.0;
    int cascade = depth < F.CascadeSplits.x ? 0 : depth < F.CascadeSplits.y ? 1 : 2;
    float offset = cascade == 0 ? 0.02 : cascade == 1 ? 0.05 : 0.1;
    float4 ls = mul(F.Cascade[cascade], float4(p + n * offset, 1.0));
    float3 c = ls.xyz / ls.w;
    float2 uv = ClipToUv(c.xy);
    if (any(uv < 0.0) || any(uv > 1.0) || c.z < 0.0 || c.z > 1.0) return 0.0;
    float texel = F.Misc3.w;
    float lit = 0.0;
    [unroll] for (int x = -1; x <= 1; x++)
        [unroll] for (int y = -1; y <= 1; y++)
            lit += CascadeTex.SampleCmpLevelZero(CascadeTex_s, float3(uv + float2(x, y) * texel, cascade), c.z);
    return 1.0 - lit / 9.0;
}

float3 ApplyNormalMap(float3 N, VSOut i)
{
    if (MatFlags0.w == 0) return N;
    float t = F.EyePos.w;
    float2 baseUv = i.Uv * MatParams1.z;
    float3 s1 = NormalTex.Sample(NormalTex_s, baseUv + NormalPan.xy * t).xyz * 2.0 - 1.0;
    float3 tn = s1;
    if (MatParams1.w != 1.0 || any(NormalPan.zw != 0.0))
    {
        float3 s2 = NormalTex.Sample(NormalTex_s, baseUv * MatParams1.w + NormalPan.zw * t).xyz * 2.0 - 1.0;
        tn = normalize(s1 + s2);
    }
    tn.xy *= MatParams1.y;
    tn = normalize(tn);
    float3 T = normalize(i.Tangent.xyz - N * dot(N, i.Tangent.xyz));
    float3 B = cross(N, T) * i.Tangent.w;
    return normalize(T * tn.x + B * tn.y + N * tn.z);
}

float3 SampleReflectionEnv(float3 dir)
{
    float u = atan2(dir.z, dir.x) / (2.0 * PI) + 0.5;
    float v = 0.5 - asin(clamp(dir.y, -1.0, 1.0)) / PI;
    float3 raw = ReflectionEnvTex.SampleLevel(ReflectionEnvTex_s, float2(u, v), 0).rgb * F.Misc2.x;
    return F.Misc2.z > 0.5 ? raw : pow(max(raw, 0.0), 2.2);
}

// Screen-space reflection against the opaque scene (grabbed colour + linear view depth).
float4 SsrReflect(float3 N, float3 worldPos, float2 fragCoord)
{
    if (F.Misc2.w < 0.5) return 0.0;
    float3 vp = mul(F.View, float4(worldPos, 1.0)).xyz;
    float3 vn = normalize(mul((float3x3)F.View, N));
    float3 rd = normalize(reflect(normalize(vp), vn));
    if (rd.z > 0.0) return 0.0;
    float stepSize = max(-vp.z, 1.0) * 0.08;
    float thickness = max(stepSize * 1.5, 0.15);
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    float dither = frac(magic.z * frac(dot(fragCoord + F.Misc3.x, magic.xy))) * 0.5;
    float3 ray = vp + rd * stepSize * dither, prev = ray;
    bool hit = false;
    [loop] for (int s = 0; s < 32; s++)
    {
        prev = ray;
        ray += rd * stepSize;
        float4 clip = mul(F.Proj, float4(ray, 1.0));
        if (clip.w <= 0.0) break;
        float2 uv = ClipToUv(clip.xy / clip.w);
        if (any(uv < 0.0) || any(uv > 1.0)) break;
        float sz = -SceneDepthTex.SampleLevel(SceneDepthTex_s, uv, 0).r;
        if (ray.z <= sz && ray.z > sz - thickness) { hit = true; break; }
    }
    if (!hit) return 0.0;
    float3 lo = prev, hi = ray;
    float2 huv = 0.5;
    [unroll] for (int b = 0; b < 6; b++)
    {
        float3 mid = (lo + hi) * 0.5;
        float4 clip = mul(F.Proj, float4(mid, 1.0));
        huv = ClipToUv(clip.xy / clip.w);
        if (mid.z <= -SceneDepthTex.SampleLevel(SceneDepthTex_s, huv, 0).r) hi = mid; else lo = mid;
    }
    float2 edge = min(huv, 1.0 - huv);
    float fade = saturate(min(edge.x, edge.y) / 0.1);
    // Five taps (centre + diagonals) soften the dithered hits.
    float2 texel = F.Misc3.yz;
    float3 col = SceneColorTex.SampleLevel(SceneColorTex_s, huv, 0).rgb;
    col += SceneColorTex.SampleLevel(SceneColorTex_s, huv + float2(-texel.x, -texel.y), 0).rgb;
    col += SceneColorTex.SampleLevel(SceneColorTex_s, huv + float2(texel.x, -texel.y), 0).rgb;
    col += SceneColorTex.SampleLevel(SceneColorTex_s, huv + float2(-texel.x, texel.y), 0).rgb;
    col += SceneColorTex.SampleLevel(SceneColorTex_s, huv + float2(texel.x, texel.y), 0).rgb;
    col *= 0.2;
    return float4(pow(max(col, 0.0), 2.2), fade);
}

struct PSOut
{
    float4 Color : SV_Target0;
#ifdef DEPTH_OUT
    float Depth : SV_Target1;
#endif
};

PSOut PSMain(VSOut i, bool frontFacing : SV_IsFrontFace)
{
    DrawData D = Draws[i.DrawId];
    float3 N = normalize(i.Normal) * (frontFacing ? 1.0 : -1.0);
    N = ApplyNormalMap(N, i);
    float3 V = normalize(F.EyePos.xyz - i.World);
    float3 L = normalize(F.LightDir.xyz);
    float3 H = normalize(V + L);

    float4 tex = MatFlags0.x == 1 ? AlbedoTex.Sample(AlbedoTex_s, i.Uv) : 1.0;
    tex *= BaseColor * float4(i.Color.rgb, 1.0);
    float3 raw = tex.rgb;
    if (TintColor.w > 0.5)
    {
        float4 mask = TintMaskTex.Sample(TintMaskTex_s, i.Uv);
        raw = lerp(raw, saturate(mask.rgb * TintColor.rgb * 2.2), mask.a);
    }
    float3 albedo = pow(max(raw, 0.0), 2.2);
    float alpha = saturate(tex.a * MatParams0.w * D.DrawParams.z);
    if (MatFlags0.z == 1 && alpha < MatParams1.x) discard;

    float metal = saturate(MatParams0.x);
    float rough = clamp(MatParams0.y, 0.04, 1.0);
    if (MatFlags0.y == 1)
    {
        float4 mr = MetalRoughTex.Sample(MetalRoughTex_s, i.Uv);
        rough = clamp(rough * mr.g, 0.04, 1.0);
        metal *= mr.b;
    }
    float specStrength = D.DrawParams.x >= 0.0 ? D.DrawParams.x : MatParams0.z;
    float shininess = lerp(128.0, 4.0, rough);
    float3 specColor = lerp(0.04, albedo, metal);
    float NdotL = max(dot(N, L), 0.0);
    float spec = pow(max(dot(N, H), 0.0), shininess);
    float viewDepth = -mul(F.View, float4(i.World, 1.0)).z;
    float3 sun = F.LightColor.rgb * F.LightDir.w;

    float3 color = 0.0;
    if (D.Flags.x == 0)
    {
        float lit = 1.0 - max(CascadeShadow(i.World, viewDepth, N), StaticShadow(i.World, N));
        color += (albedo * NdotL + specColor * spec * NdotL * specStrength) * sun * lit;
        int n = min(D.Flags.y, MAX_POINT_LIGHTS);
        for (int li = 0; li < n; li++)
        {
            PointLightData pl = Lights[D.LightIndex[li >> 2][li & 3]];
            float4 pr = pl.PositionRadius;
            float3 lc = pl.Color.rgb;
            float3 lv = pr.xyz - i.World;
            float d = length(lv);
            float3 l = lv / max(d, 0.0001);
            float falloff = saturate(1.0 - pow(d / max(pr.w, 0.01), 4.0));
            float atten = falloff * falloff / (d * d + 1.0);
            float nl = max(dot(N, l), 0.0);
            float sp = pow(max(dot(N, normalize(V + l)), 0.0), shininess);
            color += (albedo * nl + specColor * sp * nl * specStrength) * lc * atten;
        }
    }
    else
    {
        // All baked direct light, plus the sun's share of it (N.L x visibility) so a mover's shadow can take exactly
        // the sun back out where it falls.
        float3 baked = LightmapTex.Sample(LightmapTex_s, i.LightmapUv).rgb * albedo;
        if (D.Flags.z == 1 && F.LightColor.w > 0.5)
        {
            float sunShare = SunLightmapTex.Sample(SunLightmapTex_s, i.LightmapUv).r;
            if (sunShare > 0.0) baked -= sunShare * sun * albedo * CascadeShadow(i.World, viewDepth, N);
        }
        color += max(baked, 0.0);
        if (rough < 0.15)
            color += specColor * spec * NdotL * specStrength * sun * (1.0 - StaticShadow(i.World, N));
    }

    // A full bake has the sky's light in the lightmap already, shadowed by walls and roofs (so rooms are dark
    // until lit); otherwise the sky lights everything evenly.
    if (D.Flags.w == 0)
    {
        float3 ambient = F.SkyColor.w > 0.5 ? EnvShAmbient(N) : lerp(F.GroundColor.rgb, F.SkyColor.rgb, N.y * 0.5 + 0.5);
        color += ambient * albedo;
    }

    float3 emissive = EmissiveColor.xyz;
    if (MatFlags1.y != 0) emissive *= EmissiveTex.Sample(EmissiveTex_s, i.Uv).rgb;
    if (MatFlags1.z != 0) emissive += albedo * tex.a;
    color += emissive;

    if (rough < 0.15)
    {
        float NdotV = max(dot(N, V), 0.0);
        float3 fresnel = specColor + (1.0 - specColor) * pow(1.0 - NdotV, 5.0);
        float3 refl = F.Misc2.y > 0.5 ? SampleReflectionEnv(reflect(-V, N)) : 0.0;
        if (MatFlags1.x == 1)
        {
            float4 s = SsrReflect(N, i.World, i.Pos.xy);
            refl = lerp(refl, s.rgb, s.a);
        }
        float k = saturate(max(fresnel.r, max(fresnel.g, fresnel.b)) * specStrength);
        color = lerp(color, refl, min(k, 0.6));
    }

    color = color / (color + 1.0);
    color = pow(color, 1.0 / 2.2);
    if (F.FogColor.w > 0.5)
    {
        float fog = saturate((viewDepth - F.FogParams.x) / max(F.FogParams.y - F.FogParams.x, 0.001)) * F.FogParams.z;
        color = lerp(color, F.FogColor.rgb, fog);
    }

    float spawnAmount = D.DrawParams.w;
    if (spawnAmount > 0.0)
    {
        float t = 1.0 - spawnAmount;
        float h = (i.World.y - D.SpawnParams.x) / max(D.SpawnParams.y, 0.01);
        float line_ = lerp(-0.12, 1.12, saturate(t / 0.6));
        float edge = (h - line_) / 0.03;
        if (edge > 0.0 && Hash12(i.Pos.xy) < saturate(edge)) discard;
        float band = 1.0 - saturate((line_ - h) / 0.12);
        float body = 1.0 - saturate((t - 0.6) / 0.4);
        color += D.SpawnColor.rgb * (band * band * 2.5 + body * 0.35);
    }
    float dissolve = D.DrawParams.y;
    if (dissolve > 0.0)
    {
        color *= 1.0 - saturate(dissolve / 0.35);
        float vanish = saturate((dissolve - 0.55) / 0.45);
        if (vanish > 0.0 && Hash12(i.Pos.xy) < vanish) discard;
    }

    PSOut o;
    o.Color = float4(color, MatFlags0.z == 2 ? alpha : 1.0);
#ifdef DEPTH_OUT
    o.Depth = viewDepth;
#endif
    return o;
}

#endif // STAGE_FRAGMENT

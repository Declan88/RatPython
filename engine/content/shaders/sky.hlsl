// Equirectangular sky on a full-screen triangle at the far plane (reversed Z: depth 0), drawn after opaque geometry
// with a GREATER_OR_EQUAL test so it only fills pixels nothing else covered.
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
FRAG_CBUFFER(SkyCB, 0)
{
    float4x4 InvViewProj;   // rotation-only view
    float4 Params;          // x exposure, y is hdr, z yaw radians, w flat span degrees (0 = spherical)
    float4 Fog;             // rgb, a sky density
};
FRAG_TEXTURE(Texture2D, SkyTex, 0)

struct PSOut
{
    float4 Color : SV_Target0;
#ifdef DEPTH_OUT
    float Depth : SV_Target1;
#endif
};

PSOut PSMain(VSOut i)
{
    float2 ndc = float2(i.Uv.x * 2.0 - 1.0, 1.0 - i.Uv.y * 2.0);
    float c = cos(Params.z), s = sin(Params.z);
    float4 p = mul(InvViewProj, float4(ndc, 0.5, 1.0));
    float3 dir = normalize(p.xyz / p.w);
    dir = float3(c * dir.x - s * dir.z, dir.y, s * dir.x + c * dir.z);
    float u = atan2(dir.z, dir.x) / (2.0 * PI) + 0.5;
    float v = 0.5 - asin(clamp(dir.y, -1.0, 1.0)) / PI;
    if (Params.w > 0.0)
    {
        // Flat: the panorama laid straight on the screen by longitude/latitude around the view's centre, Params.w
        // degrees of its height in view and as many across as the screen's shape gives: nothing is stretched.
        float4 pc = mul(InvViewProj, float4(0.0, 0.0, 0.5, 1.0));
        float4 pr = mul(InvViewProj, float4(1.0, 0.0, 0.5, 1.0));
        float4 pu = mul(InvViewProj, float4(0.0, 1.0, 0.5, 1.0));
        float3 centre = pc.xyz / pc.w;
        float aspect = length(pr.xyz / pr.w - centre) / length(pu.xyz / pu.w - centre);
        float3 f = normalize(centre);
        f = float3(c * f.x - s * f.z, f.y, s * f.x + c * f.z);
        float2 n = float2(i.Uv.x - 0.5, 0.5 - i.Uv.y);
        u = atan2(f.z, f.x) / (2.0 * PI) + 0.5 + n.x * Params.w * aspect / 360.0;
        v = 0.5 - asin(clamp(f.y, -1.0, 1.0)) / PI - n.y * Params.w / 180.0;
    }
    float3 col = SkyTex.SampleLevel(SkyTex_s, float2(u, clamp(v, 0.001, 0.999)), 0).rgb * Params.x;
    if (Params.y > 0.5)
    {
        col = col / (col + 1.0);
        col = pow(col, 1.0 / 2.2);
    }
    col = lerp(col, Fog.rgb, Fog.a);
    PSOut o;
    o.Color = float4(col, 1.0);
#ifdef DEPTH_OUT
    o.Depth = 1e6;
#endif
    return o;
}
#endif

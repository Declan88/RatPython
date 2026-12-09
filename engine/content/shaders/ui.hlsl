// The 2D UI (Rat.UI.Canvas, Graphics/UIRenderer): textured, tinted quads in pixel space (top-left origin), read from
// a storage buffer by SV_VertexID. Solid shapes sample a white texture, text samples the glyph atlas (white RGB,
// coverage in alpha), so everything shares one shader. Straight alpha blending.
#include "common.hlsli"

struct UIQuad
{
    float4 C01;    // corner 0 xy, corner 1 xy (pixels): top-left, top-right
    float4 C23;    // corner 2 xy, corner 3 xy: bottom-right, bottom-left
    float4 Uv01;
    float4 Uv23;
    float4 Color;
};

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;
    float4 Color : TEXCOORD1;
};

#ifdef STAGE_VERTEX
VERT_STORAGE_BUFFER(UIQuad, Quads, 0)
VERT_CBUFFER(UICB, 0)
{
    float4 Screen;   // xy: target size in pixels; z: the batch's first quad
};

static const uint CornerOf[6] = { 0, 1, 2, 0, 2, 3 };

VSOut VSMain(uint id : SV_VertexID)
{
    UIQuad q = Quads[(uint)Screen.z + id / 6];
    uint c = CornerOf[id % 6];
    float2 p = c == 0 ? q.C01.xy : c == 1 ? q.C01.zw : c == 2 ? q.C23.xy : q.C23.zw;
    float2 uv = c == 0 ? q.Uv01.xy : c == 1 ? q.Uv01.zw : c == 2 ? q.Uv23.xy : q.Uv23.zw;
    VSOut o;
    o.Pos = float4(p.x / Screen.x * 2.0 - 1.0, 1.0 - p.y / Screen.y * 2.0, 0.0, 1.0);
    o.Uv = uv;
    o.Color = q.Color;
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_TEXTURE(Texture2D, Tex, 0)
float4 PSMain(VSOut i) : SV_Target0
{
    return Tex.Sample(Tex_s, i.Uv) * i.Color;
}
#endif

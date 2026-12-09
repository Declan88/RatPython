// The editor's Dear ImGui draw lists (Rat.Editor ImGuiRenderer): vertices read from a storage buffer by the index
// buffer's values (SV_VertexID), pixel space with a top-left origin, colour packed RGBA8. Straight alpha blending.
// An "opaque" draw (the 3D viewport's picture) ignores the texture's alpha.
#include "common.hlsli"

struct ImVert
{
    float2 Pos;
    float2 Uv;
    uint Col;
};

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv : TEXCOORD0;
    float4 Color : TEXCOORD1;
};

#ifdef STAGE_VERTEX
VERT_STORAGE_BUFFER(ImVert, Verts, 0)
VERT_CBUFFER(ImGuiVertCB, 0)
{
    float4 Screen;   // xy: display size in pixels; z: this draw list's first vertex
};

VSOut VSMain(uint id : SV_VertexID)
{
    ImVert v = Verts[(uint)Screen.z + id];
    VSOut o;
    o.Pos = float4(v.Pos.x / Screen.x * 2.0 - 1.0, 1.0 - v.Pos.y / Screen.y * 2.0, 0.0, 1.0);
    o.Uv = v.Uv;
    o.Color = float4(v.Col & 0xff, (v.Col >> 8) & 0xff, (v.Col >> 16) & 0xff, v.Col >> 24) / 255.0;
    return o;
}
#endif

#ifdef STAGE_FRAGMENT
FRAG_TEXTURE(Texture2D, Tex, 0)
FRAG_CBUFFER(ImGuiFragCB, 0)
{
    float4 Mode;   // x: 1 = opaque picture
};

float4 PSMain(VSOut i) : SV_Target0
{
    float4 t = Tex.Sample(Tex_s, i.Uv);
    if (Mode.x > 0.5) t.a = 1.0;
    return t * i.Color;
}
#endif

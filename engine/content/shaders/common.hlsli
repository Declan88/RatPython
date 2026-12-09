// Shared declarations for every shader. Compiled offline by tools/Rat.ShaderCompiler (DXC → SPIR-V and DXIL, spirv-cross → MSL).
//
// SDL GPU resource layout (SPIR-V descriptor sets):
//   vertex:   set 0 = sampled textures then storage buffers, set 1 = uniform buffers
//   fragment: set 2 = sampled textures then storage buffers, set 3 = uniform buffers
// The same registers serve D3D12 (DXIL): vertex t/s space0 and b space1, fragment t/s space2 and b space3.
// Vertex inputs: [[vk::location(N)]] with the semantic TEXCOORDN (SDL's D3D12 backend binds attribute N to
// TEXCOORD N; Vulkan and Metal go by the location).
// Textures are combined image samplers. Matrices are System.Numerics row-major uploads read as HLSL column_major,
// so mul(M, v) here equals v * M on the C# side.
//
// Conventions: clip space y up, depth 0..1 with REVERSED Z for the camera (near = 1, far = 0), texture and screen
// origin top-left. Shadow maps use normal 0..1 depth.

#ifndef RAT_COMMON_HLSLI
#define RAT_COMMON_HLSLI

#define VERT_CBUFFER(name, slot) [[vk::binding(slot, 1)]] cbuffer name : register(b##slot, space1)
#define FRAG_CBUFFER(name, slot) [[vk::binding(slot, 3)]] cbuffer name : register(b##slot, space3)

// Read-only storage buffer for the vertex stage (set 0, after any vertex textures; none of ours have any).
// Uniform pushes are limited to a few KiB per block, so big arrays (bone palettes) live here.
#define VERT_STORAGE_BUFFER(type, name, slot) [[vk::binding(slot, 0)]] StructuredBuffer<type> name : register(t##slot, space0);

// Read-only storage buffer for the fragment stage: set 2, numbered after the stage's textures.
#define FRAG_STORAGE_BUFFER(type, name, slot) [[vk::binding(slot, 2)]] StructuredBuffer<type> name : register(t##slot, space2);

#define FRAG_TEXTURE(type, name, slot) \
    [[vk::combinedImageSampler]] [[vk::binding(slot, 2)]] type name : register(t##slot, space2); \
    [[vk::combinedImageSampler]] [[vk::binding(slot, 2)]] SamplerState name##_s : register(s##slot, space2);

#define FRAG_SHADOW(type, name, slot) \
    [[vk::combinedImageSampler]] [[vk::binding(slot, 2)]] type name : register(t##slot, space2); \
    [[vk::combinedImageSampler]] [[vk::binding(slot, 2)]] SamplerComparisonState name##_s : register(s##slot, space2);

static const float PI = 3.14159265359;

// clip-space xy (y up) → texture uv (origin top-left)
float2 ClipToUv(float2 ndc) { return float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5); }

// Fullscreen triangle from SV_VertexID: uv origin top-left.
void FullscreenTriangle(uint id, float depth, out float4 pos, out float2 uv)
{
    float2 p = float2((id << 1) & 2, id & 2);
    pos = float4(p * 2.0 - 1.0, depth, 1.0);
    uv = float2(p.x, 1.0 - p.y);
}

float Hash12(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }

// Per-frame values shared by every lit draw. Must match FrameBlock in Rendering/Renderer.cs.
struct FrameData
{
    float4x4 ViewProj;
    float4x4 View;
    float4x4 Proj;
    float4x4 Cascade[3];
    float4x4 StaticShadow;
    float4 CascadeSplits;   // xyz splits (view depth)
    float4 EyePos;          // xyz eye, w time
    float4 LightDir;        // xyz towards the sun, w intensity
    float4 LightColor;      // rgb, w has cascades
    float4 SkyColor;        // rgb, w use env SH
    float4 GroundColor;     // rgb, w env yaw (radians)
    float4 EnvSh[9];
    float4 FogColor;        // rgb, w enabled
    float4 FogParams;       // x start, y end, z max density
    float4 Misc;            // x near, y far, z static shadow texel, w has static shadow
    float4 Misc2;           // x reflection exposure, y has reflection env, z reflection is hdr, w has scene grab
    float4 Misc3;           // x frame offset, y 1/width, z 1/height (SSR taps), w cascade texel
};

#endif

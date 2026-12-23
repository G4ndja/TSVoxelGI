#ifndef TSVOXELGI_SCREEN_HLSL
#define TSVOXELGI_SCREEN_HLSL
#include "TSVoxelGICommon.hlsl"

// Fullscreen vertex and depth helpers shared by the screen passes.
UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
float4 _CameraDepthTexture_TexelSize;
float4x4 _TSVGI_InvViewProj;

struct ScreenVarying
{
    float4 pos : SV_POSITION;
    float2 uv : TEXCOORD0;
};

ScreenVarying ScreenVert(uint id : SV_VertexID)
{
    const float2 corners[6] = { float2(0, 0), float2(0, 1), float2(1, 0), float2(1, 0), float2(0, 1), float2(1, 1) };
    ScreenVarying o;
    o.uv = corners[id];
    float2 ndc = o.uv * 2.0 - 1.0;
    o.pos = float4(ndc.x, ndc.y * _ProjectionParams.x, 0.0, 1.0);
    return o;
}

float SampleRawDepth(float2 uv)
{
    return SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
}

bool IsSkyDepth(float raw)
{
    #if defined(UNITY_REVERSED_Z)
        return raw <= 1e-6;
    #else
        return raw >= 0.999999;
    #endif
}

float3 ReconstructWorldPos(float2 uv, float raw)
{
    #if !defined(UNITY_REVERSED_Z)
        raw = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, raw);
    #endif
    float4 world = mul(_TSVGI_InvViewProj, float4(uv * 2.0 - 1.0, raw, 1.0));
    return world.xyz * rcp(world.w);
}

// Flat surface normal from depth. Normal maps must not decide which side of a wall
// a pixel is on. Raw depth is linear on a plane, so the closer neighbour is on it.
float3 ReconstructSurfaceNormal(float2 uv, float raw, float3 worldPos, float3 view, float3 shadingNormal)
{
    float2 t = _CameraDepthTexture_TexelSize.xy;
    if (t.x <= 0.0 || t.y <= 0.0) return shadingNormal;

    float2 dx = float2(t.x, 0.0), dy = float2(0.0, t.y);
    float left = SampleRawDepth(uv - dx), right = SampleRawDepth(uv + dx);
    float down = SampleRawDepth(uv - dy), up = SampleRawDepth(uv + dy);
    bool useRight = uv.x < t.x || (uv.x <= 1.0 - t.x && abs(right - raw) < abs(left - raw));
    bool useUp = uv.y < t.y || (uv.y <= 1.0 - t.y && abs(up - raw) < abs(down - raw));
    float rawH = useRight ? right : left;
    float rawV = useUp ? up : down;
    if (IsSkyDepth(rawH) || IsSkyDepth(rawV)) return shadingNormal;

    float3 h = ReconstructWorldPos(uv + (useRight ? dx : -dx), rawH) - worldPos;
    float3 v = ReconstructWorldPos(uv + (useUp ? dy : -dy), rawV) - worldPos;
    // Both neighbours lie across a silhouette.
    float reach = 0.08 * length(_WorldSpaceCameraPos - worldPos);
    if (max(dot(h, h), dot(v, v)) > reach * reach) return shadingNormal;

    float3 n = cross(v, h);
    float len2 = dot(n, n);
    if (len2 < 1e-12) return shadingNormal;
    n *= rsqrt(len2);
    return dot(n, view) < 0.0 ? -n : n;
}

// 1 in the middle of a solid voxel, falling to 0 in the middle of an empty neighbour.
Texture3D<float> _TSVGI_Solidity;
SamplerState sampler_TSVGI_Solidity;
float4 _TSVGI_GridOriginSize;

float Solidity(float3 rel)
{
    return _TSVGI_Solidity.SampleLevel(sampler_TSVGI_Solidity, rel / float3(TSVGI_VOXEL_X, TSVGI_VOXEL_Y, TSVGI_VOXEL_Z), 0);
}

// Voxels are thicker than walls and chair legs. A pixel next to one can lie inside its voxel, where
// no probe sees it, so its light sample moves out to the open side. A wall that is open on both sides
// is special: the light behind it is another room's, so there the side of the camera counts.
// slack: how much softer visibility gets for a point that is still inside something small, in metres.
// Everything here changes smoothly. A yes or no per voxel would draw the voxel grid on the floor.
float3 LeaveSolid(float3 pos, float3 n, float3 v, out float slack)
{
    float size = _TSVGI_GridOriginSize.w;
    float3 rel = (pos - _TSVGI_GridOriginSize.xyz) / size;
    float inside = Solidity(rel);
    slack = 0.0;
    if (inside < 0.004) return pos;
    float3 ahead = 1.0 - float3(Solidity(rel + float3(1, 0, 0)), Solidity(rel + float3(0, 1, 0)), Solidity(rel + float3(0, 0, 1)));
    float3 behind = 1.0 - float3(Solidity(rel - float3(1, 0, 0)), Solidity(rel - float3(0, 1, 0)), Solidity(rel - float3(0, 0, 1)));
    // A wall goes on for more than a metre to a side, and up from a floor or down from a ceiling.
    // A chair does not.
    float along_x = max(Solidity(rel + float3(2.5, 0, 0)), Solidity(rel - float3(2.5, 0, 0)));
    float along_z = max(Solidity(rel + float3(0, 0, 2.5)), Solidity(rel - float3(0, 0, 2.5)));
    float high = max(Solidity(rel + float3(0, 2.5, 0)) * saturate(1.0 + n.y), Solidity(rel - float3(0, 2.5, 0)) * saturate(1.0 - n.y));
    float3 wall = float3(along_z, 0.0, along_x) * high;
    float3 towards = lerp(0.5, saturate(0.5 + 1.5 * v), wall);
    float3 push = ahead * towards - behind * (1.0 - towards);
    rel += push * (inside * 1.2);
    slack = Solidity(rel) * (1.0 - max(wall.x, wall.z)) * 0.5;
    return rel * size + _TSVGI_GridOriginSize.xyz;
}

#endif

#ifndef TSVOXELGI_SCREEN_HLSL
#define TSVOXELGI_SCREEN_HLSL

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

#endif

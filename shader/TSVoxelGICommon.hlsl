#ifndef TSVOXELGI_COMMON_HLSL
#define TSVOXELGI_COMMON_HLSL

// Enlarged v0.3.0 volume: 192x64x192 @ 0.5m = 96m x 32m x 96m voxels
#define TSVGI_VOXEL_X 192
#define TSVGI_VOXEL_Y 64
#define TSVGI_VOXEL_Z 192
#define TSVGI_VOXEL_COUNT (TSVGI_VOXEL_X * TSVGI_VOXEL_Y * TSVGI_VOXEL_Z)

#define TSVGI_COARSE_X 48
#define TSVGI_COARSE_Y 16
#define TSVGI_COARSE_Z 48

// Probe grid dimensions (ProbeX, ProbeY, ProbeZ) and atlas layout (ProbesPerRow, ProbeRows)
// are driven dynamically via uniforms so GI Radius (16..40m) and vertical height scale cleanly.
#define TSVGI_IRR_INNER 6
#define TSVGI_IRR_TILE 8
#define TSVGI_DIST_INNER 14
#define TSVGI_DIST_TILE 16

// 8x2x8 spatial light cluster grid (up to 512 scene lights, 32 per 12x16x12m cell)
#define TSVGI_CLUSTER_X 8
#define TSVGI_CLUSTER_Y 2
#define TSVGI_CLUSTER_Z 8
#define TSVGI_CLUSTER_MAX_LIGHTS 32

#define TSVGI_IRR_GAMMA 5.0
#define TSVGI_PI 3.14159265359
#define TSVGI_TWO_PI 6.28318530718

struct GiPointLight
{
    float4 PositionRange;   // xyz = world pos, w = range
    float4 ColorIntensity;  // rgb = linear color, w = intensity
    float4 DirectionCone;   // xyz = normalized spot dir, w = cos(halfAngle) or -2 for point light
};

// -----------------------------------------------------------------------------
// Voxel & cluster addressing
// -----------------------------------------------------------------------------
uint VoxelFlatIndex(int3 cell)
{
    return (uint)(cell.x + cell.z * TSVGI_VOXEL_X + cell.y * (TSVGI_VOXEL_X * TSVGI_VOXEL_Z));
}

uint CoarseFlatIndex(int3 coarseCell)
{
    return (uint)(coarseCell.x + coarseCell.z * TSVGI_COARSE_X + coarseCell.y * (TSVGI_COARSE_X * TSVGI_COARSE_Z));
}

uint LightClusterIndex(int3 c)
{
    return (uint)(c.x + c.z * TSVGI_CLUSTER_X + c.y * (TSVGI_CLUSTER_X * TSVGI_CLUSTER_Z));
}

bool IsCellInBounds(int3 cell)
{
    return cell.x >= 0 && cell.x < TSVGI_VOXEL_X &&
           cell.y >= 0 && cell.y < TSVGI_VOXEL_Y &&
           cell.z >= 0 && cell.z < TSVGI_VOXEL_Z;
}

uint PackAlbedoConfidence(float3 linearColor, uint confidence)
{
    float3 enc = sqrt(saturate(linearColor));
    uint r = (uint)round(enc.r * 255.0);
    uint g = (uint)round(enc.g * 255.0);
    uint b = (uint)round(enc.b * 255.0);
    uint a = min(confidence, 255u);
    return (a << 24) | (b << 16) | (g << 8) | r;
}

// One 32-bit entry per voxel. Same-frame samples compete by perceptual luminance
// (7-bit rank in bits 24..30). During resolve the priority byte becomes a countdown.
// The low 24 bits always describe the same face and linear HDR value.
uint SurfaceFace(float3 n)
{
    float3 a = abs(n);
    if (a.x >= max(a.y, a.z)) return n.x >= 0 ? 0u : 1u;
    if (a.y >= a.z) return n.y >= 0 ? 2u : 3u;
    return n.z >= 0 ? 4u : 5u;
}

uint PackSurfaceLight(float3 radiance, float3 normal, uint rank)
{
    uint3 rgb = (uint3)round(sqrt(saturate(radiance * 0.125)) * 127.0);
    return 0x80000000u | (min(rank, 127u) << 24u) | (SurfaceFace(normal) << 21u)
        | (rgb.b << 14u) | (rgb.g << 7u) | rgb.r;
}

float3 ReadSurfaceLight(uint packed, float3 face)
{
    if (packed == 0u || ((packed >> 21u) & 7u) != SurfaceFace(face)) return 0.0;
    float3 enc = float3(packed & 127u, (packed >> 7u) & 127u, (packed >> 14u) & 127u) / 127.0;
    return enc * enc * (8.0 * saturate(float(packed >> 24u) / 4.0));
}

float3 UnpackAlbedo(uint packed)
{
    if (packed == 0u)
        return float3(0.28, 0.25, 0.22);
    float3 enc = float3(
        (float)(packed & 255u),
        (float)((packed >> 8) & 255u),
        (float)((packed >> 16) & 255u)) * (1.0 / 255.0);
    return enc * enc;
}

// -----------------------------------------------------------------------------
// Octahedral mapping (Cigolle et al. 2014 / Majercik et al. 2019)
// -----------------------------------------------------------------------------
float2 SignNotZero(float2 v)
{
    return float2(v.x >= 0.0 ? 1.0 : -1.0, v.y >= 0.0 ? 1.0 : -1.0);
}

float2 OctEncode(float3 v)
{
    float l1 = abs(v.x) + abs(v.y) + abs(v.z);
    float2 p = v.xy * rcp(max(l1, 1e-6));
    if (v.z <= 0.0)
        p = (1.0 - abs(p.yx)) * SignNotZero(p);
    return p;
}

float3 OctDecode(float2 p)
{
    float3 v = float3(p.x, p.y, 1.0 - abs(p.x) - abs(p.y));
    if (v.z < 0.0)
        v.xy = (1.0 - abs(v.yx)) * SignNotZero(v.xy);
    return normalize(v);
}

float2 InteriorTexelToOct(uint2 localCoord, uint innerSize)
{
    return (((float2(localCoord) - 0.5) / float(innerSize)) * 2.0) - 1.0;
}

uint2 OctBorderSource(uint2 localCoord, uint innerSize)
{
    uint M = innerSize + 1u;
    bool left   = (localCoord.x == 0u);
    bool right  = (localCoord.x == M);
    bool bottom = (localCoord.y == 0u);
    bool top    = (localCoord.y == M);

    if (left  && bottom) return uint2(innerSize, innerSize);
    if (right && bottom) return uint2(1u, innerSize);
    if (left  && top)    return uint2(innerSize, 1u);
    if (right && top)    return uint2(1u, 1u);

    if (left)   return uint2(1u, M - localCoord.y);
    if (right)  return uint2(innerSize, M - localCoord.y);
    if (bottom) return uint2(M - localCoord.x, 1u);
    return uint2(M - localCoord.x, innerSize);
}

float3 SphericalFibonacci(uint i, uint n)
{
    const float PHI = 1.6180339887498948;
    float z = 1.0 - (2.0 * float(i) + 1.0) / float(n);
    float r = sqrt(max(0.0, 1.0 - z * z));
    float theta = TSVGI_TWO_PI * frac(float(i) / PHI);
    return float3(cos(theta) * r, sin(theta) * r, z);
}

// -----------------------------------------------------------------------------
// Probe grid toroidal storage mapping
// -----------------------------------------------------------------------------
int3 ToroidalMod(int3 coord, int3 dims)
{
    // The input is the sum or difference of two coordinates in [0, dim).
    return coord + int3(coord < 0) * dims - int3(coord >= dims) * dims;
}

uint StorageCoordToProbeIndex(int3 sc, int3 probeCounts)
{
    return (uint)(sc.x + sc.z * probeCounts.x + sc.y * (probeCounts.x * probeCounts.z));
}

int3 ProbeIndexToStorageCoord(uint idx, int3 probeCounts)
{
    uint px = (uint)probeCounts.x;
    uint plane = px * (uint)probeCounts.z;
    int y = (int)(idx / plane);
    uint rem = idx - (uint)y * plane;
    int z = (int)(rem / px);
    int x = (int)(rem - (uint)z * px);
    return int3(x, y, z);
}

uint2 ProbeIndexToAtlasTile(uint probeIdx, uint probesPerRow)
{
    uint ty = probeIdx / probesPerRow;
    uint tx = probeIdx - ty * probesPerRow;
    return uint2(tx, ty);
}

float2 ProbeIrradianceUV(uint probeIdx, float3 dir, uint probesPerRow, float2 irrInvSize)
{
    uint2 tile = ProbeIndexToAtlasTile(probeIdx, probesPerRow);
    float2 oct = OctEncode(dir / max(length(dir), 1e-6));
    float2 texel = float2(tile * TSVGI_IRR_TILE) + 1.0 + (oct * 0.5 + 0.5) * float(TSVGI_IRR_INNER);
    return texel * irrInvSize;
}

float2 ProbeDistanceUV(uint probeIdx, float3 dir, uint probesPerRow, float2 distInvSize)
{
    uint2 tile = ProbeIndexToAtlasTile(probeIdx, probesPerRow);
    float2 oct = OctEncode(dir / max(length(dir), 1e-6));
    float2 texel = float2(tile * TSVGI_DIST_TILE) + 1.0 + (oct * 0.5 + 0.5) * float(TSVGI_DIST_INNER);
    return texel * distInvSize;
}

float3 EvalAnalyticalAmbient(float3 N, float3 skyCol, float3 eqCol, float3 gndCol)
{
    float ny = clamp(N.y, -1.0, 1.0);
    return ny >= 0.0 ? lerp(eqCol, skyCol, ny) : lerp(eqCol, gndCol, -ny);
}

// -----------------------------------------------------------------------------
// DDGI Volume Sampling (Majercik et al. 2019/2021 + NVIDIA RTXGI Chebyshev)
// state.w conventions:
//   < 0.0  : confirmed trapped/inactive inside solid wall or hollow cavity (resolved, skipped)
//   0.25   : freshly scrolled, waiting for first trace (untraced, skipped -> zero pop-in!)
//   >= 1.0 : traced valid probe
// -----------------------------------------------------------------------------
float3 DDGISampleIrradiance(
    float3 worldPos,
    float3 biasedPos,
    float3 N_geo,
    float3 N_shading,
    float3 probeOrigin,
    float3 probeSpacing,
    int3 scrollOffset,
    int3 probeCounts,
    uint probesPerRow,
    float4 atlasInvSize,
    Texture2D<float4> irrAtlas,
    Texture2D<float2> distAtlas,
    SamplerState linearClamp,
    StructuredBuffer<float4> probeStates,
    out float validConfidence)
{
    float3 relPos = (biasedPos - probeOrigin) / probeSpacing;
    int3 baseCoord = clamp(int3(floor(relPos)), int3(0, 0, 0), probeCounts - 2);
    float3 alpha = saturate(relPos - float3(baseCoord));

    float3 sumIrr = float3(0.0, 0.0, 0.0);
    float sumWeight = 0.0;
    float readySum = 0.0;

    [unroll]
    for (int i = 0; i < 8; ++i)
    {
        int3 offset = int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        int3 gridCoord = baseCoord + offset;

        int3 storageCoord = ToroidalMod(gridCoord + scrollOffset, probeCounts);
        uint probeIdx = StorageCoordToProbeIndex(storageCoord, probeCounts);

        float3 tri = lerp(1.0 - alpha, alpha, float3(offset));
        float trilinearWeight = max(0.001, tri.x * tri.y * tri.z);

        float4 pState = probeStates[probeIdx];
        if (pState.w < 0.0)
        {
            // Confirmed inactive wall/cavity probes are resolved: preserve readySum in corners
            readySum += trilinearWeight;
            continue;
        }
        if (pState.w < 0.8) continue;
        readySum += trilinearWeight;

        float3 probePos = probeOrigin + float3(gridCoord) * probeSpacing + pState.xyz;

        float3 toProbeUnbiased = probePos - worldPos;
        float unbiasedDist = length(toProbeUnbiased);
        float3 dirToProbeUnbiased = toProbeUnbiased * rcp(max(unbiasedDist, 1e-5));
        float facing = dot(dirToProbeUnbiased, N_geo);
        float wrap = (facing + 1.0) * 0.5;
        float weight = (wrap * wrap) + 0.2;

        float3 biasedToProbe = probePos - biasedPos;
        float distToProbe = length(biasedToProbe);
        float3 dirFromProbe = -biasedToProbe * rcp(max(distToProbe, 1e-5));

        float2 distMoments = distAtlas.SampleLevel(linearClamp, ProbeDistanceUV(probeIdx, dirFromProbe, probesPerRow, atlasInvSize.zw), 0).rg;
        float chebyshev = 1.0;
        if (distToProbe > distMoments.x)
        {
            float variance = max(abs(distMoments.x * distMoments.x - distMoments.y), 0.0025);
            float diff = distToProbe - distMoments.x;
            chebyshev = variance / (variance + diff * diff);
            chebyshev = max(chebyshev * chebyshev * chebyshev, 0.0);
        }
        weight *= max(0.05, chebyshev);

        weight = max(1e-6, weight);
        const float crushThreshold = 0.2;
        if (weight < crushThreshold)
            weight *= (weight * weight) * (1.0 / (crushThreshold * crushThreshold));

        weight *= trilinearWeight;

        float3 irr = irrAtlas.SampleLevel(linearClamp, ProbeIrradianceUV(probeIdx, N_shading, probesPerRow, atlasInvSize.xy), 0).rgb;
        irr = pow(max(irr, 0.0), TSVGI_IRR_GAMMA * 0.5);

        sumIrr += irr * weight;
        sumWeight += weight;
    }

    // If all 8 surrounding probes are inactive (sumWeight == 0), fall back cleanly to vanilla ambient.
    validConfidence = saturate(readySum * 2.0) * step(1e-6, sumWeight);
    float3 result = sumIrr * rcp(max(sumWeight, 1e-6));
    result *= result;
    // Wall-leak guard alongside RTXGI 0.05 Chebyshev floor: open surfaces have sumWeight >> 0.002,
    // while dark rooms with inactive indoor probes will not normalize an occluded ~2.5e-5 outdoor probe.
    result *= smoothstep(0.0, 0.002, sumWeight);
    return result;
}

#endif

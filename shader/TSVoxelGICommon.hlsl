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

// One 32-bit entry per voxel. New samples compete by distance to the
// cell centre. During resolve the priority byte becomes a countdown.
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
    return 0x80000000u | ((rank >> 1u) << 24u) | (SurfaceFace(normal) << 21u)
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

// Each cell retains one representative geometric plane from rasterization.
// 2x10 octahedral normal bits, 11 distance bits and a validity bit. The
// normal points away from the cell centre. InterlockedMax chooses the
// closest plane consistently, even when the three projections overlap.
uint PackSurfacePlane(float3 posInCell, float3 geometricNormal)
{
    float len2 = dot(geometricNormal, geometricNormal);
    if (len2 <= 1e-14) return 0;
    float3 n = geometricNormal * rsqrt(len2);
    float d = dot(posInCell - 0.5, n);
    if (d < 0) n = -n;
    uint2 oct = (uint2)round(saturate(OctEncode(n) * 0.5 + 0.5) * 1023.0);
    uint rank = (uint)round((1.0 - saturate(abs(d))) * 2047.0);
    return 0x80000000u | (rank << 20) | (oct.y << 10) | oct.x;
}

bool SameSurface(uint packed, float3 posInCell, float3 normal)
{
    if (packed == 0) return false;
    float2 oct = float2(packed & 1023u, (packed >> 10) & 1023u);
    float3 planeN = OctDecode(oct * (2.0 / 1023.0) - 1.0);
    float d = 1.0 - float((packed >> 20) & 2047u) / 2047.0;
    // Only tolerate the quantization error of the stored plane. Do not
    // infer ownership from the distance to the next cell boundary.
    return abs(dot(planeN, normal)) > 0.65 &&
        abs(dot(posInCell - 0.5, planeN) - d) < 0.003;
}

// Walk every crossed face in ray order. Clamp on the original segment so
// even grazing hits cannot push a shading point behind its own surface.
float3 ClipProbeBias(float3 pos, float3 bias, float3 N, float4 grid,
    StructuredBuffer<uint> occupancy, StructuredBuffer<uint> planes, bool checkOwner)
{
    float len = length(bias);
    if (len < 1e-6) return pos;
    float3 p = (pos - grid.xyz) / grid.w;
    float3 v = bias / grid.w;
    int3 cell = int3(floor(p));
    if (all(cell == int3(floor(p + v)))) return pos + bias;
    int3 dir = int3(sign(v));
    float3 dt = rcp(max(abs(v), 1e-9));
    float3 tMax = lerp(frac(p), 1.0 - frac(p), step(0.0, v)) * dt;
    // At most ceil(sqrt(3) * 1.7 / 0.5) + 3 faces with the UI limits.
    [loop]
    for (int i = 0; i < 10; ++i)
    {
        float t = min(tMax.x, min(tMax.y, tMax.z));
        if (t > 1.0) break;
        int3 crossed = int3(step(tMax, t.xxx + 1e-6));
        cell += dir * crossed;
        tMax += dt * float3(crossed);
        if (!IsCellInBounds(cell)) break;
        uint f = VoxelFlatIndex(cell);
        if ((occupancy[f >> 5] & (1u << (f & 31u))) == 0u) continue;
        if (checkOwner && dot(N, bias) > 0.0 && SameSurface(planes[f], p - float3(cell), N))
            continue;
        return pos + bias * saturate(t - 0.001 / len);
    }
    return pos + bias;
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
// DDGI Volume Sampling (Majercik et al. 2019/2021 + Chebyshev Visibility)
// state.w conventions:
//   < 0.0  : trapped/inactive inside solid wall (skipped)
//   0.25   : freshly scrolled, waiting for first trace (skipped -> zero pop-in!)
//   >= 1.0 : traced valid probe (smoothly fades weight in on first trace, full at >= 1.5)
// -----------------------------------------------------------------------------
float BiasClearance(float3 pos, float3 safePos, float3 desired)
{
    float3 moved = safePos - pos;
    float fraction = (dot(moved, moved) + 1e-8) / (dot(desired, desired) + 1e-8);
    return smoothstep(0.18, 0.86, fraction);
}

float3 DDGISampleIrradianceBiased(
    float3 worldPos,
    float3 biasedPos,
    float3 N,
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
    float receiverDepth,
    float freePath,
    out float validConfidence)
{
    float3 relPos = (biasedPos - probeOrigin) / probeSpacing;
    int3 baseCoord = clamp(int3(floor(relPos)), int3(0, 0, 0), probeCounts - 2);
    float3 alpha = saturate(relPos - float3(baseCoord));

    float3 sumIrr = float3(0.0, 0.0, 0.0);
    float sumWeight = 0.0;
    float readySum = 0.0;
    float4 front = 0;
    float3 sumRadiance = 0;
    float sumLinearWeight = 0;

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
        if (pState.w < 0.8) continue;
        readySum += trilinearWeight;

        float3 probePos = probeOrigin + float3(gridCoord) * probeSpacing + pState.xyz;

        float3 toProbeUnbiased = probePos - worldPos;
        float unbiasedDist = length(toProbeUnbiased);
        float3 dirToProbeUnbiased = toProbeUnbiased * rcp(max(unbiasedDist, 1e-5));
        float facing = dot(dirToProbeUnbiased, N);
        float wrap = (facing + 1.0) * 0.5;
        float weight = (wrap * wrap) + 0.2;

        float3 biasedToProbe = probePos - biasedPos;
        float distToProbe = length(biasedToProbe);
        float3 dirFromProbe = -biasedToProbe * rcp(max(distToProbe, 1e-5));

        float2 distMoments = distAtlas.SampleLevel(linearClamp, ProbeDistanceUV(probeIdx, dirFromProbe, probesPerRow, atlasInvSize.zw), 0).rg;
        float chebyshev = 1.0;
        if (distToProbe > distMoments.x)
        {
            float variance = abs(distMoments.x * distMoments.x - distMoments.y);
            variance = max(variance, 1e-4);
            float diff = distToProbe - distMoments.x;
            chebyshev = variance / (variance + diff * diff);
            chebyshev = max(chebyshev * chebyshev * chebyshev, 0.0);
        }
        weight *= max(0.0, chebyshev);

        weight = max(1e-6, weight);
        const float crushThreshold = 0.2;
        if (weight < crushThreshold)
            weight *= (weight * weight) * (1.0 / (crushThreshold * crushThreshold));

        weight *= trilinearWeight;

        float3 irr = irrAtlas.SampleLevel(linearClamp, ProbeIrradianceUV(probeIdx, N, probesPerRow, atlasInvSize.xy), 0).rgb;
        // Keep the perceptual estimate for contacts. In open space use
        // linear irradiance, rejecting back-side samples relative to the
        // biased receiver instead of suppressing all high-contrast lights.
        irr = pow(max(irr, 0.0), TSVGI_IRR_GAMMA * 0.5);
        float frontWeight = weight * lerp(0.15, 1.0, smoothstep(-0.8, 0.0, -dot(dirFromProbe, N)));
        sumRadiance += irr * irr * frontWeight;
        sumLinearWeight += frontWeight;
        sumIrr += irr * weight;
        sumWeight += weight;

        // A thin prop can fill an entire receiver voxel. In this case the
        // probe sees the near face of that voxel, up to one cell in front
        // of the mesh. Keep a separate estimate on the outward hemisphere.
        // Only allow this estimate close to the visible surface.
        if (receiverDepth > 0.0)
        {
            float gap = (distToProbe - distMoments.x) * saturate(facing);
            float support = smoothstep(0.25, 0.75, facing) *
                (1.0 - smoothstep(receiverDepth * 0.92, receiverDepth * 1.20, gap));
            float3 axis = max(tri, 0.065);
            front += float4(irr, 1.0) * (support * axis.x * axis.y * axis.z);
        }
    }

    // Only replace ambient when a real, visible probe contributed. A
    // measured zero radiance remains black; missing data keeps vanilla.
    validConfidence = saturate(readySum * 2.0) * smoothstep(1e-6, 0.0035, sumWeight);
    float3 result = sumIrr * rcp(max(sumWeight, 1e-6));
    if (receiverDepth > 0.0)
    {
        float rescue = (1.0 - validConfidence) * smoothstep(0.0003, 0.018, front.w);
        float confidence = validConfidence + rescue;
        result = (result * validConfidence + front.rgb * (rescue / max(front.w, 1e-6)))
            / max(confidence, 1e-6);
        validConfidence = confidence;
    }
    result *= result;
    float3 linearIrr = sumRadiance * rcp(max(sumLinearWeight, 1e-6));
    return lerp(result, linearIrr, freePath * smoothstep(1e-5, 0.0035, sumLinearWeight));
}

#endif

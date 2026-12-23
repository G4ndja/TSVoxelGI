#ifndef TSVOXELGI_COMMON_HLSL
#define TSVOXELGI_COMMON_HLSL

// Voxel volume: 192x64x192 cells of 0.5 m. Must match VoxelVolume.cs.
#define TSVGI_VOXEL_X 192
#define TSVGI_VOXEL_Y 64
#define TSVGI_VOXEL_Z 192
#define TSVGI_VOXEL_COUNT (TSVGI_VOXEL_X * TSVGI_VOXEL_Y * TSVGI_VOXEL_Z)

#define TSVGI_COARSE_X 48
#define TSVGI_COARSE_Y 16
#define TSVGI_COARSE_Z 48

// Octahedral tiles, one border texel on each side.
#define TSVGI_IRR_INNER 6
#define TSVGI_IRR_TILE 8
#define TSVGI_DIST_INNER 14
#define TSVGI_DIST_TILE 16

// Light clusters over the voxel volume. Must match LightScene.cs.
#define TSVGI_CLUSTER_X 32
#define TSVGI_CLUSTER_Y 4
#define TSVGI_CLUSTER_Z 32
#define TSVGI_CLUSTER_MAX_LIGHTS 64

// Probe masks live in one buffer: visible, near geometry, needs a trace. Two more words at the end
// count and add up the distances in the middle of the screen, in centimetres.
#define TSVGI_MASK_WORDS 2816

#define TSVGI_IRR_GAMMA 5.0
#define TSVGI_TWO_PI 6.28318530718

// Probe state.w
#define TSVGI_PROBE_OFF (-1.0)       // no open space around it, never shaded
#define TSVGI_PROBE_NEW 0.25         // waits for its first trace, not shaded
#define TSVGI_PROBE_RECHECK 1.0      // shaded, geometry around it changed
#define TSVGI_PROBE_READY 2.0

struct GiPointLight
{
    float4 PositionRange;   // xyz = world position, w = range
    float4 ColorIntensity;  // rgb = linear color, w = intensity. Negative w: TSDynamicLights falloff
    float4 DirectionCone;   // xyz = spot direction, w = cos(half angle), or -2 for a point light
};

// -----------------------------------------------------------------------------
// Voxels
// -----------------------------------------------------------------------------
uint VoxelFlatIndex(int3 cell)
{
    return (uint)(cell.x + cell.z * TSVGI_VOXEL_X + cell.y * (TSVGI_VOXEL_X * TSVGI_VOXEL_Z));
}

uint CoarseFlatIndex(int3 cell)
{
    return (uint)(cell.x + cell.z * TSVGI_COARSE_X + cell.y * (TSVGI_COARSE_X * TSVGI_COARSE_Z));
}

uint LightClusterIndex(int3 c)
{
    return (uint)(c.x + c.z * TSVGI_CLUSTER_X + c.y * (TSVGI_CLUSTER_X * TSVGI_CLUSTER_Z));
}

bool IsCellInBounds(int3 cell)
{
    return all(cell >= 0) && all(cell < int3(TSVGI_VOXEL_X, TSVGI_VOXEL_Y, TSVGI_VOXEL_Z));
}

// 24-bit color with a gamma of 2 and a key in the top byte.
// The key orders candidates in InterlockedMax, and tells where a stored color came from.
#define TSVGI_ALBEDO_SEEN 255u
#define TSVGI_EMISSION_RANGE 8.0

uint PackColor(float3 color, uint key)
{
    uint3 c = (uint3)round(sqrt(saturate(color)) * 255.0);
    return (min(key, 255u) << 24) | (c.b << 16) | (c.g << 8) | c.r;
}

float3 UnpackColor(uint packed)
{
    float3 c = float3(packed & 255u, (packed >> 8) & 255u, (packed >> 16) & 255u) * (1.0 / 255.0);
    return c * c;
}

float3 UnpackAlbedo(uint packed)
{
    return packed == 0u ? float3(0.28, 0.25, 0.22) : UnpackColor(packed);
}

// The key of an emission entry is the part of the cell that its mesh covers. A glowing candle
// must not shine like a glowing block of half a metre.
float3 UnpackEmission(uint packed)
{
    return UnpackColor(packed) * (TSVGI_EMISSION_RANGE * float(packed >> 24) / 255.0);
}

// -----------------------------------------------------------------------------
// Octahedral mapping (Cigolle et al. 2014)
// -----------------------------------------------------------------------------
float2 SignNotZero(float2 v)
{
    return float2(v.x >= 0.0 ? 1.0 : -1.0, v.y >= 0.0 ? 1.0 : -1.0);
}

float2 OctEncode(float3 v)
{
    float2 p = v.xy * rcp(max(abs(v.x) + abs(v.y) + abs(v.z), 1e-6));
    return v.z <= 0.0 ? (1.0 - abs(p.yx)) * SignNotZero(p) : p;
}

float3 OctDecode(float2 p)
{
    float3 v = float3(p.x, p.y, 1.0 - abs(p.x) - abs(p.y));
    if (v.z < 0.0)
        v.xy = (1.0 - abs(v.yx)) * SignNotZero(v.xy);
    return normalize(v);
}

float2 InteriorTexelToOct(float2 texel, uint innerSize)
{
    return (texel - 0.5) / float(innerSize) * 2.0 - 1.0;
}

uint2 OctBorderSource(uint2 texel, uint innerSize)
{
    uint last = innerSize + 1u;
    bool edgeX = texel.x == 0u || texel.x == last;
    bool edgeY = texel.y == 0u || texel.y == last;
    if (edgeX && edgeY)
        return uint2(texel.x == 0u ? innerSize : 1u, texel.y == 0u ? innerSize : 1u);
    if (edgeX)
        return uint2(texel.x == 0u ? 1u : innerSize, last - texel.y);
    return uint2(last - texel.x, texel.y == 0u ? 1u : innerSize);
}

float3 SphericalFibonacci(uint i, uint n)
{
    float z = 1.0 - (2.0 * float(i) + 1.0) / float(n);
    float r = sqrt(max(0.0, 1.0 - z * z));
    float theta = TSVGI_TWO_PI * frac(float(i) * 0.6180339887498949);
    return float3(cos(theta) * r, sin(theta) * r, z);
}

float3 RotateByQuaternion(float3 v, float4 q)
{
    float3 t = 2.0 * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

// -----------------------------------------------------------------------------
// Probe grid. Slots are toroidal, so scrolling does not move data.
// -----------------------------------------------------------------------------
int3 ToroidalMod(int3 coord, int3 dims)
{
    // The input is the sum or difference of two coordinates in [0, dim).
    return coord + int3(coord < 0) * dims - int3(coord >= dims) * dims;
}

uint StorageCoordToProbeIndex(int3 sc, int3 dims)
{
    return (uint)(sc.x + sc.z * dims.x + sc.y * (dims.x * dims.z));
}

int3 ProbeIndexToStorageCoord(uint idx, int3 dims)
{
    uint px = (uint)dims.x;
    uint plane = px * (uint)dims.z;
    uint y = idx / plane;
    uint rem = idx - y * plane;
    uint z = rem / px;
    return int3(rem - z * px, y, z);
}

uint2 ProbeIndexToAtlasTile(uint probe, uint perRow)
{
    uint row = probe / perRow;
    return uint2(probe - row * perRow, row);
}

float2 ProbeTileUV(uint probe, float3 dir, uint perRow, uint tile, uint inner, float2 invSize)
{
    float2 texel = float2(ProbeIndexToAtlasTile(probe, perRow) * tile) + 1.0 + (OctEncode(dir) * 0.5 + 0.5) * float(inner);
    return texel * invSize;
}

float3 EvalAnalyticalAmbient(float3 n, float3 sky, float3 equator, float3 ground)
{
    return n.y >= 0.0 ? lerp(equator, sky, saturate(n.y)) : lerp(equator, ground, saturate(-n.y));
}

// Offset of a shading point off its surface, limited by the probe spacing.
float3 SurfaceBias(float3 n, float3 v, float normalBias, float viewBias, float spacing)
{
    float3 bias = n * min(normalBias, spacing * 0.28) + v * min(viewBias, spacing * 0.25);
    float len = length(bias);
    float limit = min(spacing * 0.38, 0.65);
    return len > limit ? bias * (limit * rcp(len)) : bias;
}

// -----------------------------------------------------------------------------
// Irradiance from the eight probes around a point (Majercik et al. 2019, 2021)
// slack: softens what counts as visible, in metres. For points that are inside something small.
// confidence: 1 = probe light, 0 = no probe has been traced here yet.
// -----------------------------------------------------------------------------
float3 DDGISampleIrradiance(
    float3 worldPos, float3 biasedPos, float slack, float3 surfaceNormal, float3 lookupNormal,
    float3 probeOrigin, float3 probeSpacing, int3 scrollOffset, int3 dims, uint perRow, float4 atlasInvSize,
    Texture2D<float4> irrAtlas, Texture2D<float2> distAtlas, SamplerState linearClamp,
    StructuredBuffer<float4> probeStates, out float confidence)
{
    float3 rel = (biasedPos - probeOrigin) / probeSpacing;
    int3 base = clamp(int3(floor(rel)), int3(0, 0, 0), dims - 2);
    float3 alpha = saturate(rel - float3(base));

    float3 seen = 0.0, near = 0.0;
    float seenWeight = 0.0, nearWeight = 0.0, known = 0.0;

    [unroll]
    for (int i = 0; i < 8; ++i)
    {
        int3 corner = int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        int3 grid = base + corner;
        uint probe = StorageCoordToProbeIndex(ToroidalMod(grid + scrollOffset, dims), dims);
        float3 tri = lerp(1.0 - alpha, alpha, float3(corner));
        float trilinear = tri.x * tri.y * tri.z;

        float4 state = probeStates[probe];
        if (state.w >= 0.0 && state.w < 0.8) continue;
        known += trilinear;
        if (state.w < 0.0) continue;

        float3 probePos = probeOrigin + float3(grid) * probeSpacing + state.xyz;
        float3 toProbe = probePos - worldPos;
        // Probes behind the surface see the other side of the wall.
        float facing = dot(toProbe, surfaceNormal) * rcp(max(length(toProbe), 1e-5));
        float wrap = saturate(facing * 0.5 + 0.5);
        float weight = wrap * wrap + 0.02;

        float3 fromProbe = biasedPos - probePos;
        float distance = length(fromProbe);
        float2 moments = distAtlas.SampleLevel(linearClamp,
            ProbeTileUV(probe, fromProbe * rcp(max(distance, 1e-5)), perRow, TSVGI_DIST_TILE, TSVGI_DIST_INNER, atlasInvSize.zw), 0);
        float visible = 1.0;
        if (distance > moments.x)
        {
            float variance = max(moments.y - moments.x * moments.x, 0.0025 + slack * slack);
            float excess = distance - moments.x;
            visible = variance * rcp(variance + excess * excess);
            visible *= visible * visible;
        }

        float3 irr = max(irrAtlas.SampleLevel(linearClamp,
            ProbeTileUV(probe, lookupNormal, perRow, TSVGI_IRR_TILE, TSVGI_IRR_INNER, atlasInvSize.xy), 0).rgb, 0.0);
        irr = irr * irr * irr * irr * irr;  // TSVGI_IRR_GAMMA

        float dark = rcp(dot(irr, float3(0.2126, 0.7152, 0.0722)) + 0.002);
        near += irr * (trilinear * weight * dark * dark);
        nearWeight += trilinear * weight * dark * dark;
        weight *= trilinear * visible;
        seen += irr * weight;
        seenWeight += weight;
    }

    confidence = saturate(known * 2.0) * step(1e-6, nearWeight);
    // No probe sees into a narrow gap. Take the darkest neighbours instead of black: the bright ones
    // can be on the other side of the roof.
    float trust = smoothstep(0.0, 0.03, seenWeight);
    float3 fallback = near * rcp(max(nearWeight, 1e-6)) * 0.7;
    float3 result = lerp(fallback, seen * rcp(max(seenWeight, 1e-6)), trust);
    return result;
}

#endif

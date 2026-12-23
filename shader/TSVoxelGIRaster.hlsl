// Voxelizes a mesh along one axis. Define TSVGI_AXIS (0 to 2) and TSVGI_AXIS_UV before including.
#pragma target 5.0
#pragma vertex VoxelVert
#pragma fragment VoxelFrag
#include "UnityCG.cginc"
#include "TSVoxelGICommon.hlsl"

struct InstanceMatrix { float4 Col0; float4 Col1; float4 Col2; float4 Col3; };
StructuredBuffer<InstanceMatrix> TS_Zone_MasterTransformBuffer;
int TS_Zone_AssetMeshRendererOffset;
float4 _TSVGI_GridOriginSize;
float4 _TSVGI_MeshAlbedo;       // rgb = flat color, a = 1 when _TSVGI_MeshTexture holds the color
Texture2D _TSVGI_MeshTexture;
SamplerState sampler_TSVGI_MeshTexture;
RWStructuredBuffer<uint> _TSVGI_VoxelBitsUAV : register(u1);
RWStructuredBuffer<uint> _TSVGI_VoxelColorUAV : register(u2);
RWStructuredBuffer<uint> _TSVGI_VoxelCoverageUAV : register(u3);

struct VoxelVarying
{
    float4 pos : SV_POSITION;
    float3 cell : TEXCOORD0;
    float2 uv : TEXCOORD1;
    float3 normal : TEXCOORD2;
};

VoxelVarying VoxelVert(float4 vertex : POSITION, float3 normal : NORMAL, float2 uv : TEXCOORD0, uint instance : SV_InstanceID)
{
    InstanceMatrix m = TS_Zone_MasterTransformBuffer[instance + (uint)TS_Zone_AssetMeshRendererOffset];
    float3 world = m.Col0.xyz * vertex.x + m.Col1.xyz * vertex.y + m.Col2.xyz * vertex.z + m.Col3.xyz;
    VoxelVarying o;
    o.cell = (world - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w;
    float3 u = o.cell / float3(TSVGI_VOXEL_X, TSVGI_VOXEL_Y, TSVGI_VOXEL_Z);
    o.pos = float4(TSVGI_AXIS_UV * 2.0 - 1.0, 0.5, 1.0);
    o.uv = uv;
    o.normal = m.Col0.xyz * normal.x + m.Col1.xyz * normal.y + m.Col2.xyz * normal.z;
    return o;
}

float4 VoxelFrag(VoxelVarying i) : SV_Target
{
    // Board tiles end exactly on voxel borders. Look a little below the surface, so a wall or
    // a ceiling fills its own voxels and not the air in front of it.
    float3 inside = i.cell - i.normal * (0.24 * rsqrt(max(dot(i.normal, i.normal), 1e-8)));
    int3 cell = int3(floor(inside));
    // The raster grid is coarse, so automatic mip selection averages the texture.
    float3 albedo = _TSVGI_MeshAlbedo.rgb;
    if (_TSVGI_MeshAlbedo.a > 0.5)
        albedo = _TSVGI_MeshTexture.Sample(sampler_TSVGI_MeshTexture, i.uv).rgb;
    if (IsCellInBounds(cell))
    {
        uint flat = VoxelFlatIndex(cell);
        InterlockedOr(_TSVGI_VoxelBitsUAV[flat >> 5], 1u << (flat & 31u));
        // Each cell has 2x2 samples per axis. They tell how much of it the mesh really covers.
        uint2 quarter = uint2(i.pos.xy) & 1u;
        InterlockedOr(_TSVGI_VoxelCoverageUAV[flat], 1u << (TSVGI_AXIS * 4u + quarter.y * 2u + quarter.x));
        // The sample closest to the cell center gives the color, in any draw order.
        float3 d = inside - float3(cell) - 0.5;
        uint key = 254u - (uint)round(saturate(dot(d, d)) * 253.0);
        InterlockedMax(_TSVGI_VoxelColorUAV[flat], PackColor(clamp(albedo, 0.01, 0.9), key));
    }
    return 0;
}

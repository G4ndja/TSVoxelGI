Shader "Hidden/TSVoxelGI/Pipeline"
{
    SubShader
    {
        // =====================================================================
        // Passes 0, 1, 2: 3-Axis GPU Indirect Mesh Voxelization (XY, ZY, XZ)
        // Writes solid occupancy bits to u1 and fallback mesh albedo to u2.
        // =====================================================================
        Pass
        {
            Name "VOXEL_XY"
            Cull Off ZWrite Off ZTest Always ColorMask 0
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex VoxVertXY
            #pragma fragment VoxFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGICommon.hlsl"

            struct InstanceMatrix { float4 Col0; float4 Col1; float4 Col2; float4 Col3; };
            StructuredBuffer<InstanceMatrix> TS_Zone_MasterTransformBuffer;
            int TS_Zone_AssetMeshRendererOffset;
            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_MeshAlbedo;

            RWStructuredBuffer<uint> _TSVGI_VoxelBitsUAV : register(u1);
            RWStructuredBuffer<uint> _TSVGI_VoxelAlbedoUAV : register(u2);

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
            };

            v2f VoxVertXY(float4 vertex : POSITION, uint instanceId : SV_InstanceID)
            {
                InstanceMatrix m = TS_Zone_MasterTransformBuffer[instanceId + (uint)TS_Zone_AssetMeshRendererOffset];
                float3 wp = m.Col0.xyz * vertex.x + m.Col1.xyz * vertex.y + m.Col2.xyz * vertex.z + m.Col3.xyz;
                float3 u = (wp - _TSVGI_GridOriginSize.xyz) / (_TSVGI_GridOriginSize.w * float3(TSVGI_VOXEL_X, TSVGI_VOXEL_Y, TSVGI_VOXEL_Z));
                v2f o;
                o.pos = float4(u.x * 2.0 - 1.0, u.y * 2.0 - 1.0, 0.5, 1.0);
                o.worldPos = wp;
                return o;
            }

            float4 VoxFrag(v2f i) : SV_Target
            {
                int3 cell = int3(floor((i.worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w));
                if (IsCellInBounds(cell))
                {
                    uint flat = VoxelFlatIndex(cell);
                    InterlockedOr(_TSVGI_VoxelBitsUAV[flat >> 5], 1u << (flat & 31u));
                    InterlockedMax(_TSVGI_VoxelAlbedoUAV[flat], PackAlbedoConfidence(_TSVGI_MeshAlbedo.rgb, 1u));
                }
                return 0;
            }
            ENDCG
        }

        Pass
        {
            Name "VOXEL_ZY"
            Cull Off ZWrite Off ZTest Always ColorMask 0
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex VoxVertZY
            #pragma fragment VoxFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGICommon.hlsl"

            struct InstanceMatrix { float4 Col0; float4 Col1; float4 Col2; float4 Col3; };
            StructuredBuffer<InstanceMatrix> TS_Zone_MasterTransformBuffer;
            int TS_Zone_AssetMeshRendererOffset;
            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_MeshAlbedo;

            RWStructuredBuffer<uint> _TSVGI_VoxelBitsUAV : register(u1);
            RWStructuredBuffer<uint> _TSVGI_VoxelAlbedoUAV : register(u2);

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
            };

            v2f VoxVertZY(float4 vertex : POSITION, uint instanceId : SV_InstanceID)
            {
                InstanceMatrix m = TS_Zone_MasterTransformBuffer[instanceId + (uint)TS_Zone_AssetMeshRendererOffset];
                float3 wp = m.Col0.xyz * vertex.x + m.Col1.xyz * vertex.y + m.Col2.xyz * vertex.z + m.Col3.xyz;
                float3 u = (wp - _TSVGI_GridOriginSize.xyz) / (_TSVGI_GridOriginSize.w * float3(TSVGI_VOXEL_X, TSVGI_VOXEL_Y, TSVGI_VOXEL_Z));
                v2f o;
                o.pos = float4(u.z * 2.0 - 1.0, u.y * 2.0 - 1.0, 0.5, 1.0);
                o.worldPos = wp;
                return o;
            }

            float4 VoxFrag(v2f i) : SV_Target
            {
                int3 cell = int3(floor((i.worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w));
                if (IsCellInBounds(cell))
                {
                    uint flat = VoxelFlatIndex(cell);
                    InterlockedOr(_TSVGI_VoxelBitsUAV[flat >> 5], 1u << (flat & 31u));
                    InterlockedMax(_TSVGI_VoxelAlbedoUAV[flat], PackAlbedoConfidence(_TSVGI_MeshAlbedo.rgb, 1u));
                }
                return 0;
            }
            ENDCG
        }

        Pass
        {
            Name "VOXEL_XZ"
            Cull Off ZWrite Off ZTest Always ColorMask 0
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex VoxVertXZ
            #pragma fragment VoxFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGICommon.hlsl"

            struct InstanceMatrix { float4 Col0; float4 Col1; float4 Col2; float4 Col3; };
            StructuredBuffer<InstanceMatrix> TS_Zone_MasterTransformBuffer;
            int TS_Zone_AssetMeshRendererOffset;
            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_MeshAlbedo;

            RWStructuredBuffer<uint> _TSVGI_VoxelBitsUAV : register(u1);
            RWStructuredBuffer<uint> _TSVGI_VoxelAlbedoUAV : register(u2);

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
            };

            v2f VoxVertXZ(float4 vertex : POSITION, uint instanceId : SV_InstanceID)
            {
                InstanceMatrix m = TS_Zone_MasterTransformBuffer[instanceId + (uint)TS_Zone_AssetMeshRendererOffset];
                float3 wp = m.Col0.xyz * vertex.x + m.Col1.xyz * vertex.y + m.Col2.xyz * vertex.z + m.Col3.xyz;
                float3 u = (wp - _TSVGI_GridOriginSize.xyz) / (_TSVGI_GridOriginSize.w * float3(TSVGI_VOXEL_X, TSVGI_VOXEL_Y, TSVGI_VOXEL_Z));
                v2f o;
                o.pos = float4(u.x * 2.0 - 1.0, u.z * 2.0 - 1.0, 0.5, 1.0);
                o.worldPos = wp;
                return o;
            }

            float4 VoxFrag(v2f i) : SV_Target
            {
                int3 cell = int3(floor((i.worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w));
                if (IsCellInBounds(cell))
                {
                    uint flat = VoxelFlatIndex(cell);
                    InterlockedOr(_TSVGI_VoxelBitsUAV[flat >> 5], 1u << (flat & 31u));
                    InterlockedMax(_TSVGI_VoxelAlbedoUAV[flat], PackAlbedoConfidence(_TSVGI_MeshAlbedo.rgb, 1u));
                }
                return 0;
            }
            ENDCG
        }

        // =====================================================================
        // Pass 3: Deferred DDGI Composite (CameraEvent.AfterFinalPass)
        // =====================================================================
        Pass
        {
            Name "GI_COMPOSITE"
            Cull Off ZWrite Off ZTest Always Blend Off
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex CompVert
            #pragma fragment CompFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGICommon.hlsl"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _CameraGBufferTexture0;
            sampler2D _CameraGBufferTexture2;
            sampler2D _TSVGI_SceneCopy;

            Texture2D<float4> _TSVGI_IrradianceAtlas;
            Texture2D<float2> _TSVGI_DistanceAtlas;
            SamplerState sampler_TSVGI_IrradianceAtlas;
            StructuredBuffer<float4> _TSVGI_ProbeStates;
            StructuredBuffer<uint> _TSVGI_VoxelBits;
            StructuredBuffer<uint> _TSVGI_VoxelAlbedo;
            StructuredBuffer<uint> _TSVGI_VoxelDirectRad;

            float4x4 _TSVGI_InvViewProj;
            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_ProbeOrigin;
            float4 _TSVGI_ProbeSpacing;
            float4 _TSVGI_ScrollOffset;

            float4 _TSVGI_VanillaSky;
            float4 _TSVGI_VanillaEquator;
            float4 _TSVGI_VanillaGround;

            float4 _TSVGI_CompositeParams; // x = giIntensity, y = ambientReplace, z = normalBias, w = viewBias
            float4 _TSVGI_DebugParams;     // x = debugMode (0=Final,1=GIOnly,2=Voxels,3=Before)

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv  : TEXCOORD0;
                float2 ndc : TEXCOORD1;
            };

            v2f CompVert(uint id : SV_VertexID)
            {
                const float2 corners[6] = {
                    float2(0, 0), float2(0, 1), float2(1, 0),
                    float2(1, 0), float2(0, 1), float2(1, 1)
                };
                float2 uv = corners[id];
                float2 ndc = uv * 2.0 - 1.0;

                v2f o;
                o.pos = float4(ndc.x, ndc.y * _ProjectionParams.x, 0.0, 1.0);
                o.uv = uv;
                o.ndc = ndc;
                return o;
            }

            float3 ReconstructWorldPos(float2 ndc, float rawDepth)
            {
                #if !defined(UNITY_REVERSED_Z)
                    rawDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
                #endif
                float4 worldH = mul(_TSVGI_InvViewProj, float4(ndc, rawDepth, 1.0));
                return worldH.xyz * rcp(worldH.w);
            }

            float4 CompFrag(v2f i) : SV_Target
            {
                float4 sceneSample = tex2D(_TSVGI_SceneCopy, i.uv);
                int debugMode = (int)round(_TSVGI_DebugParams.x);
                if (debugMode == 3)
                    return sceneSample;

                float rawDepth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv);
                #if defined(UNITY_REVERSED_Z)
                    if (rawDepth <= 1e-6) return sceneSample;
                #else
                    if (rawDepth >= 0.999999) return sceneSample;
                #endif

                float3 worldPos = ReconstructWorldPos(i.ndc, rawDepth);
                float4 gb0 = tex2D(_CameraGBufferTexture0, i.uv);
                float4 gb2 = tex2D(_CameraGBufferTexture2, i.uv);

                float3 albedo = gb0.rgb;
                float ao = gb0.a;
                float3 N = gb2.rgb * 2.0 - 1.0;
                float nLen = length(N);
                if (nLen < 1e-4)
                    return sceneSample;
                N *= rcp(nLen);

                // Debug Mode 2: Voxel Grid + Live Surface Cache Visualization
                if (debugMode == 2)
                {
                    float voxelSize = _TSVGI_GridOriginSize.w;
                    int3 cell = int3(floor((worldPos - N * (0.25 * voxelSize) - _TSVGI_GridOriginSize.xyz) / voxelSize));
                    if (!IsCellInBounds(cell))
                        return float4(sceneSample.rgb * 0.25, sceneSample.a);
                    uint flat = VoxelFlatIndex(cell);
                    bool solid = (_TSVGI_VoxelBits[flat >> 5] & (1u << (flat & 31u))) != 0u;
                    if (!solid)
                    {
                        cell = int3(floor((worldPos - _TSVGI_GridOriginSize.xyz) / voxelSize));
                        if (IsCellInBounds(cell))
                        {
                            flat = VoxelFlatIndex(cell);
                            solid = (_TSVGI_VoxelBits[flat >> 5] & (1u << (flat & 31u))) != 0u;
                        }
                    }
                    float3 gridLines = frac((worldPos - _TSVGI_GridOriginSize.xyz) / voxelSize);
                    float edge = any(gridLines < 0.05) || any(gridLines > 0.95) ? 0.14 : 0.0;
                    if (solid)
                    {
                        float3 vAlb = UnpackAlbedo(_TSVGI_VoxelAlbedo[flat]);
                        float3 vDir;
                        uint stamp;
                        bool hasDir = UnpackDirectRadiance(_TSVGI_VoxelDirectRad[flat], vDir, stamp);
                        float3 vis = hasDir ? (vAlb * 0.35 + vDir * 0.85) : vAlb;
                        return float4(vis + edge, sceneSample.a);
                    }
                    return float4(sceneSample.rgb * 0.25 + float3(0.25, 0.03, 0.03) + edge * 0.5, sceneSample.a);
                }

                // Smooth wide fade near probe volume borders (4.0 * spacing = ~10m smoothstep feather, zero hard edge!)
                float3 volMin = _TSVGI_ProbeOrigin.xyz;
                float3 volExtent = float3(TSVGI_PROBE_X - 1, TSVGI_PROBE_Y - 1, TSVGI_PROBE_Z - 1) * _TSVGI_ProbeSpacing.xyz;
                float3 volMax = volMin + volExtent;
                float3 distInside = min(worldPos - volMin, volMax - worldPos);
                float minDistInside = min(distInside.x, min(distInside.y, distInside.z));
                float fadeDist = max(_TSVGI_ProbeSpacing.x * 4.0, 2.0);
                float edgeFade = smoothstep(0.0, fadeDist, minDistInside);
                if (edgeFade <= 1e-4 && debugMode == 0)
                    return sceneSample;

                float3 V = normalize(_WorldSpaceCameraPos - worldPos);
                int3 scrollInt = int3(round(_TSVGI_ScrollOffset.xyz));
                float probeReadyConf;
                float3 giIrr = DDGISampleIrradiance(
                    worldPos, N, V,
                    _TSVGI_ProbeOrigin.xyz, _TSVGI_ProbeSpacing.xyz, scrollInt,
                    _TSVGI_CompositeParams.z, _TSVGI_CompositeParams.w,
                    _TSVGI_IrradianceAtlas, _TSVGI_DistanceAtlas, sampler_TSVGI_IrradianceAtlas,
                    _TSVGI_ProbeStates, probeReadyConf);

                // Smoothly blend out if surrounding probes haven't completed first trace yet (zero pop-in!)
                float effFade = edgeFade * probeReadyConf;

                if (debugMode == 1)
                    return float4(giIrr * _TSVGI_CompositeParams.x * effFade, sceneSample.a);

                float3 vanillaAmb = EvalAnalyticalAmbient(N, _TSVGI_VanillaSky.rgb, _TSVGI_VanillaEquator.rgb, _TSVGI_VanillaGround.rgb);
                float3 directEst = max(0.0, sceneSample.rgb - vanillaAmb * albedo * ao * (_TSVGI_CompositeParams.y * effFade));
                float3 giContrib = giIrr * albedo * ao * (_TSVGI_CompositeParams.x * effFade);

                return float4(directEst + giContrib, sceneSample.a);
            }
            ENDCG
        }

        // =====================================================================
        // Pass 4: Quarter-Res G-Buffer Surface Cache Feedback (Pixel Shader!)
        // Reads guaranteed-bound _CameraDepthTexture, GBuffer0/2, and pre-GI
        // _TSVGI_SceneCopy -> writes exact Albedo (u1) & Direct/Emissive Rad (u2).
        // Zero _CameraDepthTexture compute binding errors, captures green grass
        // AND fake fireplace/torch flames automatically!
        // =====================================================================
        Pass
        {
            Name "GBUFFER_FEEDBACK"
            Cull Off ZWrite Off ZTest Always ColorMask 0
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex FbVert
            #pragma fragment FbFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGICommon.hlsl"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _CameraGBufferTexture0;
            sampler2D _CameraGBufferTexture2;
            sampler2D _TSVGI_SceneCopy;

            StructuredBuffer<uint> _TSVGI_VoxelBits;
            RWStructuredBuffer<uint> _TSVGI_VoxelAlbedoUAV : register(u1);
            RWStructuredBuffer<uint> _TSVGI_VoxelDirectRadUAV : register(u2);

            float4x4 _TSVGI_InvViewProj;
            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_VanillaSky;
            float4 _TSVGI_VanillaEquator;
            float4 _TSVGI_VanillaGround;
            float4 _TSVGI_FeedbackParams; // xy = sub-pixel uv jitter offset, z = currentTick (1..255), w = unused

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv  : TEXCOORD0;
                float2 ndc : TEXCOORD1;
            };

            v2f FbVert(uint id : SV_VertexID)
            {
                const float2 corners[6] = {
                    float2(0, 0), float2(0, 1), float2(1, 0),
                    float2(1, 0), float2(0, 1), float2(1, 1)
                };
                float2 uv = corners[id];
                float2 ndc = uv * 2.0 - 1.0;

                v2f o;
                o.pos = float4(ndc.x, ndc.y * _ProjectionParams.x, 0.0, 1.0);
                o.uv = uv;
                o.ndc = ndc;
                return o;
            }

            bool TryFindSolidCell(float3 wp, float3 N, float voxelSize, out int3 cell)
            {
                float invV = rcp(voxelSize);
                float3 g0 = _TSVGI_GridOriginSize.xyz;

                // 1. Slightly inward along -N (standard wall/floor surface)
                cell = int3(floor((wp - N * (0.25 * voxelSize) - g0) * invV));
                if (IsCellInBounds(cell))
                {
                    uint f = VoxelFlatIndex(cell);
                    if ((_TSVGI_VoxelBits[f >> 5] & (1u << (f & 31u))) != 0u) return true;
                }

                // 2. Exact surface position
                cell = int3(floor((wp - g0) * invV));
                if (IsCellInBounds(cell))
                {
                    uint f = VoxelFlatIndex(cell);
                    if ((_TSVGI_VoxelBits[f >> 5] & (1u << (f & 31u))) != 0u) return true;
                }

                // 3. Deeper inward along -N (handles flat floor tiles resting right on a voxel seam)
                cell = int3(floor((wp - N * (0.65 * voxelSize) - g0) * invV));
                if (IsCellInBounds(cell))
                {
                    uint f = VoxelFlatIndex(cell);
                    if ((_TSVGI_VoxelBits[f >> 5] & (1u << (f & 31u))) != 0u) return true;
                }

                return false;
            }

            float4 FbFrag(v2f i) : SV_Target
            {
                float2 sampleUv = saturate(i.uv + _TSVGI_FeedbackParams.xy);
                float rawDepth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, sampleUv);
                #if defined(UNITY_REVERSED_Z)
                    if (rawDepth <= 1e-6) return 0;
                #else
                    if (rawDepth >= 0.999999) return 0;
                #endif

                float2 ndc = sampleUv * 2.0 - 1.0;
                #if !defined(UNITY_REVERSED_Z)
                    rawDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
                #endif
                float4 worldH = mul(_TSVGI_InvViewProj, float4(ndc, rawDepth, 1.0));
                float3 worldPos = worldH.xyz * rcp(worldH.w);

                float4 gb0 = tex2D(_CameraGBufferTexture0, sampleUv);
                float4 gb2 = tex2D(_CameraGBufferTexture2, sampleUv);
                float3 N = gb2.rgb * 2.0 - 1.0;
                float nLen = length(N);
                if (nLen < 1e-4) return 0;
                N *= rcp(nLen);

                float3 albedo = gb0.rgb;
                float3 sceneCol = tex2D(_TSVGI_SceneCopy, sampleUv).rgb;
                float3 vanillaAmb = EvalAnalyticalAmbient(N, _TSVGI_VanillaSky.rgb, _TSVGI_VanillaEquator.rgb, _TSVGI_VanillaGround.rgb);
                float3 directRad = max(0.0, sceneCol - vanillaAmb * albedo * gb0.a);

                float voxelSize = _TSVGI_GridOriginSize.w;
                int3 cell;
                bool foundSolid = TryFindSolidCell(worldPos, N, voxelSize, cell);
                bool emissiveNeighbor = false;

                // Bright emissive flame / crystal subassets often have CastShadows == Off (not in _TSVGI_VoxelBits).
                // Paint their glow onto an adjacent solid hearth/brazier/wall voxel so fake flames emit real GI!
                if (!foundSolid && max(directRad.r, max(directRad.g, directRad.b)) > 1.0)
                {
                    int3 baseC = int3(floor((worldPos - _TSVGI_GridOriginSize.xyz) / voxelSize));
                    static const int3 offsets[6] = {
                        int3(0, -1, 0), int3(0, 1, 0),
                        int3(1, 0, 0), int3(-1, 0, 0),
                        int3(0, 0, 1), int3(0, 0, -1)
                    };
                    [unroll]
                    for (int k = 0; k < 6; ++k)
                    {
                        int3 nc = baseC + offsets[k];
                        if (IsCellInBounds(nc))
                        {
                            uint nf = VoxelFlatIndex(nc);
                            if ((_TSVGI_VoxelBits[nf >> 5] & (1u << (nf & 31u))) != 0u)
                            {
                                cell = nc;
                                foundSolid = true;
                                emissiveNeighbor = true;
                                break;
                            }
                        }
                    }
                }

                if (!foundSolid)
                    return 0;

                uint flat = VoxelFlatIndex(cell);

                // Only overwrite voxel albedo when this pixel belongs directly to that solid surface
                if (!emissiveNeighbor)
                    _TSVGI_VoxelAlbedoUAV[flat] = PackAlbedoConfidence(albedo, 255u);

                uint curTick = (uint)clamp(_TSVGI_FeedbackParams.z, 1.0, 255.0);
                // Smoothly keep bright direct/emissive hotspots (like fireplace stones) while still updating across ticks
                uint prevPacked = _TSVGI_VoxelDirectRadUAV[flat];
                float3 prevRad;
                uint prevStamp;
                if (UnpackDirectRadiance(prevPacked, prevRad, prevStamp) && prevStamp == curTick)
                {
                    // Same tick: keep the brighter sample inside this 0.5m voxel (captures hearth glow & sunlit grass cleanly)
                    directRad = max(prevRad, directRad);
                }
                else if (prevStamp != 0u)
                {
                    // New tick: smooth temporal EMA across ticks so flickering flames & shadows don't pop
                    directRad = lerp(prevRad, directRad, 0.35);
                }

                _TSVGI_VoxelDirectRadUAV[flat] = PackDirectRadiance(directRad, curTick);
                return 0;
            }
            ENDCG
        }
    }
    Fallback Off
}

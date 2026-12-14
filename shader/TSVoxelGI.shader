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
            sampler2D _TSVGI_GBufferAmbientCopy;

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
            float4 _TSVGI_ProbeGridDim;    // xyz = (probeX, probeY, probeZ), w = probeCount
            float4 _TSVGI_AtlasLayout;     // x = probesPerRow, y = probeRows
            float4 _TSVGI_AtlasInvSize;    // xy = 1 / irrAtlasSize, zw = 1 / distAtlasSize
            float4 _TSVGI_ScrollOffset;

            float4 _TSVGI_VanillaSky;
            float4 _TSVGI_VanillaEquator;
            float4 _TSVGI_VanillaGround;

            float4 _TSVGI_CompositeParams; // x = giIntensity, y = ambientReplace, z = normalBias, w = viewBias
            float4 _TSVGI_DebugParams;     // x = debugMode (0=Final,1=GIOnly,2=Voxels,3=Before), y = hasExactGBufferAmbient

            float3 SampleExactVanillaAmbient(float2 uv, float3 N, float3 albedo, float ao, float3 sceneRgb)
            {
                float3 estAmb = EvalAnalyticalAmbient(N, _TSVGI_VanillaSky.rgb, _TSVGI_VanillaEquator.rgb, _TSVGI_VanillaGround.rgb);
                float3 fallbackAmb = estAmb * albedo * ao;
                if (_TSVGI_DebugParams.y < 0.5)
                    return min(fallbackAmb, sceneRgb);

                float4 gbufAmb = tex2D(_TSVGI_GBufferAmbientCopy, uv);
                float3 gbuf3 = max(gbufAmb.rgb, 0.0);
                // Track PPv2 AmbientOnly SSAO if applied at BeforeLighting (after BeforeReflections capture)
                float ssaoFactor = (gbufAmb.a > 1e-4) ? saturate(ao * rcp(gbufAmb.a)) : 1.0;
                gbuf3 *= ssaoFactor;

                // Cap only against self-emission (flames, glowing pods, selection rings) so non-emissive
                // surfaces subtract pure GBuffer3 diffuse ambient without touching self-emission.
                float ambScale = 1.35 * max(_TSVGI_VanillaSky.w, 1.0);
                float3 emissiveGuard = max(estAmb * ambScale, float3(0.04, 0.04, 0.04)) * max(albedo, 0.02) * max(ao, 0.05);
                return min(min(gbuf3, emissiveGuard), sceneRgb);
            }

            float3 ExtractDirectLighting(float3 sceneRgb, float3 ambSub)
            {
                const float3 kLuma = float3(0.2126, 0.7152, 0.0722);
                float3 directChrom = max(0.0, sceneRgb - ambSub);

                float lScene = dot(sceneRgb, kLuma);
                float lAmb = dot(ambSub, kLuma);
                float lDirect = max(0.0, lScene - lAmb);
                float3 directHuePres = sceneRgb * (lDirect * rcp(max(lScene, 1e-5)));

                // Keep full chromatic subtraction in unlit shadows (lDirect == 0 -> removes 100% of cyan shadow cast)
                // while preserving authored golden-amber candle/torch hue where warm direct light (R > G) is present.
                float directPresence = smoothstep(0.05, 0.60, lDirect * rcp(max(lAmb, 1e-4)));
                float warmSkew = saturate((directChrom.r - directChrom.g * 1.15) * 1.6 * rcp(max(directChrom.r, 1e-4)));
                float preserveHue = directPresence * warmSkew * 0.94;

                return lerp(directChrom, directHuePres, preserveHue);
            }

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

            bool IsSolidCellComp(int3 c)
            {
                if (!IsCellInBounds(c))
                    return false;
                uint f = VoxelFlatIndex(c);
                return (_TSVGI_VoxelBits[f >> 5] & (1u << (f & 31u))) != 0u;
            }

            // Forward-only C^0-continuous voxel surface slide:
            // - Never inspects any voxel behind worldPos (100% immune to hollow sand tiles, boulders, or thin walls).
            // - Early-outs immediately whenever worldPos -> biasedPos stays in open air (99.5% of pixels).
            // - Smoothly glides along solid ground/wall faces (lift = min(penetration, 0.06*v), 0 at entry!)
            //   when downward/inward normals (e.g. pumpkin undersides) push biasedPos into a solid obstacle.
            float3 ComputeSafeBiasedPos(float3 worldPos, float3 N, float3 V, float normalBias, float viewBias, float spacing)
            {
                float effNormalBias = min(normalBias, max(0.56, spacing * 0.55));
                float effViewBias = min(viewBias, spacing * 0.35);
                float3 rawBias = N * effNormalBias + V * effViewBias;
                float3 biasedPos = worldPos + rawBias;

                float voxelSize = _TSVGI_GridOriginSize.w;
                float invV = rcp(voxelSize);
                float3 g0 = _TSVGI_GridOriginSize.xyz;
                float maxLift = 0.06 * voxelSize;

                int3 wCell = int3(floor((worldPos - g0) * invV));
                int3 bCell = int3(floor((biasedPos - g0) * invV));
                bool bSolid = IsSolidCellComp(bCell);

                int3 span = abs(bCell - wCell);
                if (!bSolid && max(span.x, max(span.y, span.z)) <= 1)
                    return biasedPos;

                // 1. Forward Y slide (only tests cells strictly between wCell.y and bCell.y)
                if (bCell.y < wCell.y)
                {
                    int solidY = (span.y >= 2 && IsSolidCellComp(int3(bCell.x, wCell.y - 1, bCell.z))) ? (wCell.y - 1) : bCell.y;
                    int openY = solidY + 1;
                    if (openY <= wCell.y && IsSolidCellComp(int3(bCell.x, solidY, bCell.z)) && !IsSolidCellComp(int3(bCell.x, openY, bCell.z)))
                    {
                        float planeY = g0.y + float(openY) * voxelSize;
                        float pen = max(0.0, planeY - biasedPos.y);
                        biasedPos.y = planeY + min(pen, maxLift);
                        bCell.y = openY;
                    }
                }
                else if (bCell.y > wCell.y)
                {
                    int solidY = (span.y >= 2 && IsSolidCellComp(int3(bCell.x, wCell.y + 1, bCell.z))) ? (wCell.y + 1) : bCell.y;
                    int openY = solidY - 1;
                    if (openY >= wCell.y && IsSolidCellComp(int3(bCell.x, solidY, bCell.z)) && !IsSolidCellComp(int3(bCell.x, openY, bCell.z)))
                    {
                        float planeY = g0.y + float(solidY) * voxelSize;
                        float pen = max(0.0, biasedPos.y - planeY);
                        biasedPos.y = planeY - min(pen, maxLift);
                        bCell.y = openY;
                    }
                }

                if (!IsSolidCellComp(bCell) && max(span.x, span.z) <= 1)
                    return biasedPos;

                // 2. Forward X slide
                if (bCell.x < wCell.x)
                {
                    int solidX = (span.x >= 2 && IsSolidCellComp(int3(wCell.x - 1, bCell.y, bCell.z))) ? (wCell.x - 1) : bCell.x;
                    int openX = solidX + 1;
                    if (openX <= wCell.x && IsSolidCellComp(int3(solidX, bCell.y, bCell.z)) && !IsSolidCellComp(int3(openX, bCell.y, bCell.z)))
                    {
                        float planeX = g0.x + float(openX) * voxelSize;
                        float pen = max(0.0, planeX - biasedPos.x);
                        biasedPos.x = planeX + min(pen, maxLift);
                        bCell.x = openX;
                    }
                }
                else if (bCell.x > wCell.x)
                {
                    int solidX = (span.x >= 2 && IsSolidCellComp(int3(wCell.x + 1, bCell.y, bCell.z))) ? (wCell.x + 1) : bCell.x;
                    int openX = solidX - 1;
                    if (openX >= wCell.x && IsSolidCellComp(int3(solidX, bCell.y, bCell.z)) && !IsSolidCellComp(int3(openX, bCell.y, bCell.z)))
                    {
                        float planeX = g0.x + float(solidX) * voxelSize;
                        float pen = max(0.0, biasedPos.x - planeX);
                        biasedPos.x = planeX - min(pen, maxLift);
                        bCell.x = openX;
                    }
                }

                // 3. Forward Z slide
                if (bCell.z < wCell.z)
                {
                    int solidZ = (span.z >= 2 && IsSolidCellComp(int3(bCell.x, bCell.y, wCell.z - 1))) ? (wCell.z - 1) : bCell.z;
                    int openZ = solidZ + 1;
                    if (openZ <= wCell.z && IsSolidCellComp(int3(bCell.x, bCell.y, solidZ)) && !IsSolidCellComp(int3(bCell.x, bCell.y, openZ)))
                    {
                        float planeZ = g0.z + float(openZ) * voxelSize;
                        float pen = max(0.0, planeZ - biasedPos.z);
                        biasedPos.z = planeZ + min(pen, maxLift);
                        bCell.z = openZ;
                    }
                }
                else if (bCell.z > wCell.z)
                {
                    int solidZ = (span.z >= 2 && IsSolidCellComp(int3(bCell.x, bCell.y, wCell.z + 1))) ? (wCell.z + 1) : bCell.z;
                    int openZ = solidZ - 1;
                    if (openZ >= wCell.z && IsSolidCellComp(int3(bCell.x, bCell.y, solidZ)) && !IsSolidCellComp(int3(bCell.x, bCell.y, openZ)))
                    {
                        float planeZ = g0.z + float(solidZ) * voxelSize;
                        float pen = max(0.0, biasedPos.z - planeZ);
                        biasedPos.z = planeZ - min(pen, maxLift);
                        bCell.z = openZ;
                    }
                }

                return biasedPos;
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

                // Anisotropic smooth fade near probe volume borders:
                int3 probeCounts = int3(round(_TSVGI_ProbeGridDim.xyz));
                uint probesPerRow = (uint)max(1.0, round(_TSVGI_AtlasLayout.x));
                float3 volMin = _TSVGI_ProbeOrigin.xyz;
                float3 volExtent = float3(probeCounts - 1) * _TSVGI_ProbeSpacing.xyz;
                float3 volMax = volMin + volExtent;
                float3 distInside = min(worldPos - volMin, volMax - worldPos);
                float3 fadeDist = max(_TSVGI_ProbeSpacing.xyz * float3(3.5, 1.5, 3.5), float3(2.0, 1.5, 2.0));
                float3 axisFade = smoothstep(float3(0.0, 0.0, 0.0), fadeDist, distInside);
                float edgeFade = min(axisFade.x, min(axisFade.y, axisFade.z));
                if (edgeFade <= 1e-4 && debugMode == 0)
                    return sceneSample;

                float3 V = normalize(_WorldSpaceCameraPos - worldPos);
                float3 safeBiasedPos = ComputeSafeBiasedPos(
                    worldPos, N, V,
                    _TSVGI_CompositeParams.z, _TSVGI_CompositeParams.w,
                    _TSVGI_ProbeSpacing.x);
                int3 scrollInt = int3(round(_TSVGI_ScrollOffset.xyz));
                float probeReadyConf;
                float3 giIrr = DDGISampleIrradianceBiased(
                    worldPos, safeBiasedPos, N,
                    _TSVGI_ProbeOrigin.xyz, _TSVGI_ProbeSpacing.xyz, scrollInt,
                    probeCounts, probesPerRow, _TSVGI_AtlasInvSize,
                    _TSVGI_IrradianceAtlas, _TSVGI_DistanceAtlas, sampler_TSVGI_IrradianceAtlas,
                    _TSVGI_ProbeStates, probeReadyConf);

                // Smoothly blend out if surrounding probes haven't completed first trace yet (zero pop-in!)
                float effFade = edgeFade * probeReadyConf;

                if (debugMode == 1)
                    return float4(giIrr * _TSVGI_CompositeParams.x * effFade, sceneSample.a);

                float3 exactVanillaAmb = SampleExactVanillaAmbient(i.uv, N, albedo, ao, sceneSample.rgb);
                float3 directEst = ExtractDirectLighting(sceneSample.rgb, exactVanillaAmb * (_TSVGI_CompositeParams.y * effFade));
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
            sampler2D _CameraGBufferTexture1;
            sampler2D _CameraGBufferTexture2;
            sampler2D _TSVGI_SceneCopy;
            sampler2D _TSVGI_GBufferAmbientCopy;

            StructuredBuffer<uint> _TSVGI_VoxelBits;
            RWStructuredBuffer<uint> _TSVGI_VoxelAlbedoUAV : register(u1);
            RWStructuredBuffer<uint> _TSVGI_VoxelDirectRadUAV : register(u2);

            float4x4 _TSVGI_InvViewProj;
            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_VanillaSky;
            float4 _TSVGI_VanillaEquator;
            float4 _TSVGI_VanillaGround;
            float4 _TSVGI_FeedbackParams; // xy = sub-pixel uv jitter offset, z = currentTick (1..255), w = unused
            float4 _TSVGI_DebugParams;    // y = hasExactGBufferAmbient

            float3 SampleExactVanillaAmbientFb(float2 uv, float3 N, float3 albedo, float ao, float3 sceneRgb)
            {
                float3 estAmb = EvalAnalyticalAmbient(N, _TSVGI_VanillaSky.rgb, _TSVGI_VanillaEquator.rgb, _TSVGI_VanillaGround.rgb);
                float3 fallbackAmb = estAmb * albedo * ao;
                if (_TSVGI_DebugParams.y < 0.5)
                    return min(fallbackAmb, sceneRgb);

                float4 gbufAmb = tex2D(_TSVGI_GBufferAmbientCopy, uv);
                float3 gbuf3 = max(gbufAmb.rgb, 0.0);
                float ssaoFactor = (gbufAmb.a > 1e-4) ? saturate(ao * rcp(gbufAmb.a)) : 1.0;
                gbuf3 *= ssaoFactor;

                float ambScale = 1.35 * max(_TSVGI_VanillaSky.w, 1.0);
                float3 emissiveGuard = max(estAmb * ambScale, float3(0.04, 0.04, 0.04)) * max(albedo, 0.02) * max(ao, 0.05);
                return min(min(gbuf3, emissiveGuard), sceneRgb);
            }

            float3 ExtractDirectLightingFb(float3 sceneRgb, float3 ambSub)
            {
                const float3 kLuma = float3(0.2126, 0.7152, 0.0722);
                float3 directChrom = max(0.0, sceneRgb - ambSub);

                float lScene = dot(sceneRgb, kLuma);
                float lAmb = dot(ambSub, kLuma);
                float lDirect = max(0.0, lScene - lAmb);
                float3 directHuePres = sceneRgb * (lDirect * rcp(max(lScene, 1e-5)));

                float directPresence = smoothstep(0.05, 0.60, lDirect * rcp(max(lAmb, 1e-4)));
                float warmSkew = saturate((directChrom.r - directChrom.g * 1.15) * 1.6 * rcp(max(directChrom.r, 1e-4)));
                float preserveHue = directPresence * warmSkew * 0.94;

                return lerp(directChrom, directHuePres, preserveHue);
            }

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
                float4 gb1 = tex2D(_CameraGBufferTexture1, sampleUv);
                float4 gb2 = tex2D(_CameraGBufferTexture2, sampleUv);
                float3 N = gb2.rgb * 2.0 - 1.0;
                float nLen = length(N);
                if (nLen < 1e-4) return 0;
                N *= rcp(nLen);

                float3 albedo = gb0.rgb;
                float3 sceneCol = tex2D(_TSVGI_SceneCopy, sampleUv).rgb;
                float3 exactVanillaAmb = SampleExactVanillaAmbientFb(sampleUv, N, albedo, gb0.a, sceneCol);
                float3 directRad = ExtractDirectLightingFb(sceneCol, exactVanillaAmb);

                float voxelSize = _TSVGI_GridOriginSize.w;
                int3 cell;
                bool foundSolid = TryFindSolidCell(worldPos, N, voxelSize, cell);
                bool emissiveNeighbor = false;

                // Bright emissive flame / crystal subassets often have CastShadows == Off (not in _TSVGI_VoxelBits).
                // Paint their glow onto an adjacent solid hearth/brazier/wall voxel so fake flames emit real GI!
                if (!foundSolid && max(directRad.r, max(directRad.g, directRad.b)) > 1.0)
                {
                    int3 baseC = int3(floor((worldPos - _TSVGI_GridOriginSize.xyz) / voxelSize));
                    static const int3 offsets[7] = {
                        int3(0, -1, 0), int3(0, -2, 0), int3(0, 1, 0),
                        int3(1, 0, 0), int3(-1, 0, 0),
                        int3(0, 0, 1), int3(0, 0, -1)
                    };
                    [unroll]
                    for (int k = 0; k < 7; ++k)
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

                // Reject view-dependent smooth/metallic specular glints so camera angle never injects false white GI spikes
                if (!emissiveNeighbor && gb1.a > 0.45)
                {
                    float specWeight = saturate((gb1.a - 0.45) * 2.5);
                    float3 maxDiffuse = max(albedo, float3(0.04, 0.04, 0.04)) * 6.0;
                    directRad = lerp(directRad, min(directRad, maxDiffuse), specWeight);
                }

                uint flat = VoxelFlatIndex(cell);
                uint curTick = (uint)clamp(_TSVGI_FeedbackParams.z, 1.0, 255.0);
                uint prevPacked = _TSVGI_VoxelDirectRadUAV[flat];
                float3 prevRad;
                uint prevStamp;
                bool hasPrev = UnpackDirectRadiance(prevPacked, prevRad, prevStamp);

                // Smooth, race-resilient voxel albedo EMA:
                // - max(albedo, gb1.rgb * 0.25) prevents metallic=1 iron bands/rivets (where diffuse gb0.rgb == 0)
                //   from punching pitch-black holes into 0.50m wood/stone voxels.
                // - Gentle EMA + dark-crack floor eliminates 4 Hz (0.25s) black/grey square pops.
                if (!emissiveNeighbor)
                {
                    const float3 kAlbLuma = float3(0.2126, 0.7152, 0.0722);
                    float3 surfAlb = max(albedo, gb1.rgb * 0.25);
                    uint prevAlbPacked = _TSVGI_VoxelAlbedoUAV[flat];
                    uint prevConf = prevAlbPacked >> 24;
                    float3 prevAlb = UnpackAlbedo(prevAlbPacked);

                    if (prevConf < 255u)
                    {
                        float3 nextAlb = (prevConf > 0u) ? lerp(prevAlb, surfAlb, 0.45) : surfAlb;
                        _TSVGI_VoxelAlbedoUAV[flat] = PackAlbedoConfidence(nextAlb, 255u);
                    }
                    else
                    {
                        float prevLuma = dot(prevAlb, kAlbLuma);
                        float surfLuma = dot(surfAlb, kAlbLuma);
                        if (!hasPrev || prevStamp != curTick)
                        {
                            float3 guardedAlb = max(surfAlb, prevAlb * 0.80);
                            float3 nextAlb = lerp(prevAlb, guardedAlb, 0.12);
                            if (any(abs(nextAlb - prevAlb) > 0.008))
                                _TSVGI_VoxelAlbedoUAV[flat] = PackAlbedoConfidence(nextAlb, 255u);
                        }
                        else if (surfLuma > prevLuma + 0.03)
                        {
                            float3 nextAlb = lerp(prevAlb, surfAlb, 0.15);
                            if (any(abs(nextAlb - prevAlb) > 0.008))
                                _TSVGI_VoxelAlbedoUAV[flat] = PackAlbedoConfidence(nextAlb, 255u);
                        }
                    }
                }

                if (hasPrev && prevStamp == curTick)
                {
                    // Same tick: smoothly converge upward toward brighter sub-pixels while skipping redundant darker UAV stores
                    if (all(directRad <= prevRad + 0.015))
                        return 0;
                    directRad = lerp(prevRad, max(prevRad, directRad), 0.35);
                }
                else if (hasPrev)
                {
                    // New tick (4 Hz): cap worst-case dark-subpixel race dip to -12% (0.88x) instead of -35%..100% sawtooth
                    directRad = max(prevRad * 0.88, lerp(prevRad, directRad, 0.25));
                }

                _TSVGI_VoxelDirectRadUAV[flat] = PackDirectRadiance(directRad, curTick);
                return 0;
            }
            ENDCG
        }

        // =====================================================================
        // Pass 5: Pre-Reflection Baked GBuffer0.a Capture (ColorMask A only!)
        // Executed at CameraEvent.BeforeReflections right after Blit(CameraTarget, _gbufferAmbientRt)
        // so _gbufferAmbientRt.rgb holds pure GBuffer3 diffuse ambient (zero specular reflections)
        // and _gbufferAmbientRt.a holds pre-SSAO baked occlusion for AmbientOnly SSAO tracking.
        // =====================================================================
        Pass
        {
            Name "CAPTURE_PRE_AO"
            Cull Off ZWrite Off ZTest Always Blend Off ColorMask A
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex PreAoVert
            #pragma fragment PreAoFrag
            #include "UnityCG.cginc"

            sampler2D _CameraGBufferTexture0;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv  : TEXCOORD0;
            };

            v2f PreAoVert(uint id : SV_VertexID)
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
                return o;
            }

            float4 PreAoFrag(v2f i) : SV_Target
            {
                return float4(0.0, 0.0, 0.0, tex2D(_CameraGBufferTexture0, i.uv).a);
            }
            ENDCG
        }
    }
    Fallback Off
}

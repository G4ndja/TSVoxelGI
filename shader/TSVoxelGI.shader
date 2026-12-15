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
                float3 voxelPos = (i.worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w;
                int3 cell = int3(floor(voxelPos));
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
                float3 voxelPos = (i.worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w;
                int3 cell = int3(floor(voxelPos));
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
                float3 voxelPos = (i.worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w;
                int3 cell = int3(floor(voxelPos));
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
            float4 _CameraDepthTexture_TexelSize;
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
            float4 _TSVGI_DebugParams;     // x = debugMode (0=Final,1=GIOnly,2=Voxels,3=Before,4=Confidence,5=GeoNormal), y = hasExactGBufferAmbient, z = hasLightBaseline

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

            // 5-tap cross min-raw-depth-difference geometric normal (Turanszki 2019 + Yuwen Wu 2019).
            // Raw 1/z depth is affine on sloped planes (zero slope bias) and isolates macro geometry from normal maps.
            float3 ReconstructWorldGeoNormal(float2 uv, float rawC, float3 worldPos, float3 V, float3 N_shading)
            {
                float2 t = _CameraDepthTexture_TexelSize.xy;
                if (t.x <= 0.0 || t.y <= 0.0)
                    return N_shading;

                float2 uvL = uv - float2(t.x, 0.0);
                float2 uvR = uv + float2(t.x, 0.0);
                float2 uvD = uv - float2(0.0, t.y);
                float2 uvU = uv + float2(0.0, t.y);

                float dL = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvL, 0.0, 0.0));
                float dR = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvR, 0.0, 0.0));
                float dD = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvD, 0.0, 0.0));
                float dU = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvU, 0.0, 0.0));

                // Prevent clamped screen-edge taps from yielding zero-length vectors
                float diffL = (uv.x >= t.x)       ? abs(dL - rawC) : 1e6;
                float diffR = (uv.x <= 1.0 - t.x) ? abs(dR - rawC) : 1e6;
                float diffD = (uv.y >= t.y)       ? abs(dD - rawC) : 1e6;
                float diffU = (uv.y <= 1.0 - t.y) ? abs(dU - rawC) : 1e6;

                bool useR = diffR < diffL;
                bool useU = diffU < diffD;
                float2 uvH = useR ? uvR : uvL;
                float dH = useR ? dR : dL;
                float2 uvV = useU ? uvU : uvD;
                float dV = useU ? dU : dD;

                #if defined(UNITY_REVERSED_Z)
                    if (dH <= 1e-6 || dV <= 1e-6) return N_shading;
                #else
                    if (dH >= 0.999999 || dV >= 0.999999) return N_shading;
                #endif

                if (abs(_ZBufferParams.z) + abs(_ZBufferParams.w) > 1e-9)
                {
                    float zC = LinearEyeDepth(rawC);
                    float invZC = rcp(max(zC, 0.1));
                    if (abs(LinearEyeDepth(dH) - zC) * invZC > 0.08 || abs(LinearEyeDepth(dV) - zC) * invZC > 0.08)
                        return N_shading;
                }

                float3 pH = ReconstructWorldPos(uvH * 2.0 - 1.0, dH);
                float3 pV = ReconstructWorldPos(uvV * 2.0 - 1.0, dV);
                float3 hVec = useR ? (pH - worldPos) : (worldPos - pH);
                float3 vVec = useU ? (pV - worldPos) : (worldPos - pV);

                float3 rawN = cross(vVec, hVec);
                float len2 = dot(rawN, rawN);
                if (len2 < 1e-12) return N_shading;
                float3 nGeo = rawN * rsqrt(len2);
                if (dot(nGeo, V) < 0.0) nGeo = -nGeo;
                return nGeo;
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
                float3 N_shading = gb2.rgb * 2.0 - 1.0;
                float nLen = length(N_shading);
                if (nLen < 1e-4)
                    return sceneSample;
                N_shading *= rcp(nLen);

                float3 toCam = _WorldSpaceCameraPos - worldPos;
                float3 V = toCam * rcp(max(length(toCam), 1e-5));
                float3 N_geo = ReconstructWorldGeoNormal(i.uv, rawDepth, worldPos, V, N_shading);

                // Debug Mode 5: Geometric Normal (N_geo * 0.5 + 0.5)
                if (debugMode == 5)
                    return float4(N_geo * 0.5 + 0.5, sceneSample.a);

                // Debug Mode 2: Voxel Grid + Live Surface Cache Visualization
                if (debugMode == 2)
                {
                    float voxelSize = _TSVGI_GridOriginSize.w;
                    int3 cell = int3(floor((worldPos - N_geo * (0.25 * voxelSize) - _TSVGI_GridOriginSize.xyz) / voxelSize));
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
                        return float4(vAlb + edge, sceneSample.a);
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

                float spacing = _TSVGI_ProbeSpacing.x;
                float effNormalBias = min(_TSVGI_CompositeParams.z, spacing * 0.28);
                float effViewBias = min(_TSVGI_CompositeParams.w, spacing * 0.25);
                float3 bias = N_geo * effNormalBias + V * effViewBias;
                float maxTotalBias = min(spacing * 0.38, 0.65);
                float biasLen = length(bias);
                if (biasLen > maxTotalBias)
                    bias *= maxTotalBias * rcp(biasLen);
                float3 biasedPos = worldPos + bias;

                int3 scrollInt = int3(round(_TSVGI_ScrollOffset.xyz));
                float probeReadyConf;
                float3 giIrr = DDGISampleIrradiance(
                    worldPos, biasedPos, N_geo, N_shading,
                    _TSVGI_ProbeOrigin.xyz, _TSVGI_ProbeSpacing.xyz, scrollInt,
                    probeCounts, probesPerRow, _TSVGI_AtlasInvSize,
                    _TSVGI_IrradianceAtlas, _TSVGI_DistanceAtlas, sampler_TSVGI_IrradianceAtlas,
                    _TSVGI_ProbeStates, probeReadyConf);

                // Smoothly blend out if surrounding probes haven't completed first trace yet (zero pop-in!)
                float effFade = edgeFade * probeReadyConf;

                if (debugMode == 4)
                    return float4(effFade.xxx, sceneSample.a);

                if (debugMode == 1)
                    return float4(giIrr * _TSVGI_CompositeParams.x * effFade, sceneSample.a);

                float3 exactVanillaAmb = SampleExactVanillaAmbient(i.uv, N_shading, albedo, ao, sceneSample.rgb);
                float3 directEst = ExtractDirectLighting(sceneSample.rgb, exactVanillaAmb * (_TSVGI_CompositeParams.y * effFade));
                float3 giContrib = giIrr * albedo * ao * (_TSVGI_CompositeParams.x * effFade);

                return float4(directEst + giContrib, sceneSample.a);
            }
            ENDCG
        }

        // =====================================================================
        // Pass 4: Albedo and diffuse lighting are reduced separately. The
        // pre-light sample already includes reflections from the environment.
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
            float4 _CameraDepthTexture_TexelSize;
            sampler2D _CameraGBufferTexture0;
            sampler2D _CameraGBufferTexture2;
            StructuredBuffer<uint> _TSVGI_VoxelBits;
            RWStructuredBuffer<uint> _TSVGI_FeedbackCandidates : register(u1);
            RWStructuredBuffer<uint> _TSVGI_SurfaceLightRW : register(u2);
            sampler2D _CameraGBufferTexture1;
            sampler2D _TSVGI_GBufferAmbientCopy;
            Texture2D<float4> _TSVGI_SceneCopy;
            Texture2D<float4> _TSVGI_PreDirect;
            float4 _TSVGI_DebugParams;
            float4 _TSVGI_VanillaSky, _TSVGI_VanillaEquator, _TSVGI_VanillaGround;
            float4x4 _TSVGI_InvViewProj;
            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_FeedbackParams;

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

            float3 ReconstructWorldPos(float2 ndc, float rawDepth)
            {
                #if !defined(UNITY_REVERSED_Z)
                    rawDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
                #endif
                float4 worldH = mul(_TSVGI_InvViewProj, float4(ndc, rawDepth, 1.0));
                return worldH.xyz * rcp(worldH.w);
            }

            float3 ReconstructWorldGeoNormal(float2 uv, float rawC, float3 worldPos, float3 V, float3 N_shading)
            {
                float2 t = _CameraDepthTexture_TexelSize.xy;
                if (t.x <= 0.0 || t.y <= 0.0)
                    return N_shading;

                float2 uvL = uv - float2(t.x, 0.0);
                float2 uvR = uv + float2(t.x, 0.0);
                float2 uvD = uv - float2(0.0, t.y);
                float2 uvU = uv + float2(0.0, t.y);

                float dL = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvL, 0.0, 0.0));
                float dR = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvR, 0.0, 0.0));
                float dD = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvD, 0.0, 0.0));
                float dU = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uvU, 0.0, 0.0));

                float diffL = (uv.x >= t.x)       ? abs(dL - rawC) : 1e6;
                float diffR = (uv.x <= 1.0 - t.x) ? abs(dR - rawC) : 1e6;
                float diffD = (uv.y >= t.y)       ? abs(dD - rawC) : 1e6;
                float diffU = (uv.y <= 1.0 - t.y) ? abs(dU - rawC) : 1e6;

                bool useR = diffR < diffL;
                bool useU = diffU < diffD;
                float2 uvH = useR ? uvR : uvL;
                float dH = useR ? dR : dL;
                float2 uvV = useU ? uvU : uvD;
                float dV = useU ? dU : dD;

                #if defined(UNITY_REVERSED_Z)
                    if (dH <= 1e-6 || dV <= 1e-6) return N_shading;
                #else
                    if (dH >= 0.999999 || dV >= 0.999999) return N_shading;
                #endif

                if (abs(_ZBufferParams.z) + abs(_ZBufferParams.w) > 1e-9)
                {
                    float zC = LinearEyeDepth(rawC);
                    float invZC = rcp(max(zC, 0.1));
                    if (abs(LinearEyeDepth(dH) - zC) * invZC > 0.08 || abs(LinearEyeDepth(dV) - zC) * invZC > 0.08)
                        return N_shading;
                }

                float3 pH = ReconstructWorldPos(uvH * 2.0 - 1.0, dH);
                float3 pV = ReconstructWorldPos(uvV * 2.0 - 1.0, dV);
                float3 hVec = useR ? (pH - worldPos) : (worldPos - pH);
                float3 vVec = useU ? (pV - worldPos) : (worldPos - pV);

                float3 rawN = cross(vVec, hVec);
                float len2 = dot(rawN, rawN);
                if (len2 < 1e-12) return N_shading;
                float3 nGeo = rawN * rsqrt(len2);
                if (dot(nGeo, V) < 0.0) nGeo = -nGeo;
                return nGeo;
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
                float3 worldPos = ReconstructWorldPos(ndc, rawDepth);

                float4 gb0 = tex2D(_CameraGBufferTexture0, sampleUv);
                float4 gb2 = tex2D(_CameraGBufferTexture2, sampleUv);
                float3 N_shading = gb2.rgb * 2.0 - 1.0;
                float nLen = length(N_shading);
                if (nLen < 1e-4) return 0;
                N_shading *= rcp(nLen);

                float3 toCam = _WorldSpaceCameraPos - worldPos;
                float3 V = toCam * rcp(max(length(toCam), 1e-5));
                float3 N_geo = ReconstructWorldGeoNormal(sampleUv, rawDepth, worldPos, V, N_shading);

                int3 cell;
                if (!TryFindSolidCell(worldPos, N_geo, _TSVGI_GridOriginSize.w, cell))
                    return 0;
                float3 rel = (worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w;
                float3 delta = rel - float3(cell) - 0.5;
                uint rank = 255u - (uint)round(saturate(dot(delta, delta)) * 254.0);
                uint idx = VoxelFlatIndex(cell);
                InterlockedMax(_TSVGI_FeedbackCandidates[idx], PackAlbedoConfidence(gb0.rgb, rank));
                if (_TSVGI_DebugParams.z < 0.5) return 0;

                // Compare exactly the same source pixel, before GI and at
                // BeforeLighting. Static reflections cancel in this difference.
                int2 pixel = min(int2(sampleUv * _TSVGI_FeedbackParams.zw), int2(_TSVGI_FeedbackParams.zw) - 1);
                float4 start = _TSVGI_PreDirect.Load(int3(int2(i.pos.xy), 0));
                if (start.a < 0.5) return 0;
                float3 gain = max(0.0, _TSVGI_SceneCopy.Load(int3(pixel, 0)).rgb - start.rgb);
                float4 spec = tex2D(_CameraGBufferTexture1, sampleUv);
                // Direct lighting may still include punctual highlights. Reject
                // glossy/metallic samples, and bound the diffuse part by albedo.
                float matte = (1.0 - smoothstep(0.32, 0.68, spec.a)) *
                    (1.0 - smoothstep(0.09, 0.35, max(spec.r, max(spec.g, spec.b))));
                float3 diffuse = min(gain, gb0.rgb * 2.5) * matte;
                // Only the buffer recorded before reflections can confirm emission.
                float3 ambient = EvalAnalyticalAmbient(N_shading, _TSVGI_VanillaSky.rgb,
                    _TSVGI_VanillaEquator.rgb, _TSVGI_VanillaGround.rgb);
                float3 baked = tex2D(_TSVGI_GBufferAmbientCopy, sampleUv).rgb;
                float3 emission = max(0.0, baked - max(0.35, 2.0 * ambient * gb0.rgb * max(1.0, _TSVGI_VanillaSky.w)));
                float3 outgoing = diffuse + min(emission, 4.0);
                float outLuma = dot(outgoing, float3(0.2126, 0.7152, 0.0722));
                if (outLuma > 0.015)
                {
                    uint lightRank = clamp((uint)round(saturate(sqrt(outLuma * 0.25)) * 126.0) + 1u, 1u, 127u);
                    InterlockedMax(_TSVGI_SurfaceLightRW[idx], PackSurfaceLight(outgoing, N_geo, lightRank));
                }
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

        // Pass 6. Read the same jittered pixel as pass 4 at quarter resolution.
        Pass
        {
            Name "CAPTURE_PRE_DIRECT"
            Cull Off ZWrite Off ZTest Always Blend Off
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex CaptureVert
            #pragma fragment CaptureFrag
            #include "UnityCG.cginc"

            Texture2D<float4> _TSVGI_PreDirectSource;
            float4 _TSVGI_FeedbackParams;
            struct CaptureVarying { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            CaptureVarying CaptureVert(uint id : SV_VertexID)
            {
                const float2 corners[6] = { float2(0, 0), float2(0, 1), float2(1, 0),
                    float2(1, 0), float2(0, 1), float2(1, 1) };
                CaptureVarying o;
                o.uv = corners[id];
                float2 ndc = o.uv * 2.0 - 1.0;
                o.pos = float4(ndc.x, ndc.y * _ProjectionParams.x, 0, 1);
                return o;
            }

            float4 CaptureFrag(CaptureVarying i) : SV_Target
            {
                float2 uv = saturate(i.uv + _TSVGI_FeedbackParams.xy);
                int2 pixel = min(int2(uv * _TSVGI_FeedbackParams.zw), int2(_TSVGI_FeedbackParams.zw) - 1);
                return float4(_TSVGI_PreDirectSource.Load(int3(pixel, 0)).rgb, 1.0);
            }
            ENDCG
        }

        // =====================================================================
        // Pass 7: On-Demand GPU Frame Diagnostics Capture (zero cost when idle)
        // _TSVGI_DiagChannel:
        //   0 = GBuffer0 (albedo.rgb, postAO)
        //   1 = GBuffer1 (specular.rgb, smoothness)
        //   2 = GBuffer2 (shadingNormal01.rgb, flags)
        //   3 = GBufferAmbientCopy (beforeReflAmbient.rgb, preAO)
        //   4 = SceneCopy (sceneBeforeGI.rgb, a)
        //   5 = WorldPos + RawDepth (worldPos.xyz, rawDepth)
        // =====================================================================
        Pass
        {
            Name "DIAG_CAPTURE"
            Cull Off ZWrite Off ZTest Always Blend Off
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex DiagVert
            #pragma fragment DiagFrag
            #include "UnityCG.cginc"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _CameraGBufferTexture0;
            sampler2D _CameraGBufferTexture1;
            sampler2D _CameraGBufferTexture2;
            sampler2D _TSVGI_GBufferAmbientCopy;
            sampler2D _TSVGI_SceneCopy;
            float4x4 _TSVGI_InvViewProj;
            float _TSVGI_DiagChannel;

            struct DiagVarying
            {
                float4 pos : SV_POSITION;
                float2 uv  : TEXCOORD0;
                float2 ndc : TEXCOORD1;
            };

            DiagVarying DiagVert(uint id : SV_VertexID)
            {
                const float2 corners[6] = {
                    float2(0, 0), float2(0, 1), float2(1, 0),
                    float2(1, 0), float2(0, 1), float2(1, 1)
                };
                float2 uv = corners[id];
                float2 ndc = uv * 2.0 - 1.0;

                DiagVarying o;
                o.pos = float4(ndc.x, ndc.y * _ProjectionParams.x, 0.0, 1.0);
                o.uv = uv;
                o.ndc = ndc;
                return o;
            }

            float4 DiagFrag(DiagVarying i) : SV_Target
            {
                int ch = (int)round(_TSVGI_DiagChannel);
                if (ch == 0) return tex2D(_CameraGBufferTexture0, i.uv);
                if (ch == 1) return tex2D(_CameraGBufferTexture1, i.uv);
                if (ch == 2) return tex2D(_CameraGBufferTexture2, i.uv);
                if (ch == 3) return tex2D(_TSVGI_GBufferAmbientCopy, i.uv);
                if (ch == 4) return tex2D(_TSVGI_SceneCopy, i.uv);

                float rawDepth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv);
                #if defined(UNITY_REVERSED_Z)
                    if (rawDepth <= 1e-6) return float4(0.0, 0.0, 0.0, rawDepth);
                #else
                    if (rawDepth >= 0.999999) return float4(0.0, 0.0, 0.0, rawDepth);
                #endif

                float z = rawDepth;
                #if !defined(UNITY_REVERSED_Z)
                    z = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, z);
                #endif
                float4 worldH = mul(_TSVGI_InvViewProj, float4(i.ndc, z, 1.0));
                float3 wp = worldH.xyz * rcp(worldH.w);
                return float4(wp, rawDepth);
            }
            ENDCG
        }
    }
    Fallback Off
}

Shader "Hidden/TSVoxelGI/Pipeline"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // 0, 1, 2: rasterize board meshes along Z, X and Y into the voxel volume.
        Pass
        {
            Name "VOXEL_XY"
            ColorMask 0
            CGPROGRAM
            #define TSVGI_AXIS 0u
            #define TSVGI_AXIS_UV u.xy
            #include "TSVoxelGIRaster.hlsl"
            ENDCG
        }
        Pass
        {
            Name "VOXEL_ZY"
            ColorMask 0
            CGPROGRAM
            #define TSVGI_AXIS 1u
            #define TSVGI_AXIS_UV u.zy
            #include "TSVoxelGIRaster.hlsl"
            ENDCG
        }
        Pass
        {
            Name "VOXEL_XZ"
            ColorMask 0
            CGPROGRAM
            #define TSVGI_AXIS 2u
            #define TSVGI_AXIS_UV u.xz
            #include "TSVoxelGIRaster.hlsl"
            ENDCG
        }

        // 3: replace the game's flat ambient light with probe light and correct its reflections (AfterFinalPass).
        Pass
        {
            Name "GI_COMPOSITE"
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment CompositeFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGICommon.hlsl"
            #include "TSVoxelGIScreen.hlsl"

            sampler2D _CameraGBufferTexture0;
            sampler2D _CameraGBufferTexture2;
            sampler2D _TSVGI_SceneCopy;
            sampler2D _TSVGI_GBufferAmbientCopy;
            sampler2D _TSVGI_ReflectionCopy;

            Texture2D<float4> _TSVGI_IrradianceAtlas;
            Texture2D<float2> _TSVGI_DistanceAtlas;
            SamplerState sampler_TSVGI_IrradianceAtlas;
            StructuredBuffer<float4> _TSVGI_ProbeStates;
            StructuredBuffer<uint> _TSVGI_VoxelBits;
            StructuredBuffer<uint> _TSVGI_VoxelAlbedo;
            StructuredBuffer<uint> _TSVGI_VoxelEmission;

            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_ProbeOrigin;
            float4 _TSVGI_ProbeSpacing;
            float4 _TSVGI_ProbeGridDim;
            float4 _TSVGI_AtlasLayout;
            float4 _TSVGI_AtlasInvSize;
            float4 _TSVGI_ScrollOffset;
            float4 _TSVGI_VanillaSky;       // w = ambient intensity
            float4 _TSVGI_VanillaEquator;
            float4 _TSVGI_VanillaGround;
            float4 _TSVGI_CompositeParams;  // x = GI intensity, y = share of the game's ambient light left in the dark, z = normal bias, w = view bias
            float4 _TSVGI_DebugParams;      // x = view, y = 1 when the ambient copy exists, z = 1 when the reflections do

            // Ambient light that the game already added to this pixel.
            float3 GameAmbient(float2 uv, float3 estimate, float3 albedo, float ao, float3 scene, out float occlusion)
            {
                occlusion = 1.0;
                if (_TSVGI_DebugParams.y < 0.5)
                    return min(estimate * albedo * ao, scene);

                float4 captured = tex2D(_TSVGI_GBufferAmbientCopy, uv);
                // Screen-space occlusion may darken ambient light after the capture.
                occlusion = captured.a > 1e-4 ? saturate(ao * rcp(captured.a)) : 1.0;
                // The captured buffer also holds emission. That must stay on screen.
                float3 most = max(estimate * (1.35 * max(_TSVGI_VanillaSky.w, 1.0)), 0.04) * max(albedo, 0.02) * max(ao, 0.05);
                return min(min(max(captured.rgb, 0.0) * occlusion, most), scene);
            }

            bool IsSolid(int3 cell)
            {
                if (!IsCellInBounds(cell)) return false;
                uint flat = VoxelFlatIndex(cell);
                return (_TSVGI_VoxelBits[flat >> 5] & (1u << (flat & 31u))) != 0u;
            }

            // Voxels are thicker than walls. A pixel at the foot of a wall can lie inside one, where
            // no probe sees it. Move it to the nearest open side, first of all towards the camera:
            // that side is really open, while the opposite one can be behind the wall.
            float3 LeaveSolid(float3 pos, float3 v)
            {
                float size = _TSVGI_GridOriginSize.w;
                float3 rel = (pos - _TSVGI_GridOriginSize.xyz) / size;
                int3 cell = int3(floor(rel));
                if (!IsSolid(cell)) return pos;
                float3 local = rel - float3(cell);
                float best = 1e3;
                float3 move = 0.0;
                [unroll]
                for (int i = 0; i < 6; ++i)
                {
                    float3 axis = float3(i >> 1 == 0, i >> 1 == 1, i >> 1 == 2) * ((i & 1) ? -1.0 : 1.0);
                    float side = dot(local, axis);
                    float way = (i & 1) ? -side : 1.0 - side;
                    float cost = way + 1.5 * (1.0 - dot(axis, v));
                    if (cost < best && !IsSolid(cell + int3(axis))) { best = cost; move = axis * (way + 0.02); }
                }
                return pos + move * size;
            }

            float4 VoxelView(float3 worldPos, float3 n, float4 scene)
            {
                float size = _TSVGI_GridOriginSize.w;
                float3 rel = (worldPos - _TSVGI_GridOriginSize.xyz) / size;
                float edge = any(frac(rel) < 0.05) || any(frac(rel) > 0.95) ? 0.14 : 0.0;
                for (int i = 0; i < 2; ++i)
                {
                    int3 cell = int3(floor(rel - n * (0.25 - 0.25 * i)));
                    if (!IsCellInBounds(cell)) return float4(scene.rgb * 0.25, scene.a);
                    uint flat = VoxelFlatIndex(cell);
                    if ((_TSVGI_VoxelBits[flat >> 5] & (1u << (flat & 31u))) != 0u)
                        return float4(UnpackAlbedo(_TSVGI_VoxelAlbedo[flat]) + UnpackEmission(_TSVGI_VoxelEmission[flat]) + edge, scene.a);
                }
                return float4(scene.rgb * 0.25 + float3(0.25, 0.03, 0.03) + edge * 0.5, scene.a);
            }

            // reflection: what the game took from its reflection probes. Its screen-space reflections
            // subtract that again later, so both must stay equal.
            float4 Composite(ScreenVarying i, inout float3 reflection)
            {
                float4 scene = tex2D(_TSVGI_SceneCopy, i.uv);
                int view = (int)round(_TSVGI_DebugParams.x);
                float raw = SampleRawDepth(i.uv);
                if (view == 3 || IsSkyDepth(raw)) return scene;

                float3 n = tex2D(_CameraGBufferTexture2, i.uv).rgb * 2.0 - 1.0;
                float nLength = length(n);
                if (nLength < 1e-4) return scene;
                n *= rcp(nLength);
                float4 gb0 = tex2D(_CameraGBufferTexture0, i.uv);

                float3 worldPos = ReconstructWorldPos(i.uv, raw);
                float3 v = normalize(_WorldSpaceCameraPos - worldPos);
                float3 surfaceNormal = ReconstructSurfaceNormal(i.uv, raw, worldPos, v, n);
                if (view == 5) return float4(surfaceNormal * 0.5 + 0.5, scene.a);
                if (view == 2) return VoxelView(worldPos, surfaceNormal, scene);

                float spacing = _TSVGI_ProbeSpacing.x;
                int3 dims = int3(round(_TSVGI_ProbeGridDim.xyz));
                float3 volumeMin = _TSVGI_ProbeOrigin.xyz;
                float3 volumeMax = volumeMin + float3(dims - 1) * spacing;
                float3 fade = smoothstep(0.0, max(spacing * float3(3.5, 1.5, 3.5), float3(2.0, 1.5, 2.0)),
                    min(worldPos - volumeMin, volumeMax - worldPos));
                float blend = min(fade.x, min(fade.y, fade.z));
                if (blend <= 1e-4 && view == 0) return scene;

                float confidence;
                float3 irradiance = DDGISampleIrradiance(worldPos,
                    LeaveSolid(worldPos + SurfaceBias(surfaceNormal, v, _TSVGI_CompositeParams.z, _TSVGI_CompositeParams.w, spacing), v),
                    surfaceNormal, n, _TSVGI_ProbeOrigin.xyz, _TSVGI_ProbeSpacing.xyz, int3(round(_TSVGI_ScrollOffset.xyz)),
                    dims, (uint)round(_TSVGI_AtlasLayout.x), _TSVGI_AtlasInvSize,
                    _TSVGI_IrradianceAtlas, _TSVGI_DistanceAtlas, sampler_TSVGI_IrradianceAtlas, _TSVGI_ProbeStates, confidence);
                blend *= confidence;

                if (view == 4) return float4(blend.xxx, scene.a);
                float3 gi = irradiance * _TSVGI_CompositeParams.x;
                if (view == 1) return float4(gi * blend, scene.a);

                // Where the sky is hidden, a little of the flat light stays, or closed rooms are pitch black.
                // Under an open sky nothing is missing, and GI replaces all of it.
                float3 flatLight = EvalAnalyticalAmbient(n, _TSVGI_VanillaSky.rgb, _TSVGI_VanillaEquator.rgb, _TSVGI_VanillaGround.rgb);
                float3 missing = 1.0 - saturate(gi * rcp(max(flatLight, 1e-4)));
                float occlusion;
                float3 ambient = GameAmbient(i.uv, flatLight, gb0.rgb, gb0.a, scene.rgb, occlusion);
                ambient *= 1.0 - _TSVGI_CompositeParams.y * missing;
                // The same share of the sky is missing in reflections. The game mirrors it even in a cellar.
                float3 hidden = reflection * missing * ((1.0 - _TSVGI_CompositeParams.y) * blend);
                reflection -= hidden;
                return float4(max(scene.rgb - ambient * blend - hidden * occlusion, 0.0) + gi * gb0.rgb * (gb0.a * blend), scene.a);
            }

            struct CompositeTargets
            {
                float4 color : SV_Target0;
                float4 reflection : SV_Target1;
            };

            CompositeTargets CompositeFrag(ScreenVarying i)
            {
                CompositeTargets o;
                o.reflection = _TSVGI_DebugParams.z > 0.5 ? tex2D(_TSVGI_ReflectionCopy, i.uv) : 0.0;
                o.color = Composite(i, o.reflection.rgb);
                return o;
            }
            ENDCG
        }

        // 4: learn surface colors and emission from the screen, and mark the probes it uses.
        // Runs at a quarter of the resolution with a different pixel of each 4x4 block every frame.
        Pass
        {
            Name "SCREEN_FEEDBACK"
            ColorMask 0
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment FeedbackFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGICommon.hlsl"
            #include "TSVoxelGIScreen.hlsl"

            sampler2D _CameraGBufferTexture0;
            sampler2D _CameraGBufferTexture2;
            sampler2D _TSVGI_GBufferAmbientCopy;
            StructuredBuffer<uint> _TSVGI_VoxelBits;
            StructuredBuffer<float4> _TSVGI_ProbeStates;
            RWStructuredBuffer<uint> _TSVGI_ColorCandidatesUAV : register(u1);
            RWStructuredBuffer<uint> _TSVGI_EmissionCandidatesUAV : register(u2);
            RWStructuredBuffer<uint> _TSVGI_ProbeMasksUAV : register(u3);

            float4 _TSVGI_GridOriginSize;
            float4 _TSVGI_ProbeOrigin;
            float4 _TSVGI_ProbeSpacing;
            float4 _TSVGI_ProbeGridDim;
            float4 _TSVGI_ScrollOffset;
            float4 _TSVGI_VanillaSky, _TSVGI_VanillaEquator, _TSVGI_VanillaGround;
            float4 _TSVGI_CompositeParams;
            float4 _TSVGI_DebugParams;
            float4 _TSVGI_FeedbackParams;   // xy = uv jitter, z = frame seed, w = 1 to learn colors

            uint Hash(uint3 v)
            {
                v = v * 1664525u + 1013904223u;
                v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
                v ^= v >> 16u;
                return v.x + v.y * v.z;
            }

            void MarkProbes(float3 biasedPos)
            {
                int3 dims = int3(round(_TSVGI_ProbeGridDim.xyz));
                float3 rel = (biasedPos - _TSVGI_ProbeOrigin.xyz) / _TSVGI_ProbeSpacing.xyz;
                if (any(rel < 0.0) || any(rel > float3(dims - 1))) return;
                int3 base = min(int3(floor(rel)), dims - 2);
                for (int i = 0; i < 8; ++i)
                {
                    int3 grid = base + int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
                    uint probe = StorageCoordToProbeIndex(ToroidalMod(grid + int3(round(_TSVGI_ScrollOffset.xyz)), dims), dims);
                    if (_TSVGI_ProbeStates[probe].w >= 0.0)
                        InterlockedOr(_TSVGI_ProbeMasksUAV[probe >> 5], 1u << (probe & 31u));
                }
            }

            bool FindSolidCell(float3 worldPos, float3 n, out uint flat)
            {
                float3 rel = (worldPos - _TSVGI_GridOriginSize.xyz) / _TSVGI_GridOriginSize.w;
                const float depth[3] = { 0.25, 0.0, 0.65 };
                flat = 0u;
                for (int i = 0; i < 3; ++i)
                {
                    int3 cell = int3(floor(rel - n * depth[i]));
                    if (!IsCellInBounds(cell)) continue;
                    flat = VoxelFlatIndex(cell);
                    if ((_TSVGI_VoxelBits[flat >> 5] & (1u << (flat & 31u))) != 0u) return true;
                }
                return false;
            }

            float4 FeedbackFrag(ScreenVarying i) : SV_Target
            {
                float2 uv = saturate(i.uv + _TSVGI_FeedbackParams.xy);
                float raw = SampleRawDepth(uv);
                if (IsSkyDepth(raw)) return 0;
                float3 n = tex2D(_CameraGBufferTexture2, uv).rgb * 2.0 - 1.0;
                float nLength = length(n);
                if (nLength < 1e-4) return 0;
                n *= rcp(nLength);

                float3 worldPos = ReconstructWorldPos(uv, raw);
                float3 v = normalize(_WorldSpaceCameraPos - worldPos);
                float3 surfaceNormal = ReconstructSurfaceNormal(uv, raw, worldPos, v, n);
                uint random = Hash(uint3(uint2(i.pos.xy), (uint)_TSVGI_FeedbackParams.z));

                // Probe cells are much larger than pixels. A few samples cover them all.
                if ((random & 7u) == 0u)
                    MarkProbes(worldPos + SurfaceBias(surfaceNormal, v, _TSVGI_CompositeParams.z, _TSVGI_CompositeParams.w, _TSVGI_ProbeSpacing.x));

                uint flat;
                if (_TSVGI_FeedbackParams.w < 0.5 || !FindSolidCell(worldPos, surfaceNormal, flat)) return 0;
                // A random winner per cell and frame. Averaged over time this is the
                // mean color of the cell, so a tiny glowing detail stays tiny.
                uint key = 1u + (random >> 8) % 255u;
                float3 albedo = tex2D(_CameraGBufferTexture0, uv).rgb;
                InterlockedMax(_TSVGI_ColorCandidatesUAV[flat], PackColor(albedo, key));
                if (_TSVGI_DebugParams.y < 0.5) return 0;

                float3 ambient = EvalAnalyticalAmbient(n, _TSVGI_VanillaSky.rgb, _TSVGI_VanillaEquator.rgb, _TSVGI_VanillaGround.rgb);
                float3 captured = tex2D(_TSVGI_GBufferAmbientCopy, uv).rgb;
                float3 emission = max(0.0, captured - (1.6 * max(1.0, _TSVGI_VanillaSky.w) * ambient * albedo + 0.03));
                InterlockedMax(_TSVGI_EmissionCandidatesUAV[flat], PackColor(emission / TSVGI_EMISSION_RANGE, key));
                return 0;
            }
            ENDCG
        }

        // 5: keep the material occlusion next to the ambient copy, before SSAO changes it.
        Pass
        {
            Name "CAPTURE_OCCLUSION"
            ColorMask A
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment OcclusionFrag
            #include "UnityCG.cginc"
            #include "TSVoxelGIScreen.hlsl"
            sampler2D _CameraGBufferTexture0;
            float4 OcclusionFrag(ScreenVarying i) : SV_Target { return float4(0.0, 0.0, 0.0, tex2D(_CameraGBufferTexture0, i.uv).a); }
            ENDCG
        }
    }
    Fallback Off
}

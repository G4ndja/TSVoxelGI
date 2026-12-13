using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using Bounce.ManagedCollections;
using Bouncyrock.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TSVoxelGIprototipe
{
    /// <summary>
    /// GPU 3-axis indirect mesh voxelizer for TaleSpire boards (128x64x128 @ 0.5m = 64x32x64m).
    /// Reuses TaleSpire's ZoneGpuState.Cull & PlaceableManager meshes, keeping cut roofs solid so
    /// interiors retain physically accurate sky occlusion, and builds a 4x4x4 coarse grid for fast DDA.
    /// Runs ONLY when the board changes, is edited (debounced), or the voxel volume recenters.
    /// </summary>
    internal sealed class Voxelizer : IDisposable
    {
        public const int VoxelX = 128;
        public const int VoxelY = 64;
        public const int VoxelZ = 128;
        public const int VoxelCount = VoxelX * VoxelY * VoxelZ;
        public const int CoarseX = 32;
        public const int CoarseY = 16;
        public const int CoarseZ = 32;
        public const int CoarseCount = CoarseX * CoarseY * CoarseZ;
        public const float VoxelSize = 0.5f;

        public static readonly Vector3 VolumeSize = new Vector3(VoxelX * VoxelSize, VoxelY * VoxelSize, VoxelZ * VoxelSize);

        private const int PassVoxelXY = 0;
        private const int PassVoxelZY = 1;
        private const int PassVoxelXZ = 2;

        // 2x supersampled dummy render target eliminates thin-wall pinholes on DX11 without conservative rasterization
        private const int RasterW = VoxelX * 2;
        private const int RasterH_Y = VoxelY * 2;
        private const int RasterH_Z = VoxelZ * 2;

        private static readonly FieldInfo ZonePresentationsField =
            typeof(BoardPresentation).GetField("_zonePresentations", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly int IdVoxelBitsRW = Shader.PropertyToID("_TSVGI_VoxelBitsRW");
        private static readonly int IdVoxelBitsRO = Shader.PropertyToID("_TSVGI_VoxelBitsRO");
        private static readonly int IdCoarseGridRW = Shader.PropertyToID("_TSVGI_CoarseGridRW");
        private static readonly int IdVoxelAlbedoRW = Shader.PropertyToID("_TSVGI_VoxelAlbedoRW");

        private static readonly int IdMasterTransforms = Shader.PropertyToID("TS_Zone_MasterTransformBuffer");
        private static readonly int IdDrawArgs = Shader.PropertyToID("TS_Zone_Draw_IndirectArgsBuffer");
        private static readonly int IdOffsets = Shader.PropertyToID("TS_Zone_AssetMeshRendererOffsetBuffer");
        private static readonly int IdShaderState = Shader.PropertyToID("TS_Zone_ShaderStateBuffer");
        private static readonly int IdMeshOffset = Shader.PropertyToID("TS_Zone_AssetMeshRendererOffset");

        private static readonly int IdCullMin = Shader.PropertyToID("_TSVGI_CullMin");
        private static readonly int IdCullMax = Shader.PropertyToID("_TSVGI_CullMax");
        private static readonly int IdGridOriginSize = Shader.PropertyToID("_TSVGI_GridOriginSize");
        private static readonly int IdMeshAlbedo = Shader.PropertyToID("_TSVGI_MeshAlbedo");

        private static readonly int IdCameraDepthTex = Shader.PropertyToID("_TSVGI_CameraDepthTex");
        private static readonly int IdGBuffer0Tex = Shader.PropertyToID("_TSVGI_GBuffer0Tex");
        private static readonly int IdGBuffer2Tex = Shader.PropertyToID("_TSVGI_GBuffer2Tex");
        private static readonly int IdFeedbackInvVP = Shader.PropertyToID("_TSVGI_FeedbackInvViewProj");
        private static readonly int IdScreenParams = Shader.PropertyToID("_TSVGI_ScreenParams");

        private static readonly int IdColorProp = Shader.PropertyToID("_Color");
        private static readonly int IdBaseColorProp = Shader.PropertyToID("_BaseColor");
        private static readonly Color FallbackStoneAlbedo = new Color(0.30f, 0.27f, 0.23f, 1f);

        private readonly ManualLogSource _log;
        private readonly ComputeShader _voxelCs;
        private readonly Material _material;
        private readonly int _kClear;
        private readonly int _kCull;
        private readonly int _kCoarse;
        private readonly int _kInjectAlbedo;

        private readonly List<ZoneGpuState> _visibleZones = new List<ZoneGpuState>(64);
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();
        private readonly CommandBuffer _cmdVoxelize = new CommandBuffer { name = "TSVoxelGI Voxelize 3-Axis" };

        private ComputeBuffer _voxelBits;
        private ComputeBuffer _coarseGrid;
        private ComputeBuffer _voxelAlbedo;
        private RenderTexture _dummyTarget;

        // Pooled indirect draw buffers
        private int[] _counts = Array.Empty<int>();
        private int[] _offsets = Array.Empty<int>();
        private bool[] _drawable = Array.Empty<bool>();
        private IndirectInstancingArgs[] _initialArgs = Array.Empty<IndirectInstancingArgs>();
        private ComputeBuffer _offsetBuffer;
        private ComputeBuffer _transforms;
        private GraphicsBuffer _argsTemplate;
        private GraphicsBuffer _argsBuffer;

        private BoardPresentation _lastBoard;
        private BList<ZonePresentation> _zoneList;
        private ulong _lastGlobalRev;
        private uint _lastLocalRev;
        private int _lastZoneCount = -1;
        private float _pendingRevoxAt = -1f;
        private bool _forceRevox = true;
        private int _feedbackJitter;

        public ComputeBuffer VoxelBits => _voxelBits;
        public ComputeBuffer CoarseGrid => _coarseGrid;
        public ComputeBuffer VoxelAlbedo => _voxelAlbedo;
        public Vector3 GridOrigin { get; private set; }
        public bool HasValidVoxels { get; private set; }
        public int LastZoneCount { get; private set; }
        public int LastInstanceCount { get; private set; }

        public Voxelizer(ComputeShader voxelCs, Material pipelineMaterial, ManualLogSource log)
        {
            _log = log;
            _voxelCs = Object.Instantiate(voxelCs);
            _material = pipelineMaterial;

            _kClear = _voxelCs.FindKernel("CSClearVoxels");
            _kCull = _voxelCs.FindKernel("CSCullToVoxelVolume");
            _kCoarse = _voxelCs.FindKernel("CSBuildCoarseGrid");
            _kInjectAlbedo = _voxelCs.FindKernel("CSInjectGBufferAlbedo");

            _voxelBits = new ComputeBuffer(VoxelCount / 32, sizeof(uint), ComputeBufferType.Structured);
            _coarseGrid = new ComputeBuffer(CoarseCount, sizeof(uint), ComputeBufferType.Structured);
            _voxelAlbedo = new ComputeBuffer(VoxelCount, sizeof(uint), ComputeBufferType.Structured);

            _dummyTarget = new RenderTexture(RasterW, RasterH_Z, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
            {
                name = "TSVoxelGI_DummyVoxelRT",
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave
            };
            _dummyTarget.Create();

            ClearVoxelBuffers();
        }

        public void ForceRevoxelize()
        {
            _forceRevox = true;
            _pendingRevoxAt = -1f;
        }

        public void ResetBoard()
        {
            _lastBoard = null;
            _zoneList = null;
            _lastZoneCount = -1;
            HasValidVoxels = false;
            _forceRevox = true;
            _pendingRevoxAt = -1f;
            ClearVoxelBuffers();
        }

        /// <summary>
        /// Checks whether voxelization is needed (board edit, zone stream, or volume origin shift)
        /// and executes the 3-axis GPU voxelizer when required. Returns true if voxels were rebuilt.
        /// </summary>
        public bool Update(BoardPresentation boardPresentation, Vector3 desiredGridOrigin, float unscaledTime)
        {
            if (boardPresentation == null)
                return false;

            if (_lastBoard != boardPresentation)
            {
                _lastBoard = boardPresentation;
                _zoneList = ResolveZoneList(boardPresentation);
                _lastZoneCount = -1;
                _forceRevox = true;
                _pendingRevoxAt = -1f;
            }

            if (_zoneList == null)
                return false;

            bool originChanged = !HasValidVoxels || (desiredGridOrigin - GridOrigin).sqrMagnitude > 0.01f;
            bool boardEdited = CheckBoardRevisionChanged();
            int curZoneCount = _zoneList.Length;
            bool zonesChanged = curZoneCount != _lastZoneCount;

            if (boardEdited || zonesChanged)
            {
                // Debounce rapid edits (e.g. dragging tiles) by 0.25s so editing stays butter-smooth
                if (_pendingRevoxAt < 0f)
                    _pendingRevoxAt = unscaledTime + 0.25f;
                _lastZoneCount = curZoneCount;
            }

            bool dueDebounced = _pendingRevoxAt >= 0f && unscaledTime >= _pendingRevoxAt;
            if (!_forceRevox && !originChanged && !dueDebounced)
                return false;

            GridOrigin = desiredGridOrigin;
            _forceRevox = false;
            _pendingRevoxAt = -1f;
            _lastZoneCount = curZoneCount;

            bool ok = ExecuteVoxelization(boardPresentation);
            if (!ok)
                _forceRevox = true;
            return ok;
        }

        private bool CheckBoardRevisionChanged()
        {
            try
            {
                var board = BoardSessionManager.Board;
                if (board == null) return false;
                ulong gRev = board.MostRecentGlobalId;
                uint lRev = board.LocalOps != null ? board.LocalOps.MostRecentlyEnqueuedLocalId : 0u;
                if (gRev != _lastGlobalRev || lRev != _lastLocalRev)
                {
                    _lastGlobalRev = gRev;
                    _lastLocalRev = lRev;
                    return true;
                }
            }
            catch
            {
                // Board may be transitioning
            }
            return false;
        }

        private BList<ZonePresentation> ResolveZoneList(BoardPresentation board)
        {
            try
            {
                object zp = ZonePresentationsField?.GetValue(board);
                return zp?.GetType().GetField("List")?.GetValue(zp) as BList<ZonePresentation>;
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"Could not access BoardPresentation._zonePresentations: {ex.Message}");
                return null;
            }
        }

        private void ClearVoxelBuffers()
        {
            if (_voxelCs == null || _voxelBits == null) return;
            _voxelCs.SetBuffer(_kClear, IdVoxelBitsRW, _voxelBits);
            _voxelCs.SetBuffer(_kClear, IdCoarseGridRW, _coarseGrid);
            _voxelCs.SetBuffer(_kClear, IdVoxelAlbedoRW, _voxelAlbedo);
            int groups = (VoxelCount + 255) / 256;
            _voxelCs.Dispatch(_kClear, groups, 1, 1);
        }

        private bool ExecuteVoxelization(BoardPresentation board)
        {
            ClearVoxelBuffers();

            int meshCount = PlaceableManager.AssetMeshRendererCount;
            if (meshCount <= 0)
            {
                HasValidVoxels = true;
                LastZoneCount = 0;
                LastInstanceCount = 0;
                return true;
            }

            EnsureCatalogCapacity(meshCount);
            Array.Clear(_counts, 0, meshCount);
            _visibleZones.Clear();

            Vector3 volMin = GridOrigin;
            Vector3 volMax = GridOrigin + VolumeSize;
            Bounds volBounds = new Bounds((volMin + volMax) * 0.5f, VolumeSize);

            var zones = _zoneList.GetBufferUnsafe(out int zoneLen);
            int totalInstances = 0;
            for (int z = 0; z < zoneLen; ++z)
            {
                var zone = zones[z];
                if (zone == null) continue;
                if (!volBounds.Intersects(zone.ZoneBoundsWithOverlap)) continue;

                var batches = zone.TsBatches;
                for (int b = 0; b < batches.Length; ++b)
                {
                    var batch = batches[b];
                    int idx = batch.MeshRendererIndex.AsInt;
                    if ((uint)idx >= (uint)meshCount)
                        return false; // Catalog still loading; retry next frame
                    _counts[idx] += batch.InstanceCount;
                    totalInstances += batch.InstanceCount;
                }
                if (zone.ZoneGpuState != null && zone.ZoneGpuState.MostRecentTotalInstanceCount > 0)
                    _visibleZones.Add(zone.ZoneGpuState);
            }

            LastZoneCount = _visibleZones.Count;
            LastInstanceCount = totalInstances;

            if (totalInstances == 0 || _visibleZones.Count == 0)
            {
                HasValidVoxels = true;
                return true;
            }

            EnsureTransformCapacity(totalInstances);
            RecordIndirectCommands(meshCount);

            // 1. Copy template indirect args and run GPU zone culling into single master transform list
            Graphics.CopyBuffer(_argsTemplate, _argsBuffer);
            board.ShaderStateManager.GetGpuStateInternals(out var shaderStateBuffer);

            _voxelCs.SetBuffer(_kCull, IdMasterTransforms, _transforms);
            _voxelCs.SetBuffer(_kCull, IdDrawArgs, _argsBuffer);
            _voxelCs.SetBuffer(_kCull, IdOffsets, _offsetBuffer);
            _voxelCs.SetBuffer(_kCull, IdShaderState, shaderStateBuffer);
            _voxelCs.SetVector(IdCullMin, new Vector4(volMin.x, volMin.y, volMin.z, 0f));
            _voxelCs.SetVector(IdCullMax, new Vector4(volMax.x, volMax.y, volMax.z, 0f));

            for (int i = 0; i < _visibleZones.Count; ++i)
                _visibleZones[i].Cull(_kCull, _voxelCs, null);

            // 2. 3-axis orthographic GPU rasterization (XY, ZY, XZ) inside a single atomic CommandBuffer
            _material.SetVector(IdGridOriginSize, new Vector4(volMin.x, volMin.y, volMin.z, VoxelSize));

            var prevActive = RenderTexture.active;
            try
            {
                Graphics.ExecuteCommandBuffer(_cmdVoxelize);
            }
            finally
            {
                Graphics.ClearRandomWriteTargets();
                RenderTexture.active = prevActive;
            }

            // 3. Build 4x4x4 coarse empty-space-skipping grid (32x16x32)
            _voxelCs.SetBuffer(_kCoarse, IdVoxelBitsRO, _voxelBits);
            _voxelCs.SetBuffer(_kCoarse, IdCoarseGridRW, _coarseGrid);
            _voxelCs.Dispatch(_kCoarse, CoarseX / 4, CoarseY / 4, CoarseZ / 4);

            HasValidVoxels = true;
            return true;
        }

        /// <summary>
        /// Records a tiny quarter-res (4x4 strided) compute pass inside the camera's AfterFinalPass CommandBuffer
        /// to paint real rendered G-Buffer Albedo directly into occupied voxels (~0.04 ms/frame).
        /// </summary>
        public void RecordGBufferAlbedoFeedback(CommandBuffer cmd, int width, int height, Matrix4x4 invViewProj)
        {
            if (!HasValidVoxels || _voxelCs == null || _voxelBits == null || _voxelAlbedo == null)
                return;

            const int stride = 4;
            _feedbackJitter = (_feedbackJitter + 1) & 15;

            cmd.SetComputeBufferParam(_voxelCs, _kInjectAlbedo, IdVoxelBitsRO, _voxelBits);
            cmd.SetComputeBufferParam(_voxelCs, _kInjectAlbedo, IdVoxelAlbedoRW, _voxelAlbedo);
            cmd.SetComputeTextureParam(_voxelCs, _kInjectAlbedo, IdCameraDepthTex, new RenderTargetIdentifier("_CameraDepthTexture"));
            cmd.SetComputeTextureParam(_voxelCs, _kInjectAlbedo, IdGBuffer0Tex, BuiltinRenderTextureType.GBuffer0);
            cmd.SetComputeTextureParam(_voxelCs, _kInjectAlbedo, IdGBuffer2Tex, BuiltinRenderTextureType.GBuffer2);
            cmd.SetComputeMatrixParam(_voxelCs, IdFeedbackInvVP, invViewProj);
            cmd.SetComputeVectorParam(_voxelCs, IdGridOriginSize, new Vector4(GridOrigin.x, GridOrigin.y, GridOrigin.z, VoxelSize));
            cmd.SetComputeIntParams(_voxelCs, IdScreenParams, width, height, stride, _feedbackJitter);

            int gx = ((width + stride - 1) / stride + 7) / 8;
            int gy = ((height + stride - 1) / stride + 7) / 8;
            cmd.DispatchCompute(_voxelCs, _kInjectAlbedo, Math.Max(1, gx), Math.Max(1, gy), 1);
        }

        private void EnsureCatalogCapacity(int meshCount)
        {
            if (meshCount <= _counts.Length) return;
            int cap = ((meshCount + 63) / 64) * 64;
            _counts = new int[cap];
            _offsets = new int[cap];
            _drawable = new bool[cap];
            _initialArgs = new IndirectInstancingArgs[cap];

            _offsetBuffer?.Release();
            _argsTemplate?.Dispose();
            _argsBuffer?.Dispose();

            int stride = GraphicsBuffer.IndirectDrawIndexedArgs.size;
            _offsetBuffer = new ComputeBuffer(cap, sizeof(int), ComputeBufferType.Structured);
            _argsTemplate = new GraphicsBuffer(GraphicsBuffer.Target.CopySource, cap, stride);
            _argsBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination,
                cap, stride);
        }

        private void EnsureTransformCapacity(int required)
        {
            if (_transforms != null && required <= _transforms.count) return;
            int cap = ((required + 1023) / 1024) * 1024;
            _transforms?.Release();
            _transforms = new ComputeBuffer(cap, 64, ComputeBufferType.Structured);
        }

        private void RecordIndirectCommands(int meshCount)
        {
            _cmdVoxelize.Clear();
            _cmdVoxelize.SetRenderTarget(_dummyTarget);
            _cmdVoxelize.ClearRandomWriteTargets();
            _cmdVoxelize.SetRandomWriteTarget(1, _voxelBits, false);
            _cmdVoxelize.SetRandomWriteTarget(2, _voxelAlbedo, false);

            int offset = 0;
            int argStride = GraphicsBuffer.IndirectDrawIndexedArgs.size;
            bool isLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;

            // Collect valid drawable submeshes first so we record XY, ZY, XZ with minimal viewport switches
            for (int i = 0; i < meshCount; ++i)
            {
                int start = offset;
                _offsets[i] = start;
                _drawable[i] = false;
                offset += _counts[i];
                if (_counts[i] == 0)
                {
                    _initialArgs[i] = default;
                    continue;
                }

                var renderer = PlaceableManager.GetAssetMeshRendererByGlobalIndex(i);
                if (renderer == null || renderer.CastShadows == ShadowCastingMode.Off)
                {
                    _initialArgs[i] = default;
                    continue;
                }

                var mesh = renderer.OccluderMesh != null ? renderer.OccluderMesh : renderer.Mesh;
                if (mesh == null || mesh.subMeshCount <= 0)
                {
                    _initialArgs[i] = default;
                    continue;
                }

                int submesh = renderer.SubMeshIndex;
                if ((uint)submesh >= (uint)mesh.subMeshCount)
                {
                    if (mesh.subMeshCount != 1)
                    {
                        _initialArgs[i] = default;
                        continue;
                    }
                    submesh = 0;
                }

                _initialArgs[i] = new IndirectInstancingArgs(mesh, submesh);
                _drawable[i] = true;
            }

            _argsTemplate.SetData(_initialArgs);
            _offsetBuffer.SetData(_offsets);

            // Pass 0 (XY) & Pass 1 (ZY) at 256x128
            _cmdVoxelize.SetViewport(new Rect(0f, 0f, RasterW, RasterH_Y));
            RecordAxisPass(meshCount, PassVoxelXY, argStride, isLinear);
            RecordAxisPass(meshCount, PassVoxelZY, argStride, isLinear);

            // Pass 2 (XZ) at 256x256
            _cmdVoxelize.SetViewport(new Rect(0f, 0f, RasterW, RasterH_Z));
            RecordAxisPass(meshCount, PassVoxelXZ, argStride, isLinear);

            _cmdVoxelize.ClearRandomWriteTargets();
        }

        private void RecordAxisPass(int meshCount, int shaderPass, int argStride, bool isLinear)
        {
            for (int i = 0; i < meshCount; ++i)
            {
                if (!_drawable[i])
                    continue;

                var renderer = PlaceableManager.GetAssetMeshRendererByGlobalIndex(i);
                if (renderer == null) continue;
                var mesh = renderer.OccluderMesh != null ? renderer.OccluderMesh : renderer.Mesh;
                if (mesh == null || mesh.subMeshCount <= 0) continue;
                int submesh = (uint)renderer.SubMeshIndex < (uint)mesh.subMeshCount ? renderer.SubMeshIndex : 0;

                Color albedo = ExtractFallbackAlbedo(renderer.Material, isLinear);
                _mpb.Clear();
                _mpb.SetBuffer(IdMasterTransforms, _transforms);
                _mpb.SetInt(IdMeshOffset, _offsets[i]);
                _mpb.SetVector(IdMeshAlbedo, new Vector4(albedo.r, albedo.g, albedo.b, 1f));

                _cmdVoxelize.DrawMeshInstancedIndirect(mesh, submesh, _material, shaderPass, _argsBuffer, i * argStride, _mpb);
            }
        }

        private static Color ExtractFallbackAlbedo(Material mat, bool isLinear)
        {
            if (mat != null)
            {
                Color c = Color.white;
                bool hasColor = false;
                if (mat.HasProperty(IdBaseColorProp)) { c = mat.GetColor(IdBaseColorProp); hasColor = true; }
                else if (mat.HasProperty(IdColorProp)) { c = mat.GetColor(IdColorProp); hasColor = true; }

                // TaleSpire textured tile materials usually keep tint = pure white; use neutral warm stone until G-Buffer feedback paints exact texture color
                if (hasColor && (c.r < 0.92f || c.g < 0.92f || c.b < 0.92f))
                {
                    Color lin = isLinear ? c.linear : c;
                    return new Color(Mathf.Clamp(lin.r, 0.04f, 0.80f), Mathf.Clamp(lin.g, 0.04f, 0.80f), Mathf.Clamp(lin.b, 0.04f, 0.80f), 1f);
                }
            }
            return FallbackStoneAlbedo;
        }

        public void Dispose()
        {
            _cmdVoxelize.Release();

            _voxelBits?.Release();
            _coarseGrid?.Release();
            _voxelAlbedo?.Release();
            _offsetBuffer?.Release();
            _transforms?.Release();
            _argsTemplate?.Dispose();
            _argsBuffer?.Dispose();

            _voxelBits = null;
            _coarseGrid = null;
            _voxelAlbedo = null;
            _offsetBuffer = null;
            _transforms = null;
            _argsTemplate = null;
            _argsBuffer = null;

            if (_dummyTarget != null)
            {
                _dummyTarget.Release();
                Object.Destroy(_dummyTarget);
                _dummyTarget = null;
            }
            if (_voxelCs != null)
                Object.Destroy(_voxelCs);
        }
    }
}

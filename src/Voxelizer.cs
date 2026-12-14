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
    /// GPU 3-axis indirect mesh voxelizer for TaleSpire boards (192x64x192 @ 0.5m = 96x32x96m).
    /// Stores occupancy, a representative surface plane and diffuse albedo.
    /// The reprojection scratch buffer doubles as the screen sample reduction target.
    /// </summary>
    internal sealed class Voxelizer : IDisposable
    {
        public const int VoxelX = 192;
        public const int VoxelY = 64;
        public const int VoxelZ = 192;
        public const int VoxelCount = VoxelX * VoxelY * VoxelZ;
        public const int CoarseX = 48;
        public const int CoarseY = 16;
        public const int CoarseZ = 48;
        public const int CoarseCount = CoarseX * CoarseY * CoarseZ;
        public const float VoxelSize = 0.5f;

        private const float StreamPollInterval = 0.25f;

        public static readonly Vector3 VolumeSize = new Vector3(VoxelX * VoxelSize, VoxelY * VoxelSize, VoxelZ * VoxelSize);

        private const int PassVoxelXY = 0;
        private const int PassVoxelZY = 1;
        private const int PassVoxelXZ = 2;
        private const int PassFeedback = 4;

        // 2x supersampled dummy render target eliminates thin-wall pinholes on DX11 without conservative rasterization
        private const int RasterW = VoxelX * 2;
        private const int RasterH_Y = VoxelY * 2;
        private const int RasterH_Z = VoxelZ * 2;

        // 4x4 Bayer low-discrepancy subpixel jitter order covers all 4 quadrants every 4 frames
        private static readonly byte[] Bayer4x4 =
        {
            0, 10, 2, 8,
            5, 15, 7, 13,
            1, 11, 3, 9,
            4, 14, 6, 12
        };

        private struct CatalogEntry
        {
            public Mesh Mesh;
            public int Submesh;
            public Vector4 Albedo;
            public bool Drawable;
            public bool Cached;
        }

        private static readonly FieldInfo ZonePresentationsField =
            typeof(BoardPresentation).GetField("_zonePresentations", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly int IdVoxelBitsRW = Shader.PropertyToID("_TSVGI_VoxelBitsRW");
        private static readonly int IdVoxelBitsRO = Shader.PropertyToID("_TSVGI_VoxelBitsRO");
        private static readonly int IdCoarseGridRW = Shader.PropertyToID("_TSVGI_CoarseGridRW");
        private static readonly int IdVoxelAlbedoRW = Shader.PropertyToID("_TSVGI_VoxelAlbedoRW");
        private static readonly int IdSurfacePlanesRW = Shader.PropertyToID("_TSVGI_SurfacePlanesRW");

        private static readonly int IdClearSurfaceCache = Shader.PropertyToID("_TSVGI_ClearSurfaceCache");
        private static readonly int IdPruneEmptyCache = Shader.PropertyToID("_TSVGI_PruneEmptyCache");
        private static readonly int IdReprojectSrc = Shader.PropertyToID("_TSVGI_ReprojectSrc");
        private static readonly int IdReprojectDst = Shader.PropertyToID("_TSVGI_ReprojectDst");
        private static readonly int IdReprojectShift = Shader.PropertyToID("_TSVGI_ReprojectShift");
        private static readonly int IdFeedbackCandidates = Shader.PropertyToID("_TSVGI_FeedbackCandidates");

        private static readonly int IdMasterTransforms = Shader.PropertyToID("TS_Zone_MasterTransformBuffer");
        private static readonly int IdDrawArgs = Shader.PropertyToID("TS_Zone_Draw_IndirectArgsBuffer");
        private static readonly int IdOffsets = Shader.PropertyToID("TS_Zone_AssetMeshRendererOffsetBuffer");
        private static readonly int IdShaderState = Shader.PropertyToID("TS_Zone_ShaderStateBuffer");
        private static readonly int IdMeshOffset = Shader.PropertyToID("TS_Zone_AssetMeshRendererOffset");
        private static readonly int IdMaxMeshCount = Shader.PropertyToID("_TSVGI_MaxMeshCount");

        private static readonly int IdCullMin = Shader.PropertyToID("_TSVGI_CullMin");
        private static readonly int IdCullMax = Shader.PropertyToID("_TSVGI_CullMax");
        private static readonly int IdGridOriginSize = Shader.PropertyToID("_TSVGI_GridOriginSize");
        private static readonly int IdMeshAlbedo = Shader.PropertyToID("_TSVGI_MeshAlbedo");

        private static readonly int IdFeedbackDummy = Shader.PropertyToID("_TSVGI_FeedbackDummyRT");
        private static readonly int IdFeedbackParams = Shader.PropertyToID("_TSVGI_FeedbackParams");

        private static readonly int IdColorProp = Shader.PropertyToID("_Color");
        private static readonly int IdBaseColorProp = Shader.PropertyToID("_BaseColor");
        private static readonly Vector4 FallbackStoneAlbedo = new Vector4(0.28f, 0.25f, 0.22f, 1f);

        private readonly ManualLogSource _log;
        private readonly ComputeShader _voxelCs;
        private readonly Material _material;
        private readonly int _kClear;
        private readonly int _kCopySurface;
        private readonly int _kReproject;
        private readonly int _kResolve;
        private readonly int _kCull;
        private readonly int _kCoarse;

        private readonly List<ZoneGpuState> _visibleZones = new List<ZoneGpuState>(64);
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();
        private readonly CommandBuffer _cmdVoxelize = new CommandBuffer { name = "TSVoxelGI Voxelize 3-Axis" };
        private readonly int[] _reprojectShiftInts = new int[4];

        private static readonly int IdPreviousBits = Shader.PropertyToID("_TSVGI_PreviousBits");
        private ComputeBuffer _previousBits;
        private ComputeBuffer _voxelBits;
        private ComputeBuffer _coarseGrid;
        private ComputeBuffer _voxelAlbedo;
        private ComputeBuffer _surfacePlanes;
        private ComputeBuffer _voxelScratch;
        private static readonly int IdSurfaceLightRW = Shader.PropertyToID("_TSVGI_SurfaceLightRW");
        private ComputeBuffer _surfaceLight;
        public ComputeBuffer SurfaceLight => _surfaceLight;
        private RenderTexture _dummyTarget;

        // Pooled indirect draw buffers & catalog cache
        private int[] _counts = Array.Empty<int>();
        private int[] _lastRecordedCounts = Array.Empty<int>();
        private int[] _offsets = Array.Empty<int>();
        private CatalogEntry[] _catalog = Array.Empty<CatalogEntry>();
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
        private int _lastStreamSignature;
        private bool _retryCatalog;
        private float _retryAfter;
        private Bounds? _pendingBounds;
        public bool CheckOccupancyChanges { get; private set; }
        public Bounds? UpdatedBounds { get; private set; }
        private int _lastObservedCatalogCount = -1;
        private float _nextStreamPollAt;
        private float _pendingRevoxAt = -1f;
        private bool _forceRevox = true;
        private bool _geometryDirty = true;
        private bool _sceneLightsDirty = true;
        private bool _cmdLayoutDirty = true;
        private int _lastRecordedMeshCount = -1;
        private bool _lastRecordedLinear;
        private int _feedbackJitter;
        private float _nextResolveAt;

        public ComputeBuffer VoxelBits => _voxelBits;
        public ComputeBuffer CoarseGrid => _coarseGrid;
        public ComputeBuffer VoxelAlbedo => _voxelAlbedo;
        public ComputeBuffer SurfacePlanes => _surfacePlanes;
        public Vector3 GridOrigin { get; private set; }
        public bool HasValidVoxels { get; private set; }
        public int LastZoneCount { get; private set; }
        public int LastInstanceCount { get; private set; }

        public Voxelizer(ComputeShader voxelCs, Material pipelineMaterial, ManualLogSource log)
        {
            _log = log;
            try
            {
                _voxelCs = Object.Instantiate(voxelCs);
                _material = pipelineMaterial;

                _kClear = _voxelCs.FindKernel("CSClearVoxels");
                _kCopySurface = _voxelCs.FindKernel("CSCopySurface");
                _kReproject = _voxelCs.FindKernel("CSReprojectSurface");
                _kResolve = _voxelCs.FindKernel("CSResolveAlbedo");
                _kCull = _voxelCs.FindKernel("CSCullToVoxelVolume");
                _kCoarse = _voxelCs.FindKernel("CSBuildCoarseGrid");

                _previousBits = new ComputeBuffer(VoxelCount / 32, sizeof(uint), ComputeBufferType.Structured);
                _voxelBits = new ComputeBuffer(VoxelCount / 32, sizeof(uint), ComputeBufferType.Structured);
                _coarseGrid = new ComputeBuffer(CoarseCount, sizeof(uint), ComputeBufferType.Structured);
                _voxelAlbedo = new ComputeBuffer(VoxelCount, sizeof(uint), ComputeBufferType.Structured);
                _surfacePlanes = new ComputeBuffer(VoxelCount, sizeof(uint), ComputeBufferType.Structured);
                _surfaceLight = new ComputeBuffer(VoxelCount, sizeof(uint), ComputeBufferType.Structured);
                _voxelScratch = new ComputeBuffer(VoxelCount, sizeof(uint), ComputeBufferType.Structured);

                _dummyTarget = new RenderTexture(RasterW, RasterH_Z, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
                {
                    name = "TSVoxelGI_DummyVoxelRT",
                    useMipMap = false,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Point,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!_dummyTarget.Create()) throw new InvalidOperationException("Cannot create voxel raster target");

                BindPersistentComputeBuffers();
                ClearVoxelBuffers(clearSurfaceCache: true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void BindPersistentComputeBuffers()
        {
            _voxelCs.SetBuffer(_kClear, IdPreviousBits, _previousBits);
            _voxelCs.SetBuffer(_kCoarse, IdPreviousBits, _previousBits);
            _voxelCs.SetBuffer(_kClear, IdVoxelBitsRW, _voxelBits);
            _voxelCs.SetBuffer(_kClear, IdCoarseGridRW, _coarseGrid);
            _voxelCs.SetBuffer(_kClear, IdVoxelAlbedoRW, _voxelAlbedo);
            _voxelCs.SetBuffer(_kClear, IdSurfacePlanesRW, _surfacePlanes);

            _voxelCs.SetBuffer(_kClear, IdFeedbackCandidates, _voxelScratch);
            _voxelCs.SetBuffer(_kClear, IdSurfaceLightRW, _surfaceLight);
            _voxelCs.SetBuffer(_kResolve, IdSurfaceLightRW, _surfaceLight);
            _voxelCs.SetBuffer(_kResolve, IdFeedbackCandidates, _voxelScratch);
            _voxelCs.SetBuffer(_kResolve, IdVoxelAlbedoRW, _voxelAlbedo);

            _voxelCs.SetBuffer(_kCoarse, IdVoxelBitsRO, _voxelBits);
            _voxelCs.SetBuffer(_kCoarse, IdCoarseGridRW, _coarseGrid);
            _voxelCs.SetBuffer(_kCoarse, IdVoxelAlbedoRW, _voxelAlbedo);
        }

        public bool ConsumeSceneDirtyFlag()
        {
            if (!_sceneLightsDirty) return false;
            _sceneLightsDirty = false;
            return true;
        }

        public void ForceRevoxelize()
        {
            _forceRevox = true;
            _geometryDirty = true;
            _sceneLightsDirty = true;
            _cmdLayoutDirty = true;
            _pendingRevoxAt = -1f;
            _retryAfter = 0f;
            InvalidateCatalogCache();
        }

        public void ResetBoard()
        {
            if (_lastBoard != null) _lastBoard.OnZoneHasPresented -= ZoneChanged;
            _pendingBounds = UpdatedBounds = null;
            _visibleZones.Clear();
            _lastBoard = null;
            _zoneList = null;
            _lastZoneCount = -1;
            _lastStreamSignature = 0;
            _lastObservedCatalogCount = -1;
            _nextStreamPollAt = 0f;
            HasValidVoxels = false;
            _forceRevox = true;
            _geometryDirty = true;
            _sceneLightsDirty = true;
            _cmdLayoutDirty = true;
            _pendingRevoxAt = -1f;
            _retryAfter = 0f;
            _nextResolveAt = 0f;
            InvalidateCatalogCache();
        }

        private void InvalidateCatalogCache()
        {
            for (int i = 0; i < _catalog.Length; ++i)
                _catalog[i] = default;
        }

        private void ZoneChanged(ZonePresentation zone)
        {
            if (zone == null) return;
            Bounds dirty = zone.ZoneBoundsWithOverlap;
            if (HasValidVoxels && !new Bounds(GridOrigin + VolumeSize * 0.5f, VolumeSize).Intersects(dirty))
                return;
            if (_pendingBounds.HasValue) dirty.Encapsulate(_pendingBounds.Value);
            _pendingBounds = dirty;
            _geometryDirty = _sceneLightsDirty = _cmdLayoutDirty = true;
            if (_pendingRevoxAt < 0f) _pendingRevoxAt = Time.unscaledTime + 0.1f;
        }

        public bool Update(BoardPresentation boardPresentation, Vector3 desiredGridOrigin, float unscaledTime)
        {
            if (!ReferenceEquals(_lastBoard, boardPresentation))
            {
                ResetBoard();
                _lastBoard = boardPresentation;
                if (_lastBoard != null) _lastBoard.OnZoneHasPresented += ZoneChanged;
            }
            if (boardPresentation == null || unscaledTime < _retryAfter) return false;
            _zoneList ??= ResolveZoneList(boardPresentation);
            if (_zoneList == null)
            {
                HasValidVoxels = false;
                _retryAfter = unscaledTime + StreamPollInterval;
                return false;
            }

            bool originChanged = !HasValidVoxels || (desiredGridOrigin - GridOrigin).sqrMagnitude > 0.01f;
            bool boardEdited = CheckBoardRevisionChanged();
            int curZoneCount = _zoneList.Length;
            bool zonesChanged = curZoneCount != _lastZoneCount;
            bool streamedChanged = PollAsyncStreamingChanges(unscaledTime);

            if (boardEdited || zonesChanged || streamedChanged)
            {
                _geometryDirty = true;
                _sceneLightsDirty = true;
                if (_pendingRevoxAt < 0f)
                    _pendingRevoxAt = unscaledTime + 0.25f;
                _lastZoneCount = curZoneCount;
            }

            bool dueDebounced = _pendingRevoxAt >= 0f && unscaledTime >= _pendingRevoxAt;
            if (!_forceRevox && !originChanged && !dueDebounced)
                return false;

            Vector3 prevOrigin = GridOrigin;
            bool preserveSurfaceCache = HasValidVoxels && !_forceRevox && !_geometryDirty && originChanged;

            if (_pendingBounds.HasValue || streamedChanged || zonesChanged)
            {
                InvalidateCatalogCache();
                _cmdLayoutDirty = true;
            }
            CheckOccupancyChanges = _geometryDirty;
            HasValidVoxels = false;
            _retryCatalog = false;
            GridOrigin = desiredGridOrigin;
            _forceRevox = false;
            _geometryDirty = false;
            _pendingRevoxAt = -1f;
            _lastZoneCount = curZoneCount;

            bool ok = ExecuteVoxelization(boardPresentation, prevOrigin, preserveSurfaceCache);
            if (ok)
            {
                UpdatedBounds = _pendingBounds;
                _pendingBounds = null;
                if (_retryCatalog)
                {
                    _geometryDirty = true;
                    _pendingRevoxAt = unscaledTime + StreamPollInterval;
                }
            }
            else
            {
                GridOrigin = prevOrigin;
                _retryAfter = unscaledTime + 0.1f;
                _forceRevox = true;
                _geometryDirty = true;
            }
            return ok;
        }

        private bool PollAsyncStreamingChanges(float unscaledTime)
        {
            if (unscaledTime < _nextStreamPollAt)
                return false;
            _nextStreamPollAt = unscaledTime + StreamPollInterval;

            int catalogCount = PlaceableManager.AssetMeshRendererCount;
            var zones = _zoneList.GetBufferUnsafe(out int zoneLen);
            int signature = zoneLen;
            for (int i = 0; i < zoneLen; ++i)
            {
                var gpu = zones[i]?.ZoneGpuState;
                if (gpu == null) continue;
                unchecked
                {
                    signature = signature * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(gpu);
                    signature = signature * 31 + gpu.MostRecentTotalInstanceCount;
                }
            }
            bool changed = _lastObservedCatalogCount >= 0 &&
                (signature != _lastStreamSignature || catalogCount != _lastObservedCatalogCount);
            _lastStreamSignature = signature;
            _lastObservedCatalogCount = catalogCount;
            return changed;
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
                // Board transitioning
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

        private void ClearVoxelBuffers(bool clearSurfaceCache)
        {
            if (_voxelCs == null || _voxelBits == null) return;
            _voxelCs.SetInt(IdClearSurfaceCache, clearSurfaceCache ? 1 : 0);
            int elementCount = VoxelCount;
            int groups = (elementCount + 255) / 256;
            _voxelCs.Dispatch(_kClear, groups, 1, 1);
        }

        private void ReprojectSurfaceBuffers()
        {
            int copyGroups = (VoxelCount + 255) / 256;
            int gx = VoxelX / 8;
            int gy = VoxelY / 4;
            int gz = VoxelZ / 8;

            // 1. Shift-preserve overlapping G-Buffer Albedo via shared scratch buffer
            _voxelCs.SetBuffer(_kCopySurface, IdReprojectSrc, _voxelAlbedo);
            _voxelCs.SetBuffer(_kCopySurface, IdReprojectDst, _voxelScratch);
            _voxelCs.Dispatch(_kCopySurface, copyGroups, 1, 1);

            _voxelCs.SetBuffer(_kReproject, IdReprojectSrc, _voxelScratch);
            _voxelCs.SetBuffer(_kReproject, IdReprojectDst, _voxelAlbedo);
            _voxelCs.Dispatch(_kReproject, gx, gy, gz);

        }

        public void ResolveFeedback(float now)
        {
            if (!HasValidVoxels || now < _nextResolveAt) return;
            _nextResolveAt = now + 1f / 12f;
            _voxelCs.Dispatch(_kResolve, (VoxelCount + 255) / 256, 1, 1);
        }

        private bool ExecuteVoxelization(BoardPresentation board, Vector3 prevOrigin, bool preserveSurfaceCache)
        {
            if (_dummyTarget != null && !_dummyTarget.IsCreated())
            {
                if (!_dummyTarget.Create()) return false;
                _cmdLayoutDirty = true;
            }

            // Validate the zone layout before overwriting the previous GPU volume.
            int meshCount = PlaceableManager.AssetMeshRendererCount;
            if (meshCount <= 0) return false;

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
                int before = totalInstances;
                for (int b = 0; b < batches.Length; ++b)
                {
                    var batch = batches[b];
                    int idx = batch.MeshRendererIndex.AsInt;
                    if ((uint)idx >= (uint)meshCount)
                        return false;
                    _counts[idx] += batch.InstanceCount;
                    totalInstances += batch.InstanceCount;
                }
                var gpu = zone.ZoneGpuState;
                if (gpu != null && gpu.MostRecentTotalInstanceCount > 0)
                    _visibleZones.Add(gpu);
                else if (totalInstances != before)
                    return false;
            }

            if (totalInstances > 0)
            {
                EnsureTransformCapacity(totalInstances);
                EnsureIndirectLayoutRecorded(meshCount);
            }

            LastZoneCount = _visibleZones.Count;
            LastInstanceCount = totalInstances;
            Vector3Int shift = Vector3Int.RoundToInt((GridOrigin - prevOrigin) / VoxelSize);
            _reprojectShiftInts[0] = shift.x;
            _reprojectShiftInts[1] = shift.y;
            _reprojectShiftInts[2] = shift.z;
            _voxelCs.SetInts(IdReprojectShift, _reprojectShiftInts);
            preserveSurfaceCache &= Math.Abs(shift.x) < VoxelX && Math.Abs(shift.y) < VoxelY &&
                Math.Abs(shift.z) < VoxelZ && shift != Vector3Int.zero;
            if (preserveSurfaceCache)
            {
                ReprojectSurfaceBuffers();
                // Scratch contains the old albedo after reprojection. Clear it before feedback.
                ClearVoxelBuffers(clearSurfaceCache: false);
            }
            else
            {
                ClearVoxelBuffers(clearSurfaceCache: true);
            }

            if (totalInstances == 0)
            {
                _voxelCs.SetInt(IdPruneEmptyCache, preserveSurfaceCache ? 1 : 0);
                _voxelCs.Dispatch(_kCoarse, CoarseX / 4, CoarseY / 4, CoarseZ / 4);
                HasValidVoxels = true;
                return true;
            }

            Graphics.CopyBuffer(_argsTemplate, _argsBuffer);
            board.ShaderStateManager.GetGpuStateInternals(out var shaderStateBuffer);

            _voxelCs.SetBuffer(_kCull, IdMasterTransforms, _transforms);
            _voxelCs.SetBuffer(_kCull, IdDrawArgs, _argsBuffer);
            _voxelCs.SetBuffer(_kCull, IdOffsets, _offsetBuffer);
            _voxelCs.SetBuffer(_kCull, IdShaderState, shaderStateBuffer);
            _voxelCs.SetInt(IdMaxMeshCount, meshCount);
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
                GL.Viewport(new Rect(0f, 0f, Screen.width, Screen.height));
            }

            // 3. Build 4x4x4 coarse empty-space-skipping grid (48x16x48) & prune shifted non-solid cells
            _voxelCs.SetInt(IdPruneEmptyCache, preserveSurfaceCache ? 1 : 0);
            _voxelCs.Dispatch(_kCoarse, CoarseX / 4, CoarseY / 4, CoarseZ / 4);

            HasValidVoxels = true;
            return true;
        }

        public void UpdateFeedbackUniforms(int screenW, int screenH)
        {
            if (_material == null)
                return;

            _feedbackJitter = (_feedbackJitter + 1) & 15;
            byte bayer = Bayer4x4[_feedbackJitter];
            float jx = (bayer & 3) - 1.5f;
            float jy = ((bayer >> 2) & 3) - 1.5f;
            _material.SetVector(IdFeedbackParams, new Vector4(
                jx / Math.Max(1, screenW),
                jy / Math.Max(1, screenH),
                screenW,
                screenH));
        }

        public void RecordGBufferFeedbackPass(CommandBuffer cmd, int screenW, int screenH)
        {
            if (_material == null || _voxelScratch == null)
                return;

            const int stride = 4;
            int fbW = Math.Max(1, (screenW + stride - 1) / stride);
            int fbH = Math.Max(1, (screenH + stride - 1) / stride);

            cmd.GetTemporaryRT(IdFeedbackDummy, fbW, fbH, 0, FilterMode.Point, RenderTextureFormat.R8, RenderTextureReadWrite.Linear);
            cmd.SetRenderTarget(IdFeedbackDummy);
            cmd.ClearRandomWriteTargets();
            cmd.SetRandomWriteTarget(1, _voxelScratch, false);
            cmd.SetRandomWriteTarget(2, _surfaceLight, false);
            cmd.DrawProcedural(Matrix4x4.identity, _material, PassFeedback, MeshTopology.Triangles, 6, 1);
            cmd.ClearRandomWriteTargets();
            cmd.ReleaseTemporaryRT(IdFeedbackDummy);
        }

        private void EnsureCatalogCapacity(int meshCount)
        {
            if (meshCount + 1 <= _offsets.Length && meshCount <= _counts.Length)
                return;

            int cap = ((meshCount + 1 + 63) / 64) * 64;
            _counts = new int[cap];
            _lastRecordedCounts = new int[cap];
            _offsets = new int[cap];
            var newCatalog = new CatalogEntry[cap];
            if (_catalog.Length > 0)
                Array.Copy(_catalog, newCatalog, Math.Min(_catalog.Length, cap));
            _catalog = newCatalog;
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
            _cmdLayoutDirty = true;
        }

        private void EnsureTransformCapacity(int required)
        {
            if (_transforms != null && required <= _transforms.count)
                return;
            int cap = ((required + 1023) / 1024) * 1024;
            _transforms?.Release();
            _transforms = new ComputeBuffer(cap, 64, ComputeBufferType.Structured);
            _cmdLayoutDirty = true;
        }

        private bool LayoutMatches(int meshCount, bool isLinear)
        {
            if (_cmdLayoutDirty || meshCount != _lastRecordedMeshCount || isLinear != _lastRecordedLinear)
                return false;

            for (int i = 0; i < meshCount; ++i)
            {
                int c = _counts[i];
                if (c != _lastRecordedCounts[i])
                    return false;
                if (c > 0)
                {
                    ref CatalogEntry entry = ref _catalog[i];
                    if (!entry.Cached || (entry.Drawable && entry.Mesh == null))
                        return false;
                }
            }
            return true;
        }

        private ref CatalogEntry ResolveCatalogEntry(int index, bool isLinear)
        {
            ref CatalogEntry entry = ref _catalog[index];
            if (entry.Cached && (!entry.Drawable || entry.Mesh != null))
                return ref entry;

            entry = default;
            var renderer = PlaceableManager.GetAssetMeshRendererByGlobalIndex(index);
            if (renderer == null) return ref entry;
            if (renderer.CastShadows == ShadowCastingMode.Off)
            {
                entry.Cached = true;
                return ref entry;
            }

            var mesh = renderer.OccluderMesh != null ? renderer.OccluderMesh : renderer.Mesh;
            if (mesh == null || mesh.subMeshCount <= 0)
                return ref entry;

            entry.Cached = true;
            int submesh = renderer.SubMeshIndex;
            if ((uint)submesh >= (uint)mesh.subMeshCount)
            {
                if (mesh.subMeshCount != 1)
                    return ref entry;
                submesh = 0;
            }

            entry.Mesh = mesh;
            entry.Submesh = submesh;
            entry.Albedo = ExtractFallbackAlbedo(renderer.Material, isLinear);
            entry.Drawable = true;
            return ref entry;
        }

        private void EnsureIndirectLayoutRecorded(int meshCount)
        {
            bool isLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (LayoutMatches(meshCount, isLinear))
                return;

            _cmdVoxelize.Clear();
            _cmdVoxelize.SetRenderTarget(_dummyTarget);
            _cmdVoxelize.ClearRandomWriteTargets();
            _cmdVoxelize.SetRandomWriteTarget(1, _voxelBits, false);
            _cmdVoxelize.SetRandomWriteTarget(2, _voxelAlbedo, false);
            _cmdVoxelize.SetRandomWriteTarget(3, _surfacePlanes, false);

            int offset = 0;
            int argStride = GraphicsBuffer.IndirectDrawIndexedArgs.size;

            for (int i = 0; i < meshCount; ++i)
            {
                _offsets[i] = offset;
                int count = _counts[i];
                if (count == 0)
                {
                    _initialArgs[i] = default;
                    continue;
                }

                ref CatalogEntry entry = ref ResolveCatalogEntry(i, isLinear);
                if (!entry.Drawable)
                {
                    if (!entry.Cached) _retryCatalog = true;
                    _initialArgs[i] = default;
                    continue;
                }

                offset += count;
                _initialArgs[i] = new IndirectInstancingArgs(entry.Mesh, entry.Submesh);
            }
            _offsets[meshCount] = offset;

            _argsTemplate.SetData(_initialArgs, 0, 0, meshCount);
            _offsetBuffer.SetData(_offsets, 0, 0, meshCount + 1);
            _material.SetBuffer(IdMasterTransforms, _transforms);

            _cmdVoxelize.SetViewport(new Rect(0f, 0f, RasterW, RasterH_Y));
            RecordAxisPass(meshCount, PassVoxelXY, argStride);
            RecordAxisPass(meshCount, PassVoxelZY, argStride);

            _cmdVoxelize.SetViewport(new Rect(0f, 0f, RasterW, RasterH_Z));
            RecordAxisPass(meshCount, PassVoxelXZ, argStride);

            _cmdVoxelize.ClearRandomWriteTargets();

            Array.Copy(_counts, _lastRecordedCounts, meshCount);
            _lastRecordedMeshCount = meshCount;
            _lastRecordedLinear = isLinear;
            _cmdLayoutDirty = false;
        }

        private void RecordAxisPass(int meshCount, int shaderPass, int argStride)
        {
            for (int i = 0; i < meshCount; ++i)
            {
                if (_counts[i] == 0)
                    continue;

                ref CatalogEntry entry = ref _catalog[i];
                if (!entry.Drawable || entry.Mesh == null)
                    continue;

                _mpb.Clear();
                _mpb.SetInt(IdMeshOffset, _offsets[i]);
                _mpb.SetVector(IdMeshAlbedo, entry.Albedo);

                _cmdVoxelize.DrawMeshInstancedIndirect(entry.Mesh, entry.Submesh, _material, shaderPass, _argsBuffer, i * argStride, _mpb);
            }
        }

        private static Vector4 ExtractFallbackAlbedo(Material mat, bool isLinear)
        {
            if (mat != null)
            {
                Color c = Color.white;
                bool hasColor = false;
                if (mat.HasProperty(IdBaseColorProp)) { c = mat.GetColor(IdBaseColorProp); hasColor = true; }
                else if (mat.HasProperty(IdColorProp)) { c = mat.GetColor(IdColorProp); hasColor = true; }

                if (hasColor && (c.r < 0.92f || c.g < 0.92f || c.b < 0.92f))
                {
                    Color lin = isLinear ? c.linear : c;
                    return new Vector4(Mathf.Clamp(lin.r, 0.04f, 0.80f), Mathf.Clamp(lin.g, 0.04f, 0.80f), Mathf.Clamp(lin.b, 0.04f, 0.80f), 1f);
                }
            }
            return FallbackStoneAlbedo;
        }

        public void Dispose()
        {
            if (_lastBoard != null) _lastBoard.OnZoneHasPresented -= ZoneChanged;
            _cmdVoxelize.Release();
            _previousBits?.Release();

            _voxelBits?.Release();
            _coarseGrid?.Release();
            _voxelAlbedo?.Release();
            _surfacePlanes?.Release();
            _voxelScratch?.Release();
            _surfaceLight?.Release();
            _offsetBuffer?.Release();
            _transforms?.Release();
            _argsTemplate?.Dispose();
            _argsBuffer?.Dispose();

            _voxelBits = null;
            _coarseGrid = null;
            _voxelAlbedo = null;
            _surfacePlanes = null;
            _voxelScratch = null;
            _surfaceLight = null;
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

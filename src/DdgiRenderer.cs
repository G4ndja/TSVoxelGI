using System;
using System.IO;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TSVoxelGIprototipe
{
    /// <summary>
    /// Core Voxel-DDGI renderer for TaleSpire (DX11 SM5.0).
    /// - Enlarged volume: 192x64x192 voxels (96x32x96m), dynamic probe grid up to 64x22x64 (16..40m GI Radius; 21..26m vertical height).
    /// - Priority dirty-probe queue: toroidal scrolls trace newly exposed edge probes first (with up to 2x burst budget on fast pans).
    /// - Pre-trace probe relocation escapes solid wall voxels on Frame 0 while preserving settle-lock stability.
    /// - Power-sorted 8x2x8 spatial light clustering supports up to 512 board lights.
    /// - Photo Mode & FreeFly camera support via live camera-forward focus fallback.
    /// </summary>
    internal sealed class DdgiRenderer : IDisposable
    {
        private const string BundleResource = "TSVoxelGIprototipe.Shader";
        private const int MaxProbeXZ = 64;
        private const int MaxProbeY = 22;
        private const int MaxProbeCount = MaxProbeXZ * MaxProbeY * MaxProbeXZ;
        private const int MaxBatchProbes = 1024;
        private const int MaxRaysPerProbe = 64;
        private const int PassComposite = 3;
        private const int PassCapturePreAo = 5;
        private const int PassPreDirect = 6;
        private static readonly int IdSurfaceLight = Shader.PropertyToID("_TSVGI_SurfaceLight");
        private static readonly int IdPreDirect = Shader.PropertyToID("_TSVGI_PreDirect");
        private static readonly int IdPreDirectSource = Shader.PropertyToID("_TSVGI_PreDirectSource");
        private readonly CommandBuffer _beforeLighting = new CommandBuffer { name = "TSVoxelGI Reflections Baseline" };

        // Constant horizontal 3.7mm offset keeps axis-aligned walls off integer floor() voxel seams,
        // while +8cm vertical bias keeps Y=0.0, 0.5, 1.0 floors & sculpted cobblestones cleanly inside
        // a single floor voxel layer ([-0.42, +0.08]) while scroll deltas remain exact 2.0m (4-voxel) steps.
        private const float VoxelGridSeamBiasXZ = 0.0037f;
        private const float VoxelGridSeamBiasY = 0.08f;

        // R3 plastic-constant low-discrepancy sequence for jitter-free SO(3) ray rotations
        private const double R3_A1 = 0.8191725133961644;
        private const double R3_A2 = 0.6710436067037893;
        private const double R3_A3 = 0.5497004779019703;

        private static readonly int IdVoxelBits = Shader.PropertyToID("_TSVGI_VoxelBits");
        private static readonly int IdCoarseGrid = Shader.PropertyToID("_TSVGI_CoarseGrid");
        private static readonly int IdVoxelAlbedo = Shader.PropertyToID("_TSVGI_VoxelAlbedo");
        private static readonly int IdLights = Shader.PropertyToID("_TSVGI_Lights");
        private static readonly int IdLightClusterCounts = Shader.PropertyToID("_TSVGI_LightClusterCounts");
        private static readonly int IdLightClusterIndices = Shader.PropertyToID("_TSVGI_LightClusterIndices");
        private static readonly int IdActiveProbeIndices = Shader.PropertyToID("_TSVGI_ActiveProbeIndices");

        private static readonly int IdProbeStatesRW = Shader.PropertyToID("_TSVGI_ProbeStatesRW");
        private static readonly int IdProbeStatesRO = Shader.PropertyToID("_TSVGI_ProbeStatesRO");
        private static readonly int IdProbeStates = Shader.PropertyToID("_TSVGI_ProbeStates");

        private static readonly int IdRayResultsRW = Shader.PropertyToID("_TSVGI_RayResultsRW");
        private static readonly int IdRayResultsRO = Shader.PropertyToID("_TSVGI_RayResultsRO");

        private static readonly int IdIrradianceAtlasRW = Shader.PropertyToID("_TSVGI_IrradianceAtlasRW");
        private static readonly int IdIrradianceAtlasRO = Shader.PropertyToID("_TSVGI_IrradianceAtlasRO");
        private static readonly int IdIrradianceAtlas = Shader.PropertyToID("_TSVGI_IrradianceAtlas");

        private static readonly int IdDistanceAtlasRW = Shader.PropertyToID("_TSVGI_DistanceAtlasRW");
        private static readonly int IdDistanceAtlasRO = Shader.PropertyToID("_TSVGI_DistanceAtlasRO");
        private static readonly int IdDistanceAtlas = Shader.PropertyToID("_TSVGI_DistanceAtlas");

        private static readonly int IdGridOriginSize = Shader.PropertyToID("_TSVGI_GridOriginSize");
        private static readonly int IdProbeOrigin = Shader.PropertyToID("_TSVGI_ProbeOrigin");
        private static readonly int IdProbeSpacing = Shader.PropertyToID("_TSVGI_ProbeSpacing");
        private static readonly int IdProbeGridDim = Shader.PropertyToID("_TSVGI_ProbeGridDim");
        private static readonly int IdAtlasLayout = Shader.PropertyToID("_TSVGI_AtlasLayout");
        private static readonly int IdAtlasInvSize = Shader.PropertyToID("_TSVGI_AtlasInvSize");
        private static readonly int IdScrollOffset = Shader.PropertyToID("_TSVGI_ScrollOffset");
        private static readonly int IdClearScrollMin = Shader.PropertyToID("_TSVGI_ClearScrollMin");
        private static readonly int IdClearScrollMax = Shader.PropertyToID("_TSVGI_ClearScrollMax");

        private static readonly int IdSunDirIntensity = Shader.PropertyToID("_TSVGI_SunDirIntensity");
        private static readonly int IdSunColor = Shader.PropertyToID("_TSVGI_SunColor");
        private static readonly int IdSkyColor = Shader.PropertyToID("_TSVGI_SkyColor");
        private static readonly int IdEquatorColor = Shader.PropertyToID("_TSVGI_EquatorColor");
        private static readonly int IdGroundColor = Shader.PropertyToID("_TSVGI_GroundColor");

        private static readonly int IdRayRotRow0 = Shader.PropertyToID("_TSVGI_RayRotRow0");
        private static readonly int IdRayRotRow1 = Shader.PropertyToID("_TSVGI_RayRotRow1");
        private static readonly int IdRayRotRow2 = Shader.PropertyToID("_TSVGI_RayRotRow2");
        private static readonly int IdBatchParams = Shader.PropertyToID("_TSVGI_BatchParams");
        private static readonly int IdBlendParams = Shader.PropertyToID("_TSVGI_BlendParams");

        private static readonly int IdSceneCopy = Shader.PropertyToID("_TSVGI_SceneCopy");
        private static readonly int IdGBufferAmbientCopy = Shader.PropertyToID("_TSVGI_GBufferAmbientCopy");
        private static readonly int IdInvViewProj = Shader.PropertyToID("_TSVGI_InvViewProj");
        private static readonly int IdVanillaSky = Shader.PropertyToID("_TSVGI_VanillaSky");
        private static readonly int IdVanillaEquator = Shader.PropertyToID("_TSVGI_VanillaEquator");
        private static readonly int IdVanillaGround = Shader.PropertyToID("_TSVGI_VanillaGround");
        private static readonly int IdCompositeParams = Shader.PropertyToID("_TSVGI_CompositeParams");
        private static readonly int IdDebugParams = Shader.PropertyToID("_TSVGI_DebugParams");

        private readonly ManualLogSource _log;
        private readonly FrameDiagnosticsDumper _diagnostics;
        private readonly CommandBuffer _preLightCmd = new CommandBuffer { name = "TSVoxelGI GBuffer Ambient Capture" };
        private readonly CommandBuffer _compositeCmd = new CommandBuffer { name = "TSVoxelGI Deferred Composite" };
        private SceneLightCollector _lights;

        // Zero-GC pre-allocated integer uniform buffers for ComputeShader.SetInts
        private readonly int[] _gridDimInts = new int[4];
        private readonly int[] _atlasLayoutInts = new int[4];
        private readonly int[] _scrollInts = new int[4];
        private readonly int[] _clearMinInts = new int[4];
        private readonly int[] _clearMaxInts = new int[4];
        private readonly int[] _batchInts = new int[4];

        // Pre-allocated priority queue with one entry per physical slot (sized for max 64x22x64 grid)
        private readonly uint[] _priorityQueue = new uint[MaxProbeCount];
        private readonly bool[] _inPriorityQueue = new bool[MaxProbeCount];
        // Matches ActiveProbe in TSVoxelGIDDGI.compute. Index is a physical (toroidal) slot.
        private struct ActiveProbe
        {
            public uint Index;
            public float Retention;
        }
        private readonly ActiveProbe[] _activeProbeBatch = new ActiveProbe[MaxBatchProbes];
        private readonly double[] _lastTraceTime = new double[MaxProbeCount];
        private readonly uint[] _batchStamp = new uint[MaxProbeCount];
        private uint _stampEpoch;
        private int _coreCursor;
        private int _warmupRemaining;
        private readonly int[] _priorityYOrder = new int[MaxProbeY];
        private int _pqHead;
        private int _pqTail;
        private int _pqCount;

        // Active dynamic probe grid & atlas dimensions
        private int _probeX = 32;
        private int _probeY = 14;
        private int _probeZ = 32;
        private int _probeCount = 32 * 14 * 32;
        private int _probesPerRow = 128;
        private int _probeRows = 112;
        private int _irrAtlasW = 128 * 8;
        private int _irrAtlasH = 112 * 8;
        private int _distAtlasW = 128 * 16;
        private int _distAtlasH = 112 * 16;
        private RenderTextureFormat _distAtlasFormat = RenderTextureFormat.ARGBHalf;

        private AssetBundle _bundle;
        private Material _material;
        private ComputeShader _ddgiCs;
        private int _kClearProbes = -1;
        private int _kRelocate = -1;
        private int _kRayTrace = -1;
        private int _kBlendIrr = -1;
        private int _kBlendDist = -1;

        private Voxelizer _voxelizer;
        private RenderTexture _irrAtlas;
        private RenderTexture _distAtlas;
        private RenderTexture _gbufferAmbientRt;
        private RenderTexture _preDirectRt;
        private int _preDirectFailedWidth, _preDirectFailedHeight;
        private ComputeBuffer _probeStates;
        private ComputeBuffer _rayResults;
        private ComputeBuffer _activeProbeIndicesBuffer;

        private Camera _attachedCam;
        private GiState _activeState;
        private Guid _lastBoardId;
        private BoardPresentation _lastPresentation;
        private Vector3Int _probeGridCell;
        private Vector3Int _scrollOffset;
        private Vector3 _probeOrigin;
        private Vector3 _lastFocus;
        private float _activeSpacing = 2.0f;
        private int _activeRadius = 32;
        private bool _gridInitialized;
        private bool _needsFullProbeReset = true;
        private bool _gpuBindingsDirty = true;
        private bool _cmdDirty = true;
        private int _cmdLastW = -1;
        private int _cmdLastH = -1;
        private RenderTextureFormat _cmdLastFmt;
        private bool _cmdLastFeedback;
        private bool _lastFeedback = true;
        private bool _lastRelocation = true;
        private bool _cmdLastHdr;
        private int _batchCursor;
        private long _rotSequenceIndex;
        private bool _ready;
        private bool _disposed;

        public bool IsReady => _ready;

        private float _fallbackSpacing;
        private int _fallbackRadius;
        private int _ambientFailedWidth, _ambientFailedHeight;

        public DdgiRenderer(ManualLogSource log, GiState state)
        {
            _log = log;
            _diagnostics = new FrameDiagnosticsDumper(log);
            _activeSpacing = Mathf.Clamp(state.ProbeSpacing, 1f, 2f);
            _activeRadius = GiState.SnapRadius(state.GiRadius, _activeSpacing);
            _lastFeedback = state.GBufferAlbedoFeedback;
            _lastRelocation = state.ProbeRelocation;
            TryInitializeGpu();
            if (_ready)
            {
                Camera.onPreRender += OnCameraPreRender;
                Camera.onPostRender += OnCameraPostRender;
            }
            else Dispose();
        }

        private void TryInitializeGpu()
        {
            try
            {
                if (!SystemInfo.supportsComputeShaders)
                    throw new NotSupportedException("GPU does not support Compute Shaders.");

                using var stream = typeof(DdgiRenderer).Assembly.GetManifestResourceStream(BundleResource);
                if (stream == null)
                    throw new InvalidDataException($"Embedded shader bundle '{BundleResource}' not found.");

                var bytes = new byte[checked((int)stream.Length)];
                for (int off = 0; off < bytes.Length;)
                {
                    int read = stream.Read(bytes, off, bytes.Length - off);
                    if (read == 0) throw new EndOfStreamException();
                    off += read;
                }

                _bundle = AssetBundle.LoadFromMemory(bytes);
                if (_bundle == null)
                    throw new InvalidDataException("AssetBundle.LoadFromMemory returned null.");

                var shader = _bundle.LoadAsset<Shader>("Assets/TSVoxelGI.shader");
                var voxelCs = _bundle.LoadAsset<ComputeShader>("Assets/TSVoxelGIVoxel.compute");
                var ddgiCs = _bundle.LoadAsset<ComputeShader>("Assets/TSVoxelGIDDGI.compute");

                if (shader == null || !shader.isSupported || shader.passCount < 8)
                    throw new InvalidDataException("TSVoxelGI.shader is missing or unsupported on this GPU.");
                if (voxelCs == null || ddgiCs == null)
                    throw new InvalidDataException("Compute shaders missing in bundle.");

                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _ddgiCs = Object.Instantiate(ddgiCs);
                _kClearProbes = _ddgiCs.FindKernel("CSClearProbes");
                _kRelocate = _ddgiCs.FindKernel("CSRelocateActiveProbes");
                _kRayTrace = _ddgiCs.FindKernel("CSRayTraceProbes");
                _kBlendIrr = _ddgiCs.FindKernel("CSBlendIrradianceAndRelocate");
                _kBlendDist = _ddgiCs.FindKernel("CSBlendDistance");

                _lights = new SceneLightCollector(_log);
                _voxelizer = new Voxelizer(voxelCs, _material, _log);
                _distAtlasFormat = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf) &&
                    SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.RGHalf)
                    ? RenderTextureFormat.RGHalf
                    : RenderTextureFormat.ARGBHalf;

                _rayResults = new ComputeBuffer(MaxBatchProbes * MaxRaysPerProbe, 16, ComputeBufferType.Structured);
                _activeProbeIndicesBuffer = new ComputeBuffer(MaxBatchProbes, sizeof(uint) + sizeof(float), ComputeBufferType.Structured);

                SelectGrid(_activeSpacing, ref _activeRadius);

                _cmdDirty = true;
                _ready = true;
                _log?.LogInfo($"Voxel-DDGI GPU pipeline initialized (grid {_probeX}x{_probeY}x{_probeZ} = {_probeCount} probes, Irr {_irrAtlasW}x{_irrAtlasH}, Dist {_distAtlasW}x{_distAtlasH}, 96m voxels).");
            }
            catch (Exception ex)
            {
                _ready = false;
                _log?.LogError($"Failed to initialize Voxel-DDGI GPU pipeline: {ex}");
            }
        }

        private static RenderTexture CreateAtlas(string name, int w, int h, RenderTextureFormat fmt)
        {
            if (w > SystemInfo.maxTextureSize || h > SystemInfo.maxTextureSize ||
                !SystemInfo.SupportsRenderTextureFormat(fmt) || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(fmt))
                throw new NotSupportedException($"Cannot allocate {name} {w}x{h} {fmt}");
            var rt = new RenderTexture(w, h, 0, fmt, RenderTextureReadWrite.Linear)
            {
                name = name,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                if (!rt.Create() || !rt.IsCreated()) throw new InvalidOperationException($"Failed to allocate {name}");
                return rt;
            }
            catch
            {
                ReleaseAtlas(rt);
                throw;
            }
        }

        private static void ComputeGridLayout(float spacing, int requestedRadius, out int px, out int py, out int pz, out int ppr, out int prows)
        {
            int effRadius = GiState.SnapRadius(requestedRadius, spacing);
            int xz = Mathf.Clamp((Mathf.RoundToInt((effRadius * 2f) / spacing) + 1) & ~1, 16, MaxProbeXZ);
            int y = Mathf.Clamp(Mathf.RoundToInt(22f / spacing) + 1, 14, MaxProbeY);
            int count = xz * y * xz;

            int maxTex = Mathf.Max(2048, SystemInfo.maxTextureSize);
            ppr = count <= 16384 ? 128 : 256;
            prows = (count + ppr - 1) / ppr;
            while (prows * 16 > maxTex && ppr * 16 < maxTex)
            {
                ppr *= 2;
                prows = (count + ppr - 1) / ppr;
            }

            px = xz;
            py = y;
            pz = xz;
        }

        private void BuildPriorityYOrder(int probeY)
        {
            int floorLayer = Mathf.Clamp(Mathf.RoundToInt((probeY - 1) * 0.30f), 0, probeY - 1);
            int count = 0;
            _priorityYOrder[count++] = floorLayer;
            for (int step = 1; count < probeY; ++step)
            {
                int up = floorLayer + step;
                if (up < probeY) _priorityYOrder[count++] = up;
                int down = floorLayer - step;
                if (down >= 0) _priorityYOrder[count++] = down;
            }
        }

        private static void ReleaseAtlas(RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Object.Destroy(rt);
        }

        private bool SelectGrid(float spacing, ref int radius)
        {
            // Only retry a rejected size when the requested layout changes.
            if (_fallbackSpacing == spacing && _fallbackRadius == radius) radius = 16;
            else _fallbackRadius = 0;
            ComputeGridLayout(spacing, radius, out int px, out int py, out int pz, out int ppr, out int prows);
            if (_irrAtlas != null && _distAtlas != null && _probeStates != null &&
                px == _probeX && py == _probeY && pz == _probeZ &&
                ppr == _probesPerRow && prows == _probeRows)
                return false;

            RenderTexture irr = null, dist = null;
            ComputeBuffer states = null;
            try
            {
                irr = CreateAtlas("TSVoxelGI_IrradianceAtlas", ppr * 8, prows * 8, RenderTextureFormat.ARGBHalf);
                dist = CreateAtlas("TSVoxelGI_DistanceAtlas", ppr * 16, prows * 16, _distAtlasFormat);
                states = new ComputeBuffer(px * py * pz, 16, ComputeBufferType.Structured);
            }
            catch (Exception ex)
            {
                ReleaseAtlas(irr);
                ReleaseAtlas(dist);
                states?.Release();
                if (radius <= 16) throw;
                _fallbackRadius = radius;
                _fallbackSpacing = spacing;
                _log?.LogWarning($"GI radius {radius} m unavailable. Trying 16 m. {ex.Message}");
                return SelectGrid(spacing, ref radius);
            }

            ReleaseAtlas(_irrAtlas);
            ReleaseAtlas(_distAtlas);
            _probeStates?.Release();
            _irrAtlas = irr;
            _distAtlas = dist;
            _probeStates = states;
            _cmdDirty = true;
            _probeX = px;
            _probeY = py;
            _probeZ = pz;
            _probeCount = px * py * pz;
            _probesPerRow = ppr;
            _probeRows = prows;
            _irrAtlasW = ppr * 8;
            _irrAtlasH = prows * 8;
            _distAtlasW = ppr * 16;
            _distAtlasH = prows * 16;

            BuildPriorityYOrder(_probeY);

            _batchCursor = 0;
            _coreCursor = 0;
            ClearPriorityQueue();

            _gridInitialized = false;
            _needsFullProbeReset = true;
            _gpuBindingsDirty = true;
            EnsureStaticGpuBindings();
            return true;
        }

        private void EnsureStaticGpuBindings()
        {
            if (!_gpuBindingsDirty || _ddgiCs == null || _material == null || _voxelizer == null)
                return;

            // 1. Clear kernel
            _ddgiCs.SetBuffer(_kClearProbes, IdCoarseGrid, _voxelizer.CoarseGrid);
            _ddgiCs.SetBuffer(_kClearProbes, IdProbeStatesRW, _probeStates);
            _ddgiCs.SetTexture(_kClearProbes, IdIrradianceAtlasRW, _irrAtlas);
            _ddgiCs.SetTexture(_kClearProbes, IdDistanceAtlasRW, _distAtlas);

            // 2. Pre-trace relocation kernel
            _ddgiCs.SetBuffer(_kRelocate, IdActiveProbeIndices, _activeProbeIndicesBuffer);
            _ddgiCs.SetBuffer(_kRelocate, IdVoxelBits, _voxelizer.VoxelBits);
            _ddgiCs.SetBuffer(_kRelocate, IdProbeStatesRW, _probeStates);

            // 3. Ray-trace kernel
            _ddgiCs.SetBuffer(_kRayTrace, IdActiveProbeIndices, _activeProbeIndicesBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdVoxelBits, _voxelizer.VoxelBits);
            _ddgiCs.SetBuffer(_kRayTrace, IdCoarseGrid, _voxelizer.CoarseGrid);
            _ddgiCs.SetBuffer(_kRayTrace, IdVoxelAlbedo, _voxelizer.VoxelAlbedo);
            _ddgiCs.SetBuffer(_kRayTrace, IdSurfaceLight, _voxelizer.SurfaceLight);
            _ddgiCs.SetBuffer(_kRayTrace, IdLights, _lights.LightBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdLightClusterCounts, _lights.ClusterCountsBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdLightClusterIndices, _lights.ClusterIndicesBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdProbeStatesRO, _probeStates);
            _ddgiCs.SetBuffer(_kRayTrace, IdRayResultsRW, _rayResults);
            _ddgiCs.SetTexture(_kRayTrace, IdIrradianceAtlasRO, _irrAtlas);
            _ddgiCs.SetTexture(_kRayTrace, IdDistanceAtlasRO, _distAtlas);

            // 4. Irradiance blend + settle kernel
            _ddgiCs.SetBuffer(_kBlendIrr, IdActiveProbeIndices, _activeProbeIndicesBuffer);
            _ddgiCs.SetBuffer(_kBlendIrr, IdVoxelBits, _voxelizer.VoxelBits);
            _ddgiCs.SetBuffer(_kBlendIrr, IdRayResultsRO, _rayResults);
            _ddgiCs.SetBuffer(_kBlendIrr, IdProbeStatesRW, _probeStates);
            _ddgiCs.SetTexture(_kBlendIrr, IdIrradianceAtlasRW, _irrAtlas);

            // 5. Chebyshev distance blend kernel
            _ddgiCs.SetBuffer(_kBlendDist, IdActiveProbeIndices, _activeProbeIndicesBuffer);
            _ddgiCs.SetBuffer(_kBlendDist, IdRayResultsRO, _rayResults);
            _ddgiCs.SetBuffer(_kBlendDist, IdProbeStatesRO, _probeStates);
            _ddgiCs.SetTexture(_kBlendDist, IdDistanceAtlasRW, _distAtlas);

            // 6. Composite & Feedback material static bindings
            _material.SetTexture(IdIrradianceAtlas, _irrAtlas);
            _material.SetTexture(IdDistanceAtlas, _distAtlas);
            _material.SetBuffer(IdProbeStates, _probeStates);
            _material.SetBuffer(IdVoxelBits, _voxelizer.VoxelBits);
            _material.SetBuffer(IdVoxelAlbedo, _voxelizer.VoxelAlbedo);

            _gpuBindingsDirty = false;
        }

        public void ForceRebuild()
        {
            _diagnostics?.OnGridResetOrDisposed(_activeState);
            _voxelizer?.ForceRevoxelize();
            _lights?.NotifySceneChanged();
            _needsFullProbeReset = true;
            ClearPriorityQueue();
        }

        public bool RequestDiagnosticsDump(bool useCursor, Vector2 cursorScreenPos, GiState state)
        {
            if (_disposed || !_ready || _diagnostics == null || _voxelizer == null || !_voxelizer.HasValidVoxels)
                return false;

            if (_diagnostics.RequestDump(useCursor, cursorScreenPos, state))
            {
                _cmdDirty = true;
                return true;
            }
            return false;
        }

        public void UpdateFrame(GiState state, Camera boardCam, BoardPresentation boardPres, Guid boardId)
        {
            _activeState = state;
            state.DdgiReady = _ready;

            float spacing = Mathf.Clamp(state.ProbeSpacing, 1.0f, 2.0f);
            int radius = GiState.SnapRadius(state.GiRadius, spacing);
            bool gridResized = SelectGrid(spacing, ref radius);
            state.ActiveProbeCount = _probeCount;
            state.ActiveRadius = radius;

            bool boardChanged = boardId != _lastBoardId || !ReferenceEquals(boardPres, _lastPresentation);
            bool spacingChanged = Mathf.Abs(spacing - _activeSpacing) > 0.01f || radius != _activeRadius || gridResized;
            if (boardChanged || spacingChanged)
            {
                _lastBoardId = boardId;
                _lastPresentation = boardPres;
                _activeSpacing = spacing;
                _activeRadius = radius;
                _gridInitialized = false;
                _needsFullProbeReset = true;
                ClearPriorityQueue();
                if (boardChanged)
                {
                    _lights.NotifySceneChanged();
                }
            }

            if (state.GBufferAlbedoFeedback != _lastFeedback || state.ProbeRelocation != _lastRelocation)
            {
                _lastFeedback = state.GBufferAlbedoFeedback;
                _lastRelocation = state.ProbeRelocation;
                ForceRebuild();
            }

            _lastFocus = GetBoardFocusPoint(boardCam, spacing);
            UpdateProbeAndVoxelOrigins(_lastFocus, boardPres, spacing);

            if (_voxelizer.ConsumeSceneDirtyFlag())
                _lights.NotifySceneChanged();

            state.VoxelizerReady = _voxelizer.HasValidVoxels;
            state.VoxelizedZoneCount = _voxelizer.LastZoneCount;
            state.VoxelizedInstanceCount = _voxelizer.LastInstanceCount;
            state.StatusKind = _voxelizer.HasValidVoxels ? GiStatusKind.Active : GiStatusKind.Voxelizing;
            state.StatusNote = _voxelizer.HasValidVoxels ? "Active" : "Voxelizing...";

            AttachCamera(boardCam);
        }

        public static bool IsBoardReady(out Camera boardCam, out BoardPresentation boardPres, out Guid boardId)
        {
            boardCam = null;
            boardPres = null;
            boardId = Guid.Empty;

            if (!BoardSessionManager.HasInstance ||
                !BoardSessionManager.InBoard ||
                BoardSessionManager.BoardPresentation == null ||
                !BoardSessionManager.CurrentBoardInfo.IsValid ||
                !CameraController.HasInstance)
                return false;

            boardCam = CameraController.GetCamera();
            if (boardCam == null || !boardCam.isActiveAndEnabled)
                return false;

            boardPres = BoardSessionManager.BoardPresentation;
            boardId = (Guid)BoardSessionManager.CurrentBoardInfo.Id.Value;
            return true;
        }

        private static Vector3 GetBoardFocusPoint(Camera boardCam, float spacing)
        {
            Vector3 camPos = boardCam.transform.position;
            Vector3 camForward = boardCam.transform.forward;
            float freeFlyLookAhead = Mathf.Clamp(spacing * 6.5f, 6.5f, 16f);
            // FreeFlyCameraMode (Photo Mode!) does NOT override CameraModeBase.ControllerPosition (returns Vector3.zero!).
            // Center the DDGI volume ahead of the lens (scaled to spacing so 1.0m close-ups stay centered) whenever in Photo Mode / FreeFly.
            try
            {
                bool isFreeFly = PhotoModeBoardTool.IsEnabled || CameraController.GetCurrentMode() is FreeFlyCameraMode;
                if (isFreeFly)
                    return camPos + camForward * freeFlyLookAhead;

                Vector3 pivot = CameraController.ControllerPosition;
                if (float.IsFinite(pivot.x) && float.IsFinite(pivot.y) && float.IsFinite(pivot.z))
                {
                    bool looksZeroInvalid = pivot.sqrMagnitude < 1e-4f && camPos.sqrMagnitude > 225f;
                    if (!looksZeroInvalid && (pivot - camPos).sqrMagnitude < 75f * 75f)
                        return pivot;
                }
            }
            catch
            {
                // Fallback below
            }
            return camPos + camForward * freeFlyLookAhead;
        }

        private void UpdateProbeAndVoxelOrigins(Vector3 focus, BoardPresentation boardPres, float spacing)
        {
            float half = 0.5f * spacing;
            Vector3 probeExtent = new Vector3((_probeX - 1) * spacing, (_probeY - 1) * spacing, (_probeZ - 1) * spacing);
            // Half-cell (+0.5 * spacing) lattice places probes in open room centers instead of Y=0 floors / integer walls.
            // Anchor ~30% below focus.y and ~70% above focus.y so tall castle walls & multi-story tavern roofs never clip.
            Vector3Int desiredCell = new Vector3Int(
                Mathf.FloorToInt((focus.x - probeExtent.x * 0.5f - half) / spacing),
                Mathf.FloorToInt((focus.y - probeExtent.y * 0.30f - half) / spacing),
                Mathf.FloorToInt((focus.z - probeExtent.z * 0.5f - half) / spacing));

            if (!_gridInitialized)
            {
                _probeGridCell = desiredCell;
                _scrollOffset = Vector3Int.zero;
                _probeOrigin = new Vector3(
                    desiredCell.x * spacing + half,
                    desiredCell.y * spacing + half,
                    desiredCell.z * spacing + half);
                _gridInitialized = true;
                _needsFullProbeReset = true;
                ClearPriorityQueue();
            }
            else
            {
                Vector3Int delta = desiredCell - _probeGridCell;
                if (delta.x != 0 || delta.y != 0 || delta.z != 0)
                {
                    _probeGridCell = desiredCell;
                    _probeOrigin = new Vector3(
                        desiredCell.x * spacing + half,
                        desiredCell.y * spacing + half,
                        desiredCell.z * spacing + half);
                    _scrollOffset = new Vector3Int(
                        Mod(_scrollOffset.x + delta.x, _probeX),
                        Mod(_scrollOffset.y + delta.y, _probeY),
                        Mod(_scrollOffset.z + delta.z, _probeZ));

                    Vector3Int pMin = new Vector3Int(
                        Math.Max(0, -delta.x),
                        Math.Max(0, -delta.y),
                        Math.Max(0, -delta.z));
                    Vector3Int pMax = new Vector3Int(
                        Math.Min(_probeX, _probeX - delta.x),
                        Math.Min(_probeY, _probeY - delta.y),
                        Math.Min(_probeZ, _probeZ - delta.z));

                    if (pMin.x >= pMax.x || pMin.y >= pMax.y || pMin.z >= pMax.z)
                    {
                        _needsFullProbeReset = true;
                        ClearPriorityQueue();
                    }
                    else if (!_needsFullProbeReset)
                    {
                        if (_irrAtlas == null || !_irrAtlas.IsCreated() || _distAtlas == null || !_distAtlas.IsCreated())
                        {
                            _needsFullProbeReset = true;
                            ClearPriorityQueue();
                        }
                        else
                        {
                            EnsureStaticGpuBindings();
                            DispatchClearProbes(pMin, pMax, fullReset: false);
                            EnqueueNewlyExposedSlices(pMin, pMax);
                        }
                    }
                }
            }

            Vector3 probeCenter = _probeOrigin + probeExtent * 0.5f;
            Vector3 desiredVoxOrigin = SnapToVoxel(probeCenter - Voxelizer.VolumeSize * 0.5f);

            bool marginLow = !_voxelizer.HasValidVoxels;
            if (!marginLow)
            {
                Vector3 curMin = _voxelizer.GridOrigin;
                Vector3 curMax = curMin + Voxelizer.VolumeSize;
                Vector3 pMinW = _probeOrigin;
                Vector3 pMaxW = _probeOrigin + probeExtent;
                // Adapt margin smoothly to probe spacing (9.25m slack at 2.5m, 1.5m slack at 3.0m)
                float minMarginXZ = Mathf.Clamp((Voxelizer.VolumeSize.x - probeExtent.x) * 0.25f, 0.5f, 4.0f);
                float minMarginY = Mathf.Clamp((Voxelizer.VolumeSize.y - probeExtent.y) * 0.25f, 0.5f, 2.0f);
                if (pMinW.x < curMin.x + minMarginXZ || pMaxW.x > curMax.x - minMarginXZ ||
                    pMinW.y < curMin.y + minMarginY || pMaxW.y > curMax.y - minMarginY ||
                    pMinW.z < curMin.z + minMarginXZ || pMaxW.z > curMax.z - minMarginXZ)
                {
                    marginLow = true;
                }
            }

            Vector3 targetVoxOrigin = marginLow ? desiredVoxOrigin : _voxelizer.GridOrigin;
            if (!_voxelizer.Update(boardPres, targetVoxOrigin, Time.unscaledTime) ||
                !_voxelizer.CheckOccupancyChanges || _needsFullProbeReset) return;
            if (!_irrAtlas.IsCreated() || !_distAtlas.IsCreated())
            {
                _needsFullProbeReset = true;
                return;
            }
            EnsureStaticGpuBindings();
            // Compare real geometry on the GPU. A board revision alone (e.g. moving
            // a mini) shouldn't reset the entire lighting volume.
            DispatchClearProbes(default, default, fullReset: false, editsOnly: true);
            if (_voxelizer.UpdatedBounds is Bounds changed)
                PrioritizeZone(changed);
        }

        private void PrioritizeZone(Bounds changed)
        {
            changed.Expand(4f);
            Vector3Int lo = Vector3Int.Max(Vector3Int.zero,
                Vector3Int.FloorToInt((changed.min - _probeOrigin) / _activeSpacing));
            Vector3Int hi = Vector3Int.Min(new Vector3Int(_probeX, _probeY, _probeZ),
                Vector3Int.CeilToInt((changed.max - _probeOrigin) / _activeSpacing));
            for (int y = lo.y; y < hi.y; y++)
            for (int z = lo.z; z < hi.z; z++)
            {
                int row = (Mod(y + _scrollOffset.y, _probeY) * _probeZ + Mod(z + _scrollOffset.z, _probeZ)) * _probeX;
                for (int x = lo.x; x < hi.x; x++)
                    EnqueuePriorityProbe((uint)(row + Mod(x + _scrollOffset.x, _probeX)));
            }
        }

        private void ClearPriorityQueue()
        {
            _pqHead = 0;
            _warmupRemaining = 0;
            _pqTail = 0;
            _pqCount = 0;
            Array.Clear(_inPriorityQueue, 0, _probeCount);
        }

        private void EnqueuePriorityProbe(uint probeIdx)
        {
            if (probeIdx >= (uint)_probeCount || _inPriorityQueue[probeIdx])
                return;
            if (_pqCount >= _probeCount)
                return;

            _inPriorityQueue[probeIdx] = true;
            _priorityQueue[_pqTail] = probeIdx;
            _pqTail = (_pqTail + 1) % _probeCount;
            _pqCount++;
        }

        private void EnqueueNewlyExposedSlices(Vector3Int preserveMin, Vector3Int preserveMax)
        {
            // Iterate outward from floorLayer first so visible board floors converge immediately on Frame 0!
            int planeSize = _probeX * _probeZ;
            for (int yi = 0; yi < _probeY; ++yi)
            {
                int y = _priorityYOrder[yi];
                bool yOutside = y < preserveMin.y || y >= preserveMax.y;
                int sy = Mod(y + _scrollOffset.y, _probeY);
                int syOff = sy * planeSize;

                for (int z = 0; z < _probeZ; ++z)
                {
                    bool yzOutside = yOutside || z < preserveMin.z || z >= preserveMax.z;
                    int sz = Mod(z + _scrollOffset.z, _probeZ);
                    int syzOff = syOff + sz * _probeX;

                    if (yzOutside)
                    {
                        for (int x = 0; x < _probeX; ++x)
                        {
                            int sx = Mod(x + _scrollOffset.x, _probeX);
                            EnqueuePriorityProbe((uint)(syzOff + sx));
                        }
                    }
                    else
                    {
                        for (int x = 0; x < preserveMin.x; ++x)
                        {
                            int sx = Mod(x + _scrollOffset.x, _probeX);
                            EnqueuePriorityProbe((uint)(syzOff + sx));
                        }
                        for (int x = preserveMax.x; x < _probeX; ++x)
                        {
                            int sx = Mod(x + _scrollOffset.x, _probeX);
                            EnqueuePriorityProbe((uint)(syzOff + sx));
                        }
                    }
                }
            }
        }

        private void SeedFullResetPriorityOrder()
        {
            // Enqueue camera-focus core (inner <=16x16 XZ around floorLayer) FIRST so board entry,
            // spacing/radius switch, and Re-Voxelize light the visible screen immediately on Frame 0-1.
            int coreHalfX = Mathf.Min(8, _probeX / 4);
            int coreHalfZ = Mathf.Min(8, _probeZ / 4);
            int coreMinX = (_probeX / 2) - coreHalfX;
            int coreMaxX = (_probeX / 2) + coreHalfX;
            int coreMinZ = (_probeZ / 2) - coreHalfZ;
            int coreMaxZ = (_probeZ / 2) + coreHalfZ;
            int planeSize = _probeX * _probeZ;

            for (int pass = 0; pass < 2; ++pass)
            {
                bool innerCore = (pass == 0);
                for (int yi = 0; yi < _probeY; ++yi)
                {
                    if (innerCore && yi >= 5)
                        break;

                    int y = _priorityYOrder[yi];
                    int sy = Mod(y + _scrollOffset.y, _probeY);
                    int syOff = sy * planeSize;

                    int zStart = innerCore ? coreMinZ : 0;
                    int zEnd = innerCore ? coreMaxZ : _probeZ;
                    int xStart = innerCore ? coreMinX : 0;
                    int xEnd = innerCore ? coreMaxX : _probeX;

                    for (int z = zStart; z < zEnd; ++z)
                    {
                        int sz = Mod(z + _scrollOffset.z, _probeZ);
                        int syzOff = syOff + sz * _probeX;
                        for (int x = xStart; x < xEnd; ++x)
                        {
                            int sx = Mod(x + _scrollOffset.x, _probeX);
                            EnqueuePriorityProbe((uint)(syzOff + sx));
                        }
                    }
                }
            }
        }

        private int FillActiveProbeBatch(int batchCount, float stability)
        {
            int filled = 0;

            _stampEpoch++;
            if (_stampEpoch == 0u)
            {
                Array.Clear(_batchStamp, 0, MaxProbeCount);
                _stampEpoch = 1u;
            }

            // A full warm-up already visits every slot. Later, reserve a quarter of
            // each burst for established lighting even while continuously panning.
            int regular = _warmupRemaining > 0 ? 0 : Math.Max(batchCount / 4, batchCount - _pqCount);

            // On dense grids (>4096 probes, e.g. 1.0m spacing), split regular budget 65% Near-Focus Core
            // (16x8x16 <= 2048 probes -> ~8-frame visible cycle) / 35% Full-Grid Sweep at zero extra ray cost.
            if (regular > 0 && _probeCount > 4096)
            {
                int coreTarget = (regular * 65) / 100;
                int fx = Mathf.Clamp(Mathf.RoundToInt((_lastFocus.x - _probeOrigin.x) / _activeSpacing), 0, _probeX - 1);
                int fy = Mathf.Clamp(Mathf.RoundToInt((_lastFocus.y - _probeOrigin.y) / _activeSpacing), 0, _probeY - 1);
                int fz = Mathf.Clamp(Mathf.RoundToInt((_lastFocus.z - _probeOrigin.z) / _activeSpacing), 0, _probeZ - 1);

                int minX = Math.Max(0, fx - 8);
                int maxX = Math.Min(_probeX, minX + 16);
                minX = Math.Max(0, maxX - 16);

                int minY = Math.Max(0, fy - 3);
                int maxY = Math.Min(_probeY, minY + 8);
                minY = Math.Max(0, maxY - 8);

                int minZ = Math.Max(0, fz - 8);
                int maxZ = Math.Min(_probeZ, minZ + 16);
                minZ = Math.Max(0, maxZ - 16);

                int coreX = maxX - minX;
                int coreY = maxY - minY;
                int coreZ = maxZ - minZ;
                int coreCount = coreX * coreY * coreZ;

                if (coreCount > 0)
                {
                    if (_coreCursor >= coreCount)
                        _coreCursor %= coreCount;
                    int corePlane = coreX * coreZ;
                    int probePlane = _probeX * _probeZ;
                    int maxCoreScan = Math.Min(coreCount, coreTarget * 3);

                    for (int i = 0; i < maxCoreScan && filled < coreTarget; ++i)
                    {
                        int c = _coreCursor;
                        _coreCursor++;
                        if (_coreCursor >= coreCount)
                            _coreCursor = 0;

                        int cy = c / corePlane;
                        int rem = c - cy * corePlane;
                        int cz = rem / coreX;
                        int cx = rem - cz * coreX;

                        int sx = Mod(minX + cx + _scrollOffset.x, _probeX);
                        int sy = Mod(minY + cy + _scrollOffset.y, _probeY);
                        int sz = Mod(minZ + cz + _scrollOffset.z, _probeZ);
                        uint idx = (uint)(sy * probePlane + sz * _probeX + sx);

                        if (_inPriorityQueue[idx] || _batchStamp[idx] == _stampEpoch)
                            continue;
                        _batchStamp[idx] = _stampEpoch;
                        _activeProbeBatch[filled++].Index = idx;
                    }
                }
            }

            // Never wrap more than once. Pending slots are handled exclusively by
            // the queue below, and _batchStamp prevents any duplicate dispatch within a batch.
            int maxScan = Math.Min(_probeCount, batchCount * 3);
            for (int i = 0; i < maxScan && filled < regular; i++)
            {
                uint idx = (uint)_batchCursor;
                _batchCursor = (_batchCursor + 1) % _probeCount;
                if (_inPriorityQueue[idx] || _batchStamp[idx] == _stampEpoch)
                    continue;
                _batchStamp[idx] = _stampEpoch;
                _activeProbeBatch[filled++].Index = idx;
            }
            while (filled < batchCount && _pqCount > 0)
            {
                uint idx = _priorityQueue[_pqHead];
                _pqHead = (_pqHead + 1) % _probeCount;
                _pqCount--;
                if (_warmupRemaining > 0) _warmupRemaining--;
                _inPriorityQueue[idx] = false;
                if (_batchStamp[idx] == _stampEpoch)
                    continue;
                _batchStamp[idx] = _stampEpoch;
                _activeProbeBatch[filled++].Index = idx;
            }

            double now = Time.unscaledTimeAsDouble;
            float tau = GiMath.HistoryTimeConstant(stability);
            bool notifyDiag = _diagnostics != null && _diagnostics.IsRecordingTrace;
            for (int i = 0; i < filled; ++i)
            {
                uint idx = _activeProbeBatch[i].Index;
                double last = _lastTraceTime[idx];
                _lastTraceTime[idx] = now;
                float ret = GiMath.Retention(last, now, tau);
                _activeProbeBatch[i].Retention = ret;
                if (notifyDiag)
                    _diagnostics.NotifyBatchTraced(idx, ret);
            }
            if (filled > 0)
                _activeProbeIndicesBuffer.SetData(_activeProbeBatch, 0, 0, filled);
            return filled;
        }

        private static Vector3 SnapToVoxel(Vector3 v)
        {
            const float step = Voxelizer.VoxelSize * 4f; // 2.0m = exact 4-voxel delta
            return new Vector3(
                Mathf.Round(v.x / step) * step + VoxelGridSeamBiasXZ,
                Mathf.Round(v.y / step) * step + VoxelGridSeamBiasY,
                Mathf.Round(v.z / step) * step + VoxelGridSeamBiasXZ);
        }

        private static int Mod(int x, int m)
        {
            int r = x % m;
            return r < 0 ? r + m : r;
        }

        private void OnCameraPreRender(Camera cam)
        {
            if (_disposed || !_ready || cam == null || cam != _attachedCam || _activeState == null || !_activeState.Enabled)
                return;

            if (!_irrAtlas.IsCreated() || !_distAtlas.IsCreated())
            {
                _needsFullProbeReset = true;
                _gpuBindingsDirty = true;
                _cmdDirty = true;
                _voxelizer?.ForceRevoxelize();
                _preLightCmd.Clear();
                _beforeLighting.Clear();
                _compositeCmd.Clear();
                if ((!_irrAtlas.IsCreated() && !_irrAtlas.Create()) ||
                    (!_distAtlas.IsCreated() && !_distAtlas.Create()))
                {
                    _log?.LogError("Failed to restore GI atlases. Disabling renderer.");
                    _ready = false;
                    DetachCamera();
                }
                return;
            }

            EnsureStaticGpuBindings();
            _lights.CaptureLiveEnvironment();

            if (_voxelizer == null || !_voxelizer.HasValidVoxels)
            {
                _preLightCmd.Clear();
                _beforeLighting.Clear();
                _compositeCmd.Clear();
                _cmdDirty = true;
                return;
            }

            _lights.CollectLocalLights(_voxelizer.GridOrigin, Voxelizer.VolumeSize, _lastFocus);

            _activeState.NativeLightCount = _lights.NativeLightCount;
            _activeState.SceneLightCount = _lights.SceneLightCount;
            _activeState.DynamicLightCount = _lights.DynamicLightCount;
            _activeState.TotalActiveLights = _lights.ActiveLightCount;

            if (_activeState.GBufferAlbedoFeedback)
                _voxelizer.ResolveFeedback(Time.unscaledTime);

            if (_needsFullProbeReset)
            {
                _diagnostics?.OnGridResetOrDisposed(_activeState);
                DispatchClearProbes(Vector3Int.zero, Vector3Int.zero, fullReset: true);
                ClearPriorityQueue();
                SeedFullResetPriorityOrder();
                _warmupRemaining = _pqCount;
                Array.Clear(_lastTraceTime, 0, _probeCount);
                _needsFullProbeReset = false;
                _batchCursor = 0;
                _coreCursor = 0;
            }

            DispatchDdgiStep(_activeState);
            UpdateCompositeUniformsAndCommandBuffer(cam, _activeState);
        }

        private void OnCameraPostRender(Camera cam)
        {
            if (_disposed || !_ready || cam == null || cam != _attachedCam || _activeState == null || !_activeState.Enabled)
                return;
            if (_diagnostics == null || (!_diagnostics.IsArmedFrame0 && !_diagnostics.IsRecordingTrace))
                return;
            if (_voxelizer == null || !_voxelizer.HasValidVoxels || _irrAtlas == null || _distAtlas == null || _probeStates == null)
                return;

            var ctx = new FrameDiagnosticsDumper.SnapshotContext
            {
                Camera = cam,
                GiState = _activeState,
                Voxelizer = _voxelizer,
                Lights = _lights,
                IrrAtlas = _irrAtlas,
                DistAtlas = _distAtlas,
                ProbeStates = _probeStates,
                LastFocus = _lastFocus,
                ProbeOrigin = _probeOrigin,
                ProbeDim = new Vector3Int(_probeX, _probeY, _probeZ),
                ScrollOffset = _scrollOffset,
                ProbesPerRow = _probesPerRow,
                ProbeRows = _probeRows,
                Spacing = _activeSpacing,
                HasExactAmbient = _cmdLastHdr,
                HasLightBaseline = _preDirectRt != null && _preDirectRt.IsCreated()
            };

            if (_diagnostics.OnCameraPostRender(in ctx))
                _cmdDirty = true;
        }

        private void SetComputeGridUniforms()
        {
            _gridDimInts[0] = _probeX;
            _gridDimInts[1] = _probeY;
            _gridDimInts[2] = _probeZ;
            _gridDimInts[3] = _probeCount;

            _atlasLayoutInts[0] = _probesPerRow;
            _atlasLayoutInts[1] = _probeRows;
            _atlasLayoutInts[2] = 0;
            _atlasLayoutInts[3] = 0;

            _ddgiCs.SetInts(IdProbeGridDim, _gridDimInts);
            _ddgiCs.SetInts(IdAtlasLayout, _atlasLayoutInts);
            _ddgiCs.SetVector(IdAtlasInvSize, new Vector4(1f / _irrAtlasW, 1f / _irrAtlasH, 1f / _distAtlasW, 1f / _distAtlasH));
        }

        private void DispatchClearProbes(Vector3Int preserveMin, Vector3Int preserveMax, bool fullReset, bool editsOnly = false)
        {
            float maxProbeDist = Mathf.Sqrt(3f) * _activeSpacing * 1.5f;

            _scrollInts[0] = _scrollOffset.x;
            _scrollInts[1] = _scrollOffset.y;
            _scrollInts[2] = _scrollOffset.z;
            _scrollInts[3] = 0;

            _clearMinInts[0] = preserveMin.x;
            _clearMinInts[1] = preserveMin.y;
            _clearMinInts[2] = preserveMin.z;
            _clearMinInts[3] = fullReset ? -1 : editsOnly ? 1 : 0;
            if (editsOnly)
            {
                Vector3 o = _voxelizer.GridOrigin;
                _ddgiCs.SetVector(IdGridOriginSize, new Vector4(o.x, o.y, o.z, Voxelizer.VoxelSize));
                _ddgiCs.SetVector(IdProbeOrigin, _probeOrigin);
            }

            _clearMaxInts[0] = preserveMax.x;
            _clearMaxInts[1] = preserveMax.y;
            _clearMaxInts[2] = preserveMax.z;
            _clearMaxInts[3] = 0;

            SetComputeGridUniforms();
            _ddgiCs.SetVector(IdProbeSpacing, new Vector4(_activeSpacing, _activeSpacing, _activeSpacing, maxProbeDist));
            _ddgiCs.SetInts(IdScrollOffset, _scrollInts);
            _ddgiCs.SetInts(IdClearScrollMin, _clearMinInts);
            _ddgiCs.SetInts(IdClearScrollMax, _clearMaxInts);
            _ddgiCs.SetVector(IdEquatorColor, new Vector4(_lights.AmbientEquatorLinear.r, _lights.AmbientEquatorLinear.g, _lights.AmbientEquatorLinear.b, 1f));

            int groups = (_probeCount + 63) / 64;
            _ddgiCs.Dispatch(_kClearProbes, groups, 1, 1);
        }

        private void DispatchDdgiStep(GiState state)
        {
            int baseBudget = Mathf.Clamp(state.ProbesPerFrame, 64, MaxBatchProbes);
            // Allow up to 2x scroll burst (capped at MaxBatchProbes = 1024) ONLY while draining large 1.0m priority slices
            int targetBudget = _pqCount > baseBudget ? Mathf.Min(baseBudget * 2, MaxBatchProbes) : baseBudget;
            int raysPerProbe = Mathf.Clamp(state.RaysPerProbe, 16, MaxRaysPerProbe);

            int batchCount = FillActiveProbeBatch(targetBudget, state.Hysteresis);
            if (batchCount <= 0)
                return;

            float maxProbeDist = Mathf.Sqrt(3f) * _activeSpacing * 1.5f;
            Quaternion rot = NextQuasiRandomRotation();
            Matrix4x4 rotMat = Matrix4x4.Rotate(rot);

            _scrollInts[0] = _scrollOffset.x;
            _scrollInts[1] = _scrollOffset.y;
            _scrollInts[2] = _scrollOffset.z;
            _scrollInts[3] = 0;

            _batchInts[0] = 0;
            _batchInts[1] = batchCount;
            _batchInts[2] = raysPerProbe;
            _batchInts[3] = _lights.ActiveLightCount;

            SetComputeGridUniforms();
            _ddgiCs.SetVector(IdGridOriginSize, new Vector4(_voxelizer.GridOrigin.x, _voxelizer.GridOrigin.y, _voxelizer.GridOrigin.z, Voxelizer.VoxelSize));
            _ddgiCs.SetVector(IdProbeOrigin, new Vector4(_probeOrigin.x, _probeOrigin.y, _probeOrigin.z, 0f));
            _ddgiCs.SetVector(IdProbeSpacing, new Vector4(_activeSpacing, _activeSpacing, _activeSpacing, maxProbeDist));
            _ddgiCs.SetInts(IdScrollOffset, _scrollInts);

            _ddgiCs.SetVector(IdSunDirIntensity, new Vector4(
                _lights.SunDirectionToSun.x, _lights.SunDirectionToSun.y, _lights.SunDirectionToSun.z,
                _lights.SunActive ? state.SunBounce : 0f));
            _ddgiCs.SetVector(IdSunColor, new Vector4(
                _lights.SunLinearColor.r, _lights.SunLinearColor.g, _lights.SunLinearColor.b,
                _lights.SunActive ? 1f : 0f));
            _ddgiCs.SetVector(IdSkyColor, new Vector4(_lights.AmbientSkyLinear.r, _lights.AmbientSkyLinear.g, _lights.AmbientSkyLinear.b, state.SkyWeight));
            _ddgiCs.SetVector(IdEquatorColor, new Vector4(_lights.AmbientEquatorLinear.r, _lights.AmbientEquatorLinear.g, _lights.AmbientEquatorLinear.b, state.TorchBounce));
            _ddgiCs.SetVector(IdGroundColor, new Vector4(_lights.AmbientGroundLinear.r, _lights.AmbientGroundLinear.g, _lights.AmbientGroundLinear.b, state.MultiBounce));

            _ddgiCs.SetVector(IdRayRotRow0, rotMat.GetRow(0));
            _ddgiCs.SetVector(IdRayRotRow1, rotMat.GetRow(1));
            _ddgiCs.SetVector(IdRayRotRow2, rotMat.GetRow(2));
            _ddgiCs.SetInts(IdBatchParams, _batchInts);
            _ddgiCs.SetVector(IdBlendParams, new Vector4(
                state.GBufferAlbedoFeedback && _preDirectRt != null && _preDirectRt.IsCreated() ? 1f : 0f,
                state.NormalBias,
                state.ViewBias,
                state.ProbeRelocation ? 1f : 0f));

            // Kernel A: Pre-trace escape from solid voxels (Frame-0 valid position, preserves settle-lock)
            _ddgiCs.Dispatch(_kRelocate, (batchCount + 63) / 64, 1, 1);

            // Kernel B: Ray Trace Active Batch (Priority + Round-Robin, 8x2x8 Clustered Lights)
            _ddgiCs.Dispatch(_kRayTrace, batchCount, 1, 1);

            // Kernel C: Blend Irradiance (6x6 + 1px Border) + Sub-voxel Settle Clearance
            _ddgiCs.Dispatch(_kBlendIrr, batchCount, 1, 1);

            // Kernel D: Blend Chebyshev Distance Moments (14x14 + 1px Border)
            _ddgiCs.Dispatch(_kBlendDist, batchCount, 1, 1);
        }

        private void UpdateCompositeUniformsAndCommandBuffer(Camera cam, GiState state)
        {
            int w = Math.Max(1, cam.scaledPixelWidth);
            int h = Math.Max(1, cam.scaledPixelHeight);
            RenderTextureFormat fmt = cam.allowHDR
                ? (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                    ? RenderTextureFormat.ARGBHalf
                    : RenderTextureFormat.DefaultHDR)
                : RenderTextureFormat.Default;

            bool hdrAmbient = cam.allowHDR;
            bool ambientRtChanged = false;
            if (hdrAmbient)
            {
                ambientRtChanged = EnsureGBufferAmbientRt(w, h, fmt);
            }
            else if (_gbufferAmbientRt != null)
            {
                ReleaseGBufferAmbientRt();
                ambientRtChanged = true;
            }

            Matrix4x4 invViewProj = cam.cameraToWorldMatrix * GL.GetGPUProjectionMatrix(cam.projectionMatrix, false).inverse;

            _material.SetMatrix(IdInvViewProj, invViewProj);
            _material.SetVector(IdGridOriginSize, new Vector4(_voxelizer.GridOrigin.x, _voxelizer.GridOrigin.y, _voxelizer.GridOrigin.z, Voxelizer.VoxelSize));
            _material.SetVector(IdProbeOrigin, new Vector4(_probeOrigin.x, _probeOrigin.y, _probeOrigin.z, 0f));
            _material.SetVector(IdProbeSpacing, new Vector4(_activeSpacing, _activeSpacing, _activeSpacing, Mathf.Sqrt(3f) * _activeSpacing * 1.5f));
            _material.SetVector(IdProbeGridDim, new Vector4(_probeX, _probeY, _probeZ, _probeCount));
            _material.SetVector(IdAtlasLayout, new Vector4(_probesPerRow, _probeRows, 0f, 0f));
            _material.SetVector(IdAtlasInvSize, new Vector4(1f / _irrAtlasW, 1f / _irrAtlasH, 1f / _distAtlasW, 1f / _distAtlasH));
            _material.SetVector(IdScrollOffset, new Vector4(_scrollOffset.x, _scrollOffset.y, _scrollOffset.z, 0f));

            float ambIntensity = Mathf.Max(1f, RenderSettings.ambientIntensity);
            _material.SetVector(IdVanillaSky, new Vector4(_lights.AmbientSkyLinear.r, _lights.AmbientSkyLinear.g, _lights.AmbientSkyLinear.b, ambIntensity));
            _material.SetVector(IdVanillaEquator, new Vector4(_lights.AmbientEquatorLinear.r, _lights.AmbientEquatorLinear.g, _lights.AmbientEquatorLinear.b, 1f));
            _material.SetVector(IdVanillaGround, new Vector4(_lights.AmbientGroundLinear.r, _lights.AmbientGroundLinear.g, _lights.AmbientGroundLinear.b, 1f));

            _material.SetVector(IdCompositeParams, new Vector4(
                state.GiIntensity,
                state.AmbientReplace,
                state.NormalBias,
                state.ViewBias));

            DebugViewMode effectiveView = state.HoldBefore ? DebugViewMode.Before : state.DebugView;
            bool hasExactAmbient = hdrAmbient && _gbufferAmbientRt != null;
            bool feedback = state.GBufferAlbedoFeedback;
            bool capture = EnsureLightBaseline(w, h, feedback && hasExactAmbient);
            _material.SetVector(IdDebugParams, new Vector4((int)effectiveView, hasExactAmbient ? 1f : 0f,
                capture ? 1f : 0f, 0f));

            if (feedback)
                _voxelizer.UpdateFeedbackUniforms(w, h);

            bool diagPending = _diagnostics != null && _diagnostics.IsPendingFrame0;
            if (!_cmdDirty && !ambientRtChanged && !diagPending &&
                w == _cmdLastW && h == _cmdLastH && fmt == _cmdLastFmt &&
                feedback == _cmdLastFeedback && hasExactAmbient == _cmdLastHdr)
                return;

            if (hasExactAmbient)
                _material.SetTexture(IdGBufferAmbientCopy, _gbufferAmbientRt);

            _preLightCmd.Clear();
            _beforeLighting.Clear();
            if (hasExactAmbient)
            {
                _preLightCmd.Blit(BuiltinRenderTextureType.CameraTarget, _gbufferAmbientRt);
                _preLightCmd.SetRenderTarget(_gbufferAmbientRt);
                _preLightCmd.DrawProcedural(Matrix4x4.identity, _material, PassCapturePreAo, MeshTopology.Triangles, 6, 1);
                _preLightCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }

            if (capture)
            {
                // Baseline already contains reflection probes and emission. Read a
                // single jittered pixel per 4x4 block, with no full-size copy.
                _beforeLighting.SetGlobalTexture(IdPreDirectSource, BuiltinRenderTextureType.CameraTarget);
                _beforeLighting.SetRenderTarget(_preDirectRt);
                _beforeLighting.DrawProcedural(Matrix4x4.identity, _material, PassPreDirect, MeshTopology.Triangles, 6, 1);
                _beforeLighting.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }
            _compositeCmd.Clear();
            _compositeCmd.GetTemporaryRT(IdSceneCopy, w, h, 0, FilterMode.Point, fmt);
            _compositeCmd.Blit(BuiltinRenderTextureType.CameraTarget, IdSceneCopy);

            if (feedback)
                _voxelizer.RecordGBufferFeedbackPass(_compositeCmd, w, h);

            _compositeCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            _compositeCmd.DrawProcedural(Matrix4x4.identity, _material, PassComposite, MeshTopology.Triangles, 6, 1);
            if (diagPending)
                _diagnostics.RecordFrame0IntoCommandBuffer(_compositeCmd, _material, w, h, hasExactAmbient, capture);
            _compositeCmd.ReleaseTemporaryRT(IdSceneCopy);

            _cmdLastW = w;
            _cmdLastH = h;
            _cmdLastFmt = fmt;
            _cmdLastFeedback = feedback;
            _cmdLastHdr = hasExactAmbient;
            _cmdDirty = false;
        }

        // Must survive the boundary between BeforeLighting and AfterFinalPass.
        // A temporary target owned by the first command buffer may be released.
        private bool EnsureLightBaseline(int screenW, int screenH, bool enable)
        {
            int w = (screenW + 3) / 4, h = (screenH + 3) / 4;
            if (_preDirectRt != null)
            {
                if (enable && _preDirectRt.width == w && _preDirectRt.height == h && _preDirectRt.IsCreated())
                    return true;
                ReleaseLightBaseline();
            }
            if (!enable || (_preDirectFailedWidth == w && _preDirectFailedHeight == h)) return false;
            _preDirectFailedWidth = _preDirectFailedHeight = 0;
            try
            {
                _preDirectRt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                {
                    name = "TSVoxelGI_PreDirect",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!_preDirectRt.Create() || !_preDirectRt.IsCreated())
                    throw new InvalidOperationException("Cannot allocate pre-light capture");
                _material.SetTexture(IdPreDirect, _preDirectRt);
                _cmdDirty = true;
                return true;
            }
            catch (Exception ex)
            {
                ReleaseLightBaseline();
                _preDirectFailedWidth = w;
                _preDirectFailedHeight = h;
                _log?.LogWarning($"Screen Cache will update albedo only. {ex.Message}");
                return false;
            }
        }

        private void ReleaseLightBaseline()
        {
            if (_preDirectRt == null) return;
            if (_material != null) _material.SetTexture(IdPreDirect, null);
            ReleaseAtlas(_preDirectRt);
            _preDirectRt = null;
            _cmdDirty = true;
        }

        private bool EnsureGBufferAmbientRt(int w, int h, RenderTextureFormat fmt)
        {
            if (_ambientFailedWidth == w && _ambientFailedHeight == h) return false;
            _ambientFailedWidth = _ambientFailedHeight = 0;
            if (_gbufferAmbientRt != null &&
                _gbufferAmbientRt.width == w &&
                _gbufferAmbientRt.height == h &&
                _gbufferAmbientRt.format == fmt)
            {
                if (_gbufferAmbientRt.IsCreated()) return false;
            }

            ReleaseGBufferAmbientRt();
            _gbufferAmbientRt = new RenderTexture(w, h, 0, fmt, RenderTextureReadWrite.Linear)
            {
                name = "TSVoxelGI_GBufferAmbientCopy",
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                if (!_gbufferAmbientRt.Create() || !_gbufferAmbientRt.IsCreated())
                    throw new InvalidOperationException("Ambient capture unavailable");
                _material.SetTexture(IdGBufferAmbientCopy, _gbufferAmbientRt);
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"Using estimated ambient for {w}x{h}. {ex.Message}");
                ReleaseGBufferAmbientRt();
                _ambientFailedWidth = w;
                _ambientFailedHeight = h;
            }
            return true;
        }

        private void ReleaseGBufferAmbientRt()
        {
            ReleaseLightBaseline();
            if (_gbufferAmbientRt != null)
            {
                if (_material != null)
                    _material.SetTexture(IdGBufferAmbientCopy, null);
                _gbufferAmbientRt.Release();
                Object.Destroy(_gbufferAmbientRt);
                _gbufferAmbientRt = null;
            }
        }

        private Quaternion NextQuasiRandomRotation()
        {
            _rotSequenceIndex++;
            double n = _rotSequenceIndex;
            double u1 = (0.5 + n * R3_A1) % 1.0;
            double u2 = ((0.5 + n * R3_A2) % 1.0) * (2.0 * Math.PI);
            double u3 = ((0.5 + n * R3_A3) % 1.0) * (2.0 * Math.PI);
            float sq1 = (float)Math.Sqrt(1.0 - u1);
            float sq2 = (float)Math.Sqrt(u1);
            return new Quaternion(
                sq1 * (float)Math.Sin(u2),
                sq1 * (float)Math.Cos(u2),
                sq2 * (float)Math.Sin(u3),
                sq2 * (float)Math.Cos(u3));
        }

        private void AttachCamera(Camera cam)
        {
            if (_attachedCam == cam) return;
            DetachCamera();
            _attachedCam = cam;
            if (_attachedCam != null)
            {
                _cmdDirty = true;
                _attachedCam.depthTextureMode |= DepthTextureMode.Depth;
                _attachedCam.AddCommandBuffer(CameraEvent.BeforeReflections, _preLightCmd);
                _attachedCam.AddCommandBuffer(CameraEvent.BeforeLighting, _beforeLighting);
                _attachedCam.AddCommandBuffer(CameraEvent.AfterFinalPass, _compositeCmd);
            }
        }

        public void DetachCamera()
        {
            if (ReferenceEquals(_attachedCam, null) && _gbufferAmbientRt == null) return;
            if (_attachedCam != null)
            {
                try { _attachedCam.RemoveCommandBuffer(CameraEvent.BeforeReflections, _preLightCmd); }
                catch { /* camera destroyed during scene unload */ }
                try { _attachedCam.RemoveCommandBuffer(CameraEvent.BeforeLighting, _beforeLighting); }
                catch { /* camera destroyed during scene unload */ }
                try { _attachedCam.RemoveCommandBuffer(CameraEvent.AfterFinalPass, _compositeCmd); }
                catch { /* camera destroyed during scene unload */ }
            }
            _attachedCam = null;
            _preLightCmd.Clear();
            _beforeLighting.Clear();
            _compositeCmd.Clear();
            ReleaseGBufferAmbientRt();
            _cmdDirty = true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _ready = false;

            Camera.onPreRender -= OnCameraPreRender;
            Camera.onPostRender -= OnCameraPostRender;
            _diagnostics?.OnGridResetOrDisposed(_activeState);
            _diagnostics?.Dispose();
            DetachCamera();
            _preLightCmd.Release();
            _beforeLighting.Release();
            _compositeCmd.Release();
            ReleaseGBufferAmbientRt();

            _voxelizer?.Dispose();
            _voxelizer = null;
            _lights?.Dispose();

            _probeStates?.Release();
            _rayResults?.Release();
            _activeProbeIndicesBuffer?.Release();
            _probeStates = null;
            _rayResults = null;
            _activeProbeIndicesBuffer = null;

            if (_irrAtlas != null) { _irrAtlas.Release(); Object.Destroy(_irrAtlas); _irrAtlas = null; }
            if (_distAtlas != null) { _distAtlas.Release(); Object.Destroy(_distAtlas); _distAtlas = null; }
            if (_material != null) { Object.Destroy(_material); _material = null; }
            if (_ddgiCs != null) { Object.Destroy(_ddgiCs); _ddgiCs = null; }
            if (_bundle != null) { _bundle.Unload(true); _bundle = null; }
        }
    }
}

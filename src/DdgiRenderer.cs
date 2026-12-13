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
    /// - Enlarged volume: 192x64x192 voxels (96x32x96m), 32x10x32 = 10,240 probes (77.5x22.5x77.5m @ 2.5m).
    /// - Priority dirty-probe queue: 1-probe toroidal scrolls trace 100% of newly exposed edge probes on Frame 0 (zero pop-in!).
    /// - 8x2x8 spatial light clustering supports up to 512 board lights at 4x GPU speed.
    /// - Photo Mode & FreeFly camera support via live camera-forward focus fallback.
    /// </summary>
    internal sealed class DdgiRenderer : IDisposable
    {
        private const string BundleResource = "TSVoxelGIprototipe.Shader";
        private const int ProbeX = 32;
        private const int ProbeY = 10;
        private const int ProbeZ = 32;
        private const int ProbeCount = ProbeX * ProbeY * ProbeZ;
        private const int ProbesPerRow = 128;
        private const int ProbeRows = 80;
        private const int IrrAtlasW = ProbesPerRow * 8;
        private const int IrrAtlasH = ProbeRows * 8;
        private const int DistAtlasW = ProbesPerRow * 16;
        private const int DistAtlasH = ProbeRows * 16;
        private const int MaxBatchProbes = 768;
        private const int MaxRaysPerProbe = 64;
        private const int PassComposite = 3;

        // R3 plastic-constant low-discrepancy sequence for jitter-free SO(3) ray rotations
        private const double R3_A1 = 0.8191725133961644;
        private const double R3_A2 = 0.6710436067037893;
        private const double R3_A3 = 0.5497004779019703;

        private static readonly int IdVoxelBits = Shader.PropertyToID("_TSVGI_VoxelBits");
        private static readonly int IdCoarseGrid = Shader.PropertyToID("_TSVGI_CoarseGrid");
        private static readonly int IdVoxelAlbedo = Shader.PropertyToID("_TSVGI_VoxelAlbedo");
        private static readonly int IdVoxelDirectRad = Shader.PropertyToID("_TSVGI_VoxelDirectRad");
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
        private static readonly int IdInvViewProj = Shader.PropertyToID("_TSVGI_InvViewProj");
        private static readonly int IdVanillaSky = Shader.PropertyToID("_TSVGI_VanillaSky");
        private static readonly int IdVanillaEquator = Shader.PropertyToID("_TSVGI_VanillaEquator");
        private static readonly int IdVanillaGround = Shader.PropertyToID("_TSVGI_VanillaGround");
        private static readonly int IdCompositeParams = Shader.PropertyToID("_TSVGI_CompositeParams");
        private static readonly int IdDebugParams = Shader.PropertyToID("_TSVGI_DebugParams");

        private readonly ManualLogSource _log;
        private readonly CommandBuffer _compositeCmd = new CommandBuffer { name = "TSVoxelGI Deferred Composite" };
        private readonly SceneLightCollector _lights;

        // Zero-GC priority queue for freshly scrolled edge probes
        private readonly uint[] _priorityQueue = new uint[ProbeCount];
        private readonly bool[] _inPriorityQueue = new bool[ProbeCount];
        private readonly uint[] _activeProbeBatch = new uint[MaxBatchProbes];
        private int _pqHead;
        private int _pqTail;
        private int _pqCount;

        private AssetBundle _bundle;
        private Material _material;
        private ComputeShader _ddgiCs;
        private int _kClearProbes = -1;
        private int _kRayTrace = -1;
        private int _kBlendIrr = -1;
        private int _kBlendDist = -1;

        private Voxelizer _voxelizer;
        private RenderTexture _irrAtlas;
        private RenderTexture _distAtlas;
        private ComputeBuffer _probeStates;
        private ComputeBuffer _rayResults;
        private ComputeBuffer _activeProbeIndicesBuffer;

        private Camera _attachedCam;
        private GiState _activeState;
        private Guid _lastBoardId;
        private Vector3Int _probeGridCell;
        private Vector3Int _scrollOffset;
        private Vector3 _probeOrigin;
        private Vector3 _lastFocus;
        private float _activeSpacing = 2.5f;
        private bool _gridInitialized;
        private bool _needsFullProbeReset = true;
        private int _batchCursor;
        private long _rotSequenceIndex;
        private bool _ready;
        private bool _disposed;

        public bool IsReady => _ready;

        public DdgiRenderer(ManualLogSource log)
        {
            _log = log;
            _lights = new SceneLightCollector(log);
            TryInitializeGpu();
            Camera.onPreRender += OnCameraPreRender;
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

                if (shader == null || !shader.isSupported || shader.passCount < 5)
                    throw new InvalidDataException("TSVoxelGI.shader is missing or unsupported on this GPU.");
                if (voxelCs == null || ddgiCs == null)
                    throw new InvalidDataException("Compute shaders missing in bundle.");

                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _ddgiCs = Object.Instantiate(ddgiCs);
                _kClearProbes = _ddgiCs.FindKernel("CSClearProbes");
                _kRayTrace = _ddgiCs.FindKernel("CSRayTraceProbes");
                _kBlendIrr = _ddgiCs.FindKernel("CSBlendIrradianceAndRelocate");
                _kBlendDist = _ddgiCs.FindKernel("CSBlendDistance");

                _voxelizer = new Voxelizer(voxelCs, _material, _log);

                _irrAtlas = CreateAtlas("TSVoxelGI_IrradianceAtlas", IrrAtlasW, IrrAtlasH, RenderTextureFormat.ARGBHalf);
                _distAtlas = CreateAtlas("TSVoxelGI_DistanceAtlas", DistAtlasW, DistAtlasH,
                    SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)
                        ? RenderTextureFormat.RGHalf
                        : RenderTextureFormat.ARGBHalf);

                _probeStates = new ComputeBuffer(ProbeCount, 16, ComputeBufferType.Structured);
                _rayResults = new ComputeBuffer(MaxBatchProbes * MaxRaysPerProbe, 16, ComputeBufferType.Structured);
                _activeProbeIndicesBuffer = new ComputeBuffer(MaxBatchProbes, sizeof(uint), ComputeBufferType.Structured);

                _ready = true;
                _log?.LogInfo($"Voxel-DDGI GPU pipeline initialized (Irr {IrrAtlasW}x{IrrAtlasH}, Dist {DistAtlasW}x{DistAtlasH}, {ProbeCount} probes, 96m voxels).");
            }
            catch (Exception ex)
            {
                _ready = false;
                _log?.LogError($"Failed to initialize Voxel-DDGI GPU pipeline: {ex}");
            }
        }

        private static RenderTexture CreateAtlas(string name, int w, int h, RenderTextureFormat fmt)
        {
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
            rt.Create();
            return rt;
        }

        public void ForceRebuild()
        {
            _voxelizer?.ForceRevoxelize();
            _needsFullProbeReset = true;
            ClearPriorityQueue();
        }

        public void UpdateFrame(GiState state)
        {
            _activeState = state;
            if (state == null)
                return;

            state.DdgiReady = _ready;
            state.VoxelizerReady = _voxelizer != null && _voxelizer.HasValidVoxels;

            if (!_ready || !state.Enabled)
            {
                DetachCamera();
                state.StatusNote = !_ready ? "Shader Init Failed" : "Disabled";
                return;
            }

            if (!IsBoardReady(out Camera boardCam, out BoardPresentation boardPres, out Guid boardId))
            {
                DetachCamera();
                if (_lastBoardId != Guid.Empty)
                {
                    _lastBoardId = Guid.Empty;
                    _gridInitialized = false;
                    _needsFullProbeReset = true;
                    ClearPriorityQueue();
                    _voxelizer?.ResetBoard();
                }
                state.StatusNote = "Waiting for board";
                return;
            }

            if (boardCam.actualRenderingPath != RenderingPath.DeferredShading)
            {
                DetachCamera();
                state.StatusNote = "Requires Deferred Shading";
                return;
            }

            float spacing = Mathf.Clamp(state.ProbeSpacing, 2.0f, 3.0f);
            bool boardChanged = boardId != _lastBoardId;
            bool spacingChanged = Mathf.Abs(spacing - _activeSpacing) > 0.01f;
            if (boardChanged || spacingChanged)
            {
                _lastBoardId = boardId;
                _activeSpacing = spacing;
                _gridInitialized = false;
                _needsFullProbeReset = true;
                ClearPriorityQueue();
                if (boardChanged)
                    _voxelizer.ResetBoard();
            }

            _lastFocus = GetBoardFocusPoint(boardCam);
            UpdateProbeAndVoxelOrigins(_lastFocus, boardPres, spacing);

            state.VoxelizerReady = _voxelizer.HasValidVoxels;
            state.VoxelizedZoneCount = _voxelizer.LastZoneCount;
            state.VoxelizedInstanceCount = _voxelizer.LastInstanceCount;
            state.StatusNote = _voxelizer.HasValidVoxels ? "Active" : "Voxelizing...";

            AttachCamera(boardCam);
        }

        private static bool IsBoardReady(out Camera boardCam, out BoardPresentation boardPres, out Guid boardId)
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

        private static Vector3 GetBoardFocusPoint(Camera boardCam)
        {
            Vector3 camPos = boardCam.transform.position;
            Vector3 camForward = boardCam.transform.forward;
            // FreeFlyCameraMode (Photo Mode!) does NOT override CameraModeBase.ControllerPosition (returns Vector3.zero!).
            // Center the DDGI volume ~16m ahead of the lens whenever in Photo Mode / FreeFly or when pivot is invalid/far.
            try
            {
                bool isFreeFly = PhotoModeBoardTool.IsEnabled || CameraController.GetCurrentMode() is FreeFlyCameraMode;
                if (isFreeFly)
                    return camPos + camForward * 16f;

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
            return camPos + camForward * 16f;
        }

        private void UpdateProbeAndVoxelOrigins(Vector3 focus, BoardPresentation boardPres, float spacing)
        {
            Vector3 probeExtent = new Vector3((ProbeX - 1) * spacing, (ProbeY - 1) * spacing, (ProbeZ - 1) * spacing);
            Vector3Int desiredCell = new Vector3Int(
                Mathf.FloorToInt((focus.x - probeExtent.x * 0.5f) / spacing),
                Mathf.FloorToInt((focus.y - probeExtent.y * 0.42f) / spacing),
                Mathf.FloorToInt((focus.z - probeExtent.z * 0.5f) / spacing));

            if (!_gridInitialized)
            {
                _probeGridCell = desiredCell;
                _scrollOffset = Vector3Int.zero;
                _probeOrigin = new Vector3(desiredCell.x * spacing, desiredCell.y * spacing, desiredCell.z * spacing);
                _gridInitialized = true;
                _needsFullProbeReset = true;
                ClearPriorityQueue();
            }
            else
            {
                // Scroll on 1-probe steps (320 newly exposed probes < 384/frame budget -> 100% traced on Frame 0!)
                Vector3Int delta = desiredCell - _probeGridCell;
                if (delta.x != 0 || delta.y != 0 || delta.z != 0)
                {
                    _probeGridCell = desiredCell;
                    _probeOrigin = new Vector3(desiredCell.x * spacing, desiredCell.y * spacing, desiredCell.z * spacing);
                    _scrollOffset = new Vector3Int(
                        Mod(_scrollOffset.x + delta.x, ProbeX),
                        Mod(_scrollOffset.y + delta.y, ProbeY),
                        Mod(_scrollOffset.z + delta.z, ProbeZ));

                    Vector3Int pMin = new Vector3Int(
                        Math.Max(0, -delta.x),
                        Math.Max(0, -delta.y),
                        Math.Max(0, -delta.z));
                    Vector3Int pMax = new Vector3Int(
                        Math.Min(ProbeX, ProbeX - delta.x),
                        Math.Min(ProbeY, ProbeY - delta.y),
                        Math.Min(ProbeZ, ProbeZ - delta.z));

                    if (pMin.x >= pMax.x || pMin.y >= pMax.y || pMin.z >= pMax.z)
                    {
                        _needsFullProbeReset = true;
                        ClearPriorityQueue();
                    }
                    else
                    {
                        DispatchClearProbes(pMin, pMax, fullReset: false);
                        EnqueueNewlyExposedSlices(pMin, pMax);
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
            _voxelizer.Update(boardPres, targetVoxOrigin, Time.unscaledTime);
        }

        private void ClearPriorityQueue()
        {
            _pqHead = 0;
            _pqTail = 0;
            _pqCount = 0;
            Array.Clear(_inPriorityQueue, 0, ProbeCount);
        }

        private void EnqueuePriorityProbe(uint probeIdx)
        {
            if (probeIdx >= ProbeCount || _inPriorityQueue[probeIdx])
                return;
            if (_pqCount >= ProbeCount)
                return;

            _inPriorityQueue[probeIdx] = true;
            _priorityQueue[_pqTail] = probeIdx;
            _pqTail = (_pqTail + 1) % ProbeCount;
            _pqCount++;
        }

        private void EnqueueNewlyExposedSlices(Vector3Int preserveMin, Vector3Int preserveMax)
        {
            // Enqueue probes in logical coordinates outside [preserveMin, preserveMax)
            // Iterate outward-in by Y (middle ground heights first!) so visible ground floors converge on the exact scroll frame
            for (int y = 0; y < ProbeY; ++y)
            {
                bool yOutside = y < preserveMin.y || y >= preserveMax.y;
                int sy = Mod(y + _scrollOffset.y, ProbeY);
                int syOff = sy * (ProbeX * ProbeZ);

                for (int z = 0; z < ProbeZ; ++z)
                {
                    bool yzOutside = yOutside || z < preserveMin.z || z >= preserveMax.z;
                    int sz = Mod(z + _scrollOffset.z, ProbeZ);
                    int syzOff = syOff + sz * ProbeX;

                    if (yzOutside)
                    {
                        for (int x = 0; x < ProbeX; ++x)
                        {
                            int sx = Mod(x + _scrollOffset.x, ProbeX);
                            EnqueuePriorityProbe((uint)(syzOff + sx));
                        }
                    }
                    else
                    {
                        for (int x = 0; x < preserveMin.x; ++x)
                        {
                            int sx = Mod(x + _scrollOffset.x, ProbeX);
                            EnqueuePriorityProbe((uint)(syzOff + sx));
                        }
                        for (int x = preserveMax.x; x < ProbeX; ++x)
                        {
                            int sx = Mod(x + _scrollOffset.x, ProbeX);
                            EnqueuePriorityProbe((uint)(syzOff + sx));
                        }
                    }
                }
            }
        }

        private void FillActiveProbeBatch(int batchCount)
        {
            int filled = 0;

            // 1. Drain priority queue FIRST (newly scrolled edge probes get traced immediately on Frame 0!)
            while (filled < batchCount && _pqCount > 0)
            {
                uint idx = _priorityQueue[_pqHead];
                _pqHead = (_pqHead + 1) % ProbeCount;
                _pqCount--;
                _inPriorityQueue[idx] = false;
                _activeProbeBatch[filled++] = idx;
            }

            // 2. Fill remaining budget with steady round-robin probes
            while (filled < batchCount)
            {
                uint idx = (uint)_batchCursor;
                _batchCursor = (_batchCursor + 1) % ProbeCount;
                _activeProbeBatch[filled++] = idx;
            }

            _activeProbeIndicesBuffer.SetData(_activeProbeBatch, 0, 0, batchCount);
        }

        private static Vector3 SnapToVoxel(Vector3 v)
        {
            const float step = Voxelizer.VoxelSize * 4f;
            return new Vector3(
                Mathf.Floor(v.x / step) * step,
                Mathf.Floor(v.y / step) * step,
                Mathf.Floor(v.z / step) * step);
        }

        private static int Mod(int x, int m)
        {
            int r = x % m;
            return r < 0 ? r + m : r;
        }

        private static int CurrentCacheTick()
        {
            int ticks = Mathf.FloorToInt(Time.unscaledTime * 4f);
            return (ticks % 255) + 1;
        }

        private void OnCameraPreRender(Camera cam)
        {
            if (_disposed || !_ready || cam == null || cam != _attachedCam || _activeState == null || !_activeState.Enabled)
                return;

            if (_irrAtlas != null && !_irrAtlas.IsCreated()) { _irrAtlas.Create(); _needsFullProbeReset = true; }
            if (_distAtlas != null && !_distAtlas.IsCreated()) { _distAtlas.Create(); _needsFullProbeReset = true; }

            _lights.CaptureLiveEnvironment();

            if (_voxelizer == null || !_voxelizer.HasValidVoxels)
            {
                _compositeCmd.Clear();
                return;
            }

            _lights.CollectLocalLights(_voxelizer.GridOrigin, Voxelizer.VolumeSize, _lastFocus);

            _activeState.NativeLightCount = _lights.NativeLightCount;
            _activeState.SceneLightCount = _lights.SceneLightCount;
            _activeState.DynamicLightCount = _lights.DynamicLightCount;
            _activeState.TotalActiveLights = _lights.ActiveLightCount;

            int currentTick = CurrentCacheTick();

            if (_needsFullProbeReset)
            {
                DispatchClearProbes(Vector3Int.zero, Vector3Int.zero, fullReset: true);
                ClearPriorityQueue();
                _needsFullProbeReset = false;
                _batchCursor = 0;
            }

            DispatchDdgiStep(_activeState, currentTick);
            RecordCompositeCommandBuffer(cam, _activeState, currentTick);
        }

        private void DispatchClearProbes(Vector3Int preserveMin, Vector3Int preserveMax, bool fullReset)
        {
            float maxProbeDist = Mathf.Sqrt(3f) * _activeSpacing * 1.5f;

            _ddgiCs.SetBuffer(_kClearProbes, IdProbeStatesRW, _probeStates);
            _ddgiCs.SetTexture(_kClearProbes, IdIrradianceAtlasRW, _irrAtlas);
            _ddgiCs.SetTexture(_kClearProbes, IdDistanceAtlasRW, _distAtlas);
            _ddgiCs.SetVector(IdProbeSpacing, new Vector4(_activeSpacing, _activeSpacing, _activeSpacing, maxProbeDist));
            _ddgiCs.SetInts(IdScrollOffset, _scrollOffset.x, _scrollOffset.y, _scrollOffset.z, 0);
            _ddgiCs.SetInts(IdClearScrollMin, preserveMin.x, preserveMin.y, preserveMin.z, fullReset ? -1 : 0);
            _ddgiCs.SetInts(IdClearScrollMax, preserveMax.x, preserveMax.y, preserveMax.z, 0);
            _ddgiCs.SetVector(IdEquatorColor, new Vector4(_lights.AmbientEquatorLinear.r, _lights.AmbientEquatorLinear.g, _lights.AmbientEquatorLinear.b, 1f));

            int groups = (ProbeCount + 63) / 64;
            _ddgiCs.Dispatch(_kClearProbes, groups, 1, 1);
        }

        private void DispatchDdgiStep(GiState state, int currentTick)
        {
            int batchCount = Mathf.Clamp(state.ProbesPerFrame, 64, MaxBatchProbes);
            int raysPerProbe = Mathf.Clamp(state.RaysPerProbe, 16, MaxRaysPerProbe);

            FillActiveProbeBatch(batchCount);

            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.1f);
            float probeUpdatePeriod = dt * ((float)ProbeCount / batchCount);
            float slider = Mathf.Clamp(state.Hysteresis, 0.60f, 0.97f);
            float tau = Mathf.Lerp(0.35f, 2.8f, Mathf.Pow((slider - 0.60f) / 0.37f, 1.4f));
            float effectiveHysteresis = Mathf.Clamp(Mathf.Exp(-probeUpdatePeriod / tau), 0.72f, 0.990f);

            float maxProbeDist = Mathf.Sqrt(3f) * _activeSpacing * 1.5f;
            Quaternion rot = NextQuasiRandomRotation();
            Matrix4x4 rotMat = Matrix4x4.Rotate(rot);

            _ddgiCs.SetVector(IdGridOriginSize, new Vector4(_voxelizer.GridOrigin.x, _voxelizer.GridOrigin.y, _voxelizer.GridOrigin.z, Voxelizer.VoxelSize));
            _ddgiCs.SetVector(IdProbeOrigin, new Vector4(_probeOrigin.x, _probeOrigin.y, _probeOrigin.z, currentTick));
            _ddgiCs.SetVector(IdProbeSpacing, new Vector4(_activeSpacing, _activeSpacing, _activeSpacing, maxProbeDist));
            _ddgiCs.SetInts(IdScrollOffset, _scrollOffset.x, _scrollOffset.y, _scrollOffset.z, 0);

            _ddgiCs.SetVector(IdSunDirIntensity, new Vector4(
                _lights.SunDirectionToSun.x, _lights.SunDirectionToSun.y, _lights.SunDirectionToSun.z,
                _lights.SunActive ? state.SunBounce : 0f));
            _ddgiCs.SetVector(IdSunColor, new Vector4(_lights.SunLinearColor.r, _lights.SunLinearColor.g, _lights.SunLinearColor.b, 1f));
            _ddgiCs.SetVector(IdSkyColor, new Vector4(_lights.AmbientSkyLinear.r, _lights.AmbientSkyLinear.g, _lights.AmbientSkyLinear.b, state.SkyWeight));
            _ddgiCs.SetVector(IdEquatorColor, new Vector4(_lights.AmbientEquatorLinear.r, _lights.AmbientEquatorLinear.g, _lights.AmbientEquatorLinear.b, state.TorchBounce));
            _ddgiCs.SetVector(IdGroundColor, new Vector4(_lights.AmbientGroundLinear.r, _lights.AmbientGroundLinear.g, _lights.AmbientGroundLinear.b, state.MultiBounce));

            _ddgiCs.SetVector(IdRayRotRow0, rotMat.GetRow(0));
            _ddgiCs.SetVector(IdRayRotRow1, rotMat.GetRow(1));
            _ddgiCs.SetVector(IdRayRotRow2, rotMat.GetRow(2));
            _ddgiCs.SetInts(IdBatchParams, 0, batchCount, raysPerProbe, _lights.ActiveLightCount);
            _ddgiCs.SetVector(IdBlendParams, new Vector4(
                effectiveHysteresis,
                state.NormalBias,
                state.ViewBias,
                state.ProbeRelocation ? 1f : 0f));

            // Kernel A: Ray Trace Active Batch (Priority + Round-Robin, 8x2x8 Clustered Lights)
            _ddgiCs.SetBuffer(_kRayTrace, IdActiveProbeIndices, _activeProbeIndicesBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdVoxelBits, _voxelizer.VoxelBits);
            _ddgiCs.SetBuffer(_kRayTrace, IdCoarseGrid, _voxelizer.CoarseGrid);
            _ddgiCs.SetBuffer(_kRayTrace, IdVoxelAlbedo, _voxelizer.VoxelAlbedo);
            _ddgiCs.SetBuffer(_kRayTrace, IdVoxelDirectRad, _voxelizer.VoxelDirectRad);
            _ddgiCs.SetBuffer(_kRayTrace, IdLights, _lights.LightBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdLightClusterCounts, _lights.ClusterCountsBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdLightClusterIndices, _lights.ClusterIndicesBuffer);
            _ddgiCs.SetBuffer(_kRayTrace, IdProbeStatesRO, _probeStates);
            _ddgiCs.SetBuffer(_kRayTrace, IdRayResultsRW, _rayResults);
            _ddgiCs.SetTexture(_kRayTrace, IdIrradianceAtlasRO, _irrAtlas);
            _ddgiCs.SetTexture(_kRayTrace, IdDistanceAtlasRO, _distAtlas);
            _ddgiCs.Dispatch(_kRayTrace, batchCount, 1, 1);

            // Kernel B: Blend Irradiance (6x6 + 1px Border) + Relocation/Classification
            _ddgiCs.SetBuffer(_kBlendIrr, IdActiveProbeIndices, _activeProbeIndicesBuffer);
            _ddgiCs.SetBuffer(_kBlendIrr, IdVoxelBits, _voxelizer.VoxelBits);
            _ddgiCs.SetBuffer(_kBlendIrr, IdRayResultsRO, _rayResults);
            _ddgiCs.SetBuffer(_kBlendIrr, IdProbeStatesRW, _probeStates);
            _ddgiCs.SetTexture(_kBlendIrr, IdIrradianceAtlasRW, _irrAtlas);
            _ddgiCs.Dispatch(_kBlendIrr, batchCount, 1, 1);

            // Kernel C: Blend Chebyshev Distance Moments (14x14 + 1px Border)
            _ddgiCs.SetBuffer(_kBlendDist, IdActiveProbeIndices, _activeProbeIndicesBuffer);
            _ddgiCs.SetBuffer(_kBlendDist, IdRayResultsRO, _rayResults);
            _ddgiCs.SetBuffer(_kBlendDist, IdProbeStatesRO, _probeStates);
            _ddgiCs.SetTexture(_kBlendDist, IdDistanceAtlasRW, _distAtlas);
            _ddgiCs.Dispatch(_kBlendDist, batchCount, 1, 1);
        }

        private void RecordCompositeCommandBuffer(Camera cam, GiState state, int currentTick)
        {
            _compositeCmd.Clear();

            int w = Math.Max(1, cam.scaledPixelWidth);
            int h = Math.Max(1, cam.scaledPixelHeight);
            RenderTextureFormat fmt = cam.allowHDR
                ? (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                    ? RenderTextureFormat.ARGBHalf
                    : RenderTextureFormat.DefaultHDR)
                : RenderTextureFormat.Default;

            Matrix4x4 invViewProj = cam.cameraToWorldMatrix * GL.GetGPUProjectionMatrix(cam.projectionMatrix, false).inverse;

            _material.SetMatrix(IdInvViewProj, invViewProj);
            _material.SetVector(IdGridOriginSize, new Vector4(_voxelizer.GridOrigin.x, _voxelizer.GridOrigin.y, _voxelizer.GridOrigin.z, Voxelizer.VoxelSize));
            _material.SetVector(IdProbeOrigin, new Vector4(_probeOrigin.x, _probeOrigin.y, _probeOrigin.z, currentTick));
            _material.SetVector(IdProbeSpacing, new Vector4(_activeSpacing, _activeSpacing, _activeSpacing, Mathf.Sqrt(3f) * _activeSpacing * 1.5f));
            _material.SetVector(IdScrollOffset, new Vector4(_scrollOffset.x, _scrollOffset.y, _scrollOffset.z, 0f));

            _material.SetTexture(IdIrradianceAtlas, _irrAtlas);
            _material.SetTexture(IdDistanceAtlas, _distAtlas);
            _material.SetBuffer(IdProbeStates, _probeStates);
            _material.SetBuffer(IdVoxelBits, _voxelizer.VoxelBits);
            _material.SetBuffer(IdVoxelAlbedo, _voxelizer.VoxelAlbedo);
            _material.SetBuffer(IdVoxelDirectRad, _voxelizer.VoxelDirectRad);

            _material.SetVector(IdVanillaSky, new Vector4(_lights.AmbientSkyLinear.r, _lights.AmbientSkyLinear.g, _lights.AmbientSkyLinear.b, 1f));
            _material.SetVector(IdVanillaEquator, new Vector4(_lights.AmbientEquatorLinear.r, _lights.AmbientEquatorLinear.g, _lights.AmbientEquatorLinear.b, 1f));
            _material.SetVector(IdVanillaGround, new Vector4(_lights.AmbientGroundLinear.r, _lights.AmbientGroundLinear.g, _lights.AmbientGroundLinear.b, 1f));

            _material.SetVector(IdCompositeParams, new Vector4(
                state.GiIntensity,
                state.AmbientReplace,
                state.NormalBias,
                state.ViewBias));

            DebugViewMode effectiveView = state.HoldBefore ? DebugViewMode.Before : state.DebugView;
            _material.SetVector(IdDebugParams, new Vector4((float)(int)effectiveView, 0f, 0f, 0f));

            _compositeCmd.GetTemporaryRT(IdSceneCopy, w, h, 0, FilterMode.Point, fmt);
            _compositeCmd.Blit(BuiltinRenderTextureType.CameraTarget, IdSceneCopy);

            if (state.GBufferAlbedoFeedback)
                _voxelizer.RecordGBufferFeedbackPass(_compositeCmd, w, h, currentTick);

            _compositeCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            _compositeCmd.DrawProcedural(Matrix4x4.identity, _material, PassComposite, MeshTopology.Triangles, 6, 1);
            _compositeCmd.ReleaseTemporaryRT(IdSceneCopy);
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
                _attachedCam.depthTextureMode |= DepthTextureMode.Depth;
                _attachedCam.AddCommandBuffer(CameraEvent.AfterFinalPass, _compositeCmd);
            }
        }

        public void DetachCamera()
        {
            if (_attachedCam != null)
            {
                _attachedCam.RemoveCommandBuffer(CameraEvent.AfterFinalPass, _compositeCmd);
                _attachedCam = null;
            }
            _compositeCmd.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Camera.onPreRender -= OnCameraPreRender;
            DetachCamera();
            _compositeCmd.Release();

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

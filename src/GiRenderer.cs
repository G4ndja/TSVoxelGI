using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TSVoxelGI
{
    /// <summary>What the board looks like this frame.</summary>
    internal struct GiFrame
    {
        public Camera Camera;
        public Vector3 Focus;           // center of the lit area
        public IVoxelSource Source;
        public bool GeometryChanged;    // voxelize again
        public bool NewBoard;           // forget everything
    }

    /// <summary>
    /// Dynamic diffuse GI from a grid of light probes that trace rays through voxels (DirectX 11).
    /// Knows nothing about TaleSpire, so tests can run it on a synthetic scene.
    /// </summary>
    internal sealed class GiRenderer : IDisposable
    {
        private const int MaxGridXZ = 64, MaxGridY = 22;
        private const int RayStride = 64;       // the group size of CSTraceLight
        private const int PassComposite = 3, PassCaptureOcclusion = 5;
        private const int MaskFrames = 3;       // frames of screen samples in one visibility report

        private static readonly int IdBits = Shader.PropertyToID("_TSVGI_VoxelBits");
        private static readonly int IdCoarse = Shader.PropertyToID("_TSVGI_CoarseGrid");
        private static readonly int IdAlbedo = Shader.PropertyToID("_TSVGI_VoxelAlbedo");
        private static readonly int IdEmission = Shader.PropertyToID("_TSVGI_VoxelEmission");
        private static readonly int IdLights = Shader.PropertyToID("_TSVGI_Lights");
        private static readonly int IdClusterCounts = Shader.PropertyToID("_TSVGI_LightClusterCounts");
        private static readonly int IdClusterIndices = Shader.PropertyToID("_TSVGI_LightClusterIndices");
        private static readonly int IdActiveProbes = Shader.PropertyToID("_TSVGI_ActiveProbes");
        private static readonly int IdRotations = Shader.PropertyToID("_TSVGI_Rotations");
        private static readonly int IdStatesRW = Shader.PropertyToID("_TSVGI_ProbeStatesRW");
        private static readonly int IdStatesRO = Shader.PropertyToID("_TSVGI_ProbeStatesRO");
        private static readonly int IdStates = Shader.PropertyToID("_TSVGI_ProbeStates");
        private static readonly int IdRaysRW = Shader.PropertyToID("_TSVGI_RaysRW");
        private static readonly int IdRaysRO = Shader.PropertyToID("_TSVGI_RaysRO");
        private static readonly int IdMasksRW = Shader.PropertyToID("_TSVGI_ProbeMasksRW");
        private static readonly int IdIrradianceRW = Shader.PropertyToID("_TSVGI_IrradianceAtlasRW");
        private static readonly int IdIrradianceRO = Shader.PropertyToID("_TSVGI_IrradianceAtlasRO");
        private static readonly int IdIrradiance = Shader.PropertyToID("_TSVGI_IrradianceAtlas");
        private static readonly int IdDistanceRW = Shader.PropertyToID("_TSVGI_DistanceAtlasRW");
        private static readonly int IdDistanceRO = Shader.PropertyToID("_TSVGI_DistanceAtlasRO");
        private static readonly int IdDistance = Shader.PropertyToID("_TSVGI_DistanceAtlas");
        private static readonly int IdGridOriginSize = Shader.PropertyToID("_TSVGI_GridOriginSize");
        private static readonly int IdProbeOrigin = Shader.PropertyToID("_TSVGI_ProbeOrigin");
        private static readonly int IdProbeSpacing = Shader.PropertyToID("_TSVGI_ProbeSpacing");
        private static readonly int IdProbeGridDim = Shader.PropertyToID("_TSVGI_ProbeGridDim");
        private static readonly int IdAtlasLayout = Shader.PropertyToID("_TSVGI_AtlasLayout");
        private static readonly int IdAtlasInvSize = Shader.PropertyToID("_TSVGI_AtlasInvSize");
        private static readonly int IdScrollOffset = Shader.PropertyToID("_TSVGI_ScrollOffset");
        private static readonly int IdKeepMin = Shader.PropertyToID("_TSVGI_KeepMin");
        private static readonly int IdKeepMax = Shader.PropertyToID("_TSVGI_KeepMax");
        private static readonly int IdSunDirection = Shader.PropertyToID("_TSVGI_SunDirection");
        private static readonly int IdSunColor = Shader.PropertyToID("_TSVGI_SunColor");
        private static readonly int IdSkyColor = Shader.PropertyToID("_TSVGI_SkyColor");
        private static readonly int IdEquatorColor = Shader.PropertyToID("_TSVGI_EquatorColor");
        private static readonly int IdGroundColor = Shader.PropertyToID("_TSVGI_GroundColor");
        private static readonly int IdBatchParams = Shader.PropertyToID("_TSVGI_BatchParams");
        private static readonly int IdProbeParams = Shader.PropertyToID("_TSVGI_ProbeParams");
        private static readonly int IdSceneCopy = Shader.PropertyToID("_TSVGI_SceneCopy");
        private static readonly int IdAmbientCopy = Shader.PropertyToID("_TSVGI_GBufferAmbientCopy");
        private static readonly int IdReflectionCopy = Shader.PropertyToID("_TSVGI_ReflectionCopy");
        private static readonly int IdInvViewProj = Shader.PropertyToID("_TSVGI_InvViewProj");
        private static readonly int IdVanillaSky = Shader.PropertyToID("_TSVGI_VanillaSky");
        private static readonly int IdVanillaEquator = Shader.PropertyToID("_TSVGI_VanillaEquator");
        private static readonly int IdVanillaGround = Shader.PropertyToID("_TSVGI_VanillaGround");
        private static readonly int IdCompositeParams = Shader.PropertyToID("_TSVGI_CompositeParams");
        private static readonly int IdDebugParams = Shader.PropertyToID("_TSVGI_DebugParams");

        private readonly Action<string> _warn;
        private readonly Material _material;
        private readonly ComputeShader _shader;
        private readonly int _invalidate, _classify, _place, _distance, _light, _blend;
        private readonly CommandBuffer _captureCmd = new CommandBuffer { name = "TSVoxelGI Ambient Capture" };
        private readonly CommandBuffer _compositeCmd = new CommandBuffer { name = "TSVoxelGI Composite" };
        private readonly CommandBuffer _viewCmd = new CommandBuffer { name = "TSVoxelGI Debug View" };
        private readonly MaterialPropertyBlock _viewBlock = new MaterialPropertyBlock();
        private readonly RenderTargetIdentifier[] _screenTargets = { BuiltinRenderTextureType.CameraTarget, BuiltinRenderTextureType.Reflections };
        private readonly ProbeScheduler _scheduler = new ProbeScheduler();
        private readonly ActiveProbe[] _batch = new ActiveProbe[ProbeScheduler.MaxBatch];
        private readonly uint[] _noProbes = new uint[ProbeScheduler.MaskWords];
        private readonly int[] _ints = new int[4];
        private readonly ComputeBuffer _active, _rotations, _rays, _masks;
        private readonly Action<AsyncGPUReadbackRequest> _onMasks;

        private ComputeBuffer _states;
        private RenderTexture _irradiance, _distances, _ambient;
        private int _gridX, _gridY, _gridZ, _probes, _perRow, _rows;
        private float _spacing;
        private int _radius, _requestedRadius;
        private float _requestedSpacing;
        private Vector3Int _cell, _scroll;
        private Vector3 _origin;
        private bool _placed, _resetProbes = true, _revoxelize = true, _bindingsDirty = true, _commandsDirty = true, _relocate = true;
        private float _retryVoxels;
        private int _maskFrame, _maskEpoch;
        private bool _maskPending, _classified;
        private double _classifiedAt;
        private int _requestEpoch, _requestProbes, _readEpoch;
        private double _requestTime;
        private Vector4 _sunSeen;
        private Color _sunColorSeen, _skySeen;
        private float _settingsSeen;
        private Camera _camera;
        private Vector2Int _screen;
        private bool _hasAmbient, _hasReflections, _hdr;
        private DebugViewMode _view;
        private RenderTextureFormat _format;
        private GiState _state;
        private bool _disposed;

        public LightScene Lights { get; } = new LightScene();
        public VoxelVolume Volume { get; }
        public ProbeScheduler Scheduler => _scheduler;
        public Material Material => _material;
        public int ProbeCount => _probes;
        public int Radius => _radius;
        public int LastBatch { get; private set; }
        /// <summary>Metres to what the middle of the screen showed a few frames ago. Null: only sky, or not known yet.</summary>
        public float? SeenDistance { get; private set; }
        public Vector3 ProbeOrigin => _origin;
        public Vector3Int ProbeGrid => new Vector3Int(_gridX, _gridY, _gridZ);
        public RenderTexture IrradianceAtlas => _irradiance;
        public bool Attached => _camera != null;

        public GiRenderer(Shader pipeline, ComputeShader voxelShader, ComputeShader probeShader, GiState state, Action<string> warn)
        {
            _warn = warn;
            _onMasks = OnMasks;
            try
            {
                if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                    throw new NotSupportedException("This GPU cannot run compute shaders with readback.");
                if (pipeline == null || !pipeline.isSupported || voxelShader == null || probeShader == null)
                    throw new NotSupportedException("The GI shaders are missing or not supported by this GPU.");

                _material = new Material(pipeline) { hideFlags = HideFlags.HideAndDontSave };
                _shader = Object.Instantiate(probeShader);
                _invalidate = _shader.FindKernel("CSInvalidateProbes");
                _classify = _shader.FindKernel("CSClassifyProbes");
                _place = _shader.FindKernel("CSPlaceProbes");
                _distance = _shader.FindKernel("CSTraceDistance");
                _light = _shader.FindKernel("CSTraceLight");
                _blend = _shader.FindKernel("CSBlendIrradiance");
                Volume = new VoxelVolume(voxelShader, _material);
                _active = new ComputeBuffer(ProbeScheduler.MaxBatch, 16);
                _rays = new ComputeBuffer(ProbeScheduler.MaxBatch * RayStride, 16);
                _masks = new ComputeBuffer(ProbeScheduler.MaskWords * 3 + 2, sizeof(uint));
                _masks.SetData(new uint[ProbeScheduler.MaskWords * 3 + 2]);
                _rotations = new ComputeBuffer(ProbeScheduler.Rotations, 16);
                _rotations.SetData(ProbeScheduler.BuildRotations());
                SelectGrid(state.ProbeSpacing, state.GiRadius);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // ---------------------------------------------------------------------------------------
        // Per frame, before the camera renders
        // ---------------------------------------------------------------------------------------

        /// <summary>Follows the camera and the board. Call once per frame after both have moved.</summary>
        public void Update(GiState state, in GiFrame frame, float now)
        {
            _state = state;
            if (state.ProbeSpacing != _requestedSpacing || state.GiRadius != _requestedRadius) SelectGrid(state.ProbeSpacing, state.GiRadius);
            if (frame.NewBoard) _revoxelize = _resetProbes = true;
            if (state.ProbeRelocation != _relocate)
            {
                _relocate = state.ProbeRelocation;
                _resetProbes = true;
            }
            if (!_irradiance.IsCreated() || !_distances.IsCreated())
            {
                // The graphics device was lost.
                if (!_irradiance.Create() || !_distances.Create()) throw new InvalidOperationException("Cannot restore the probe textures.");
                _resetProbes = _revoxelize = _bindingsDirty = _commandsDirty = true;
            }

            MoveProbes(frame.Focus);
            UpdateVoxels(frame, now);
            Attach(frame.Camera);
        }

        /// <summary>Traces probes and prepares the screen passes. Call from Camera.onPreRender after filling Lights.</summary>
        public void Render(GiState state, double now)
        {
            if (_disposed || _camera == null || !_irradiance.IsCreated() || !_distances.IsCreated()) return;
            if (!Volume.Valid)
            {
                _captureCmd.Clear();
                _compositeCmd.Clear();
                _viewCmd.Clear();
                _commandsDirty = true;
                return;
            }
            _state = state;
            BindStatic();
            Lights.End(Volume.Origin, VoxelVolume.Size);
            if (state.ScreenColors) Volume.ResolveFeedback((float)now);
            SetGridUniforms();
            if (_resetProbes)
            {
                _resetProbes = false;
                _scheduler.Reset();
                Invalidate(-1, default, default);
            }
            FollowLight(now);
            ExchangeMasks(now);
            TraceProbes(state, now);
            PrepareScreen(state);
        }

        private void SelectGrid(float spacing, int radius)
        {
            _requestedSpacing = spacing;
            _requestedRadius = radius;
            spacing = Mathf.Clamp(spacing, 1f, 2f);
            radius = GiState.SnapRadius(radius, spacing);
            int xz = Mathf.Clamp(Mathf.RoundToInt(radius * 2f / spacing) + 1 & ~1, 16, MaxGridXZ);
            int y = Mathf.Clamp(Mathf.RoundToInt(22f / spacing) + 1, 14, MaxGridY);
            int count = xz * y * xz;
            int perRow = count <= 16384 ? 128 : 256;
            int rows = (count + perRow - 1) / perRow;

            RenderTexture irradiance = null, distances = null;
            ComputeBuffer states = null;
            try
            {
                irradiance = CreateAtlas("TSVoxelGI Irradiance", perRow * 8, rows * 8, RenderTextureFormat.ARGBHalf);
                distances = CreateAtlas("TSVoxelGI Distance", perRow * 16, rows * 16, RenderTextureFormat.RGHalf);
                states = new ComputeBuffer(count, 16);
            }
            catch (Exception ex)
            {
                GiUtil.Destroy(irradiance);
                GiUtil.Destroy(distances);
                states?.Release();
                if (radius <= 16) throw;
                _warn?.Invoke($"GI radius {radius} m does not fit into video memory. Using 16 m. {ex.Message}");
                SelectGrid(spacing, 16);
                _requestedRadius = radius;
                return;
            }

            GiUtil.Destroy(_irradiance);
            GiUtil.Destroy(_distances);
            _states?.Release();
            _irradiance = irradiance;
            _distances = distances;
            _states = states;
            _gridX = _gridZ = xz;
            _gridY = y;
            _probes = count;
            _perRow = perRow;
            _rows = rows;
            _spacing = spacing;
            _radius = radius;
            _scheduler.Configure(count);
            _placed = false;
            _resetProbes = _bindingsDirty = _commandsDirty = true;
        }

        private static RenderTexture CreateAtlas(string name, int width, int height, RenderTextureFormat format)
        {
            if (width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize || !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(format))
                throw new NotSupportedException($"{name}: {width}x{height} {format}");
            var atlas = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear)
            {
                name = name,
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (atlas.Create()) return atlas;
            GiUtil.Destroy(atlas);
            throw new InvalidOperationException($"{name}: out of video memory");
        }

        private void MoveProbes(Vector3 focus)
        {
            // Probes sit between the board's grid lines, in the middle of rooms rather than in walls.
            float half = _spacing * 0.5f;
            Vector3 extent = new Vector3(_gridX - 1, _gridY - 1, _gridZ - 1) * _spacing;
            // Most of the height goes above the focus: towers and upper floors.
            Vector3 corner = (focus - new Vector3(extent.x * 0.5f, extent.y * 0.3f, extent.z * 0.5f) - Vector3.one * half) / _spacing;
            if (_placed)
            {
                // Follow only after leaving the cell by a quarter, or a focus on its border would flip back and forth.
                Vector3 off = corner - (_cell + Vector3.one * 0.5f);
                if (Mathf.Max(Mathf.Abs(off.x), Mathf.Max(Mathf.Abs(off.y), Mathf.Abs(off.z))) < 0.75f) return;
            }
            Vector3Int cell = Vector3Int.FloorToInt(corner);
            Vector3Int delta = cell - _cell;
            _cell = cell;
            _origin = (Vector3)cell * _spacing + Vector3.one * half;
            if (!_placed || Math.Abs(delta.x) >= _gridX || Math.Abs(delta.y) >= _gridY || Math.Abs(delta.z) >= _gridZ)
            {
                _placed = true;
                _scroll = Vector3Int.zero;
                _resetProbes = true;
                return;
            }
            if (delta == Vector3Int.zero) return;
            _scroll = new Vector3Int(GiMath.Mod(_scroll.x + delta.x, _gridX), GiMath.Mod(_scroll.y + delta.y, _gridY), GiMath.Mod(_scroll.z + delta.z, _gridZ));
            if (_resetProbes) return;

            var keepMin = new Vector3Int(Math.Max(0, -delta.x), Math.Max(0, -delta.y), Math.Max(0, -delta.z));
            var keepMax = new Vector3Int(Math.Min(_gridX, _gridX - delta.x), Math.Min(_gridY, _gridY - delta.y), Math.Min(_gridZ, _gridZ - delta.z));
            BindStatic();
            SetGridUniforms();
            Invalidate(0, keepMin, keepMax);
            for (int y = 0; y < _gridY; ++y)
            for (int z = 0; z < _gridZ; ++z)
            {
                bool row = y < keepMin.y || y >= keepMax.y || z < keepMin.z || z >= keepMax.z;
                for (int x = 0; x < _gridX; ++x)
                    if (row || x < keepMin.x || x >= keepMax.x) _scheduler.Forget(Slot(x, y, z));
            }
        }

        private int Slot(int x, int y, int z) =>
            GiMath.Mod(x + _scroll.x, _gridX) + _gridX * (GiMath.Mod(z + _scroll.z, _gridZ) + _gridZ * GiMath.Mod(y + _scroll.y, _gridY));

        private void UpdateVoxels(in GiFrame frame, float now)
        {
            Vector3 extent = new Vector3(_gridX - 1, _gridY - 1, _gridZ - 1) * _spacing;
            bool move = !Volume.Valid;
            if (!move)
            {
                Vector3 low = _origin - Volume.Origin, high = Volume.Origin + VoxelVolume.Size - _origin - extent;
                Vector3 slack = Vector3.Max((VoxelVolume.Size - extent) * 0.25f, Vector3.one * 0.5f);
                slack = Vector3.Min(slack, new Vector3(4f, 2f, 4f));
                move = low.x < slack.x || low.y < slack.y || low.z < slack.z || high.x < slack.x || high.y < slack.y || high.z < slack.z;
            }
            if (!move && !_revoxelize && !frame.GeometryChanged || now < _retryVoxels)
            {
                _revoxelize |= frame.GeometryChanged;
                return;
            }

            Vector3 target = move ? SnapVolume(_origin + extent * 0.5f - VoxelVolume.Size * 0.5f) : Volume.Origin;
            bool edited = _revoxelize || frame.GeometryChanged;
            if (!Volume.Rebuild(frame.Source, target, frame.NewBoard))
            {
                _revoxelize = true;
                _retryVoxels = now + 0.1f;
                return;
            }
            _revoxelize = false;
            BindStatic();
            SetGridUniforms();
            if (!_resetProbes && edited) Invalidate(1, default, default);
            _classified = false;
        }

        private static Vector3 SnapVolume(Vector3 v)
        {
            const float step = VoxelVolume.CellSize * 4f;   // whole coarse blocks
            return new Vector3(Mathf.Round(v.x / step) * step, Mathf.Round(v.y / step) * step, Mathf.Round(v.z / step) * step);
        }

        /// <summary>Rebuilds voxels and probes from scratch.</summary>
        public void Restart() => _revoxelize = _resetProbes = true;

        // ---------------------------------------------------------------------------------------
        // Probes
        // ---------------------------------------------------------------------------------------

        private void Invalidate(int mode, Vector3Int keepMin, Vector3Int keepMax)
        {
            SetInts(IdKeepMin, keepMin.x, keepMin.y, keepMin.z, mode);
            SetInts(IdKeepMax, keepMax.x, keepMax.y, keepMax.z, 0);
            _shader.Dispatch(_invalidate, (_probes + 63) / 64, 1, 1);
            _classified = false;
        }

        private void FollowLight(double now)
        {
            // Sun, sky and settings light every probe at once.
            var sun = new Vector4(Lights.ToSun.x, Lights.ToSun.y, Lights.ToSun.z, Lights.SunActive ? 1f : 0f);
            float settings = _state.SunBounce + _state.SkyWeight * 7f + _state.TorchBounce * 53f + _state.MultiBounce * 401f;
            bool changed = settings != _settingsSeen || sun.w != _sunSeen.w || Vector3.Dot(sun, _sunSeen) < 0.9994f ||
                Differs(Lights.Sun, _sunColorSeen) || Differs(Lights.Sky + Lights.Equator + Lights.Ground, _skySeen);
            if (changed)
            {
                _settingsSeen = settings;
                _sunSeen = sun;
                _sunColorSeen = Lights.Sun;
                _skySeen = Lights.Sky + Lights.Equator + Lights.Ground;
                _scheduler.ForgetAll(3);
            }
            foreach (Bounds area in Lights.Changes) ForgetArea(area);
        }

        private static bool Differs(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) > 0.06f * (b.r + b.g + b.b) + 0.002f;

        private void ForgetArea(Bounds area)
        {
            Vector3 low = (area.min - _origin) / _spacing, high = (area.max - _origin) / _spacing;
            int x0 = Math.Max(0, Mathf.FloorToInt(low.x)), x1 = Math.Min(_gridX - 1, Mathf.CeilToInt(high.x));
            int y0 = Math.Max(0, Mathf.FloorToInt(low.y)), y1 = Math.Min(_gridY - 1, Mathf.CeilToInt(high.y));
            int z0 = Math.Max(0, Mathf.FloorToInt(low.z)), z1 = Math.Min(_gridZ - 1, Mathf.CeilToInt(high.z));
            for (int y = y0; y <= y1; ++y)
            for (int z = z0; z <= z1; ++z)
            for (int x = x0; x <= x1; ++x)
                _scheduler.Forget(Slot(x, y, z), 2);
        }

        /// <summary>Asks the GPU which probes the screen used and which of them stand near geometry.</summary>
        private void ExchangeMasks(double now)
        {
            if (!_classified)
            {
                _classified = true;
                _classifiedAt = now;
                _maskEpoch++;
                _shader.Dispatch(_classify, (ProbeScheduler.MaskWords + 15) / 16, 1, 1);
            }
            if (_maskPending || ++_maskFrame < MaskFrames) return;
            _maskFrame = 0;
            _maskPending = true;
            _requestEpoch = _maskEpoch;
            _requestProbes = _probes;
            _requestTime = _classifiedAt;
            AsyncGPUReadback.Request(_masks, _onMasks);
            _masks.SetData(_noProbes, 0, 0, ProbeScheduler.MaskWords);
            _masks.SetData(_noProbes, 0, ProbeScheduler.MaskWords * 3, 2);
        }

        private void OnMasks(AsyncGPUReadbackRequest request)
        {
            _maskPending = false;
            if (_disposed || request.hasError) return;
            NativeArray<uint> masks = request.GetData<uint>();
            uint seen = masks[ProbeScheduler.MaskWords * 3];
            SeenDistance = seen > 0u ? masks[ProbeScheduler.MaskWords * 3 + 1] * 0.01f / seen : (float?)null;
            if (_requestProbes != _probes || _resetProbes) return;
            _scheduler.SetVisible(masks);
            if (_readEpoch == _requestEpoch) return;
            _readEpoch = _requestEpoch;
            _scheduler.SetGeometry(masks, _requestTime);
        }

        private void TraceProbes(GiState state, double now)
        {
            LastBatch = _scheduler.Fill(_batch, state.ProbesPerFrame, now, GiMath.HistorySeconds(state.Stability));
            if (LastBatch == 0) return;
            _active.SetData(_batch, 0, 0, LastBatch);

            GiUtil.Vector(_shader, IdSunDirection, Lights.ToSun, state.SunBounce);
            GiUtil.Color(_shader, IdSunColor, Lights.Sun, Lights.SunActive ? 1f : 0f);
            GiUtil.Color(_shader, IdSkyColor, Lights.Sky, state.SkyWeight);
            GiUtil.Color(_shader, IdEquatorColor, Lights.Equator, state.TorchBounce);
            GiUtil.Color(_shader, IdGroundColor, Lights.Ground, state.MultiBounce);
            _shader.SetVector(IdProbeParams, new Vector4(state.NormalBias, state.ViewBias, state.ProbeRelocation ? 1f : 0f, 0f));
            SetInts(IdBatchParams, LastBatch, Mathf.Clamp(state.RaysPerProbe, 16, RayStride), Lights.Count, 0);
            _shader.Dispatch(_place, (LastBatch + 63) / 64, 1, 1);
            _shader.Dispatch(_distance, LastBatch, 1, 1);
            _shader.Dispatch(_light, LastBatch, 1, 1);
            _shader.Dispatch(_blend, LastBatch, 1, 1);
        }

        private void SetInts(int id, int x, int y, int z, int w)
        {
            _ints[0] = x; _ints[1] = y; _ints[2] = z; _ints[3] = w;
            _shader.SetInts(id, _ints);
        }

        private Vector4 AtlasInvSize => new Vector4(1f / (_perRow * 8), 1f / (_rows * 8), 1f / (_perRow * 16), 1f / (_rows * 16));

        private Vector4 SpacingVector => new Vector4(_spacing, _spacing, _spacing, Mathf.Sqrt(3f) * _spacing * 1.5f);

        private void SetGridUniforms()
        {
            GiUtil.Vector(_shader, IdGridOriginSize, Volume.Origin, VoxelVolume.CellSize);
            GiUtil.Vector(_shader, IdProbeOrigin, _origin, 0f);
            _shader.SetVector(IdProbeSpacing, SpacingVector);
            _shader.SetVector(IdAtlasInvSize, AtlasInvSize);
            SetInts(IdProbeGridDim, _gridX, _gridY, _gridZ, _probes);
            SetInts(IdAtlasLayout, _perRow, _rows, 0, 0);
            SetInts(IdScrollOffset, _scroll.x, _scroll.y, _scroll.z, 0);
        }

        private void BindStatic()
        {
            if (!_bindingsDirty) return;
            _bindingsDirty = false;
            foreach (int kernel in new[] { _invalidate, _classify, _place, _distance, _light, _blend })
            {
                _shader.SetBuffer(kernel, IdBits, Volume.Bits);
                _shader.SetBuffer(kernel, IdCoarse, Volume.Coarse);
                _shader.SetBuffer(kernel, IdActiveProbes, _active);
                _shader.SetBuffer(kernel, IdRotations, _rotations);
                _shader.SetBuffer(kernel, IdMasksRW, _masks);
                if (kernel == _light)
                {
                    _shader.SetBuffer(kernel, IdStatesRO, _states);
                    _shader.SetBuffer(kernel, IdRaysRW, _rays);
                }
                else
                {
                    _shader.SetBuffer(kernel, IdStatesRW, _states);
                    _shader.SetBuffer(kernel, IdRaysRO, _rays);
                }
            }
            _shader.SetBuffer(_light, IdAlbedo, Volume.Albedo);
            _shader.SetBuffer(_light, IdEmission, Volume.Emission);
            _shader.SetBuffer(_light, IdLights, Lights.Lights);
            _shader.SetBuffer(_light, IdClusterCounts, Lights.ClusterCounts);
            _shader.SetBuffer(_light, IdClusterIndices, Lights.ClusterIndices);
            _shader.SetTexture(_light, IdIrradianceRO, _irradiance);
            _shader.SetTexture(_light, IdDistanceRO, _distances);
            _shader.SetTexture(_distance, IdDistanceRW, _distances);
            _shader.SetTexture(_blend, IdIrradianceRW, _irradiance);

            _material.SetTexture(IdIrradiance, _irradiance);
            _material.SetTexture(IdDistance, _distances);
            _material.SetBuffer(IdStates, _states);
            _material.SetBuffer(IdBits, Volume.Bits);
            _material.SetBuffer(IdAlbedo, Volume.Albedo);
            _material.SetBuffer(IdEmission, Volume.Emission);
        }

        // ---------------------------------------------------------------------------------------
        // Screen
        // ---------------------------------------------------------------------------------------

        private void PrepareScreen(GiState state)
        {
            var screen = new Vector2Int(Math.Max(1, _camera.scaledPixelWidth), Math.Max(1, _camera.scaledPixelHeight));
            bool hdr = _camera.allowHDR;
            if (screen != _screen || hdr != _hdr || hdr && _hasAmbient && !_ambient.IsCreated())
            {
                _screen = screen;
                _hdr = hdr;
                _format = hdr ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.Default;
                _commandsDirty = true;
                GiUtil.Destroy(_ambient);
                _ambient = null;
                // In LDR the lighting buffer is encoded, so the ambient light is estimated instead.
                _hasAmbient = hdr && CreateAmbientCopy();
                _hasReflections = hdr && GraphicsSettings.GetShaderMode(BuiltinShaderType.DeferredReflections) != BuiltinShaderMode.Disabled;
            }

            Matrix4x4 invViewProj = _camera.cameraToWorldMatrix * GL.GetGPUProjectionMatrix(_camera.projectionMatrix, false).inverse;
            _material.SetMatrix(IdInvViewProj, invViewProj);
            _material.SetVector(IdProbeOrigin, _origin);
            _material.SetVector(IdProbeSpacing, SpacingVector);
            _material.SetVector(IdProbeGridDim, new Vector4(_gridX, _gridY, _gridZ, _probes));
            _material.SetVector(IdAtlasLayout, new Vector4(_perRow, _rows, 0f, 0f));
            _material.SetVector(IdAtlasInvSize, AtlasInvSize);
            _material.SetVector(IdScrollOffset, new Vector4(_scroll.x, _scroll.y, _scroll.z, 0f));
            GiUtil.Color(_material, IdVanillaSky, Lights.Sky, Mathf.Max(1f, RenderSettings.ambientIntensity));
            GiUtil.Color(_material, IdVanillaEquator, Lights.Equator, 1f);
            GiUtil.Color(_material, IdVanillaGround, Lights.Ground, 1f);
            _material.SetVector(IdCompositeParams, new Vector4(state.GiIntensity, 1f - state.IndoorDarkness, state.NormalBias, state.ViewBias));
            var view = state.HoldBefore ? DebugViewMode.Before : state.DebugView;
            if (view != _view)
            {
                _view = view;
                _commandsDirty = true;
            }
            bool hidden = view == DebugViewMode.Before;
            _material.SetVector(IdDebugParams, ViewParams(hidden ? view : DebugViewMode.Final));
            Volume.SetFeedbackUniforms(screen.x, screen.y, state.ScreenColors);
            if (!_commandsDirty) return;
            _commandsDirty = false;

            _captureCmd.Clear();
            if (_hasAmbient)
            {
                _material.SetTexture(IdAmbientCopy, _ambient);
                _captureCmd.Blit(BuiltinRenderTextureType.CameraTarget, _ambient);
                _captureCmd.SetRenderTarget(_ambient);
                _captureCmd.DrawProcedural(Matrix4x4.identity, _material, PassCaptureOcclusion, MeshTopology.Triangles, 6, 1);
                _captureCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }
            _compositeCmd.Clear();
            _compositeCmd.GetTemporaryRT(IdSceneCopy, screen.x, screen.y, 0, FilterMode.Point, _format);
            _compositeCmd.Blit(BuiltinRenderTextureType.CameraTarget, IdSceneCopy);
            Volume.RecordFeedback(_compositeCmd, screen.x, screen.y, _masks);
            if (_hasReflections)
            {
                _compositeCmd.GetTemporaryRT(IdReflectionCopy, screen.x, screen.y, 0, FilterMode.Point, _format);
                _compositeCmd.Blit(BuiltinRenderTextureType.Reflections, IdReflectionCopy);
                _compositeCmd.SetRenderTarget(_screenTargets, BuiltinRenderTextureType.CameraTarget);
            }
            else _compositeCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            _compositeCmd.DrawProcedural(Matrix4x4.identity, _material, PassComposite, MeshTopology.Triangles, 6, 1);
            _compositeCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            CompositeRecorded?.Invoke(_compositeCmd, screen);
            _compositeCmd.ReleaseTemporaryRT(IdSceneCopy);
            if (_hasReflections) _compositeCmd.ReleaseTemporaryRT(IdReflectionCopy);

            _viewCmd.Clear();
            if (_view == DebugViewMode.Final || hidden) return;
            _viewBlock.SetVector(IdDebugParams, ViewParams(_view));
            _viewCmd.GetTemporaryRT(IdSceneCopy, screen.x, screen.y, 0, FilterMode.Point, _format);
            _viewCmd.Blit(BuiltinRenderTextureType.CameraTarget, IdSceneCopy);
            _viewCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            _viewCmd.DrawProcedural(Matrix4x4.identity, _material, PassComposite, MeshTopology.Triangles, 6, 1, _viewBlock);
            _viewCmd.ReleaseTemporaryRT(IdSceneCopy);
        }

        /// <summary>The value of _TSVGI_DebugParams that draws a view.</summary>
        public Vector4 ViewParams(DebugViewMode view) => new Vector4((int)view, _hasAmbient ? 1f : 0f, _hasReflections ? 1f : 0f, 0f);

        /// <summary>Lets diagnostics append passes while the scene copy still exists.</summary>
        public event Action<CommandBuffer, Vector2Int> CompositeRecorded;

        public void RecordAgain() => _commandsDirty = true;

        private bool CreateAmbientCopy()
        {
            _ambient = new RenderTexture(_screen.x, _screen.y, 0, _format, RenderTextureReadWrite.Linear)
            {
                name = "TSVoxelGI Ambient",
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (_ambient.Create()) return true;
            GiUtil.Destroy(_ambient);
            _ambient = null;
            _warn?.Invoke($"No video memory for a {_screen.x}x{_screen.y} ambient copy. Ambient light is estimated.");
            return false;
        }

        private void Attach(Camera camera)
        {
            if (_camera == camera) return;
            Detach();
            _camera = camera;
            if (camera == null) return;
            camera.depthTextureMode |= DepthTextureMode.Depth;
            camera.AddCommandBuffer(CameraEvent.BeforeReflections, _captureCmd);
            camera.AddCommandBuffer(CameraEvent.AfterFinalPass, _compositeCmd);
            // The game adds reflections and fog in between. A debug view must not show them.
            camera.AddCommandBuffer(CameraEvent.AfterImageEffectsOpaque, _viewCmd);
            _commandsDirty = true;
        }

        public void Detach()
        {
            if (_camera != null)
            {
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _captureCmd);
                _camera.RemoveCommandBuffer(CameraEvent.AfterFinalPass, _compositeCmd);
                _camera.RemoveCommandBuffer(CameraEvent.AfterImageEffectsOpaque, _viewCmd);
            }
            _camera = null;
            SeenDistance = null;
            _captureCmd.Clear();
            _compositeCmd.Clear();
            _viewCmd.Clear();
            _commandsDirty = true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
            _captureCmd.Release();
            _compositeCmd.Release();
            _viewCmd.Release();
            Volume?.Dispose();
            Lights.Dispose();
            _active?.Release();
            _rotations?.Release();
            _rays?.Release();
            _masks?.Release();
            _states?.Release();
            GiUtil.Destroy(_irradiance);
            GiUtil.Destroy(_distances);
            GiUtil.Destroy(_ambient);
            GiUtil.Destroy(_material);
            GiUtil.Destroy(_shader);
        }
    }
}

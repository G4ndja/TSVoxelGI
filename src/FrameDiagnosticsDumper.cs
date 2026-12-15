using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TSVoxelGIprototipe
{
    /// <summary>
    /// On-demand one-click GPU Frame Diagnostics Dumper (zero steady-state GPU/GC cost when idle).
    /// Captures exact linear float32 GBuffer0/1/2, BeforeReflections ambient + Pre-AO vs Post-AO,
    /// SceneBeforeGI, Final, GIOnly, GeoNormal, Confidence, Voxels, horizontal/vertical voxel slices,
    /// nearest 27 probes' octahedral irradiance/distance tiles + JSON telemetry, AND a 60-frame
    /// per-probe temporal flicker trace of the 8 probes surrounding the target pixel.
    /// </summary>
    internal sealed class FrameDiagnosticsDumper : IDisposable
    {
        public const int TraceFrameTarget = 60;
        private const int PassComposite = 3;
        private const int PassDiagCapture = 7;

        private static readonly int IdDiagChannel = Shader.PropertyToID("_TSVGI_DiagChannel");
        private static readonly int IdDebugParams = Shader.PropertyToID("_TSVGI_DebugParams");

        private static readonly string[] DirNames = { "+X", "-X", "+Y", "-Y", "+Z", "-Z" };
        private static readonly Vector3[] CardinalDirs =
        {
            Vector3.right, Vector3.left,
            Vector3.up, Vector3.down,
            Vector3.forward, Vector3.back
        };
        private static readonly string[] FaceNames = { "+X", "-X", "+Y", "-Y", "+Z", "-Z" };

        private enum State
        {
            Idle = 0,
            PendingFrame0 = 1,
            ArmedFrame0 = 2,
            RecordingTrace = 3
        }

        private readonly ManualLogSource _log;
        private State _state = State.Idle;
        private bool _useCursorPixel;
        private Vector2 _cursorScreenPos;
        private string _dumpDir;

        // Temporary Frame-0 capture RenderTextures (allocated for 1 frame only, then destroyed)
        private int _capW;
        private int _capH;
        private RenderTexture _rtGb0;
        private RenderTexture _rtGb1;
        private RenderTexture _rtGb2;
        private RenderTexture _rtAmb;
        private RenderTexture _rtScene;
        private RenderTexture _rtWorldDepth;
        private RenderTexture _rtGeoNormal;
        private RenderTexture _rtGiOnly;
        private RenderTexture _rtFinal;
        private RenderTexture _rtConfidence;
        private RenderTexture _rtVoxels;
        private MaterialPropertyBlock[] _diagMpbs;

        // 60-frame flicker trace state (lightweight, only active during recording)
        private readonly int[] _trackedProbeIndices = new int[8];
        private readonly Vector3Int[] _trackedGridCoords = new Vector3Int[8];
        private readonly Vector3Int[] _trackedStorageCoords = new Vector3Int[8];
        private readonly bool[] _trackedTracedThisFrame = new bool[8];
        private readonly float[] _trackedRetentionThisFrame = new float[8];
        private readonly Vector4[] _singleStateRead = new Vector4[1];
        private readonly List<SceneLightCollector.DiagLightEntry> _traceLightScratch = new List<SceneLightCollector.DiagLightEntry>(64);
        private readonly List<TraceFrameRecord> _traceFrames = new List<TraceFrameRecord>(TraceFrameTarget);
        private Vector3 _traceTargetWorldPos;
        private Vector3 _traceProbeOrigin;
        private Vector3Int _traceScrollOffset;
        private Vector3Int _traceProbeDim;
        private int _traceProbesPerRow;
        private float _traceSpacing;
        private RenderTexture _traceIrrCopyRt;
        private RenderTexture _traceIrrFloatRt;
        private RenderTexture _traceDistCopyRt;
        private RenderTexture _traceDistFloatRt;
        private Texture2D _traceIrrTex;
        private Texture2D _traceDistTex;
        private int _traceFramesCaptured;
        private bool _disposed;

        private struct TraceProbeSample
        {
            public bool Traced;
            public float Retention;
            public Vector4 State;
            public float MeanLuma;
            public Vector3 IrrPosY;
            public Vector3 IrrNegY;
            public Vector3 IrrPosX;
            public Vector3 IrrNegX;
            public Vector3 IrrPosZ;
            public Vector3 IrrNegZ;
            public float DistMeanAvg;
            public float DistMinMean;
        }

        private struct TraceFrameRecord
        {
            public int FrameIndex;
            public double UnscaledTime;
            public Color SunLinear;
            public Color SkyLinear;
            public float NearestLightPower;
            public float NearestLightDist;
            public TraceProbeSample[] Probes;
        }

        internal struct SnapshotContext
        {
            public Camera Camera;
            public GiState GiState;
            public Voxelizer Voxelizer;
            public SceneLightCollector Lights;
            public RenderTexture IrrAtlas;
            public RenderTexture DistAtlas;
            public ComputeBuffer ProbeStates;
            public Vector3 LastFocus;
            public Vector3 ProbeOrigin;
            public Vector3Int ProbeDim;
            public Vector3Int ScrollOffset;
            public int ProbesPerRow;
            public int ProbeRows;
            public float Spacing;
            public bool HasExactAmbient;
            public bool HasLightBaseline;
        }

        public bool IsPendingFrame0 => _state == State.PendingFrame0;
        public bool IsArmedFrame0 => _state == State.ArmedFrame0;
        public bool IsRecordingTrace => _state == State.RecordingTrace;
        public bool IsBusy => _state != State.Idle;

        public FrameDiagnosticsDumper(ManualLogSource log)
        {
            _log = log;
        }

        public bool RequestDump(bool useCursor, Vector2 cursorScreenPos, GiState giState)
        {
            if (_disposed || _state != State.Idle)
                return false;

            _useCursorPixel = useCursor;
            _cursorScreenPos = cursorScreenPos;
            _state = State.PendingFrame0;
            if (giState != null)
            {
                giState.DiagRecording = true;
                giState.DiagTraceFrame = 0;
                giState.DiagTraceTotal = TraceFrameTarget;
                giState.DiagStatusMessage = giState.Russian ? "Захват кадра..." : "Capturing frame...";
                giState.DiagStatusUntil = Time.unscaledTime + 15f;
            }
            return true;
        }

        public void RecordFrame0IntoCommandBuffer(
            CommandBuffer cmd,
            Material material,
            int screenW,
            int screenH,
            bool hasExactAmbient,
            bool hasLightBaseline)
        {
            if (_state != State.PendingFrame0 || material == null)
                return;

            ReleaseFrame0Rts();

            // Cap diagnostic capture width to 960px (crisp 16:9 960x540, fast readback, tiny PNGs)
            float scale = screenW > 960 ? (960f / screenW) : 1f;
            _capW = Mathf.Clamp(Mathf.RoundToInt(screenW * scale), 64, 960);
            _capH = Mathf.Clamp(Mathf.RoundToInt(screenH * scale), 64, 540);

            try
            {
                _rtGb0 = CreateFloatRt("TSVGI_Diag_GB0", _capW, _capH);
                _rtGb1 = CreateFloatRt("TSVGI_Diag_GB1", _capW, _capH);
                _rtGb2 = CreateFloatRt("TSVGI_Diag_GB2", _capW, _capH);
                _rtAmb = CreateFloatRt("TSVGI_Diag_Amb", _capW, _capH);
                _rtScene = CreateFloatRt("TSVGI_Diag_Scene", _capW, _capH);
                _rtWorldDepth = CreateFloatRt("TSVGI_Diag_WorldDepth", _capW, _capH);
                _rtGeoNormal = CreateFloatRt("TSVGI_Diag_GeoNormal", _capW, _capH);
                _rtGiOnly = CreateFloatRt("TSVGI_Diag_GIOnly", _capW, _capH);
                _rtFinal = CreateFloatRt("TSVGI_Diag_Final", _capW, _capH);
                _rtConfidence = CreateFloatRt("TSVGI_Diag_Conf", _capW, _capH);
                _rtVoxels = CreateFloatRt("TSVGI_Diag_Voxels", _capW, _capH);

                if (_diagMpbs == null)
                {
                    _diagMpbs = new MaterialPropertyBlock[11];
                    for (int i = 0; i < _diagMpbs.Length; ++i)
                        _diagMpbs[i] = new MaterialPropertyBlock();
                }

                // Pass 7 channels 0..5 (GBuffer0/1/2, AmbientCopy, SceneCopy, WorldPos+RawDepth)
                RecordDiagPass(cmd, material, _rtGb0, _diagMpbs[0], 0f);
                RecordDiagPass(cmd, material, _rtGb1, _diagMpbs[1], 1f);
                RecordDiagPass(cmd, material, _rtGb2, _diagMpbs[2], 2f);
                RecordDiagPass(cmd, material, _rtAmb, _diagMpbs[3], 3f);
                RecordDiagPass(cmd, material, _rtScene, _diagMpbs[4], 4f);
                RecordDiagPass(cmd, material, _rtWorldDepth, _diagMpbs[5], 5f);

                // Pass 3 views (Final=0, GIOnly=1, Voxels=2, Confidence=4, GeoNormal=5)
                RecordCompositeView(cmd, material, _rtFinal, 0f, _diagMpbs[6], hasExactAmbient, hasLightBaseline);
                RecordCompositeView(cmd, material, _rtGiOnly, 1f, _diagMpbs[7], hasExactAmbient, hasLightBaseline);
                RecordCompositeView(cmd, material, _rtVoxels, 2f, _diagMpbs[8], hasExactAmbient, hasLightBaseline);
                RecordCompositeView(cmd, material, _rtConfidence, 4f, _diagMpbs[9], hasExactAmbient, hasLightBaseline);
                RecordCompositeView(cmd, material, _rtGeoNormal, 5f, _diagMpbs[10], hasExactAmbient, hasLightBaseline);

                cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                _state = State.ArmedFrame0;
            }
            catch (Exception ex)
            {
                _log?.LogError($"Failed to arm Frame Diagnostics capture: {ex}");
                ReleaseFrame0Rts();
                _state = State.Idle;
            }
        }

        private static void RecordDiagPass(
            CommandBuffer cmd, Material mat, RenderTexture target,
            MaterialPropertyBlock mpb, float channelVal)
        {
            mpb.Clear();
            mpb.SetFloat(IdDiagChannel, channelVal);
            cmd.SetRenderTarget(target);
            cmd.DrawProcedural(Matrix4x4.identity, mat, PassDiagCapture, MeshTopology.Triangles, 6, 1, mpb);
        }

        private static void RecordCompositeView(
            CommandBuffer cmd, Material mat, RenderTexture target, float debugMode,
            MaterialPropertyBlock mpb, bool hasExactAmbient, bool hasLightBaseline)
        {
            mpb.Clear();
            mpb.SetVector(IdDebugParams, new Vector4(debugMode, hasExactAmbient ? 1f : 0f, hasLightBaseline ? 1f : 0f, 0f));
            cmd.SetRenderTarget(target);
            cmd.DrawProcedural(Matrix4x4.identity, mat, PassComposite, MeshTopology.Triangles, 6, 1, mpb);
        }

        public void NotifyBatchTraced(uint probeIndex, float retention)
        {
            if (_state != State.RecordingTrace)
                return;

            int idx = (int)probeIndex;
            for (int i = 0; i < 8; ++i)
            {
                if (_trackedProbeIndices[i] == idx)
                {
                    _trackedTracedThisFrame[i] = true;
                    _trackedRetentionThisFrame[i] = retention;
                }
            }
        }

        public void OnGridResetOrDisposed(GiState giState)
        {
            if (_state == State.RecordingTrace && _traceFrames.Count > 0)
            {
                SaveFlickerTrace(giState, interrupted: true);
            }
            ReleaseFrame0Rts();
            ReleaseTraceResources();
            _state = State.Idle;
            if (giState != null)
                giState.DiagRecording = false;
        }

        public bool OnCameraPostRender(in SnapshotContext ctx)
        {
            if (_state == State.ArmedFrame0)
            {
                CompleteFrame0Capture(ctx);
                return true; // Caller should mark _cmdDirty = true to strip Frame-0 capture commands
            }

            if (_state == State.RecordingTrace)
            {
                CaptureTraceFrame(ctx);
                return false;
            }

            return false;
        }

        private void CompleteFrame0Capture(in SnapshotContext ctx)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            _dumpDir = Path.Combine(Paths.ConfigPath, "TSVoxelGIprototipe_Dumps", stamp);

            try
            {
                Directory.CreateDirectory(_dumpDir);

                // 1. Read back Frame-0 HDR float32 render targets
                Color[] pxGb0 = ReadFloatRt(_rtGb0);
                Color[] pxGb1 = ReadFloatRt(_rtGb1);
                Color[] pxGb2 = ReadFloatRt(_rtGb2);
                Color[] pxAmb = ReadFloatRt(_rtAmb);
                Color[] pxScene = ReadFloatRt(_rtScene);
                Color[] pxWorldDepth = ReadFloatRt(_rtWorldDepth);
                Color[] pxGeoN = ReadFloatRt(_rtGeoNormal);
                Color[] pxGiOnly = ReadFloatRt(_rtGiOnly);
                Color[] pxFinal = ReadFloatRt(_rtFinal);
                Color[] pxConf = ReadFloatRt(_rtConfidence);
                Color[] pxVoxScr = ReadFloatRt(_rtVoxels);

                // 2. Read back GPU Voxel + Probe buffers
                uint[] voxelBits = new uint[Voxelizer.VoxelCount / 32];
                uint[] voxelAlbedo = new uint[Voxelizer.VoxelCount];
                uint[] surfaceLight = new uint[Voxelizer.VoxelCount];
                ctx.Voxelizer.VoxelBits.GetData(voxelBits);
                ctx.Voxelizer.VoxelAlbedo.GetData(voxelAlbedo);
                ctx.Voxelizer.SurfaceLight.GetData(surfaceLight);

                int probeCount = ctx.ProbeDim.x * ctx.ProbeDim.y * ctx.ProbeDim.z;
                Vector4[] probeStates = new Vector4[probeCount];
                ctx.ProbeStates.GetData(probeStates);

                Color[] irrPixels = ReadAtlasAsFloat(ctx.IrrAtlas, out int irrW, out int irrH);
                Color[] distPixels = ReadAtlasAsFloat(ctx.DistAtlas, out int distW, out int distH);

                // 3. Determine primary target world position (cursor pixel -> screen center -> focus)
                Vector2 cursorUv = new Vector2(
                    Mathf.Clamp01(_cursorScreenPos.x / Mathf.Max(1f, Screen.width)),
                    Mathf.Clamp01(_cursorScreenPos.y / Mathf.Max(1f, Screen.height)));

                Vector3 cursorWorldPos = Vector3.zero;
                bool hasCursorHit = _useCursorPixel && TrySampleWorldPos(pxWorldDepth, _capW, _capH, cursorUv, out cursorWorldPos);
                bool hasCenterHit = TrySampleWorldPos(pxWorldDepth, _capW, _capH, new Vector2(0.5f, 0.5f), out Vector3 centerWorldPos);

                Vector3 targetWorldPos = hasCursorHit ? cursorWorldPos : (hasCenterHit ? centerWorldPos : ctx.LastFocus);
                string targetSource = hasCursorHit ? "cursor" : (hasCenterHit ? "screen_center" : "camera_focus");

                // 4. Write all screen-space diagnostic PNGs
                SaveHdrPng(Path.Combine(_dumpDir, "01_SceneBeforeGI.png"), pxScene, _capW, _capH);
                SaveHdrPng(Path.Combine(_dumpDir, "02_FinalAfterGI.png"), pxFinal, _capW, _capH);
                SaveHdrPng(Path.Combine(_dumpDir, "03_GIOnly.png"), pxGiOnly, _capW, _capH);
                SaveLinearSrgbPng(Path.Combine(_dumpDir, "04_GBuffer0_Albedo.png"), pxGb0, _capW, _capH);
                SaveAoComparisonPng(Path.Combine(_dumpDir, "05_AO_Pre_Post_SSAO.png"), pxAmb, pxGb0, _capW, _capH);
                SaveSpecSmoothPng(Path.Combine(_dumpDir, "06_GBuffer1_Spec_Smooth.png"), pxGb1, _capW, _capH);
                SaveRaw01Png(Path.Combine(_dumpDir, "07_GBuffer2_ShadingNormal.png"), pxGb2, _capW, _capH);
                SaveRaw01Png(Path.Combine(_dumpDir, "08_GeoNormal.png"), pxGeoN, _capW, _capH);
                SaveHdrPng(Path.Combine(_dumpDir, "09_AmbientBeforeRefl.png"), pxAmb, _capW, _capH);
                SaveRaw01Png(Path.Combine(_dumpDir, "10_Confidence.png"), pxConf, _capW, _capH);
                SaveLinearSrgbPng(Path.Combine(_dumpDir, "11_VoxelsScreen.png"), pxVoxScr, _capW, _capH);

                // 5. Write Horizontal & Vertical Voxel Cross-Sections with Probes + SurfaceLight overlay
                SaveHorizontalVoxelSlicesPng(
                    Path.Combine(_dumpDir, "12_VoxelSlices_Horiz.png"),
                    voxelBits, voxelAlbedo, surfaceLight, probeStates,
                    ctx.Voxelizer.GridOrigin, ctx.ProbeOrigin, ctx.ProbeDim, ctx.ScrollOffset, ctx.Spacing, targetWorldPos);

                SaveVerticalVoxelSlicesPng(
                    Path.Combine(_dumpDir, "13_VoxelSlices_Vert.png"),
                    voxelBits, voxelAlbedo, surfaceLight, probeStates,
                    ctx.Voxelizer.GridOrigin, ctx.ProbeOrigin, ctx.ProbeDim, ctx.ScrollOffset, ctx.Spacing, targetWorldPos);

                // 6. Write 3x3x3 Local Probes Irradiance + Distance Atlas Contact Sheet
                SaveLocalProbesAtlasPng(
                    Path.Combine(_dumpDir, "14_Probes_Local_IrrDist.png"),
                    irrPixels, irrW, irrH, distPixels, distW, distH, probeStates,
                    ctx.ProbeOrigin, ctx.ProbeDim, ctx.ScrollOffset, ctx.ProbesPerRow, ctx.Spacing, targetWorldPos);

                // 7. Write complete JSON telemetry
                WriteTelemetryJson(
                    Path.Combine(_dumpDir, "telemetry.json"),
                    ctx, targetWorldPos, targetSource, cursorUv, hasCursorHit,
                    pxGb0, pxGb1, pxGb2, pxAmb, pxScene, pxWorldDepth, pxGeoN, pxGiOnly, pxFinal, pxConf,
                    voxelBits, voxelAlbedo, surfaceLight, probeStates, irrPixels, irrW, irrH, distPixels, distW, distH);

                try { GUIUtility.systemCopyBuffer = _dumpDir; } catch { }
                _log?.LogInfo($"[Diagnostics] Frame-0 dump saved to: {_dumpDir} (path copied to clipboard). Recording {TraceFrameTarget}-frame flicker trace...");

                // 8. Begin lightweight 60-frame flicker trace on the 8 probes surrounding targetWorldPos
                StartFlickerTrace(ctx, targetWorldPos);
            }
            catch (Exception ex)
            {
                _log?.LogError($"[Diagnostics] Frame-0 capture failed: {ex}");
                if (ctx.GiState != null)
                {
                    ctx.GiState.DiagRecording = false;
                    ctx.GiState.DiagStatusMessage = ctx.GiState.Russian ? "Ошибка дампа (см. лог)" : "Dump failed (see log)";
                    ctx.GiState.DiagStatusUntil = Time.unscaledTime + 6f;
                }
                _state = State.Idle;
            }
            finally
            {
                ReleaseFrame0Rts();
            }
        }

        private void StartFlickerTrace(in SnapshotContext ctx, Vector3 targetWorldPos)
        {
            ReleaseTraceResources();
            _traceFrames.Clear();
            _traceFramesCaptured = 0;
            _traceTargetWorldPos = targetWorldPos;
            _traceProbeOrigin = ctx.ProbeOrigin;
            _traceScrollOffset = ctx.ScrollOffset;
            _traceProbeDim = ctx.ProbeDim;
            _traceProbesPerRow = ctx.ProbesPerRow;
            _traceSpacing = ctx.Spacing;

            Vector3 rel = (targetWorldPos - ctx.ProbeOrigin) / ctx.Spacing;
            Vector3Int baseCoord = new Vector3Int(
                Mathf.Clamp(Mathf.FloorToInt(rel.x), 0, ctx.ProbeDim.x - 2),
                Mathf.Clamp(Mathf.FloorToInt(rel.y), 0, ctx.ProbeDim.y - 2),
                Mathf.Clamp(Mathf.FloorToInt(rel.z), 0, ctx.ProbeDim.z - 2));

            for (int i = 0; i < 8; ++i)
            {
                Vector3Int gc = new Vector3Int(baseCoord.x + (i & 1), baseCoord.y + ((i >> 1) & 1), baseCoord.z + ((i >> 2) & 1));
                Vector3Int sc = ToroidalMod(gc + ctx.ScrollOffset, ctx.ProbeDim);
                _trackedGridCoords[i] = gc;
                _trackedStorageCoords[i] = sc;
                _trackedProbeIndices[i] = StorageCoordToProbeIndex(sc, ctx.ProbeDim);
                _trackedTracedThisFrame[i] = false;
                _trackedRetentionThisFrame[i] = 0f;
            }

            try
            {
                _traceIrrCopyRt = CreateRawRt("TSVGI_TraceIrrCopy", 64, 8, ctx.IrrAtlas.format);
                _traceIrrFloatRt = CreateFloatRt("TSVGI_TraceIrrFloat", 64, 8);
                _traceDistCopyRt = CreateRawRt("TSVGI_TraceDistCopy", 128, 16, ctx.DistAtlas.format);
                _traceDistFloatRt = CreateFloatRt("TSVGI_TraceDistFloat", 128, 16);
                _traceIrrTex = new Texture2D(64, 8, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
                _traceDistTex = new Texture2D(128, 16, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };

                _state = State.RecordingTrace;
                if (ctx.GiState != null)
                {
                    ctx.GiState.DiagRecording = true;
                    ctx.GiState.DiagTraceFrame = 0;
                    ctx.GiState.DiagTraceTotal = TraceFrameTarget;
                }
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[Diagnostics] Could not start 60-frame flicker trace: {ex.Message}");
                ReleaseTraceResources();
                _state = State.Idle;
                if (ctx.GiState != null)
                {
                    ctx.GiState.DiagRecording = false;
                    ctx.GiState.DiagStatusMessage = ctx.GiState.Russian
                        ? $"Дамп сохранён (путь скопирован): {Path.GetFileName(_dumpDir)}"
                        : $"Dump saved (path copied): {Path.GetFileName(_dumpDir)}";
                    ctx.GiState.DiagStatusUntil = Time.unscaledTime + 8f;
                }
            }
        }

        private void CaptureTraceFrame(in SnapshotContext ctx)
        {
            try
            {
                // Stop early if probe grid shifted or resized mid-trace
                if (ctx.ProbeDim != _traceProbeDim || ctx.ScrollOffset != _traceScrollOffset ||
                    ctx.ProbesPerRow != _traceProbesPerRow || (ctx.ProbeOrigin - _traceProbeOrigin).sqrMagnitude > 1e-4f)
                {
                    SaveFlickerTrace(ctx.GiState, interrupted: true);
                    ReleaseTraceResources();
                    _state = State.Idle;
                    return;
                }

                // Copy only the 8 tracked probes' 8x8 irradiance & 16x16 distance tiles (~40 KB total!)
                for (int i = 0; i < 8; ++i)
                {
                    int pIdx = _trackedProbeIndices[i];
                    int ty = pIdx / _traceProbesPerRow;
                    int tx = pIdx - ty * _traceProbesPerRow;

                    // Verified on D3D11 RTX 4070 SUPER: UAV tile row ty maps directly to y = ty * tileSize
                    // in both Graphics.CopyTexture and Graphics.Blit + ReadPixels.
                    Graphics.CopyTexture(ctx.IrrAtlas, 0, 0, tx * 8, ty * 8, 8, 8, _traceIrrCopyRt, 0, 0, i * 8, 0);
                    Graphics.CopyTexture(ctx.DistAtlas, 0, 0, tx * 16, ty * 16, 16, 16, _traceDistCopyRt, 0, 0, i * 16, 0);
                }

                Graphics.Blit(_traceIrrCopyRt, _traceIrrFloatRt);
                Graphics.Blit(_traceDistCopyRt, _traceDistFloatRt);

                Color[] irrPx = ReadFloatRtInto(_traceIrrFloatRt, _traceIrrTex);
                Color[] distPx = ReadFloatRtInto(_traceDistFloatRt, _traceDistTex);

                // Find nearest light power/distance to spot native TaleSpire light flicker
                ctx.Lights.ExportActiveLights(_traceLightScratch);
                float nearestDistSq = float.MaxValue;
                float nearestPower = 0f;
                for (int li = 0; li < _traceLightScratch.Count; ++li)
                {
                    Vector4 pr = _traceLightScratch[li].PositionRange;
                    float dx = pr.x - _traceTargetWorldPos.x;
                    float dy = pr.y - _traceTargetWorldPos.y;
                    float dz = pr.z - _traceTargetWorldPos.z;
                    float d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 < nearestDistSq)
                    {
                        nearestDistSq = d2;
                        Vector4 ci = _traceLightScratch[li].ColorIntensity;
                        nearestPower = Mathf.Max(ci.x, Mathf.Max(ci.y, ci.z)) * ci.w;
                    }
                }

                var samples = new TraceProbeSample[8];
                for (int i = 0; i < 8; ++i)
                {
                    ctx.ProbeStates.GetData(_singleStateRead, 0, _trackedProbeIndices[i], 1);

                    Vector3[] dirs = new Vector3[6];
                    float lumaSum = 0f;
                    for (int d = 0; d < 6; ++d)
                    {
                        Color raw = SampleOctTile(irrPx, 64, 8, i * 8, 0, 6, CardinalDirs[d]);
                        Vector3 lin = DecodeIrradiance(raw);
                        dirs[d] = lin;
                        lumaSum += Luma(lin);
                    }

                    float distSum = 0f;
                    float distMin = float.MaxValue;
                    for (int d = 0; d < 6; ++d)
                    {
                        Color dm = SampleOctTile(distPx, 128, 16, i * 16, 0, 14, CardinalDirs[d]);
                        distSum += dm.r;
                        if (dm.r < distMin) distMin = dm.r;
                    }

                    samples[i] = new TraceProbeSample
                    {
                        Traced = _trackedTracedThisFrame[i],
                        Retention = _trackedRetentionThisFrame[i],
                        State = _singleStateRead[0],
                        MeanLuma = lumaSum / 6f,
                        IrrPosX = dirs[0],
                        IrrNegX = dirs[1],
                        IrrPosY = dirs[2],
                        IrrNegY = dirs[3],
                        IrrPosZ = dirs[4],
                        IrrNegZ = dirs[5],
                        DistMeanAvg = distSum / 6f,
                        DistMinMean = distMin < 1e9f ? distMin : 0f
                    };

                    _trackedTracedThisFrame[i] = false;
                    _trackedRetentionThisFrame[i] = 0f;
                }

                _traceFrames.Add(new TraceFrameRecord
                {
                    FrameIndex = _traceFramesCaptured,
                    UnscaledTime = Time.unscaledTimeAsDouble,
                    SunLinear = ctx.Lights.SunLinearColor,
                    SkyLinear = ctx.Lights.AmbientSkyLinear,
                    NearestLightPower = nearestPower,
                    NearestLightDist = nearestDistSq < 1e12f ? Mathf.Sqrt(nearestDistSq) : -1f,
                    Probes = samples
                });

                _traceFramesCaptured++;
                if (ctx.GiState != null)
                    ctx.GiState.DiagTraceFrame = _traceFramesCaptured;

                if (_traceFramesCaptured >= TraceFrameTarget)
                {
                    SaveFlickerTrace(ctx.GiState, interrupted: false);
                    ReleaseTraceResources();
                    _state = State.Idle;
                }
            }
            catch (Exception ex)
            {
                _log?.LogError($"[Diagnostics] Flicker trace frame failed: {ex}");
                if (_traceFrames.Count > 0)
                    SaveFlickerTrace(ctx.GiState, interrupted: true);
                ReleaseTraceResources();
                _state = State.Idle;
                if (ctx.GiState != null)
                    ctx.GiState.DiagRecording = false;
            }
        }

        private void SaveFlickerTrace(GiState giState, bool interrupted)
        {
            if (string.IsNullOrEmpty(_dumpDir))
                return;

            try
            {
                string path = Path.Combine(_dumpDir, "flicker_trace.json");
                var sb = new StringBuilder(32768);
                sb.Append("{\n");
                AppendKv(sb, 1, "framesCaptured", _traceFrames.Count, true);
                AppendKv(sb, 1, "targetFrames", TraceFrameTarget, true);
                AppendKv(sb, 1, "interrupted", interrupted, true);
                AppendVec3(sb, 1, "targetWorldPos", _traceTargetWorldPos, true);

                // Per-probe stability summary right at the top for instant diagnosis
                sb.Append("  \"probeSummary\": [\n");
                for (int p = 0; p < 8; ++p)
                {
                    float minL = float.MaxValue, maxL = float.MinValue, sumL = 0f, maxStep = 0f, maxRelocDelta = 0f;
                    int traceCount = 0;
                    for (int f = 0; f < _traceFrames.Count; ++f)
                    {
                        var cur = _traceFrames[f].Probes[p];
                        if (cur.Traced) traceCount++;
                        if (cur.MeanLuma < minL) minL = cur.MeanLuma;
                        if (cur.MeanLuma > maxL) maxL = cur.MeanLuma;
                        sumL += cur.MeanLuma;
                        if (f > 0)
                        {
                            var prev = _traceFrames[f - 1].Probes[p];
                            float dl = Mathf.Abs(cur.MeanLuma - prev.MeanLuma);
                            if (dl > maxStep) maxStep = dl;
                            float dr = (new Vector3(cur.State.x - prev.State.x, cur.State.y - prev.State.y, cur.State.z - prev.State.z)).magnitude;
                            if (dr > maxRelocDelta) maxRelocDelta = dr;
                        }
                    }
                    float meanL = _traceFrames.Count > 0 ? sumL / _traceFrames.Count : 0f;
                    float stdL = 0f;
                    for (int f = 0; f < _traceFrames.Count; ++f)
                    {
                        float d = _traceFrames[f].Probes[p].MeanLuma - meanL;
                        stdL += d * d;
                    }
                    stdL = _traceFrames.Count > 0 ? Mathf.Sqrt(stdL / _traceFrames.Count) : 0f;

                    Vector3 basePos = _traceProbeOrigin + new Vector3(
                        _trackedGridCoords[p].x * _traceSpacing,
                        _trackedGridCoords[p].y * _traceSpacing,
                        _trackedGridCoords[p].z * _traceSpacing);

                    sb.Append("    {\n");
                    AppendKv(sb, 3, "slot", p, true);
                    AppendKv(sb, 3, "probeIndex", _trackedProbeIndices[p], true);
                    AppendVec3Int(sb, 3, "gridCoord", _trackedGridCoords[p], true);
                    AppendVec3(sb, 3, "baseWorldPos", basePos, true);
                    AppendKv(sb, 3, "stateW", _traceFrames.Count > 0 ? _traceFrames[_traceFrames.Count - 1].Probes[p].State.w : 0f, true);
                    AppendKv(sb, 3, "traceCount", traceCount, true);
                    AppendKv(sb, 3, "minLuma", minL < 1e9f ? minL : 0f, true);
                    AppendKv(sb, 3, "maxLuma", maxL > -1e9f ? maxL : 0f, true);
                    AppendKv(sb, 3, "meanLuma", meanL, true);
                    AppendKv(sb, 3, "stdDevLuma", stdL, true);
                    AppendKv(sb, 3, "maxStepDelta", maxStep, true);
                    AppendKv(sb, 3, "maxRelocDelta", maxRelocDelta, false);
                    sb.Append(p < 7 ? "    },\n" : "    }\n");
                }
                sb.Append("  ],\n");

                // Per-frame timeline
                sb.Append("  \"frames\": [\n");
                for (int f = 0; f < _traceFrames.Count; ++f)
                {
                    var fr = _traceFrames[f];
                    sb.Append("    {\n");
                    AppendKv(sb, 3, "frame", fr.FrameIndex, true);
                    AppendKv(sb, 3, "t", (float)(fr.UnscaledTime - _traceFrames[0].UnscaledTime), true);
                    AppendKv(sb, 3, "sunLuma", Luma(new Vector3(fr.SunLinear.r, fr.SunLinear.g, fr.SunLinear.b)), true);
                    AppendKv(sb, 3, "skyLuma", Luma(new Vector3(fr.SkyLinear.r, fr.SkyLinear.g, fr.SkyLinear.b)), true);
                    AppendKv(sb, 3, "nearestLightPower", fr.NearestLightPower, true);
                    AppendKv(sb, 3, "nearestLightDist", fr.NearestLightDist, true);
                    sb.Append("      \"probes\": [\n");
                    for (int p = 0; p < 8; ++p)
                    {
                        var pr = fr.Probes[p];
                        sb.Append("        { ");
                        sb.Append("\"slot\": ").Append(p).Append(", ");
                        sb.Append("\"traced\": ").Append(pr.Traced ? "true" : "false").Append(", ");
                        sb.Append("\"ret\": ").Append(Fmt(pr.Retention)).Append(", ");
                        sb.Append("\"luma\": ").Append(Fmt(pr.MeanLuma)).Append(", ");
                        sb.Append("\"distAvg\": ").Append(Fmt(pr.DistMeanAvg)).Append(", ");
                        sb.Append("\"distMin\": ").Append(Fmt(pr.DistMinMean)).Append(", ");
                        sb.Append("\"state\": [").Append(Fmt(pr.State.x)).Append(", ").Append(Fmt(pr.State.y)).Append(", ").Append(Fmt(pr.State.z)).Append(", ").Append(Fmt(pr.State.w)).Append("], ");
                        sb.Append("\"irrUp\": [").Append(Fmt(pr.IrrPosY.x)).Append(", ").Append(Fmt(pr.IrrPosY.y)).Append(", ").Append(Fmt(pr.IrrPosY.z)).Append("], ");
                        sb.Append("\"irrDn\": [").Append(Fmt(pr.IrrNegY.x)).Append(", ").Append(Fmt(pr.IrrNegY.y)).Append(", ").Append(Fmt(pr.IrrNegY.z)).Append("]");
                        sb.Append(p < 7 ? " },\n" : " }\n");
                    }
                    sb.Append("      ]\n");
                    sb.Append(f < _traceFrames.Count - 1 ? "    },\n" : "    }\n");
                }
                sb.Append("  ]\n");
                sb.Append("}\n");

                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
                _log?.LogInfo($"[Diagnostics] Flicker trace saved ({_traceFrames.Count} frames): {path}");

                if (giState != null)
                {
                    giState.DiagRecording = false;
                    string folderName = Path.GetFileName(_dumpDir);
                    giState.DiagStatusMessage = giState.Russian
                        ? $"Дамп готов (путь скопирован): {folderName}"
                        : $"Dump saved (path copied): {folderName}";
                    giState.DiagStatusUntil = Time.unscaledTime + 10f;
                }
            }
            catch (Exception ex)
            {
                _log?.LogError($"[Diagnostics] Failed writing flicker_trace.json: {ex}");
            }
        }

        // =====================================================================
        // Telemetry JSON Writer (exact InvariantCulture, zero external JSON deps)
        // =====================================================================
        private void WriteTelemetryJson(
            string path,
            in SnapshotContext ctx,
            Vector3 targetWorldPos,
            string targetSource,
            Vector2 cursorUv,
            bool hasCursorHit,
            Color[] pxGb0, Color[] pxGb1, Color[] pxGb2, Color[] pxAmb, Color[] pxScene,
            Color[] pxWorldDepth, Color[] pxGeoN, Color[] pxGiOnly, Color[] pxFinal, Color[] pxConf,
            uint[] voxelBits, uint[] voxelAlbedo, uint[] surfaceLight, Vector4[] probeStates,
            Color[] irrPixels, int irrW, int irrH, Color[] distPixels, int distW, int distH)
        {
            var sb = new StringBuilder(65536);
            sb.Append("{\n");

            // Meta
            sb.Append("  \"meta\": {\n");
            AppendStr(sb, 2, "pluginVersion", GiPlugin.PluginVersion, true);
            AppendStr(sb, 2, "timestampLocal", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), true);
            AppendStr(sb, 2, "unityVersion", Application.unityVersion, true);
            AppendStr(sb, 2, "gpu", SystemInfo.graphicsDeviceName, true);
            AppendStr(sb, 2, "graphicsApi", SystemInfo.graphicsDeviceType.ToString(), true);
            AppendStr(sb, 2, "colorSpace", QualitySettings.activeColorSpace.ToString(), true);
            AppendKv(sb, 2, "uvStartsAtTop", SystemInfo.graphicsUVStartsAtTop, true);
            AppendKv(sb, 2, "reversedZ", SystemInfo.usesReversedZBuffer, true);
            AppendKv(sb, 2, "screenWidth", Screen.width, true);
            AppendKv(sb, 2, "screenHeight", Screen.height, true);
            AppendKv(sb, 2, "captureWidth", _capW, true);
            AppendKv(sb, 2, "captureHeight", _capH, true);
            AppendKv(sb, 2, "cameraAllowHDR", ctx.Camera != null && ctx.Camera.allowHDR, true);
            AppendStr(sb, 2, "renderingPath", ctx.Camera != null ? ctx.Camera.actualRenderingPath.ToString() : "None", true);
            AppendKv(sb, 2, "hasExactAmbient", ctx.HasExactAmbient, true);
            AppendKv(sb, 2, "hasLightBaseline", ctx.HasLightBaseline, false);
            sb.Append("  },\n");

            // Settings
            var st = ctx.GiState;
            sb.Append("  \"settings\": {\n");
            AppendKv(sb, 2, "giIntensity", st.GiIntensity, true);
            AppendKv(sb, 2, "ambientReplace", st.AmbientReplace, true);
            AppendKv(sb, 2, "skyWeight", st.SkyWeight, true);
            AppendKv(sb, 2, "sunBounce", st.SunBounce, true);
            AppendKv(sb, 2, "torchBounce", st.TorchBounce, true);
            AppendKv(sb, 2, "multiBounce", st.MultiBounce, true);
            AppendKv(sb, 2, "hysteresis", st.Hysteresis, true);
            AppendKv(sb, 2, "normalBias", st.NormalBias, true);
            AppendKv(sb, 2, "viewBias", st.ViewBias, true);
            AppendKv(sb, 2, "probeSpacing", st.ProbeSpacing, true);
            AppendKv(sb, 2, "giRadius", st.GiRadius, true);
            AppendKv(sb, 2, "probesPerFrame", st.ProbesPerFrame, true);
            AppendKv(sb, 2, "raysPerProbe", st.RaysPerProbe, true);
            AppendKv(sb, 2, "probeRelocation", st.ProbeRelocation, true);
            AppendKv(sb, 2, "screenCache", st.GBufferAlbedoFeedback, true);
            AppendStr(sb, 2, "debugView", st.DebugView.ToString(), false);
            sb.Append("  },\n");

            // Camera & Target
            sb.Append("  \"camera\": {\n");
            AppendVec3(sb, 2, "position", ctx.Camera != null ? ctx.Camera.transform.position : Vector3.zero, true);
            AppendVec3(sb, 2, "forward", ctx.Camera != null ? ctx.Camera.transform.forward : Vector3.forward, true);
            AppendKv(sb, 2, "fov", ctx.Camera != null ? ctx.Camera.fieldOfView : 0f, true);
            AppendKv(sb, 2, "nearClip", ctx.Camera != null ? ctx.Camera.nearClipPlane : 0f, true);
            AppendKv(sb, 2, "farClip", ctx.Camera != null ? ctx.Camera.farClipPlane : 0f, true);
            AppendVec3(sb, 2, "lastFocus", ctx.LastFocus, true);
            AppendVec3(sb, 2, "targetWorldPos", targetWorldPos, true);
            AppendStr(sb, 2, "targetSource", targetSource, false);
            sb.Append("  },\n");

            // Environment (Sun + RenderSettings Ambient)
            sb.Append("  \"environment\": {\n");
            AppendStr(sb, 2, "ambientMode", RenderSettings.ambientMode.ToString(), true);
            AppendKv(sb, 2, "ambientIntensity", RenderSettings.ambientIntensity, true);
            AppendColor(sb, 2, "ambientSkyLinear", ctx.Lights.AmbientSkyLinear, true);
            AppendColor(sb, 2, "ambientEquatorLinear", ctx.Lights.AmbientEquatorLinear, true);
            AppendColor(sb, 2, "ambientGroundLinear", ctx.Lights.AmbientGroundLinear, true);
            AppendKv(sb, 2, "sunActive", ctx.Lights.SunActive, true);
            AppendStr(sb, 2, "sunSource", ctx.Lights.RawSunSource, true);
            AppendVec3(sb, 2, "sunDirectionToSun", ctx.Lights.SunDirectionToSun, true);
            AppendColor(sb, 2, "sunLinearColor", ctx.Lights.SunLinearColor, true);
            AppendKv(sb, 2, "rawSunIntensity", ctx.Lights.RawSunIntensity, true);
            AppendColor(sb, 2, "rawSunColor", ctx.Lights.RawSunColor, true);
            AppendVec3(sb, 2, "rawSunEuler", ctx.Lights.RawSunEuler, true);
            AppendKv(sb, 2, "totalLights", ctx.Lights.ActiveLightCount, true);
            AppendKv(sb, 2, "nativeLights", ctx.Lights.NativeLightCount, true);
            AppendKv(sb, 2, "sceneLights", ctx.Lights.SceneLightCount, true);
            AppendKv(sb, 2, "dynamicLights", ctx.Lights.DynamicLightCount, false);
            sb.Append("  },\n");

            // Grid & Voxel Summary
            int totalSolid = 0, totalSurfaceLit = 0, localSolid = 0, localSurfaceLit = 0, localPosYSurfaceLit = 0;
            Vector3 localAlbSum = Vector3.zero;
            Vector3 localSurfRadSum = Vector3.zero;
            Vector3Int tCell = WorldToVoxel(targetWorldPos, ctx.Voxelizer.GridOrigin);

            for (int i = 0; i < voxelBits.Length; ++i)
                totalSolid += PopCount32(voxelBits[i]);
            for (int i = 0; i < surfaceLight.Length; ++i)
                if (surfaceLight[i] != 0u) totalSurfaceLit++;

            for (int dy = -8; dy <= 8; ++dy)
            for (int dz = -16; dz <= 16; ++dz)
            for (int dx = -16; dx <= 16; ++dx)
            {
                int vx = tCell.x + dx, vy = tCell.y + dy, vz = tCell.z + dz;
                if (!IsVoxelInBounds(vx, vy, vz)) continue;
                int flat = VoxelFlatIndex(vx, vy, vz);
                if (IsVoxelSolid(voxelBits, flat))
                {
                    localSolid++;
                    localAlbSum += UnpackAlbedo(voxelAlbedo[flat], out _);
                }
                uint sl = surfaceLight[flat];
                if (sl != 0u)
                {
                    localSurfaceLit++;
                    Vector3 rad = UnpackSurfaceLight(sl, out int face, out _);
                    localSurfRadSum += rad;
                    if (face == 2) localPosYSurfaceLit++;
                }
            }

            sb.Append("  \"volume\": {\n");
            AppendVec3(sb, 2, "voxelGridOrigin", ctx.Voxelizer.GridOrigin, true);
            AppendKv(sb, 2, "voxelSize", Voxelizer.VoxelSize, true);
            AppendKv(sb, 2, "voxelizedZones", ctx.Voxelizer.LastZoneCount, true);
            AppendKv(sb, 2, "voxelizedInstances", ctx.Voxelizer.LastInstanceCount, true);
            AppendKv(sb, 2, "totalSolidVoxels", totalSolid, true);
            AppendKv(sb, 2, "totalSurfaceLightVoxels", totalSurfaceLit, true);
            AppendVec3Int(sb, 2, "targetVoxelCell", tCell, true);
            AppendKv(sb, 2, "local16mSolidVoxels", localSolid, true);
            AppendVec3(sb, 2, "local16mMeanAlbedo", localSolid > 0 ? localAlbSum / localSolid : Vector3.zero, true);
            AppendKv(sb, 2, "local16mSurfaceLightVoxels", localSurfaceLit, true);
            AppendKv(sb, 2, "local16mPosYSurfaceLightVoxels", localPosYSurfaceLit, true);
            AppendVec3(sb, 2, "local16mMeanSurfaceLightRad", localSurfaceLit > 0 ? localSurfRadSum / localSurfaceLit : Vector3.zero, true);
            AppendVec3(sb, 2, "probeOrigin", ctx.ProbeOrigin, true);
            AppendVec3Int(sb, 2, "probeDim", ctx.ProbeDim, true);
            AppendVec3Int(sb, 2, "scrollOffset", ctx.ScrollOffset, true);
            AppendKv(sb, 2, "probesPerRow", ctx.ProbesPerRow, true);
            AppendKv(sb, 2, "spacing", ctx.Spacing, false);
            sb.Append("  },\n");

            // Nearest 24 active lights
            var allLights = new List<SceneLightCollector.DiagLightEntry>(64);
            ctx.Lights.ExportActiveLights(allLights);
            allLights.Sort((a, b) =>
            {
                float da = (new Vector3(a.PositionRange.x, a.PositionRange.y, a.PositionRange.z) - targetWorldPos).sqrMagnitude;
                float db = (new Vector3(b.PositionRange.x, b.PositionRange.y, b.PositionRange.z) - targetWorldPos).sqrMagnitude;
                return da.CompareTo(db);
            });
            int lightLimit = Math.Min(allLights.Count, 24);
            sb.Append("  \"nearestLights\": [\n");
            for (int i = 0; i < lightLimit; ++i)
            {
                var l = allLights[i];
                Vector3 lp = new Vector3(l.PositionRange.x, l.PositionRange.y, l.PositionRange.z);
                sb.Append("    { ");
                sb.Append("\"kind\": \"").Append(l.Kind).Append("\", ");
                sb.Append("\"dist\": ").Append(Fmt((lp - targetWorldPos).magnitude)).Append(", ");
                sb.Append("\"pos\": [").Append(Fmt(lp.x)).Append(", ").Append(Fmt(lp.y)).Append(", ").Append(Fmt(lp.z)).Append("], ");
                sb.Append("\"range\": ").Append(Fmt(l.PositionRange.w)).Append(", ");
                sb.Append("\"colorInt\": [").Append(Fmt(l.ColorIntensity.x)).Append(", ").Append(Fmt(l.ColorIntensity.y)).Append(", ").Append(Fmt(l.ColorIntensity.z)).Append(", ").Append(Fmt(l.ColorIntensity.w)).Append("], ");
                sb.Append("\"coneCos\": ").Append(Fmt(l.DirectionCone.w));
                sb.Append(i < lightLimit - 1 ? " },\n" : " }\n");
            }
            sb.Append("  ],\n");

            // Screen pixel probes (center, cursor if hit, plus 3x3 viewport grid)
            var probePoints = new List<(string name, Vector2 uv)>(12)
            {
                ("center", new Vector2(0.5f, 0.5f))
            };
            if (hasCursorHit)
                probePoints.Add(("cursor", cursorUv));
            float[] gridCoords = { 0.2f, 0.5f, 0.8f };
            for (int gy = 0; gy < 3; ++gy)
            for (int gx = 0; gx < 3; ++gx)
            {
                if (gx == 1 && gy == 1) continue;
                probePoints.Add(($"grid_{gx}_{gy}", new Vector2(gridCoords[gx], gridCoords[gy])));
            }

            sb.Append("  \"screenPixels\": [\n");
            for (int i = 0; i < probePoints.Count; ++i)
            {
                var pt = probePoints[i];
                int px = Mathf.Clamp(Mathf.RoundToInt(pt.uv.x * (_capW - 1)), 0, _capW - 1);
                int py = Mathf.Clamp(Mathf.RoundToInt(pt.uv.y * (_capH - 1)), 0, _capH - 1);
                int idx = py * _capW + px;

                Color gb0 = pxGb0[idx];
                Color gb1 = pxGb1[idx];
                Color gb2 = pxGb2[idx];
                Color amb = pxAmb[idx];
                Color scn = pxScene[idx];
                Color wd = pxWorldDepth[idx];
                Color gn = pxGeoN[idx];
                Color gi = pxGiOnly[idx];
                Color fin = pxFinal[idx];
                Color cnf = pxConf[idx];

                Vector3 wp = new Vector3(wd.r, wd.g, wd.b);
                Vector3 nShad = new Vector3(gb2.r * 2f - 1f, gb2.g * 2f - 1f, gb2.b * 2f - 1f);
                if (nShad.sqrMagnitude > 1e-6f) nShad.Normalize();
                Vector3 nGeo = new Vector3(gn.r * 2f - 1f, gn.g * 2f - 1f, gn.b * 2f - 1f);
                if (nGeo.sqrMagnitude > 1e-6f) nGeo.Normalize();
                float ssaoFactor = amb.a > 1e-4f ? Mathf.Clamp01(gb0.a / amb.a) : 1f;

                Vector3Int vCell = WorldToVoxel(wp - nGeo * (0.25f * Voxelizer.VoxelSize), ctx.Voxelizer.GridOrigin);
                bool vSolid = false;
                Vector3 vAlb = Vector3.zero;
                int vAlbConf = 0;
                Vector3 vSurfRad = Vector3.zero;
                int vSurfFace = -1;
                int vSurfTimer = 0;
                if (IsVoxelInBounds(vCell.x, vCell.y, vCell.z))
                {
                    int flat = VoxelFlatIndex(vCell.x, vCell.y, vCell.z);
                    vSolid = IsVoxelSolid(voxelBits, flat);
                    vAlb = UnpackAlbedo(voxelAlbedo[flat], out vAlbConf);
                    if (surfaceLight[flat] != 0u)
                        vSurfRad = UnpackSurfaceLight(surfaceLight[flat], out vSurfFace, out vSurfTimer);
                }

                sb.Append("    {\n");
                AppendStr(sb, 3, "name", pt.name, true);
                AppendVec2(sb, 3, "uv", pt.uv, true);
                AppendVec3(sb, 3, "worldPos", wp, true);
                AppendKv(sb, 3, "rawDepth", wd.a, true);
                AppendVec3(sb, 3, "albedo", new Vector3(gb0.r, gb0.g, gb0.b), true);
                AppendKv(sb, 3, "postAO", gb0.a, true);
                AppendKv(sb, 3, "preAO", amb.a, true);
                AppendKv(sb, 3, "ssaoFactor", ssaoFactor, true);
                AppendVec3(sb, 3, "specular", new Vector3(gb1.r, gb1.g, gb1.b), true);
                AppendKv(sb, 3, "smoothness", gb1.a, true);
                AppendVec3(sb, 3, "shadingNormal", nShad, true);
                AppendVec3(sb, 3, "geoNormal", nGeo, true);
                AppendVec3(sb, 3, "ambientBeforeRefl", new Vector3(amb.r, amb.g, amb.b), true);
                AppendVec3(sb, 3, "sceneBeforeGI", new Vector3(scn.r, scn.g, scn.b), true);
                AppendVec3(sb, 3, "giOnly", new Vector3(gi.r, gi.g, gi.b), true);
                AppendVec3(sb, 3, "finalAfterGI", new Vector3(fin.r, fin.g, fin.b), true);
                AppendKv(sb, 3, "confidence", cnf.r, true);
                AppendVec3Int(sb, 3, "voxelCell", vCell, true);
                AppendKv(sb, 3, "voxelSolid", vSolid, true);
                AppendVec3(sb, 3, "voxelAlbedo", vAlb, true);
                AppendKv(sb, 3, "voxelAlbedoConf", vAlbConf, true);
                AppendStr(sb, 3, "surfaceLightFace", vSurfFace >= 0 && vSurfFace < 6 ? FaceNames[vSurfFace] : "none", true);
                AppendVec3(sb, 3, "surfaceLightRad", vSurfRad, true);
                AppendKv(sb, 3, "surfaceLightRankOrTimer", vSurfTimer, false);
                sb.Append(i < probePoints.Count - 1 ? "    },\n" : "    }\n");
            }
            sb.Append("  ],\n");

            // Nearest 27 probes (3x3x3 around targetWorldPos)
            Vector3 relP = (targetWorldPos - ctx.ProbeOrigin) / ctx.Spacing;
            Vector3Int centerP = new Vector3Int(
                Mathf.Clamp(Mathf.RoundToInt(relP.x), 1, Math.Max(1, ctx.ProbeDim.x - 2)),
                Mathf.Clamp(Mathf.RoundToInt(relP.y), 1, Math.Max(1, ctx.ProbeDim.y - 2)),
                Mathf.Clamp(Mathf.RoundToInt(relP.z), 1, Math.Max(1, ctx.ProbeDim.z - 2)));

            sb.Append("  \"localProbes3x3x3\": [\n");
            int writtenProbes = 0;
            for (int dy = -1; dy <= 1; ++dy)
            for (int dz = -1; dz <= 1; ++dz)
            for (int dx = -1; dx <= 1; ++dx)
            {
                Vector3Int gc = new Vector3Int(
                    Mathf.Clamp(centerP.x + dx, 0, ctx.ProbeDim.x - 1),
                    Mathf.Clamp(centerP.y + dy, 0, ctx.ProbeDim.y - 1),
                    Mathf.Clamp(centerP.z + dz, 0, ctx.ProbeDim.z - 1));
                Vector3Int sc = ToroidalMod(gc + ctx.ScrollOffset, ctx.ProbeDim);
                int pIdx = StorageCoordToProbeIndex(sc, ctx.ProbeDim);
                Vector4 pState = probeStates[pIdx];
                Vector3 basePos = ctx.ProbeOrigin + new Vector3(gc.x * ctx.Spacing, gc.y * ctx.Spacing, gc.z * ctx.Spacing);
                Vector3 finalPos = basePos + new Vector3(pState.x, pState.y, pState.z);

                bool solidBase = IsWorldPosSolid(voxelBits, basePos, ctx.Voxelizer.GridOrigin);
                bool solidFinal = IsWorldPosSolid(voxelBits, finalPos, ctx.Voxelizer.GridOrigin);

                int ty = pIdx / ctx.ProbesPerRow;
                int tx = pIdx - ty * ctx.ProbesPerRow;
                int irrTileY = ty * 8;
                int distTileY = ty * 16;

                sb.Append("    {\n");
                AppendVec3Int(sb, 3, "gridCoord", gc, true);
                AppendKv(sb, 3, "probeIndex", pIdx, true);
                AppendVec3(sb, 3, "baseWorldPos", basePos, true);
                AppendVec3(sb, 3, "relocation", new Vector3(pState.x, pState.y, pState.z), true);
                AppendVec3(sb, 3, "finalWorldPos", finalPos, true);
                AppendKv(sb, 3, "stateW", pState.w, true);
                AppendKv(sb, 3, "solidAtBase", solidBase, true);
                AppendKv(sb, 3, "solidAtFinal", solidFinal, true);

                sb.Append("      \"irradianceLinear\": { ");
                for (int d = 0; d < 6; ++d)
                {
                    Color raw = SampleOctTile(irrPixels, irrW, irrH, tx * 8, irrTileY, 6, CardinalDirs[d]);
                    Vector3 lin = DecodeIrradiance(raw);
                    sb.Append("\"").Append(DirNames[d]).Append("\": [")
                      .Append(Fmt(lin.x)).Append(", ").Append(Fmt(lin.y)).Append(", ").Append(Fmt(lin.z)).Append("]");
                    if (d < 5) sb.Append(", ");
                }
                sb.Append(" },\n");

                sb.Append("      \"distanceMeanVar\": { ");
                for (int d = 0; d < 6; ++d)
                {
                    Color dm = SampleOctTile(distPixels, distW, distH, tx * 16, distTileY, 14, CardinalDirs[d]);
                    float var = Mathf.Abs(dm.r * dm.r - dm.g);
                    sb.Append("\"").Append(DirNames[d]).Append("\": [")
                      .Append(Fmt(dm.r)).Append(", ").Append(Fmt(var)).Append("]");
                    if (d < 5) sb.Append(", ");
                }
                sb.Append(" }\n");

                writtenProbes++;
                sb.Append(writtenProbes < 27 ? "    },\n" : "    }\n");
            }
            sb.Append("  ]\n");
            sb.Append("}\n");

            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        // =====================================================================
        // Visual Slice & Contact-Sheet PNG Generators
        // =====================================================================
        private static void SaveHorizontalVoxelSlicesPng(
            string path,
            uint[] voxelBits, uint[] voxelAlbedo, uint[] surfaceLight, Vector4[] probeStates,
            Vector3 voxelOrigin, Vector3 probeOrigin, Vector3Int probeDim, Vector3Int scrollOffset, float spacing,
            Vector3 targetWorldPos)
        {
            const int halfSpan = 32; // 64x64 voxels = 32m x 32m per slice
            const int sliceSize = halfSpan * 2;
            const int scale = 6; // 384x384 per panel, 2x2 = 768x768 total
            const int panelPx = sliceSize * scale;
            const int totalW = panelPx * 2 + 4;
            const int totalH = panelPx * 2 + 4;

            var pixels = new Color32[totalW * totalH];
            FillSolid(pixels, new Color32(42, 52, 66, 255));

            Vector3Int centerCell = WorldToVoxel(targetWorldPos, voxelOrigin);
            int[] yOffsets = { -1, 0, 1, 2 }; // Bottom-left=Y-1, Bottom-right=Y, Top-left=Y+1, Top-right=Y+2

            for (int panel = 0; panel < 4; ++panel)
            {
                int ox = (panel % 2) * (panelPx + 4);
                int oy = (panel / 2) * (panelPx + 4);
                int vy = centerCell.y + yOffsets[panel];

                for (int dz = -halfSpan; dz < halfSpan; ++dz)
                for (int dx = -halfSpan; dx < halfSpan; ++dx)
                {
                    int vx = centerCell.x + dx;
                    int vz = centerCell.z + dz;
                    Color32 col = new Color32(18, 22, 30, 255);
                    bool hasSurfLight = false;

                    if (IsVoxelInBounds(vx, vy, vz))
                    {
                        int flat = VoxelFlatIndex(vx, vy, vz);
                        if (IsVoxelSolid(voxelBits, flat))
                        {
                            Vector3 alb = UnpackAlbedo(voxelAlbedo[flat], out _);
                            col = LinearToColor32(alb * 1.15f + new Vector3(0.04f, 0.04f, 0.04f));
                        }
                        if (surfaceLight[flat] != 0u)
                            hasSurfLight = true;
                    }
                    else
                    {
                        col = new Color32(10, 10, 14, 255);
                    }

                    int px0 = ox + (dx + halfSpan) * scale;
                    int py0 = oy + (dz + halfSpan) * scale;
                    for (int sy = 0; sy < scale; ++sy)
                    for (int sx = 0; sx < scale; ++sx)
                    {
                        Color32 c = col;
                        if (hasSurfLight && (sx == 0 || sy == 0 || sx == scale - 1 || sy == scale - 1))
                            c = new Color32(255, 210, 60, 255);
                        pixels[(py0 + sy) * totalW + (px0 + sx)] = c;
                    }
                }

                // Overlay probes whose Y is within +-0.5*spacing of this voxel Y plane
                float sliceWorldY = voxelOrigin.y + (vy + 0.5f) * Voxelizer.VoxelSize;
                for (int py = 0; py < probeDim.y; ++py)
                {
                    float baseY = probeOrigin.y + py * spacing;
                    if (Mathf.Abs(baseY - sliceWorldY) > spacing * 0.55f) continue;

                    for (int pz = 0; pz < probeDim.z; ++pz)
                    for (int px = 0; px < probeDim.x; ++px)
                    {
                        Vector3Int sc = ToroidalMod(new Vector3Int(px, py, pz) + scrollOffset, probeDim);
                        int pIdx = StorageCoordToProbeIndex(sc, probeDim);
                        Vector4 st = probeStates[pIdx];
                        Vector3 wp = probeOrigin + new Vector3(px * spacing, py * spacing, pz * spacing) + new Vector3(st.x, st.y, st.z);

                        float gx = (wp.x - voxelOrigin.x) / Voxelizer.VoxelSize - (centerCell.x - halfSpan);
                        float gz = (wp.z - voxelOrigin.z) / Voxelizer.VoxelSize - (centerCell.z - halfSpan);
                        if (gx < 0f || gx >= sliceSize || gz < 0f || gz >= sliceSize) continue;

                        Color32 dotCol = st.w < 0f
                            ? new Color32(235, 65, 65, 255)   // Trapped/inactive = Red
                            : (st.w < 0.8f ? new Color32(240, 220, 60, 255) : new Color32(65, 235, 110, 255)); // Active = Green

                        DrawDot(pixels, totalW, totalH, ox + Mathf.RoundToInt(gx * scale), oy + Mathf.RoundToInt(gz * scale), 2, dotCol);
                    }
                }

                // Cyan crosshair at target cell
                DrawCrosshair(pixels, totalW, totalH, ox + halfSpan * scale + scale / 2, oy + halfSpan * scale + scale / 2, 7, new Color32(0, 235, 255, 255));
            }

            WriteColor32Png(path, pixels, totalW, totalH);
        }

        private static void SaveVerticalVoxelSlicesPng(
            string path,
            uint[] voxelBits, uint[] voxelAlbedo, uint[] surfaceLight, Vector4[] probeStates,
            Vector3 voxelOrigin, Vector3 probeOrigin, Vector3Int probeDim, Vector3Int scrollOffset, float spacing,
            Vector3 targetWorldPos)
        {
            const int halfH = 32; // 64 voxels wide = 32m
            const int voxelsW = halfH * 2;
            const int voxelsH = Voxelizer.VoxelY; // Full 64 voxels = 32m vertical
            const int scale = 6;
            const int panelW = voxelsW * scale;
            const int panelH = voxelsH * scale;
            const int totalW = panelW * 2 + 4;
            const int totalH = panelH;

            var pixels = new Color32[totalW * totalH];
            FillSolid(pixels, new Color32(42, 52, 66, 255));

            Vector3Int cCell = WorldToVoxel(targetWorldPos, voxelOrigin);

            for (int axis = 0; axis < 2; ++axis) // 0 = XY (fixed Z), 1 = ZY (fixed X)
            {
                int ox = axis * (panelW + 4);
                for (int vy = 0; vy < voxelsH; ++vy)
                for (int dh = -halfH; dh < halfH; ++dh)
                {
                    int vx = axis == 0 ? (cCell.x + dh) : cCell.x;
                    int vz = axis == 0 ? cCell.z : (cCell.z + dh);
                    Color32 col = new Color32(18, 22, 30, 255);
                    bool hasSurfLight = false;

                    if (IsVoxelInBounds(vx, vy, vz))
                    {
                        int flat = VoxelFlatIndex(vx, vy, vz);
                        if (IsVoxelSolid(voxelBits, flat))
                        {
                            Vector3 alb = UnpackAlbedo(voxelAlbedo[flat], out _);
                            col = LinearToColor32(alb * 1.15f + new Vector3(0.04f, 0.04f, 0.04f));
                        }
                        if (surfaceLight[flat] != 0u)
                            hasSurfLight = true;
                    }
                    else
                    {
                        col = new Color32(10, 10, 14, 255);
                    }

                    int px0 = ox + (dh + halfH) * scale;
                    int py0 = vy * scale;
                    for (int sy = 0; sy < scale; ++sy)
                    for (int sx = 0; sx < scale; ++sx)
                    {
                        Color32 c = col;
                        if (hasSurfLight && (sx == 0 || sy == 0 || sx == scale - 1 || sy == scale - 1))
                            c = new Color32(255, 210, 60, 255);
                        pixels[(py0 + sy) * totalW + (px0 + sx)] = c;
                    }
                }

                // Overlay probes within +-0.5*spacing of slice plane
                float fixedWorld = axis == 0
                    ? (voxelOrigin.z + (cCell.z + 0.5f) * Voxelizer.VoxelSize)
                    : (voxelOrigin.x + (cCell.x + 0.5f) * Voxelizer.VoxelSize);

                for (int py = 0; py < probeDim.y; ++py)
                for (int pz = 0; pz < probeDim.z; ++pz)
                for (int px = 0; px < probeDim.x; ++px)
                {
                    Vector3Int sc = ToroidalMod(new Vector3Int(px, py, pz) + scrollOffset, probeDim);
                    int pIdx = StorageCoordToProbeIndex(sc, probeDim);
                    Vector4 st = probeStates[pIdx];
                    Vector3 wp = probeOrigin + new Vector3(px * spacing, py * spacing, pz * spacing) + new Vector3(st.x, st.y, st.z);

                    float orthoDist = axis == 0 ? Mathf.Abs(wp.z - fixedWorld) : Mathf.Abs(wp.x - fixedWorld);
                    if (orthoDist > spacing * 0.55f) continue;

                    float gh = axis == 0
                        ? ((wp.x - voxelOrigin.x) / Voxelizer.VoxelSize - (cCell.x - halfH))
                        : ((wp.z - voxelOrigin.z) / Voxelizer.VoxelSize - (cCell.z - halfH));
                    float gv = (wp.y - voxelOrigin.y) / Voxelizer.VoxelSize;
                    if (gh < 0f || gh >= voxelsW || gv < 0f || gv >= voxelsH) continue;

                    Color32 dotCol = st.w < 0f
                        ? new Color32(235, 65, 65, 255)
                        : (st.w < 0.8f ? new Color32(240, 220, 60, 255) : new Color32(65, 235, 110, 255));
                    DrawDot(pixels, totalW, totalH, ox + Mathf.RoundToInt(gh * scale), Mathf.RoundToInt(gv * scale), 2, dotCol);
                }

                int cy = Mathf.Clamp(cCell.y, 0, voxelsH - 1);
                DrawCrosshair(pixels, totalW, totalH, ox + halfH * scale + scale / 2, cy * scale + scale / 2, 7, new Color32(0, 235, 255, 255));
            }

            WriteColor32Png(path, pixels, totalW, totalH);
        }

        private static void SaveLocalProbesAtlasPng(
            string path,
            Color[] irrPixels, int irrW, int irrH,
            Color[] distPixels, int distW, int distH,
            Vector4[] probeStates,
            Vector3 probeOrigin, Vector3Int probeDim, Vector3Int scrollOffset, int probesPerRow, float spacing,
            Vector3 targetWorldPos)
        {
            // Layout: 9 columns (dx,dz in 3x3) x 3 rows (dy = -1, 0, +1). Each cell shows 8x8 Irr (scaled 6x = 48x48) + 16x16 Dist (scaled 3x = 48x48)
            const int tilePx = 48;
            const int cellW = tilePx * 2 + 4;
            const int cellH = tilePx + 4;
            const int cols = 9;
            const int rows = 3;
            const int totalW = cols * cellW + 4;
            const int totalH = rows * cellH + 4;

            var pixels = new Color32[totalW * totalH];
            FillSolid(pixels, new Color32(24, 30, 40, 255));

            Vector3 relP = (targetWorldPos - probeOrigin) / spacing;
            Vector3Int centerP = new Vector3Int(
                Mathf.Clamp(Mathf.RoundToInt(relP.x), 1, Math.Max(1, probeDim.x - 2)),
                Mathf.Clamp(Mathf.RoundToInt(relP.y), 1, Math.Max(1, probeDim.y - 2)),
                Mathf.Clamp(Mathf.RoundToInt(relP.z), 1, Math.Max(1, probeDim.z - 2)));

            float maxDistVis = Mathf.Sqrt(3f) * spacing * 1.5f;

            for (int ry = 0; ry < 3; ++ry)
            {
                int dy = ry - 1;
                for (int dz = -1; dz <= 1; ++dz)
                for (int dx = -1; dx <= 1; ++dx)
                {
                    int colIdx = (dz + 1) * 3 + (dx + 1);
                    int ox = 4 + colIdx * cellW;
                    int oy = 4 + ry * cellH;

                    Vector3Int gc = new Vector3Int(
                        Mathf.Clamp(centerP.x + dx, 0, probeDim.x - 1),
                        Mathf.Clamp(centerP.y + dy, 0, probeDim.y - 1),
                        Mathf.Clamp(centerP.z + dz, 0, probeDim.z - 1));
                    Vector3Int sc = ToroidalMod(gc + scrollOffset, probeDim);
                    int pIdx = StorageCoordToProbeIndex(sc, probeDim);
                    float stateW = probeStates[pIdx].w;

                    int ty = pIdx / probesPerRow;
                    int tx = pIdx - ty * probesPerRow;
                    int irrTileY = ty * 8;
                    int distTileY = ty * 16;

                    // Left 48x48: Irradiance (decoded linear -> Reinhard -> sRGB)
                    for (int py = 0; py < tilePx; ++py)
                    for (int px = 0; px < tilePx; ++px)
                    {
                        int ix = tx * 8 + Mathf.Clamp(px / 6, 0, 7);
                        int iy = Mathf.Clamp(irrTileY + Mathf.Clamp(py / 6, 0, 7), 0, irrH - 1);
                        Color raw = irrPixels[iy * irrW + ix];
                        Vector3 lin = DecodeIrradiance(raw);
                        Color32 c = stateW < 0f
                            ? new Color32(120, 20, 20, 255)
                            : HdrToColor32(lin);
                        pixels[(oy + py) * totalW + (ox + px)] = c;
                    }

                    // Right 48x48: Distance mean (grayscale normalized to maxDistVis)
                    int distOx = ox + tilePx + 2;
                    for (int py = 0; py < tilePx; ++py)
                    for (int px = 0; px < tilePx; ++px)
                    {
                        int ix = tx * 16 + Mathf.Clamp(px / 3, 0, 15);
                        int iy = Mathf.Clamp(distTileY + Mathf.Clamp(py / 3, 0, 15), 0, distH - 1);
                        Color dm = distPixels[iy * distW + ix];
                        byte v = ToByte(dm.r / Mathf.Max(0.1f, maxDistVis));
                        pixels[(oy + py) * totalW + (distOx + px)] = new Color32(v, v, v, 255);
                    }
                }
            }

            WriteColor32Png(path, pixels, totalW, totalH);
        }

        // =====================================================================
        // Screen-Space PNG Encoders
        // =====================================================================
        private static void SaveHdrPng(string path, Color[] src, int w, int h)
        {
            var dst = new Color32[w * h];
            for (int i = 0; i < src.Length; ++i)
                dst[i] = HdrToColor32(new Vector3(src[i].r, src[i].g, src[i].b));
            WriteColor32Png(path, dst, w, h);
        }

        private static void SaveLinearSrgbPng(string path, Color[] src, int w, int h)
        {
            var dst = new Color32[w * h];
            for (int i = 0; i < src.Length; ++i)
                dst[i] = LinearToColor32(new Vector3(src[i].r, src[i].g, src[i].b));
            WriteColor32Png(path, dst, w, h);
        }

        private static void SaveRaw01Png(string path, Color[] src, int w, int h)
        {
            var dst = new Color32[w * h];
            for (int i = 0; i < src.Length; ++i)
                dst[i] = new Color32(ToByte(src[i].r), ToByte(src[i].g), ToByte(src[i].b), 255);
            WriteColor32Png(path, dst, w, h);
        }

        private static void SaveAoComparisonPng(string path, Color[] ambPreAo, Color[] gb0PostAo, int w, int h)
        {
            // 3 side-by-side panels (half width each so output isn't huge): Left=Pre-AO, Mid=Post-AO, Right=SSAO Factor
            int pw = Math.Max(1, w / 2);
            int ph = Math.Max(1, h / 2);
            int outW = pw * 3 + 4;
            var dst = new Color32[outW * ph];
            FillSolid(dst, new Color32(50, 60, 75, 255));

            for (int y = 0; y < ph; ++y)
            {
                int sy = Math.Min(h - 1, y * 2);
                for (int x = 0; x < pw; ++x)
                {
                    int sx = Math.Min(w - 1, x * 2);
                    int sIdx = sy * w + sx;
                    float pre = Mathf.Clamp01(ambPreAo[sIdx].a);
                    float post = Mathf.Clamp01(gb0PostAo[sIdx].a);
                    float ratio = pre > 1e-4f ? Mathf.Clamp01(post / pre) : 1f;

                    byte bPre = ToByte(pre);
                    byte bPost = ToByte(post);
                    byte bRat = ToByte(ratio);

                    dst[y * outW + x] = new Color32(bPre, bPre, bPre, 255);
                    dst[y * outW + (pw + 2 + x)] = new Color32(bPost, bPost, bPost, 255);
                    dst[y * outW + (pw * 2 + 4 + x)] = new Color32(bRat, bRat, bRat, 255);
                }
            }
            WriteColor32Png(path, dst, outW, ph);
        }

        private static void SaveSpecSmoothPng(string path, Color[] gb1, int w, int h)
        {
            int pw = Math.Max(1, w / 2);
            int ph = Math.Max(1, h / 2);
            int outW = pw * 2 + 2;
            var dst = new Color32[outW * ph];
            FillSolid(dst, new Color32(50, 60, 75, 255));

            for (int y = 0; y < ph; ++y)
            {
                int sy = Math.Min(h - 1, y * 2);
                for (int x = 0; x < pw; ++x)
                {
                    int sx = Math.Min(w - 1, x * 2);
                    Color c = gb1[sy * w + sx];
                    byte sm = ToByte(c.a);
                    dst[y * outW + x] = LinearToColor32(new Vector3(c.r, c.g, c.b));
                    dst[y * outW + (pw + 2 + x)] = new Color32(sm, sm, sm, 255);
                }
            }
            WriteColor32Png(path, dst, outW, ph);
        }

        private static void WriteColor32Png(string path, Color32[] pixels, int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(false, false);
                byte[] png = ImageConversion.EncodeToPNG(tex);
                File.WriteAllBytes(path, png);
            }
            finally
            {
                Object.Destroy(tex);
            }
        }

        // =====================================================================
        // GPU Readback & Math Helpers
        // =====================================================================
        private static RenderTexture CreateFloatRt(string name, int w, int h) =>
            CreateRawRt(name, w, h, RenderTextureFormat.ARGBFloat);

        private static RenderTexture CreateRawRt(string name, int w, int h, RenderTextureFormat fmt)
        {
            var rt = new RenderTexture(w, h, 0, fmt, RenderTextureReadWrite.Linear)
            {
                name = name,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (!rt.Create() || !rt.IsCreated())
            {
                rt.Release();
                Object.Destroy(rt);
                throw new InvalidOperationException($"Cannot allocate diagnostic RT {name} ({w}x{h} {fmt})");
            }
            return rt;
        }

        private static Color[] ReadFloatRt(RenderTexture rt)
        {
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                return ReadFloatRtInto(rt, tex);
            }
            finally
            {
                Object.Destroy(tex);
            }
        }

        private static Color[] ReadFloatRtInto(RenderTexture rt, Texture2D reusableTex)
        {
            var prev = RenderTexture.active;
            try
            {
                RenderTexture.active = rt;
                reusableTex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                reusableTex.Apply(false, false);
                return reusableTex.GetPixels();
            }
            finally
            {
                RenderTexture.active = prev;
            }
        }

        private static Color[] ReadAtlasAsFloat(RenderTexture atlas, out int w, out int h)
        {
            w = atlas.width;
            h = atlas.height;
            var floatRt = CreateFloatRt("TSVGI_Diag_AtlasTmp", w, h);
            try
            {
                Graphics.Blit(atlas, floatRt);
                return ReadFloatRt(floatRt);
            }
            finally
            {
                ReleaseRt(ref floatRt);
            }
        }

        private static bool TrySampleWorldPos(Color[] worldDepth, int w, int h, Vector2 uv, out Vector3 worldPos)
        {
            int px = Mathf.Clamp(Mathf.RoundToInt(uv.x * (w - 1)), 0, w - 1);
            int py = Mathf.Clamp(Mathf.RoundToInt(uv.y * (h - 1)), 0, h - 1);
            Color wd = worldDepth[py * w + px];
            bool valid = SystemInfo.usesReversedZBuffer ? (wd.a > 1e-6f) : (wd.a < 0.999999f);
            if (!valid || !float.IsFinite(wd.r) || !float.IsFinite(wd.g) || !float.IsFinite(wd.b))
            {
                worldPos = Vector3.zero;
                return false;
            }
            worldPos = new Vector3(wd.r, wd.g, wd.b);
            return true;
        }

        private static Color SampleOctTile(Color[] pixels, int atlasW, int atlasH, int tileOriginX, int tileOriginY, int innerSize, Vector3 dir)
        {
            Vector2 oct = OctEncode(dir.normalized);
            float fx = tileOriginX + 1f + (oct.x * 0.5f + 0.5f) * innerSize - 0.5f;
            float fy = tileOriginY + 1f + (oct.y * 0.5f + 0.5f) * innerSize - 0.5f;

            int x0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, atlasW - 1);
            int x1 = Mathf.Clamp(x0 + 1, 0, atlasW - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(fy), 0, atlasH - 1);
            int y1 = Mathf.Clamp(y0 + 1, 0, atlasH - 1);
            float tx = Mathf.Clamp01(fx - x0);
            float ty = Mathf.Clamp01(fy - y0);

            Color c00 = pixels[y0 * atlasW + x0];
            Color c10 = pixels[y0 * atlasW + x1];
            Color c01 = pixels[y1 * atlasW + x0];
            Color c11 = pixels[y1 * atlasW + x1];
            return Color.Lerp(Color.Lerp(c00, c10, tx), Color.Lerp(c01, c11, tx), ty);
        }

        private static Vector2 OctEncode(Vector3 v)
        {
            float l1 = Mathf.Abs(v.x) + Mathf.Abs(v.y) + Mathf.Abs(v.z);
            Vector2 p = new Vector2(v.x, v.y) / Mathf.Max(l1, 1e-6f);
            if (v.z <= 0f)
            {
                float nx = (1f - Mathf.Abs(p.y)) * (p.x >= 0f ? 1f : -1f);
                float ny = (1f - Mathf.Abs(p.x)) * (p.y >= 0f ? 1f : -1f);
                p = new Vector2(nx, ny);
            }
            return p;
        }

        private static Vector3 DecodeIrradiance(Color raw)
        {
            // Matches TSVGI_IRR_GAMMA = 5.0: pow(max(raw, 0), 2.5)^2 == pow(max(raw, 0), 5.0)
            return new Vector3(
                Mathf.Pow(Mathf.Max(0f, raw.r), 5f),
                Mathf.Pow(Mathf.Max(0f, raw.g), 5f),
                Mathf.Pow(Mathf.Max(0f, raw.b), 5f));
        }

        private static float Luma(Vector3 rgb) => 0.2126f * rgb.x + 0.7152f * rgb.y + 0.0722f * rgb.z;

        private static Vector3Int WorldToVoxel(Vector3 wp, Vector3 origin) => new Vector3Int(
            Mathf.FloorToInt((wp.x - origin.x) / Voxelizer.VoxelSize),
            Mathf.FloorToInt((wp.y - origin.y) / Voxelizer.VoxelSize),
            Mathf.FloorToInt((wp.z - origin.z) / Voxelizer.VoxelSize));

        private static bool IsVoxelInBounds(int x, int y, int z) =>
            x >= 0 && x < Voxelizer.VoxelX && y >= 0 && y < Voxelizer.VoxelY && z >= 0 && z < Voxelizer.VoxelZ;

        private static int VoxelFlatIndex(int x, int y, int z) =>
            x + z * Voxelizer.VoxelX + y * (Voxelizer.VoxelX * Voxelizer.VoxelZ);

        private static bool IsVoxelSolid(uint[] bits, int flat) =>
            (bits[flat >> 5] & (1u << (flat & 31))) != 0u;

        private static bool IsWorldPosSolid(uint[] bits, Vector3 wp, Vector3 origin)
        {
            Vector3Int c = WorldToVoxel(wp, origin);
            return IsVoxelInBounds(c.x, c.y, c.z) && IsVoxelSolid(bits, VoxelFlatIndex(c.x, c.y, c.z));
        }

        private static Vector3 UnpackAlbedo(uint packed, out int conf)
        {
            if (packed == 0u)
            {
                conf = 0;
                return new Vector3(0.28f, 0.25f, 0.22f);
            }
            conf = (int)(packed >> 24);
            float r = (packed & 255u) / 255f;
            float g = ((packed >> 8) & 255u) / 255f;
            float b = ((packed >> 16) & 255u) / 255f;
            return new Vector3(r * r, g * g, b * b);
        }

        private static Vector3 UnpackSurfaceLight(uint packed, out int face, out int rankOrTimer)
        {
            if (packed == 0u)
            {
                face = -1;
                rankOrTimer = 0;
                return Vector3.zero;
            }
            face = (int)((packed >> 21) & 7u);
            rankOrTimer = (int)(packed >> 24);
            float fade = Mathf.Clamp01(rankOrTimer / 4f);
            float r = (packed & 127u) / 127f;
            float g = ((packed >> 7) & 127u) / 127f;
            float b = ((packed >> 14) & 127u) / 127f;
            float scale = 8f * fade;
            return new Vector3(r * r * scale, g * g * scale, b * b * scale);
        }

        private static Vector3Int ToroidalMod(Vector3Int c, Vector3Int dim) => new Vector3Int(
            Mod(c.x, dim.x), Mod(c.y, dim.y), Mod(c.z, dim.z));

        private static int Mod(int x, int m) { int r = x % m; return r < 0 ? r + m : r; }

        private static int StorageCoordToProbeIndex(Vector3Int sc, Vector3Int dim) =>
            sc.x + sc.z * dim.x + sc.y * (dim.x * dim.z);

        private static int PopCount32(uint v)
        {
            v -= (v >> 1) & 0x55555555u;
            v = (v & 0x33333333u) + ((v >> 2) & 0x33333333u);
            return (int)((((v + (v >> 4)) & 0x0F0F0F0Fu) * 0x01010101u) >> 24);
        }

        private static Color32 HdrToColor32(Vector3 lin)
        {
            float r = Mathf.Max(0f, lin.x);
            float g = Mathf.Max(0f, lin.y);
            float b = Mathf.Max(0f, lin.z);
            // Simple Reinhard tonemap so HDR highlights remain readable without clipping flat white
            r = r / (1f + r);
            g = g / (1f + g);
            b = b / (1f + b);
            return new Color32(
                ToByte(Mathf.LinearToGammaSpace(r)),
                ToByte(Mathf.LinearToGammaSpace(g)),
                ToByte(Mathf.LinearToGammaSpace(b)),
                255);
        }

        private static Color32 LinearToColor32(Vector3 lin) => new Color32(
            ToByte(Mathf.LinearToGammaSpace(Mathf.Clamp01(lin.x))),
            ToByte(Mathf.LinearToGammaSpace(Mathf.Clamp01(lin.y))),
            ToByte(Mathf.LinearToGammaSpace(Mathf.Clamp01(lin.z))),
            255);

        private static byte ToByte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        private static void FillSolid(Color32[] dst, Color32 c)
        {
            for (int i = 0; i < dst.Length; ++i) dst[i] = c;
        }

        private static void DrawDot(Color32[] pixels, int w, int h, int cx, int cy, int r, Color32 c)
        {
            for (int dy = -r; dy <= r; ++dy)
            for (int dx = -r; dx <= r; ++dx)
            {
                int x = cx + dx, y = cy + dy;
                if (x >= 0 && x < w && y >= 0 && y < h)
                    pixels[y * w + x] = c;
            }
        }

        private static void DrawCrosshair(Color32[] pixels, int w, int h, int cx, int cy, int arm, Color32 c)
        {
            for (int d = -arm; d <= arm; ++d)
            {
                int x = cx + d, y = cy + d;
                if (x >= 0 && x < w && cy >= 0 && cy < h) pixels[cy * w + x] = c;
                if (cx >= 0 && cx < w && y >= 0 && y < h) pixels[y * w + cx] = c;
            }
        }

        // JSON formatting helpers
        private static string Fmt(float v) => float.IsFinite(v) ? v.ToString("0.#####", CultureInfo.InvariantCulture) : "0";

        private static string EscapeJson(string s) =>
            string.IsNullOrEmpty(s) ? string.Empty : s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");

        private static void Indent(StringBuilder sb, int depth)
        {
            for (int i = 0; i < depth; ++i) sb.Append("  ");
        }

        private static void AppendStr(StringBuilder sb, int depth, string key, string val, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": \"").Append(EscapeJson(val)).Append('"').Append(comma ? ",\n" : "\n");
        }

        private static void AppendKv(StringBuilder sb, int depth, string key, int val, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": ").Append(val.ToString(CultureInfo.InvariantCulture)).Append(comma ? ",\n" : "\n");
        }

        private static void AppendKv(StringBuilder sb, int depth, string key, float val, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": ").Append(Fmt(val)).Append(comma ? ",\n" : "\n");
        }

        private static void AppendKv(StringBuilder sb, int depth, string key, bool val, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": ").Append(val ? "true" : "false").Append(comma ? ",\n" : "\n");
        }

        private static void AppendVec2(StringBuilder sb, int depth, string key, Vector2 v, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": [").Append(Fmt(v.x)).Append(", ").Append(Fmt(v.y)).Append(']').Append(comma ? ",\n" : "\n");
        }

        private static void AppendVec3(StringBuilder sb, int depth, string key, Vector3 v, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": [").Append(Fmt(v.x)).Append(", ").Append(Fmt(v.y)).Append(", ").Append(Fmt(v.z)).Append(']').Append(comma ? ",\n" : "\n");
        }

        private static void AppendVec3Int(StringBuilder sb, int depth, string key, Vector3Int v, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": [").Append(v.x).Append(", ").Append(v.y).Append(", ").Append(v.z).Append(']').Append(comma ? ",\n" : "\n");
        }

        private static void AppendColor(StringBuilder sb, int depth, string key, Color c, bool comma)
        {
            Indent(sb, depth);
            sb.Append('"').Append(key).Append("\": [").Append(Fmt(c.r)).Append(", ").Append(Fmt(c.g)).Append(", ").Append(Fmt(c.b)).Append(']').Append(comma ? ",\n" : "\n");
        }

        private void ReleaseFrame0Rts()
        {
            ReleaseRt(ref _rtGb0);
            ReleaseRt(ref _rtGb1);
            ReleaseRt(ref _rtGb2);
            ReleaseRt(ref _rtAmb);
            ReleaseRt(ref _rtScene);
            ReleaseRt(ref _rtWorldDepth);
            ReleaseRt(ref _rtGeoNormal);
            ReleaseRt(ref _rtGiOnly);
            ReleaseRt(ref _rtFinal);
            ReleaseRt(ref _rtConfidence);
            ReleaseRt(ref _rtVoxels);
        }

        private void ReleaseTraceResources()
        {
            ReleaseRt(ref _traceIrrCopyRt);
            ReleaseRt(ref _traceIrrFloatRt);
            ReleaseRt(ref _traceDistCopyRt);
            ReleaseRt(ref _traceDistFloatRt);
            if (_traceIrrTex != null) { Object.Destroy(_traceIrrTex); _traceIrrTex = null; }
            if (_traceDistTex != null) { Object.Destroy(_traceDistTex); _traceDistTex = null; }
        }

        private static void ReleaseRt(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Object.Destroy(rt);
            rt = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseFrame0Rts();
            ReleaseTraceResources();
            _state = State.Idle;
        }
    }
}

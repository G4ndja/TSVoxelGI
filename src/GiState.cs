using UnityEngine;

namespace TSVoxelGIprototipe
{
    internal enum DebugViewMode
    {
        Final = 0,
        GiOnly = 1,
        Voxels = 2,
        Before = 3,
        Confidence = 4,
        GeoNormal = 5
    }

    internal enum GiStatusKind : byte
    {
        Idle = 0,
        ShaderInitFailed = 1,
        Disabled = 2,
        WaitingForBoard = 3,
        RequiresDeferred = 4,
        Voxelizing = 5,
        Active = 6
    }

    internal sealed class GiState
    {
        public bool Enabled = true;
        public bool HoldBefore;

        public float GiIntensity = 1.0f;
        public float AmbientReplace = 0.85f;
        public float SkyWeight = 1.0f;
        public float SunBounce = 1.25f;
        public float TorchBounce = 1.50f;
        public float MultiBounce = 0.72f;

        public float Hysteresis = 0.97f;
        public float NormalBias = 0.22f;
        public float ViewBias = 0.16f;
        public float ProbeSpacing = 2.0f;
        public int GiRadius = 32;
        public int ActiveProbeCount, ActiveRadius;
        public int ProbesPerFrame = 384;
        public int RaysPerProbe = 48;
        public bool ProbeRelocation = true;
        public bool GBufferAlbedoFeedback = true;

        public DebugViewMode DebugView = DebugViewMode.Final;
        public bool Russian;
        public float WindowX = -1f;
        public float WindowY = -1f;

        // Live runtime telemetry (display only)
        public int NativeLightCount;
        public int SceneLightCount;
        public int DynamicLightCount;
        public int TotalActiveLights;
        public int VoxelizedZoneCount;
        public int VoxelizedInstanceCount;
        public bool VoxelizerReady;
        public bool DdgiReady;
        public GiStatusKind StatusKind = GiStatusKind.Idle;
        public string StatusNote = "Idle";

        // On-demand GPU Frame Diagnostics Dump state
        public bool DiagRecording;
        public int DiagTraceFrame;
        public int DiagTraceTotal = FrameDiagnosticsDumper.TraceFrameTarget;
        public string DiagStatusMessage = string.Empty;
        public float DiagStatusUntil;

        public void ResetDefaults()
        {
            GiIntensity = 1.0f;
            AmbientReplace = 0.85f;
            SkyWeight = 1.0f;
            SunBounce = 1.25f;
            TorchBounce = 1.50f;
            MultiBounce = 0.72f;
            Hysteresis = 0.97f;
            NormalBias = 0.22f;
            ViewBias = 0.16f;
            ProbeSpacing = 2.0f;
            GiRadius = 32;
            ProbesPerFrame = 384;
            RaysPerProbe = 48;
            ProbeRelocation = true;
            GBufferAlbedoFeedback = true;
            DebugView = DebugViewMode.Final;
        }

        public static int MaxRadiusForSpacing(float spacing) => spacing <= 1.25f ? 32 : 40;

        public static int SnapRadius(int radius, float spacing = 2.0f)
        {
            int maxR = MaxRadiusForSpacing(spacing);
            int snapped = ((radius + 2) / 4) * 4;
            return Mathf.Clamp(snapped, 16, maxR);
        }
    }
}

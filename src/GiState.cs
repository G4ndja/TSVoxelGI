namespace TSVoxelGIprototipe
{
    internal enum DebugViewMode
    {
        Final = 0,
        GiOnly = 1,
        Voxels = 2,
        Before = 3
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

        public float Hysteresis = 0.94f;
        public float NormalBias = 0.25f;
        public float ViewBias = 0.12f;
        public float ProbeSpacing = 2.5f;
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
        public string StatusNote = "Idle";

        public void ResetDefaults()
        {
            GiIntensity = 1.0f;
            AmbientReplace = 0.85f;
            SkyWeight = 1.0f;
            SunBounce = 1.25f;
            TorchBounce = 1.50f;
            MultiBounce = 0.72f;
            Hysteresis = 0.94f;
            NormalBias = 0.25f;
            ViewBias = 0.12f;
            ProbeSpacing = 2.5f;
            ProbesPerFrame = 384;
            RaysPerProbe = 48;
            ProbeRelocation = true;
            GBufferAlbedoFeedback = true;
            DebugView = DebugViewMode.Final;
        }
    }
}

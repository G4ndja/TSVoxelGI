using UnityEngine;

namespace TSVoxelGI
{
    internal enum DebugViewMode { Final = 0, GiOnly = 1, Voxels = 2, Before = 3, Confidence = 4, GeoNormal = 5 }

    internal enum GiStatusKind : byte { Failed, Disabled, WaitingForBoard, RequiresDeferred, Voxelizing, Active }

    /// <summary>Settings and what the window shows. Defaults are in ResetDefaults only.</summary>
    internal sealed class GiState
    {
        public bool Enabled = true;
        public bool HoldBefore;
        public bool Russian;
        public float WindowX = -1f, WindowY = -1f;

        public float GiIntensity, IndoorDarkness, SkyWeight, SunBounce, TorchBounce, MultiBounce;
        public float Stability, NormalBias, ViewBias, ProbeSpacing;
        public int GiRadius, ProbesPerFrame, RaysPerProbe;
        public bool ProbeRelocation, ScreenColors;
        public DebugViewMode DebugView;

        // Read by the window
        public GiStatusKind Status = GiStatusKind.WaitingForBoard;
        public int Probes, VisibleProbes, ActiveRadius, Zones;
        public int NativeLights, SceneLights, DynamicLights, DroppedLights;

        public static readonly GiState Defaults = new GiState();

        public GiState() => ResetDefaults();

        public void ResetDefaults()
        {
            GiIntensity = 1f;
            IndoorDarkness = 0.75f;
            SkyWeight = 1f;
            SunBounce = 2f;
            TorchBounce = 3f;
            MultiBounce = 0.9f;
            Stability = 0.97f;
            NormalBias = 0.22f;
            ViewBias = 0.16f;
            ProbeSpacing = 1f;
            GiRadius = 32;
            ProbesPerFrame = 768;
            RaysPerProbe = 64;
            ProbeRelocation = true;
            ScreenColors = true;
            DebugView = DebugViewMode.Final;
        }

        /// <summary>The grid has a limited number of probes, so wider spacing reaches further.</summary>
        public void SetSpacing(float spacing)
        {
            ProbeSpacing = Mathf.Clamp(Mathf.Round(spacing * 2f) * 0.5f, 1f, 2f);
            GiRadius = MaxRadius(ProbeSpacing);
        }

        public static int MaxRadius(float spacing) => spacing <= 1.25f ? 32 : 40;

        public static int SnapRadius(int radius, float spacing) => Mathf.Clamp((radius + 2) / 4 * 4, 16, MaxRadius(spacing));
    }
}

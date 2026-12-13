using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Bounce.ManagedCollections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace TSVoxelGIprototipe
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct GiPointLightGpu
    {
        public Vector4 PositionRange;   // xyz = world pos, w = range
        public Vector4 ColorIntensity;  // rgb = linear color, w = intensity
        public Vector4 DirectionCone;   // xyz = normalized spot dir, w = cos(halfAngle) or -2 for point

        public const int Stride = 48;
    }

    /// <summary>
    /// Collects Sun, live RenderSettings ambient, native TaleSpire PlaceableLightManager lights,
    /// and (via optional soft reflection) TSDynamicLights custom point/spot lights with zero per-frame GC.
    /// </summary>
    internal sealed class SceneLightCollector : IDisposable
    {
        public const int MaxLights = 128;
        private const string DynamicLightsGuid = "com.akmen.talespire.dynamiclights";

        private static readonly FieldInfo ApplierField =
            typeof(AtmosphereManager).GetField("_applier", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SunLightField =
            typeof(AtmosphereApplier).GetField("_sunLight", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo LightSetsField =
            typeof(PlaceableLightManager).GetField("_lightSets", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly ManualLogSource _log;
        private readonly GiPointLightGpu[] _lights = new GiPointLightGpu[MaxLights];
        private readonly float[] _lightScores = new float[MaxLights];
        private readonly Vector3[] _shDirs = { Vector3.up, Vector3.right, Vector3.down };
        private readonly Color[] _shResults = new Color[3];
        private ComputeBuffer _lightBuffer;

        // Cached optional soft-reflection bindings for TSDynamicLights
        private bool _dlProbed;
        private object _dlPlugin;
        private FieldInfo _dlStoreField;
        private PropertyInfo _dlLightsProp;
        private PropertyInfo _dlPosProp;
        private FieldInfo _dlDirField;
        private FieldInfo _dlColorField;
        private FieldInfo _dlIntensityField;
        private FieldInfo _dlRangeField;
        private FieldInfo _dlAngleField;
        private FieldInfo _dlKindField;
        private FieldInfo _dlEnabledField;

        public ComputeBuffer LightBuffer => _lightBuffer;
        public int ActiveLightCount { get; private set; }
        public int NativeLightCount { get; private set; }
        public int DynamicLightCount { get; private set; }

        public Vector3 SunDirectionToSun { get; private set; } = Vector3.up;
        public Color SunLinearColor { get; private set; } = Color.black;
        public bool SunActive { get; private set; }

        public Color AmbientSkyLinear { get; private set; } = new Color(0.25f, 0.28f, 0.34f);
        public Color AmbientEquatorLinear { get; private set; } = new Color(0.20f, 0.22f, 0.25f);
        public Color AmbientGroundLinear { get; private set; } = new Color(0.10f, 0.10f, 0.11f);

        public SceneLightCollector(ManualLogSource log)
        {
            _log = log;
            _lightBuffer = new ComputeBuffer(MaxLights, GiPointLightGpu.Stride, ComputeBufferType.Structured);
            _lightBuffer.SetData(_lights);
        }

        /// <summary>
        /// Reads live RenderSettings ambient (must be called in OnPreRender after AtmosphereApplier,
        /// TSDynamicWeather-Effects, and TSCustomLut have all finished LateUpdate).
        /// </summary>
        public void CaptureLiveEnvironment()
        {
            bool isLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            AmbientMode mode = RenderSettings.ambientMode;

            if (mode == AmbientMode.Trilight)
            {
                AmbientSkyLinear = ToLinear(RenderSettings.ambientSkyColor, isLinear);
                AmbientEquatorLinear = ToLinear(RenderSettings.ambientEquatorColor, isLinear);
                AmbientGroundLinear = ToLinear(RenderSettings.ambientGroundColor, isLinear);
            }
            else if (mode == AmbientMode.Flat)
            {
                Color flat = ToLinear(RenderSettings.ambientSkyColor, isLinear);
                AmbientSkyLinear = flat;
                AmbientEquatorLinear = flat;
                AmbientGroundLinear = flat;
            }
            else
            {
                // Skybox mode: evaluate Unity's actual ambient SH probe and scale by ambientIntensity
                float intensity = Mathf.Max(0f, RenderSettings.ambientIntensity);
                RenderSettings.ambientProbe.Evaluate(_shDirs, _shResults);
                AmbientSkyLinear = ClampNonNegative(_shResults[0] * intensity);
                AmbientEquatorLinear = ClampNonNegative(_shResults[1] * intensity);
                AmbientGroundLinear = ClampNonNegative(_shResults[2] * intensity);
            }

            CaptureSun(isLinear);
        }

        private void CaptureSun(bool isLinear)
        {
            SunActive = false;
            SunLinearColor = Color.black;
            SunDirectionToSun = Vector3.up;

            Light sun = null;
            if (AtmosphereManager.HasInstance && ApplierField != null && SunLightField != null)
            {
                var applier = ApplierField.GetValue(AtmosphereManager.Instance) as AtmosphereApplier;
                if (applier != null)
                    sun = SunLightField.GetValue(applier) as Light;
            }
            if (sun == null)
                sun = RenderSettings.sun;

            if (sun != null && sun.enabled && sun.gameObject.activeInHierarchy && sun.intensity > 0.001f)
            {
                SunActive = true;
                SunDirectionToSun = (-sun.transform.forward).normalized;
                Color c = ToLinear(sun.color, isLinear);
                SunLinearColor = new Color(c.r * sun.intensity, c.g * sun.intensity, c.b * sun.intensity, 1f);
            }
        }

        /// <summary>
        /// Collects up to MaxLights active lights intersecting the expanded voxel volume
        /// (both native TaleSpire PlaceableLightManager lights and TSDynamicLights custom lights).
        /// </summary>
        public void CollectLocalLights(Vector3 volumeCenter, Vector3 volumeHalfExtents)
        {
            ActiveLightCount = 0;
            NativeLightCount = 0;
            DynamicLightCount = 0;

            bool isLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            float margin = 12f;
            Vector3 minB = volumeCenter - volumeHalfExtents - new Vector3(margin, margin, margin);
            Vector3 maxB = volumeCenter + volumeHalfExtents + new Vector3(margin, margin, margin);

            CollectNativePlaceableLights(volumeCenter, minB, maxB, isLinear);
            CollectTSDynamicLights(volumeCenter, minB, maxB, isLinear);

            if (ActiveLightCount > 0 && _lightBuffer != null)
                _lightBuffer.SetData(_lights, 0, 0, ActiveLightCount);
        }

        private void CollectNativePlaceableLights(Vector3 center, Vector3 minB, Vector3 maxB, bool isLinear)
        {
            if (!PlaceableLightManager.HasInstance || LightSetsField == null)
                return;

            var sets = LightSetsField.GetValue(PlaceableLightManager.Instance) as BList<PlaceableLightManager.LightSet>;
            if (sets == null || sets.Length == 0)
                return;

            var buf = sets.GetBufferUnsafe(out int setCount);
            for (int s = 0; s < setCount; ++s)
            {
                var set = buf[s];
                if (set == null) continue;

                if (set.StaticLightGpuData.IsCreated && set.StaticLightGpuData.Length > 0)
                {
                    bool hasRender = set.StaticLightRenderData.IsCreated &&
                                     set.StaticLightRenderData.Length == set.StaticLightGpuData.Length;
                    int count = set.StaticLightGpuData.Length;
                    for (int i = 0; i < count; ++i)
                    {
                        if (hasRender && set.StaticLightRenderData[i].IsHidden) continue;
                        AddNativeGpuLight(set.StaticLightGpuData[i], center, minB, maxB, isLinear);
                    }
                }

                if (set.DynamicLightGpuData.IsCreated && set.DynamicLightGpuData.Length > 0)
                {
                    bool hasRender = set.DynamicLightRenderData.IsCreated &&
                                     set.DynamicLightRenderData.Length == set.DynamicLightGpuData.Length;
                    int count = set.DynamicLightGpuData.Length;
                    for (int i = 0; i < count; ++i)
                    {
                        if (hasRender && set.DynamicLightRenderData[i].IsHidden) continue;
                        AddNativeGpuLight(set.DynamicLightGpuData[i], center, minB, maxB, isLinear);
                    }
                }
            }
        }

        private void AddNativeGpuLight(in TsLight.GpuData gpu, Vector3 center, Vector3 minB, Vector3 maxB, bool isLinear)
        {
            float4 pr = gpu.PositionAndRange;
            float4 ci = gpu.ColorAndIntensity;
            float range = pr.w;
            float intensity = ci.w;
            if (range <= 0.1f || intensity <= 0.01f)
                return;

            Vector3 pos = new Vector3(pr.x, pr.y, pr.z);
            if (pos.x + range < minB.x || pos.x - range > maxB.x ||
                pos.y + range < minB.y || pos.y - range > maxB.y ||
                pos.z + range < minB.z || pos.z - range > maxB.z)
                return;

            Color col = ToLinear(new Color(ci.x, ci.y, ci.z, 1f), isLinear);
            var entry = new GiPointLightGpu
            {
                PositionRange = new Vector4(pos.x, pos.y, pos.z, range),
                ColorIntensity = new Vector4(col.r, col.g, col.b, intensity),
                DirectionCone = new Vector4(0f, -1f, 0f, -2f)
            };

            if (InsertLight(entry, pos, range, intensity, center))
                NativeLightCount++;
        }

        private void ProbeDynamicLightsPlugin()
        {
            if (_dlProbed) return;
            _dlProbed = true;

            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(DynamicLightsGuid, out var info) || info?.Instance == null)
                    return;

                _dlPlugin = info.Instance;
                var pluginType = _dlPlugin.GetType();
                _dlStoreField = pluginType.GetField("_store", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_dlStoreField == null) return;

                var storeType = _dlStoreField.FieldType;
                _dlLightsProp = storeType.GetProperty("Lights", BindingFlags.Instance | BindingFlags.Public);
                if (_dlLightsProp == null) return;

                var entryType = pluginType.Assembly.GetType("TSDynamicLights.LightEntry");
                if (entryType == null) return;

                _dlPosProp = entryType.GetProperty("Position", BindingFlags.Instance | BindingFlags.Public);
                _dlDirField = entryType.GetField("Direction", BindingFlags.Instance | BindingFlags.Public);
                _dlColorField = entryType.GetField("Color", BindingFlags.Instance | BindingFlags.Public);
                _dlIntensityField = entryType.GetField("Intensity", BindingFlags.Instance | BindingFlags.Public);
                _dlRangeField = entryType.GetField("Range", BindingFlags.Instance | BindingFlags.Public);
                _dlAngleField = entryType.GetField("Angle", BindingFlags.Instance | BindingFlags.Public);
                _dlKindField = entryType.GetField("Kind", BindingFlags.Instance | BindingFlags.Public);
                _dlEnabledField = entryType.GetField("Enabled", BindingFlags.Instance | BindingFlags.Public);

                _log?.LogInfo("Detected TSDynamicLights — custom dynamic lights will contribute to Voxel-DDGI bounce lighting.");
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"Optional TSDynamicLights bridge unavailable: {ex.Message}");
                _dlPlugin = null;
            }
        }

        private void CollectTSDynamicLights(Vector3 center, Vector3 minB, Vector3 maxB, bool isLinear)
        {
            if (!_dlProbed)
                ProbeDynamicLightsPlugin();

            if (_dlPlugin == null || _dlStoreField == null || _dlLightsProp == null || _dlPosProp == null)
                return;

            try
            {
                object store = _dlStoreField.GetValue(_dlPlugin);
                if (store == null) return;
                if (!(_dlLightsProp.GetValue(store) is IList list) || list.Count == 0) return;

                for (int i = 0; i < list.Count; ++i)
                {
                    object item = list[i];
                    if (item == null) continue;
                    if (_dlEnabledField != null && !(bool)_dlEnabledField.GetValue(item)) continue;

                    float range = (float)_dlRangeField.GetValue(item);
                    float intensity = (float)_dlIntensityField.GetValue(item);
                    if (range <= 0.1f || intensity <= 0.01f) continue;

                    Vector3 pos = (Vector3)_dlPosProp.GetValue(item);
                    if (pos.x + range < minB.x || pos.x - range > maxB.x ||
                        pos.y + range < minB.y || pos.y - range > maxB.y ||
                        pos.z + range < minB.z || pos.z - range > maxB.z)
                        continue;

                    Color rawCol = (Color)_dlColorField.GetValue(item);
                    Color col = ToLinear(rawCol, isLinear);

                    int kind = _dlKindField != null ? Convert.ToInt32(_dlKindField.GetValue(item)) : 0;
                    Vector3 dir = _dlDirField != null ? (Vector3)_dlDirField.GetValue(item) : Vector3.down;
                    if (dir.sqrMagnitude < 1e-4f) dir = Vector3.down;
                    else dir.Normalize();

                    float cosCone = -2f;
                    if (kind == 1 && _dlAngleField != null)
                    {
                        float angle = Mathf.Clamp((float)_dlAngleField.GetValue(item), 5f, 175f);
                        cosCone = Mathf.Cos(angle * 0.5f * Mathf.Deg2Rad);
                    }

                    var entry = new GiPointLightGpu
                    {
                        PositionRange = new Vector4(pos.x, pos.y, pos.z, range),
                        ColorIntensity = new Vector4(col.r, col.g, col.b, intensity),
                        DirectionCone = new Vector4(dir.x, dir.y, dir.z, cosCone)
                    };

                    if (InsertLight(entry, pos, range, intensity, center))
                        DynamicLightCount++;
                }
            }
            catch
            {
                // Keep prototype resilient if TSDynamicLights changes internals in future versions
            }
        }

        private bool InsertLight(in GiPointLightGpu entry, Vector3 pos, float range, float intensity, Vector3 center)
        {
            // Higher score = more visually important to the current probe volume
            float distSq = (pos - center).sqrMagnitude;
            float score = (intensity * range) / (4f + distSq);

            if (ActiveLightCount < MaxLights)
            {
                int idx = ActiveLightCount++;
                _lights[idx] = entry;
                _lightScores[idx] = score;
                return true;
            }

            // Replace lowest-importance light if this one is stronger/closer
            int minIdx = 0;
            float minScore = _lightScores[0];
            for (int i = 1; i < MaxLights; ++i)
            {
                if (_lightScores[i] < minScore)
                {
                    minScore = _lightScores[i];
                    minIdx = i;
                }
            }

            if (score > minScore)
            {
                _lights[minIdx] = entry;
                _lightScores[minIdx] = score;
                return true;
            }
            return false;
        }

        private static Color ToLinear(Color c, bool isLinear)
        {
            Color lin = isLinear ? c.linear : c;
            return ClampNonNegative(lin);
        }

        private static Color ClampNonNegative(Color c) =>
            new Color(Mathf.Max(0f, c.r), Mathf.Max(0f, c.g), Mathf.Max(0f, c.b), 1f);

        public void Dispose()
        {
            _lightBuffer?.Release();
            _lightBuffer = null;
        }
    }
}

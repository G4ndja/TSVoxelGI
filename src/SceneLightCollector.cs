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
using Object = UnityEngine.Object;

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
    /// active scene Unity Light components (LightFlicker fireplaces/campfires), and optional TSDynamicLights.
    /// Packs up to 512 lights into an 8x2x8 spatial cluster grid (32 lights/cluster) for fast GPU ray shading.
    /// </summary>
    internal sealed class SceneLightCollector : IDisposable
    {
        public const int MaxLights = 512;
        public const int ClusterX = 8;
        public const int ClusterY = 2;
        public const int ClusterZ = 8;
        public const int ClusterCount = ClusterX * ClusterY * ClusterZ;
        public const int MaxLightsPerCluster = 32;

        private const string DynamicLightsGuid = "com.akmen.talespire.dynamiclights";
        private const float SceneLightRescanInterval = 0.5f;

        private enum LightSourceKind : byte { Native = 0, Scene = 1, Dynamic = 2 }

        private static readonly FieldInfo ApplierField =
            typeof(AtmosphereManager).GetField("_applier", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SunLightField =
            typeof(AtmosphereApplier).GetField("_sunLight", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo LightSetsField =
            typeof(PlaceableLightManager).GetField("_lightSets", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly ManualLogSource _log;
        private readonly GiPointLightGpu[] _lights = new GiPointLightGpu[MaxLights];
        private readonly float[] _lightScores = new float[MaxLights];
        private readonly LightSourceKind[] _lightKinds = new LightSourceKind[MaxLights];
        private readonly uint[] _clusterCounts = new uint[ClusterCount];
        private readonly uint[] _clusterIndices = new uint[ClusterCount * MaxLightsPerCluster];

        private readonly Vector3[] _shDirs = { Vector3.up, Vector3.right, Vector3.down };
        private readonly Color[] _shResults = new Color[3];
        private readonly List<Light> _cachedSceneLights = new List<Light>(64);

        private ComputeBuffer _lightBuffer;
        private ComputeBuffer _clusterCountsBuffer;
        private ComputeBuffer _clusterIndicesBuffer;
        private float _nextSceneLightScan;

        // Optional soft-reflection bindings for TSDynamicLights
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
        public ComputeBuffer ClusterCountsBuffer => _clusterCountsBuffer;
        public ComputeBuffer ClusterIndicesBuffer => _clusterIndicesBuffer;

        public int ActiveLightCount { get; private set; }
        public int NativeLightCount { get; private set; }
        public int SceneLightCount { get; private set; }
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
            _clusterCountsBuffer = new ComputeBuffer(ClusterCount, sizeof(uint), ComputeBufferType.Structured);
            _clusterIndicesBuffer = new ComputeBuffer(ClusterCount * MaxLightsPerCluster, sizeof(uint), ComputeBufferType.Structured);

            _lightBuffer.SetData(_lights);
            _clusterCountsBuffer.SetData(_clusterCounts);
            _clusterIndicesBuffer.SetData(_clusterIndices);
        }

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

        public void CollectLocalLights(Vector3 voxelGridMin, Vector3 voxelGridSize, Vector3 focusCenter)
        {
            ActiveLightCount = 0;
            NativeLightCount = 0;
            SceneLightCount = 0;
            DynamicLightCount = 0;

            bool isLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Vector3 minB = voxelGridMin;
            Vector3 maxB = voxelGridMin + voxelGridSize;

            CollectNativePlaceableLights(focusCenter, minB, maxB);
            CollectUnitySceneLights(focusCenter, minB, maxB, isLinear);
            CollectTSDynamicLights(focusCenter, minB, maxB, isLinear);

            // Tally exact stored light counts by source
            for (int i = 0; i < ActiveLightCount; ++i)
            {
                switch (_lightKinds[i])
                {
                    case LightSourceKind.Native: NativeLightCount++; break;
                    case LightSourceKind.Scene: SceneLightCount++; break;
                    case LightSourceKind.Dynamic: DynamicLightCount++; break;
                }
            }

            BuildAndUploadClusters(voxelGridMin, voxelGridSize);
        }

        private void BuildAndUploadClusters(Vector3 gridMin, Vector3 gridSize)
        {
            Array.Clear(_clusterCounts, 0, ClusterCount);

            if (ActiveLightCount > 0)
            {
                float invCellX = ClusterX / Mathf.Max(gridSize.x, 1f);
                float invCellY = ClusterY / Mathf.Max(gridSize.y, 1f);
                float invCellZ = ClusterZ / Mathf.Max(gridSize.z, 1f);

                for (int li = 0; li < ActiveLightCount; ++li)
                {
                    Vector4 pr = _lights[li].PositionRange;
                    float r = pr.w;

                    int x0 = Mathf.Clamp(Mathf.FloorToInt((pr.x - r - gridMin.x) * invCellX), 0, ClusterX - 1);
                    int x1 = Mathf.Clamp(Mathf.FloorToInt((pr.x + r - gridMin.x) * invCellX), 0, ClusterX - 1);
                    int y0 = Mathf.Clamp(Mathf.FloorToInt((pr.y - r - gridMin.y) * invCellY), 0, ClusterY - 1);
                    int y1 = Mathf.Clamp(Mathf.FloorToInt((pr.y + r - gridMin.y) * invCellY), 0, ClusterY - 1);
                    int z0 = Mathf.Clamp(Mathf.FloorToInt((pr.z - r - gridMin.z) * invCellZ), 0, ClusterZ - 1);
                    int z1 = Mathf.Clamp(Mathf.FloorToInt((pr.z + r - gridMin.z) * invCellZ), 0, ClusterZ - 1);

                    for (int y = y0; y <= y1; ++y)
                    {
                        int yOff = y * (ClusterX * ClusterZ);
                        for (int z = z0; z <= z1; ++z)
                        {
                            int yzOff = yOff + z * ClusterX;
                            for (int x = x0; x <= x1; ++x)
                            {
                                int clIdx = yzOff + x;
                                uint cur = _clusterCounts[clIdx];
                                if (cur < MaxLightsPerCluster)
                                {
                                    _clusterIndices[clIdx * MaxLightsPerCluster + (int)cur] = (uint)li;
                                    _clusterCounts[clIdx] = cur + 1u;
                                }
                            }
                        }
                    }
                }

                _lightBuffer?.SetData(_lights, 0, 0, ActiveLightCount);
            }

            _clusterCountsBuffer?.SetData(_clusterCounts);
            _clusterIndicesBuffer?.SetData(_clusterIndices);
        }

        private void CollectNativePlaceableLights(Vector3 center, Vector3 minB, Vector3 maxB)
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

                if (set.StaticLightRenderData.IsCreated && set.StaticLightRenderData.Length > 0)
                {
                    int count = set.StaticLightRenderData.Length;
                    for (int i = 0; i < count; ++i)
                        AddNativeRenderLight(set.StaticLightRenderData[i], center, minB, maxB);
                }

                if (set.DynamicLightRenderData.IsCreated && set.DynamicLightRenderData.Length > 0)
                {
                    int count = set.DynamicLightRenderData.Length;
                    for (int i = 0; i < count; ++i)
                        AddNativeRenderLight(set.DynamicLightRenderData[i], center, minB, maxB);
                }
            }
        }

        private void AddNativeRenderLight(in PlaceableLightManager.TsLightRenderData rd, Vector3 center, Vector3 minB, Vector3 maxB)
        {
            if (rd.IsHidden)
                return;

            float4 pr = rd.ProcessedPosAndRange;
            if (pr.w <= 1e-6f)
                return;

            float range = 1f / Mathf.Sqrt(pr.w);
            if (range <= 0.15f)
                return;

            float4 ci = rd.ProcessedColorAndIntensity;
            float maxRgb = Mathf.Max(ci.x, Mathf.Max(ci.y, ci.z));
            if (maxRgb <= 0.01f)
                return;

            Vector3 pos = new Vector3(pr.x, pr.y, pr.z);
            if (pos.x + range < minB.x || pos.x - range > maxB.x ||
                pos.y + range < minB.y || pos.y - range > maxB.y ||
                pos.z + range < minB.z || pos.z - range > maxB.z)
                return;

            var entry = new GiPointLightGpu
            {
                PositionRange = new Vector4(pos.x, pos.y, pos.z, range),
                ColorIntensity = new Vector4(Mathf.Max(0f, ci.x), Mathf.Max(0f, ci.y), Mathf.Max(0f, ci.z), 1f),
                DirectionCone = new Vector4(0f, -1f, 0f, -2f)
            };

            InsertLight(entry, pos, range, maxRgb, center, LightSourceKind.Native);
        }

        private void CollectUnitySceneLights(Vector3 center, Vector3 minB, Vector3 maxB, bool isLinear)
        {
            float now = Time.unscaledTime;
            if (now >= _nextSceneLightScan)
            {
                _nextSceneLightScan = now + SceneLightRescanInterval;
                _cachedSceneLights.Clear();
                var all = Object.FindObjectsOfType<Light>();
                for (int i = 0; i < all.Length; ++i)
                {
                    var lt = all[i];
                    if (lt != null && (lt.type == LightType.Point || lt.type == LightType.Spot))
                        _cachedSceneLights.Add(lt);
                }
            }

            for (int i = 0; i < _cachedSceneLights.Count; ++i)
            {
                var lt = _cachedSceneLights[i];
                if (lt == null || !lt.enabled || !lt.gameObject.activeInHierarchy)
                    continue;
                float range = lt.range;
                float intensity = lt.intensity;
                if (range <= 0.15f || intensity <= 0.01f)
                    continue;

                Vector3 pos = lt.transform.position;
                if (pos.x + range < minB.x || pos.x - range > maxB.x ||
                    pos.y + range < minB.y || pos.y - range > maxB.y ||
                    pos.z + range < minB.z || pos.z - range > maxB.z)
                    continue;

                Color col = ToLinear(lt.color, isLinear);
                Vector3 dir = lt.transform.forward;
                float cosCone = lt.type == LightType.Spot
                    ? Mathf.Cos(Mathf.Clamp(lt.spotAngle, 5f, 175f) * 0.5f * Mathf.Deg2Rad)
                    : -2f;

                var entry = new GiPointLightGpu
                {
                    PositionRange = new Vector4(pos.x, pos.y, pos.z, range),
                    ColorIntensity = new Vector4(col.r, col.g, col.b, intensity),
                    DirectionCone = new Vector4(dir.x, dir.y, dir.z, cosCone)
                };

                InsertLight(entry, pos, range, intensity, center, LightSourceKind.Scene);
            }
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

                    InsertLight(entry, pos, range, intensity, center, LightSourceKind.Dynamic);
                }
            }
            catch
            {
                // Keep resilient
            }
        }

        private void InsertLight(in GiPointLightGpu entry, Vector3 pos, float range, float intensity, Vector3 center, LightSourceKind kind)
        {
            float distSq = (pos - center).sqrMagnitude;
            float score = (intensity * range) / (4f + distSq);

            if (ActiveLightCount < MaxLights)
            {
                int idx = ActiveLightCount++;
                _lights[idx] = entry;
                _lightScores[idx] = score;
                _lightKinds[idx] = kind;
                return;
            }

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
                _lightKinds[minIdx] = kind;
            }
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
            _clusterCountsBuffer?.Release();
            _clusterIndicesBuffer?.Release();
            _lightBuffer = null;
            _clusterCountsBuffer = null;
            _clusterIndicesBuffer = null;
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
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
    /// active scene Unity Light components (LightFlicker fireplaces/campfires), and optional TSDynamicLights
    /// (including multiplayer non-GM _lightSession.Remote lights and Native-backend deduplication).
    /// Packs up to 512 lights into a power-sorted 8x2x8 spatial cluster grid (32 lights/cluster).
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
        private const string DynamicLightsNativeGoName = "TSDynamicLights Native Light";
        private const float SceneLightRescanInterval = 2.5f;
        private const float DuplicateLightDistSq = 0.0225f; // 15 cm proximity deduplication

        private enum LightSourceKind : byte { Native = 0, Scene = 1, Dynamic = 2 }

        private static readonly FieldInfo ApplierField =
            typeof(AtmosphereManager).GetField("_applier", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SunLightField =
            typeof(AtmosphereApplier).GetField("_sunLight", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo LightSetsField =
            typeof(PlaceableLightManager).GetField("_lightSets", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly Func<AtmosphereManager, AtmosphereApplier> GetApplierFast =
            CompileRefFieldGetter<AtmosphereManager, AtmosphereApplier>(ApplierField);
        private static readonly Func<AtmosphereApplier, Light> GetSunLightFast =
            CompileRefFieldGetter<AtmosphereApplier, Light>(SunLightField);
        private static readonly Func<PlaceableLightManager, BList<PlaceableLightManager.LightSet>> GetLightSetsFast =
            CompileRefFieldGetter<PlaceableLightManager, BList<PlaceableLightManager.LightSet>>(LightSetsField);

        private readonly ManualLogSource _log;
        private readonly GiPointLightGpu[] _lights = new GiPointLightGpu[MaxLights];
        private readonly float[] _lightScores = new float[MaxLights];
        private readonly float[] _lightPower = new float[MaxLights];
        private readonly int[] _sortedOrder = new int[MaxLights];
        private readonly LightSourceKind[] _lightKinds = new LightSourceKind[MaxLights];
        private readonly uint[] _clusterCounts = new uint[ClusterCount];
        private readonly uint[] _clusterIndices = new uint[ClusterCount * MaxLightsPerCluster];

        private readonly Vector3[] _shDirs =
        {
            Vector3.up, Vector3.down,
            Vector3.right, Vector3.left, Vector3.forward, Vector3.back
        };
        private readonly Color[] _shResults = new Color[6];
        private readonly List<Light> _cachedSceneLights = new List<Light>(64);

        private ComputeBuffer _lightBuffer;
        private ComputeBuffer _clusterCountsBuffer;
        private ComputeBuffer _clusterIndicesBuffer;
        private float _nextSceneLightScan;

        // Optional zero-GC compiled bindings (with defensive reflection fallback) for TSDynamicLights
        private bool _dlProbed;
        private object _dlPlugin;
        private FieldInfo _dlStoreField;
        private FieldInfo _dlSessionField;
        private PropertyInfo _dlLightsProp;
        private PropertyInfo _dlRemoteProp;
        private Func<object, bool> _getDlStoreCanEdit;
        private Func<object, bool> _getDlSessionFollowing;

        private Func<object, Vector3> _getDlPos;
        private Func<object, Vector3> _getDlDir;
        private Func<object, Color> _getDlColor;
        private Func<object, float> _getDlIntensity;
        private Func<object, float> _getDlRange;
        private Func<object, float> _getDlAngle;
        private Func<object, int> _getDlKind;
        private Func<object, bool> _getDlEnabled;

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
        public float RawSunIntensity { get; private set; }
        public Color RawSunColor { get; private set; } = Color.black;
        public Vector3 RawSunEuler { get; private set; }
        public string RawSunSource { get; private set; } = "None";

        internal struct DiagLightEntry
        {
            public Vector4 PositionRange;
            public Vector4 ColorIntensity;
            public Vector4 DirectionCone;
            public string Kind;
        }

        internal void ExportActiveLights(List<DiagLightEntry> dst)
        {
            dst.Clear();
            for (int i = 0; i < ActiveLightCount; ++i)
            {
                dst.Add(new DiagLightEntry
                {
                    PositionRange = _lights[i].PositionRange,
                    ColorIntensity = _lights[i].ColorIntensity,
                    DirectionCone = _lights[i].DirectionCone,
                    Kind = _lightKinds[i].ToString()
                });
            }
        }

        public Color AmbientSkyLinear { get; private set; } = new Color(0.25f, 0.28f, 0.34f);
        public Color AmbientEquatorLinear { get; private set; } = new Color(0.20f, 0.22f, 0.25f);
        public Color AmbientGroundLinear { get; private set; } = new Color(0.10f, 0.10f, 0.11f);

        public SceneLightCollector(ManualLogSource log)
        {
            _log = log;
            try
            {
                _lightBuffer = new ComputeBuffer(MaxLights, GiPointLightGpu.Stride, ComputeBufferType.Structured);
                _clusterCountsBuffer = new ComputeBuffer(ClusterCount, sizeof(uint), ComputeBufferType.Structured);
                _clusterIndicesBuffer = new ComputeBuffer(ClusterCount * MaxLightsPerCluster, sizeof(uint), ComputeBufferType.Structured);

                _lightBuffer.SetData(_lights);
                _clusterCountsBuffer.SetData(_clusterCounts);
                _clusterIndicesBuffer.SetData(_clusterIndices);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void NotifySceneChanged()
        {
            // Coalesce zone notifications on busy boards. A scan enumerates every Light.
            _nextSceneLightScan = Mathf.Min(_nextSceneLightScan, Time.unscaledTime + 0.2f);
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
                Color eq = (_shResults[2] + _shResults[3] + _shResults[4] + _shResults[5]) * 0.25f;
                AmbientSkyLinear = ClampNonNegative(_shResults[0] * intensity);
                AmbientEquatorLinear = ClampNonNegative(eq * intensity);
                AmbientGroundLinear = ClampNonNegative(_shResults[1] * intensity);
            }

            CaptureSun(isLinear);
        }

        private void CaptureSun(bool isLinear)
        {
            SunActive = false;
            SunLinearColor = Color.black;
            SunDirectionToSun = Vector3.up;
            RawSunIntensity = 0f;
            RawSunColor = Color.black;
            RawSunEuler = Vector3.zero;
            RawSunSource = "None";

            Light sun = null;
            string source = "None";
            if (AtmosphereManager.HasInstance)
            {
                var mgr = AtmosphereManager.Instance;
                var applier = GetApplierFast != null
                    ? GetApplierFast(mgr)
                    : (ApplierField?.GetValue(mgr) as AtmosphereApplier);
                if (applier != null)
                {
                    sun = GetSunLightFast != null
                        ? GetSunLightFast(applier)
                        : (SunLightField?.GetValue(applier) as Light);
                    if (sun != null) source = "AtmosphereApplier";
                }
            }
            if (sun == null)
            {
                sun = RenderSettings.sun;
                if (sun != null) source = "RenderSettings.sun";
            }

            if (sun != null)
            {
                RawSunSource = source;
                RawSunIntensity = sun.intensity;
                RawSunColor = sun.color;
                RawSunEuler = sun.transform.eulerAngles;
            }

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

            int count = ActiveLightCount;
            if (count > 0)
            {
                // Zero-GC Shell sort by descending radiant power (linearBrightness * range) so dense rooms
                // (>32 lights) always keep bright TSDynamicLights & fireplaces ahead of tiny candles.
                for (int i = 0; i < count; ++i)
                    _sortedOrder[i] = i;

                for (int gap = count >> 1; gap > 0; gap >>= 1)
                {
                    for (int i = gap; i < count; ++i)
                    {
                        int tempIdx = _sortedOrder[i];
                        float tempPower = _lightPower[tempIdx];
                        int j = i;
                        while (j >= gap && _lightPower[_sortedOrder[j - gap]] < tempPower)
                        {
                            _sortedOrder[j] = _sortedOrder[j - gap];
                            j -= gap;
                        }
                        _sortedOrder[j] = tempIdx;
                    }
                }

                float sizeX = Mathf.Max(gridSize.x, 1f);
                float sizeY = Mathf.Max(gridSize.y, 1f);
                float sizeZ = Mathf.Max(gridSize.z, 1f);
                float cellW = sizeX / ClusterX;
                float cellH = sizeY / ClusterY;
                float cellD = sizeZ / ClusterZ;
                float invCellX = 1f / cellW;
                float invCellY = 1f / cellH;
                float invCellZ = 1f / cellD;

                for (int oi = 0; oi < count; ++oi)
                {
                    int li = _sortedOrder[oi];
                    Vector4 pr = _lights[li].PositionRange;
                    float r = pr.w;
                    float rSq = r * r;

                    int x0 = Mathf.Clamp(Mathf.FloorToInt((pr.x - r - gridMin.x) * invCellX), 0, ClusterX - 1);
                    int x1 = Mathf.Clamp(Mathf.FloorToInt((pr.x + r - gridMin.x) * invCellX), 0, ClusterX - 1);
                    int y0 = Mathf.Clamp(Mathf.FloorToInt((pr.y - r - gridMin.y) * invCellY), 0, ClusterY - 1);
                    int y1 = Mathf.Clamp(Mathf.FloorToInt((pr.y + r - gridMin.y) * invCellY), 0, ClusterY - 1);
                    int z0 = Mathf.Clamp(Mathf.FloorToInt((pr.z - r - gridMin.z) * invCellZ), 0, ClusterZ - 1);
                    int z1 = Mathf.Clamp(Mathf.FloorToInt((pr.z + r - gridMin.z) * invCellZ), 0, ClusterZ - 1);

                    for (int y = y0; y <= y1; ++y)
                    {
                        float cMinY = gridMin.y + y * cellH;
                        float cMaxY = cMinY + cellH;
                        float dy = pr.y < cMinY ? (cMinY - pr.y) : (pr.y > cMaxY ? (pr.y - cMaxY) : 0f);
                        float dySq = dy * dy;
                        if (dySq >= rSq) continue;

                        int yOff = y * (ClusterX * ClusterZ);
                        for (int z = z0; z <= z1; ++z)
                        {
                            float cMinZ = gridMin.z + z * cellD;
                            float cMaxZ = cMinZ + cellD;
                            float dz = pr.z < cMinZ ? (cMinZ - pr.z) : (pr.z > cMaxZ ? (pr.z - cMaxZ) : 0f);
                            float dyzSq = dySq + dz * dz;
                            if (dyzSq >= rSq) continue;

                            int yzOff = yOff + z * ClusterX;
                            for (int x = x0; x <= x1; ++x)
                            {
                                float cMinX = gridMin.x + x * cellW;
                                float cMaxX = cMinX + cellW;
                                float dx = pr.x < cMinX ? (cMinX - pr.x) : (pr.x > cMaxX ? (pr.x - cMaxX) : 0f);
                                if (dyzSq + dx * dx >= rSq)
                                    continue;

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

                _lightBuffer?.SetData(_lights, 0, 0, count);
            }

            _clusterCountsBuffer?.SetData(_clusterCounts);
            _clusterIndicesBuffer?.SetData(_clusterIndices);
        }

        private void CollectNativePlaceableLights(Vector3 center, Vector3 minB, Vector3 maxB)
        {
            if (!PlaceableLightManager.HasInstance)
                return;

            var mgr = PlaceableLightManager.Instance;
            var sets = GetLightSetsFast != null
                ? GetLightSetsFast(mgr)
                : (LightSetsField?.GetValue(mgr) as BList<PlaceableLightManager.LightSet>);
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
                DirectionCone = GiMath.NativeCone(rd.LocalToWorld, range)
            };

            InsertLight(entry, pos, range, maxRgb, center, LightSourceKind.Native);
        }

        private bool IsDuplicateOfNativeLight(Vector3 pos)
        {
            for (int i = 0; i < ActiveLightCount; ++i)
            {
                if (_lightKinds[i] != LightSourceKind.Native)
                    continue;
                Vector4 p = _lights[i].PositionRange;
                float dx = p.x - pos.x;
                float dy = p.y - pos.y;
                float dz = p.z - pos.z;
                if (dx * dx + dy * dy + dz * dz < DuplicateLightDistSq)
                    return true;
            }
            return false;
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
                    if (lt == null || (lt.type != LightType.Point && lt.type != LightType.Spot))
                        continue;
                    // Skip Unity Light instances spawned by TSDynamicLights' Native backend (collected directly below)
                    if (string.Equals(lt.gameObject.name, DynamicLightsNativeGoName, StringComparison.Ordinal))
                        continue;
                    _cachedSceneLights.Add(lt);
                }
            }

            for (int i = 0; i < _cachedSceneLights.Count; ++i)
            {
                var lt = _cachedSceneLights[i];
                if (lt == null || !lt.isActiveAndEnabled)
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

                if (IsDuplicateOfNativeLight(pos))
                    continue;

                Color col = ToLinear(lt.color, isLinear);
                float maxLin = Mathf.Max(col.r, Mathf.Max(col.g, col.b)) * intensity;
                if (maxLin <= 0.01f)
                    continue;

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

                InsertLight(entry, pos, range, maxLin, center, LightSourceKind.Scene);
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
                if (_dlStoreField == null)
                {
                    _dlPlugin = null;
                    return;
                }

                var storeType = _dlStoreField.FieldType;
                _dlLightsProp = storeType.GetProperty("Lights", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_dlLightsProp == null)
                {
                    _dlPlugin = null;
                    return;
                }

                var canEditProp = storeType.GetProperty("CanEdit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _getDlStoreCanEdit = BuildMemberGetter(storeType, canEditProp, true);

                _dlSessionField = pluginType.GetField("_lightSession", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_dlSessionField != null)
                {
                    var sessionType = _dlSessionField.FieldType;
                    _dlRemoteProp = sessionType.GetProperty("Remote", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    var followingProp = sessionType.GetProperty("Following", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    _getDlSessionFollowing = BuildMemberGetter(sessionType, followingProp, false);
                }

                var entryType = pluginType.Assembly.GetType("TSDynamicLights.LightEntry");
                if (entryType == null)
                {
                    _dlPlugin = null;
                    return;
                }

                var posMember = (MemberInfo)entryType.GetProperty("Position", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? entryType.GetField("Position", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (posMember == null)
                {
                    _dlPlugin = null;
                    return;
                }

                _getDlPos = BuildMemberGetter(entryType, posMember, Vector3.zero);
                _getDlDir = BuildMemberGetter(entryType, entryType.GetField("Direction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), Vector3.down);
                _getDlColor = BuildMemberGetter(entryType, entryType.GetField("Color", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), Color.white);
                _getDlIntensity = BuildMemberGetter(entryType, entryType.GetField("Intensity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), 0f);
                _getDlRange = BuildMemberGetter(entryType, entryType.GetField("Range", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), 0f);
                _getDlAngle = BuildMemberGetter(entryType, entryType.GetField("Angle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), 55f);
                _getDlKind = BuildIntOrEnumGetter(entryType, entryType.GetField("Kind", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), 0);
                _getDlEnabled = BuildMemberGetter(entryType, entryType.GetField("Enabled", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), true);

                _log?.LogInfo("Detected TSDynamicLights — custom & multiplayer synced dynamic lights will contribute to Voxel-DDGI.");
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

            if (_dlPlugin == null || _dlStoreField == null || _dlLightsProp == null || _getDlPos == null)
                return;

            try
            {
                object store = _dlStoreField.GetValue(_dlPlugin);
                object session = _dlSessionField?.GetValue(_dlPlugin);

                bool storeCanEdit = store != null && (_getDlStoreCanEdit == null || _getDlStoreCanEdit(store));
                bool localGm = false;
                try { localGm = LocalClient.HasInstance && LocalClient.IsInGmMode; } catch { }
                bool following = session != null && _getDlSessionFollowing != null && _getDlSessionFollowing(session);

                // Match TSDynamicLights.Plugin.LateUpdate: authoritative local GM uses _store.Lights;
                // non-GM players, spectators, and following co-GMs use _lightSession.Remote!
                bool useLocalStore = storeCanEdit && localGm && !following;
                object rawList = useLocalStore
                    ? (store != null ? _dlLightsProp.GetValue(store) : null)
                    : (session != null && _dlRemoteProp != null ? _dlRemoteProp.GetValue(session) : null);

                if (!(rawList is IList list) || list.Count == 0)
                    return;

                for (int i = 0; i < list.Count; ++i)
                {
                    object item = list[i];
                    if (item == null) continue;
                    if (_getDlEnabled != null && !_getDlEnabled(item)) continue;

                    float range = _getDlRange != null ? _getDlRange(item) : 0f;
                    float intensity = _getDlIntensity != null ? _getDlIntensity(item) : 0f;
                    if (range <= 0.1f || intensity <= 0.01f) continue;

                    Vector3 pos = _getDlPos(item);
                    if (pos.x + range < minB.x || pos.x - range > maxB.x ||
                        pos.y + range < minB.y || pos.y - range > maxB.y ||
                        pos.z + range < minB.z || pos.z - range > maxB.z)
                        continue;

                    Color rawCol = _getDlColor != null ? _getDlColor(item) : Color.white;
                    Color col = ToLinear(rawCol, isLinear);
                    float maxLin = Mathf.Max(col.r, Mathf.Max(col.g, col.b)) * intensity;
                    if (maxLin <= 0.01f) continue;

                    int kind = _getDlKind != null ? _getDlKind(item) : 0;
                    Vector3 dir = _getDlDir != null ? _getDlDir(item) : Vector3.down;
                    if (dir.sqrMagnitude < 1e-4f) dir = Vector3.down;
                    else dir.Normalize();

                    float cosCone = -2f;
                    if (kind == 1 && _getDlAngle != null)
                    {
                        float angle = Mathf.Clamp(_getDlAngle(item), 5f, 175f);
                        cosCone = Mathf.Cos(angle * 0.5f * Mathf.Deg2Rad);
                    }

                    var entry = new GiPointLightGpu
                    {
                        PositionRange = new Vector4(pos.x, pos.y, pos.z, range),
                        ColorIntensity = new Vector4(col.r, col.g, col.b, intensity),
                        DirectionCone = new Vector4(dir.x, dir.y, dir.z, cosCone)
                    };

                    InsertLight(entry, pos, range, maxLin, center, LightSourceKind.Dynamic);
                }
            }
            catch
            {
                // Keep resilient against external plugin updates
            }
        }

        private void InsertLight(in GiPointLightGpu entry, Vector3 pos, float range, float radiantIntensity, Vector3 center, LightSourceKind kind)
        {
            float distSq = (pos - center).sqrMagnitude;
            float power = radiantIntensity * range;
            float score = power / (4f + distSq);

            if (ActiveLightCount < MaxLights)
            {
                int idx = ActiveLightCount++;
                _lights[idx] = entry;
                _lightScores[idx] = score;
                _lightPower[idx] = power;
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
                _lightPower[minIdx] = power;
                _lightKinds[minIdx] = kind;
            }
        }

        private static Func<TOwner, TField> CompileRefFieldGetter<TOwner, TField>(FieldInfo field)
            where TOwner : class
            where TField : class
        {
            if (field == null) return null;
            try
            {
                var param = Expression.Parameter(typeof(TOwner), "x");
                var access = Expression.Field(param, field);
                var body = field.FieldType == typeof(TField)
                    ? (Expression)access
                    : Expression.TypeAs(access, typeof(TField));
                return Expression.Lambda<Func<TOwner, TField>>(body, param).Compile();
            }
            catch
            {
                return null;
            }
        }

        private static Func<object, T> BuildMemberGetter<T>(Type ownerType, MemberInfo member, T fallback)
        {
            if (ownerType == null || member == null)
                return null;

            try
            {
                Type memberType = member is FieldInfo fi ? fi.FieldType : ((PropertyInfo)member).PropertyType;
                if (memberType == typeof(T))
                {
                    var param = Expression.Parameter(typeof(object), "obj");
                    var castOwner = Expression.Convert(param, ownerType);
                    var access = member is FieldInfo f
                        ? Expression.Field(castOwner, f)
                        : Expression.Property(castOwner, (PropertyInfo)member);
                    return Expression.Lambda<Func<object, T>>(access, param).Compile();
                }
            }
            catch
            {
                // Fall through to defensive reflection wrapper
            }

            return obj =>
            {
                try
                {
                    object val = member is FieldInfo f ? f.GetValue(obj) : ((PropertyInfo)member).GetValue(obj);
                    if (val is T typed) return typed;
                    if (val != null && typeof(IConvertible).IsAssignableFrom(typeof(T)))
                        return (T)Convert.ChangeType(val, typeof(T));
                }
                catch { }
                return fallback;
            };
        }

        private static Func<object, int> BuildIntOrEnumGetter(Type ownerType, MemberInfo member, int fallback)
        {
            if (ownerType == null || member == null)
                return null;

            try
            {
                Type memberType = member is FieldInfo fi ? fi.FieldType : ((PropertyInfo)member).PropertyType;
                if (memberType == typeof(int) || memberType.IsEnum || memberType == typeof(byte) || memberType == typeof(short))
                {
                    var param = Expression.Parameter(typeof(object), "obj");
                    var castOwner = Expression.Convert(param, ownerType);
                    var access = member is FieldInfo f
                        ? Expression.Field(castOwner, f)
                        : Expression.Property(castOwner, (PropertyInfo)member);
                    var asInt = memberType == typeof(int) ? (Expression)access : Expression.Convert(access, typeof(int));
                    return Expression.Lambda<Func<object, int>>(asInt, param).Compile();
                }
            }
            catch
            {
                // Fall through to defensive reflection wrapper
            }

            return obj =>
            {
                try
                {
                    object val = member is FieldInfo f ? f.GetValue(obj) : ((PropertyInfo)member).GetValue(obj);
                    if (val != null) return Convert.ToInt32(val);
                }
                catch { }
                return fallback;
            };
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

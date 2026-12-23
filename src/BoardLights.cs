using System;
using System.Collections.Generic;
using System.Reflection;
using Bounce.ManagedCollections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TSVoxelGI
{
    /// <summary>
    /// Collects the light of a TaleSpire board: atmosphere, lamps built into tiles and props,
    /// loose Unity lights (campfires, magic) and the lights of the TSDynamicLights mod.
    /// </summary>
    internal sealed class BoardLights
    {
        private const float CollectInterval = 0.05f;    // torches flicker slowly enough for 20 Hz
        private const float SceneScanInterval = 5f;
        private const string DynamicLightsObject = "TSDynamicLights Native Light";

        private static readonly FieldInfo ApplierField = Private(typeof(AtmosphereManager), "_applier");
        private static readonly FieldInfo SunField = Private(typeof(AtmosphereApplier), "_sunLight");
        private static readonly FieldInfo LightSetsField = Private(typeof(PlaceableLightManager), "_lightSets");

        private readonly LightScene _scene;
        private readonly DynamicLightsBridge _dynamicLights;
        private readonly List<Light> _sceneLights = new List<Light>(64);
        private readonly Vector3[] _directions = { Vector3.up, Vector3.down, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        private readonly Color[] _ambient = new Color[6];
        private Light _sun;
        private float _nextCollect, _nextScan, _nextSunLookup;

        public BoardLights(LightScene scene, Action<string> warn)
        {
            _scene = scene;
            _dynamicLights = new DynamicLightsBridge(warn);
        }

        private static FieldInfo Private(Type type, string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>New tiles or props may have brought Unity lights with them.</summary>
        public void BoardChanged() => _nextScan = Mathf.Min(_nextScan, Time.unscaledTime + 0.2f);

        public void Collect(Bounds volume, float now)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            CollectAmbient(linear);
            CollectSun(linear, now);
            if (now < _nextCollect) return;
            _nextCollect = now + CollectInterval;
            _scene.Begin();
            CollectBoardLights(volume);
            CollectSceneLights(volume, linear, now);
            _dynamicLights.Collect(_scene, volume, linear);
        }

        private void CollectAmbient(bool linear)
        {
            switch (RenderSettings.ambientMode)
            {
                case AmbientMode.Trilight:
                    _scene.Sky = Working(RenderSettings.ambientSkyColor, linear);
                    _scene.Equator = Working(RenderSettings.ambientEquatorColor, linear);
                    _scene.Ground = Working(RenderSettings.ambientGroundColor, linear);
                    break;
                case AmbientMode.Flat:
                    _scene.Sky = _scene.Equator = _scene.Ground = Working(RenderSettings.ambientSkyColor, linear);
                    break;
                default:
                    RenderSettings.ambientProbe.Evaluate(_directions, _ambient);
                    float intensity = Mathf.Max(0f, RenderSettings.ambientIntensity);
                    _scene.Sky = GiMath.Positive(_ambient[0] * intensity);
                    _scene.Ground = GiMath.Positive(_ambient[1] * intensity);
                    _scene.Equator = GiMath.Positive((_ambient[2] + _ambient[3] + _ambient[4] + _ambient[5]) * (0.25f * intensity));
                    break;
            }
        }

        private static Color Working(Color c, bool linear) => GiMath.Positive(linear ? c.linear : c);

        private void CollectSun(bool linear, float now)
        {
            if (_sun == null && now >= _nextSunLookup)
            {
                _nextSunLookup = now + 1f;
                object applier = AtmosphereManager.HasInstance ? ApplierField?.GetValue(AtmosphereManager.Instance) : null;
                _sun = applier != null ? SunField?.GetValue(applier) as Light : null;
                if (_sun == null) _sun = RenderSettings.sun;
            }
            _scene.SunActive = _sun != null && _sun.isActiveAndEnabled && _sun.intensity > 0.001f;
            if (!_scene.SunActive) return;
            _scene.ToSun = -_sun.transform.forward;
            _scene.Sun = GiMath.LightColor(_sun.color, _sun.intensity, linear, GraphicsSettings.lightsUseLinearIntensity);
        }

        private void CollectBoardLights(Bounds volume)
        {
            if (!PlaceableLightManager.HasInstance) return;
            if (!(LightSetsField?.GetValue(PlaceableLightManager.Instance) is BList<PlaceableLightManager.LightSet> sets)) return;
            var buffer = sets.GetBufferUnsafe(out int count);
            for (int s = 0; s < count; ++s)
            {
                var set = buffer[s];
                if (set == null) continue;
                if (set.StaticLightRenderData.IsCreated)
                    for (int i = 0; i < set.StaticLightRenderData.Length; ++i) AddBoardLight(set.StaticLightRenderData[i], volume);
                if (set.DynamicLightRenderData.IsCreated)
                    for (int i = 0; i < set.DynamicLightRenderData.Length; ++i) AddBoardLight(set.DynamicLightRenderData[i], volume);
            }
        }

        private void AddBoardLight(in PlaceableLightManager.TsLightRenderData light, Bounds volume)
        {
            var place = light.ProcessedPosAndRange;     // w = 1 / range^2
            if (light.IsHidden || place.w <= 1e-6f) return;
            float range = 1f / Mathf.Sqrt(place.w);
            var c = light.ProcessedColorAndIntensity;   // already linear and multiplied
            Add(new Vector3(place.x, place.y, place.z), range, new Color(c.x, c.y, c.z), 1f,
                GiMath.NativeCone(light.LocalToWorld, range), GiLightKind.Native, volume);
        }

        private void CollectSceneLights(Bounds volume, bool linear, float now)
        {
            if (now >= _nextScan)
            {
                _nextScan = now + SceneScanInterval;
                _sceneLights.Clear();
                foreach (var light in Object.FindObjectsOfType<Light>())
                    if ((light.type == LightType.Point || light.type == LightType.Spot) && light.name != DynamicLightsObject)
                        _sceneLights.Add(light);
            }
            bool linearIntensity = GraphicsSettings.lightsUseLinearIntensity;
            foreach (var light in _sceneLights)
            {
                if (light == null || !light.isActiveAndEnabled) continue;
                Vector3 position = light.transform.position;
                if (_scene.HasLampAt(position, GiLightKind.Native)) continue;
                Vector3 forward = light.transform.forward;
                float cone = light.type == LightType.Spot ? Mathf.Cos(light.spotAngle * 0.5f * Mathf.Deg2Rad) : -2f;
                Add(position, light.range, GiMath.LightColor(light.color, light.intensity, linear, linearIntensity), 1f,
                    new Vector4(forward.x, forward.y, forward.z, cone), GiLightKind.Scene, volume);
            }
        }

        private void Add(Vector3 position, float range, Color color, float intensity, Vector4 cone, GiLightKind kind, Bounds volume) =>
            Add(_scene, position, range, color, intensity, cone, kind, volume);

        internal static void Add(LightScene scene, Vector3 position, float range, Color color, float intensity, Vector4 cone, GiLightKind kind, Bounds volume)
        {
            color = GiMath.Positive(color);
            if (range <= 0.15f || GiMath.MaxChannel(color) * Mathf.Abs(intensity) <= 0.01f || volume.SqrDistance(position) >= range * range) return;
            scene.Add(new GiPointLight
            {
                PositionRange = new Vector4(position.x, position.y, position.z, range),
                ColorIntensity = new Vector4(color.r, color.g, color.b, intensity),
                DirectionCone = cone
            }, kind);
        }
    }
}

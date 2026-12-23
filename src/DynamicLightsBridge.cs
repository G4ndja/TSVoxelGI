using System;
using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using BepInEx.Bootstrap;
using UnityEngine;

namespace TSVoxelGI
{
    /// <summary>
    /// Reads the lights of TSDynamicLights when that mod is installed. It has no public API, so its
    /// private members are bound once by name. If they change, GI simply works without them.
    /// </summary>
    internal sealed class DynamicLightsBridge
    {
        private const string PluginGuid = "com.akmen.talespire.dynamiclights";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private readonly Action<string> _warn;
        private bool _looked;
        private object _plugin;
        private FieldInfo _store, _session;
        private Func<object, IEnumerable> _ownLights, _receivedLights;
        private Func<object, bool> _canEdit, _following, _enabled;
        private Func<object, Vector3> _position, _direction;
        private Func<object, Color> _color;
        private Func<object, float> _intensity, _range, _angle;
        private Func<object, int> _kind;

        public DynamicLightsBridge(Action<string> warn) => _warn = warn;

        public void Collect(LightScene scene, Bounds volume, bool linear)
        {
            if (!_looked) Bind();
            if (_plugin == null) return;
            try
            {
                object store = _store.GetValue(_plugin), session = _session.GetValue(_plugin);
                if (store == null || session == null) return;
                // The same choice the mod makes: a GM shows the own lights, everyone else the received ones.
                bool own = _canEdit(store) && LocalClient.HasInstance && LocalClient.IsInGmMode && !_following(session);
                if (!((own ? _ownLights(store) : _receivedLights(session)) is IList lights)) return;
                for (int i = 0; i < lights.Count; ++i)
                {
                    object light = lights[i];
                    if (light == null || !_enabled(light)) continue;
                    Vector3 direction = _direction(light);
                    direction = direction.sqrMagnitude > 1e-4f ? direction.normalized : Vector3.down;
                    float cone = _kind(light) == 1 ? Mathf.Cos(Mathf.Clamp(_angle(light), 5f, 175f) * 0.5f * Mathf.Deg2Rad) : -2f;
                    Color color = _color(light);
                    // A negative intensity selects the falloff of that mod.
                    BoardLights.Add(scene, _position(light), _range(light), linear ? color.linear : color, -_intensity(light),
                        new Vector4(direction.x, direction.y, direction.z, cone), GiLightKind.Dynamic, volume);
                }
            }
            catch (Exception ex)
            {
                _warn?.Invoke($"TSDynamicLights cannot be read. Its lights do not bounce. {ex.Message}");
                _plugin = null;
            }
        }

        private void Bind()
        {
            _looked = true;
            if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || info?.Instance == null) return;
            try
            {
                Type plugin = info.Instance.GetType();
                Type light = plugin.Assembly.GetType("TSDynamicLights.LightEntry", true);
                _store = plugin.GetField("_store", Any) ?? throw new MissingFieldException("_store");
                _session = plugin.GetField("_lightSession", Any) ?? throw new MissingFieldException("_lightSession");
                _ownLights = Getter<IEnumerable>(_store.FieldType, "Lights");
                _canEdit = Getter<bool>(_store.FieldType, "CanEdit");
                _receivedLights = Getter<IEnumerable>(_session.FieldType, "Remote");
                _following = Getter<bool>(_session.FieldType, "Following");
                _enabled = Getter<bool>(light, "Enabled");
                _position = Getter<Vector3>(light, "Position");
                _direction = Getter<Vector3>(light, "Direction");
                _color = Getter<Color>(light, "Color");
                _intensity = Getter<float>(light, "Intensity");
                _range = Getter<float>(light, "Range");
                _angle = Getter<float>(light, "Angle");
                _kind = Getter<int>(light, "Kind");
                _plugin = info.Instance;
            }
            catch (Exception ex)
            {
                _warn?.Invoke($"This version of TSDynamicLights is not supported. Its lights do not bounce. {ex.Message}");
            }
        }

        private static Func<object, T> Getter<T>(Type owner, string member)
        {
            var target = Expression.Parameter(typeof(object));
            var typed = Expression.Convert(target, owner);
            Expression value = owner.GetField(member, Any) is FieldInfo field ? Expression.Field(typed, field)
                : owner.GetProperty(member, Any) is PropertyInfo property ? Expression.Property(typed, property)
                : throw new MissingMemberException(owner.Name, member);
            return Expression.Lambda<Func<object, T>>(Expression.Convert(value, typeof(T)), target).Compile();
        }
    }
}

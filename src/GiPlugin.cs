using System;
using BepInEx;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TSVoxelGIprototipe
{
    /// <summary>
    /// Execution order +1200 runs after TaleSpire AtmosphereApplier (0), TSDynamicWeather (-1000),
    /// TSCustomLut (+500), TSDynamicLights (+1000), and TSDynamicFoV (+1000).
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [DefaultExecutionOrder(1200)]
    public sealed class GiPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.g4ndja.tsvoxelgiprototipe";
        public const string PluginName = "TSVoxelGIprototipe";
        public const string PluginVersion = "0.1.0";

        private const float ConfigSaveDebounceSeconds = 0.4f;

        private ConfigEntry<KeyCode> _toggleKey;
        private ConfigEntry<string> _cfgLanguage;
        private ConfigEntry<float> _cfgWindowX;
        private ConfigEntry<float> _cfgWindowY;
        private ConfigEntry<bool> _cfgEnabled;
        private ConfigEntry<float> _cfgGiIntensity;
        private ConfigEntry<float> _cfgAmbientReplace;
        private ConfigEntry<float> _cfgSkyWeight;
        private ConfigEntry<float> _cfgSunBounce;
        private ConfigEntry<float> _cfgTorchBounce;
        private ConfigEntry<float> _cfgMultiBounce;
        private ConfigEntry<float> _cfgHysteresis;
        private ConfigEntry<float> _cfgNormalBias;
        private ConfigEntry<float> _cfgViewBias;
        private ConfigEntry<float> _cfgProbeSpacing;
        private ConfigEntry<int> _cfgProbesPerFrame;
        private ConfigEntry<int> _cfgRaysPerProbe;
        private ConfigEntry<bool> _cfgProbeRelocation;
        private ConfigEntry<bool> _cfgGBufferAlbedo;

        private GiState _state;
        private DdgiRenderer _renderer;
        private GiWindow _window;
        private LoginModBadge _loginBadge;

        private bool _configDirty;
        private bool _suppressConfigEvent;
        private float _nextConfigSaveTime;

        private void Awake()
        {
            try { AppStateManager.UsingCodeInjection = true; }
            catch (Exception ex) { Logger.LogWarning($"Could not set UsingCodeInjection flag: {ex.Message}"); }

            _loginBadge = new LoginModBadge(PluginName, PluginVersion, Logger);

            Config.SaveOnConfigSet = false;
            BindConfig();
            Config.Save();

            _state = new GiState();
            ApplyConfigToState();
            Config.SettingChanged += OnConfigSettingChanged;

            _renderer = new DdgiRenderer(Logger);
            _window = new GiWindow(_state, SaveStateToConfig, () => _renderer?.ForceRebuild());

            useGUILayout = false;
            Logger.LogInfo($"{PluginName} v{PluginVersion} initialized (hotkey: {_toggleKey.Value}).");
        }

        private void BindConfig()
        {
            _toggleKey = Config.Bind("General", "ToggleKey", KeyCode.F6, "Hotkey to open/close the Voxel-DDGI prototype window.");
            _cfgLanguage = Config.Bind("General", "Language", "EN", new ConfigDescription("UI language (EN or RU).", new AcceptableValueList<string>("EN", "RU")));
            _cfgWindowX = Config.Bind("UI", "WindowX", -1f, "Saved window X position (-1 = default left-center).");
            _cfgWindowY = Config.Bind("UI", "WindowY", -1f, "Saved window Y position (-1 = default left-center).");

            _cfgEnabled = Config.Bind("GI", "Enabled", true, "Enable software Voxel-DDGI global illumination.");
            _cfgGiIntensity = Config.Bind("GI", "Intensity", 1.0f, new ConfigDescription("Indirect GI brightness multiplier.", new AcceptableValueRange<float>(0f, 2.5f)));
            _cfgAmbientReplace = Config.Bind("GI", "AmbientReplace", 0.85f, new ConfigDescription("Fraction of flat vanilla ambient replaced by occluded GI.", new AcceptableValueRange<float>(0f, 1f)));
            _cfgSkyWeight = Config.Bind("GI", "SkyWeight", 1.0f, new ConfigDescription("Sky radiance weight for unobstructed rays.", new AcceptableValueRange<float>(0f, 2f)));
            _cfgSunBounce = Config.Bind("GI", "SunBounce", 1.25f, new ConfigDescription("Sun single-bounce intensity.", new AcceptableValueRange<float>(0f, 3f)));
            _cfgTorchBounce = Config.Bind("GI", "TorchBounce", 1.50f, new ConfigDescription("Point/spot light (torches & TSDynamicLights) bounce intensity.", new AcceptableValueRange<float>(0f, 3f)));
            _cfgMultiBounce = Config.Bind("GI", "MultiBounce", 0.72f, new ConfigDescription("Recursive multi-bounce feedback factor.", new AcceptableValueRange<float>(0f, 0.90f)));

            _cfgHysteresis = Config.Bind("DDGI", "Hysteresis", 0.92f, new ConfigDescription("Temporal smoothing factor for probes.", new AcceptableValueRange<float>(0.60f, 0.97f)));
            _cfgNormalBias = Config.Bind("DDGI", "NormalBias", 0.25f, new ConfigDescription("Surface normal bias to prevent self-shadowing leaks.", new AcceptableValueRange<float>(0.05f, 0.60f)));
            _cfgViewBias = Config.Bind("DDGI", "ViewBias", 0.12f, new ConfigDescription("Camera view bias for grazing surfaces.", new AcceptableValueRange<float>(0f, 0.40f)));
            _cfgProbeSpacing = Config.Bind("DDGI", "ProbeSpacing", 2.0f, new ConfigDescription("Distance between adjacent probes in meters.", new AcceptableValueList<float>(1.5f, 2.0f, 2.5f)));
            _cfgProbesPerFrame = Config.Bind("DDGI", "ProbesPerFrame", 384, new ConfigDescription("Round-robin probe updates per frame.", new AcceptableValueList<int>(192, 384, 768)));
            _cfgRaysPerProbe = Config.Bind("DDGI", "RaysPerProbe", 48, new ConfigDescription("Spherical Fibonacci rays traced per updated probe.", new AcceptableValueList<int>(32, 48, 64)));
            _cfgProbeRelocation = Config.Bind("DDGI", "ProbeRelocation", true, "Nudge probes trapped inside solid geometry into open air.");
            _cfgGBufferAlbedo = Config.Bind("DDGI", "GBufferAlbedoFeedback", true, "Continuously refine voxel surface colors from the live G-Buffer.");
        }

        private void ApplyConfigToState()
        {
            _state.Enabled = _cfgEnabled.Value;
            _state.Russian = string.Equals(_cfgLanguage.Value, "RU", StringComparison.OrdinalIgnoreCase);
            _state.WindowX = _cfgWindowX.Value;
            _state.WindowY = _cfgWindowY.Value;

            _state.GiIntensity = Mathf.Clamp(_cfgGiIntensity.Value, 0f, 2.5f);
            _state.AmbientReplace = Mathf.Clamp01(_cfgAmbientReplace.Value);
            _state.SkyWeight = Mathf.Clamp(_cfgSkyWeight.Value, 0f, 2f);
            _state.SunBounce = Mathf.Clamp(_cfgSunBounce.Value, 0f, 3f);
            _state.TorchBounce = Mathf.Clamp(_cfgTorchBounce.Value, 0f, 3f);
            _state.MultiBounce = Mathf.Clamp(_cfgMultiBounce.Value, 0f, 0.90f);

            _state.Hysteresis = Mathf.Clamp(_cfgHysteresis.Value, 0.60f, 0.97f);
            _state.NormalBias = Mathf.Clamp(_cfgNormalBias.Value, 0.05f, 0.60f);
            _state.ViewBias = Mathf.Clamp(_cfgViewBias.Value, 0f, 0.40f);
            _state.ProbeSpacing = Mathf.Clamp(_cfgProbeSpacing.Value, 1.5f, 2.5f);
            _state.ProbesPerFrame = Mathf.Clamp(_cfgProbesPerFrame.Value, 64, 768);
            _state.RaysPerProbe = Mathf.Clamp(_cfgRaysPerProbe.Value, 16, 64);
            _state.ProbeRelocation = _cfgProbeRelocation.Value;
            _state.GBufferAlbedoFeedback = _cfgGBufferAlbedo.Value;
        }

        private void SaveStateToConfig()
        {
            _suppressConfigEvent = true;
            try
            {
                _cfgEnabled.Value = _state.Enabled;
                _cfgLanguage.Value = _state.Russian ? "RU" : "EN";
                _cfgWindowX.Value = _state.WindowX;
                _cfgWindowY.Value = _state.WindowY;

                _cfgGiIntensity.Value = _state.GiIntensity;
                _cfgAmbientReplace.Value = _state.AmbientReplace;
                _cfgSkyWeight.Value = _state.SkyWeight;
                _cfgSunBounce.Value = _state.SunBounce;
                _cfgTorchBounce.Value = _state.TorchBounce;
                _cfgMultiBounce.Value = _state.MultiBounce;

                _cfgHysteresis.Value = _state.Hysteresis;
                _cfgNormalBias.Value = _state.NormalBias;
                _cfgViewBias.Value = _state.ViewBias;
                _cfgProbeSpacing.Value = _state.ProbeSpacing;
                _cfgProbesPerFrame.Value = _state.ProbesPerFrame;
                _cfgRaysPerProbe.Value = _state.RaysPerProbe;
                _cfgProbeRelocation.Value = _state.ProbeRelocation;
                _cfgGBufferAlbedo.Value = _state.GBufferAlbedoFeedback;
            }
            finally
            {
                _suppressConfigEvent = false;
            }

            _configDirty = true;
            _nextConfigSaveTime = Time.unscaledTime + ConfigSaveDebounceSeconds;
        }

        private void OnConfigSettingChanged(object sender, SettingChangedEventArgs args)
        {
            if (_suppressConfigEvent || _state == null) return;
            ApplyConfigToState();
            if (args.ChangedSetting == _cfgWindowX || args.ChangedSetting == _cfgWindowY)
                _window?.SyncWindowPosFromState();
        }

        private void LateUpdate()
        {
            HandleHotkey();
            useGUILayout = _window != null && _window.IsOpen;

            if (_configDirty && Time.unscaledTime >= _nextConfigSaveTime)
            {
                _configDirty = false;
                Config.Save();
            }

            _renderer?.UpdateFrame(_state);
        }

        private void HandleHotkey()
        {
            if (_window == null || _toggleKey == null || _toggleKey.Value == KeyCode.None)
                return;

            if (!Input.GetKeyDown(_toggleKey.Value))
                return;

            // Ignore when modifiers are held or player is typing in an input field
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
                Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                return;

            if (IsTypingInUi())
                return;

            _window.IsOpen = !_window.IsOpen;
            useGUILayout = _window.IsOpen;
        }

        private static bool IsTypingInUi()
        {
            if (GUIUtility.keyboardControl != 0)
                return true;
            var es = EventSystem.current;
            if (es == null || es.currentSelectedGameObject == null)
                return false;
            var go = es.currentSelectedGameObject;
            var tmp = go.GetComponent<TMP_InputField>();
            if (tmp != null && tmp.isFocused) return true;
            var legacy = go.GetComponent<InputField>();
            return legacy != null && legacy.isFocused;
        }

        private void OnGUI()
        {
            if (_window != null && _window.IsOpen)
                _window.Draw();
        }

        private void OnDestroy()
        {
            Config.SettingChanged -= OnConfigSettingChanged;
            if (_configDirty)
            {
                _configDirty = false;
                try { Config.Save(); } catch { }
            }

            _window?.Dispose();
            _window = null;
            _renderer?.Dispose();
            _renderer = null;
            _loginBadge?.Dispose();
            _loginBadge = null;
        }
    }
}

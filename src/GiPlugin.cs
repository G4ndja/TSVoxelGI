using System;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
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
        public const string PluginVersion = "0.5.1";

        private const float ConfigSaveDebounceSeconds = 0.4f;
        private static readonly Func<bool> IsNativeInputFieldActive = ResolveInputFieldActiveGetter();

        private ConfigEntry<KeyCode> _toggleKey;
        private ConfigEntry<bool> _migratedFromF6;
        private ConfigEntry<bool> _migratedVoxelBiasV2;
        private ConfigEntry<bool> _migratedVoxelBiasV3;
        private ConfigEntry<bool> _migratedProbeSpacingSub2m;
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
        private ConfigEntry<int> _cfgGiRadius;
        private ConfigEntry<int> _cfgProbesPerFrame;
        private ConfigEntry<int> _cfgRaysPerProbe;
        private ConfigEntry<bool> _cfgProbeRelocation;
        private ConfigEntry<bool> _cfgGBufferAlbedo;

        private GiState _state;
        private DdgiRenderer _renderer;
        private bool _renderFailed;
        private float _disposeAt;
        private GiWindow _window;
        private DockButtonHost _dockButton;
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

            _window = new GiWindow(_state, SaveStateToConfig, () => _renderer?.ForceRebuild(), () => TriggerDiagnosticsDump(useCursor: false));
            _dockButton = new DockButtonHost(ToggleWindow, () => _state != null && _state.Russian, Logger);

            useGUILayout = false;
            Logger.LogInfo($"{PluginName} v{PluginVersion} initialized (hotkey: {_toggleKey.Value}).");
        }

        private void BindConfig()
        {
            _toggleKey = Config.Bind("General", "ToggleKey", KeyCode.F8, "Hotkey to open/close the Voxel-DDGI prototype window.");
            _migratedFromF6 = Config.Bind("General", "MigratedHotkeyFromF6", false, "Internal one-time migration moving default hotkey off TaleSpire's F6 Photo Mode.");
            if (!_migratedFromF6.Value)
            {
                if (_toggleKey.Value == KeyCode.F6)
                    _toggleKey.Value = KeyCode.F8;
                _migratedFromF6.Value = true;
            }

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

            _cfgHysteresis = Config.Bind("DDGI", "Hysteresis", 0.97f, new ConfigDescription("Time-normalized temporal stability factor for probes.", new AcceptableValueRange<float>(0.60f, 0.97f)));
            _cfgNormalBias = Config.Bind("DDGI", "NormalBias", 0.22f, new ConfigDescription("Sampling offset along the geometric surface normal, in meters (capped proportionally to probe spacing).", new AcceptableValueRange<float>(0.05f, 1.00f)));
            _cfgViewBias = Config.Bind("DDGI", "ViewBias", 0.16f, new ConfigDescription("Sampling offset along the camera view ray, in meters (capped proportionally to probe spacing).", new AcceptableValueRange<float>(0f, 0.80f)));
            _migratedVoxelBiasV2 = Config.Bind("DDGI", "MigratedVoxelBiasDefaultsV2", false, "Internal one-time migration upgrading legacy 0.25/0.12 and interim 0.60/0.40 biases + 0.94 stability to 0.55/0.05 and 0.97.");
            if (!_migratedVoxelBiasV2.Value)
            {
                if (Mathf.Abs(_cfgNormalBias.Value - 0.25f) < 0.01f || Mathf.Abs(_cfgNormalBias.Value - 0.60f) < 0.01f)
                    _cfgNormalBias.Value = 0.55f;
                if (Mathf.Abs(_cfgViewBias.Value - 0.12f) < 0.01f || Mathf.Abs(_cfgViewBias.Value - 0.40f) < 0.01f)
                    _cfgViewBias.Value = 0.05f;
                if (Mathf.Abs(_cfgHysteresis.Value - 0.94f) < 0.01f)
                    _cfgHysteresis.Value = 0.97f;
                _migratedVoxelBiasV2.Value = true;
            }
            _migratedVoxelBiasV3 = Config.Bind("DDGI", "MigratedVoxelBiasDefaultsV3", false, "Internal one-time migration upgrading legacy 0.55/0.05, 0.60/0.40, and 0.25/0.12 biases to RTXGI spacing-proportional 0.22/0.16 defaults.");
            if (!_migratedVoxelBiasV3.Value)
            {
                if (Mathf.Abs(_cfgNormalBias.Value - 0.55f) < 0.01f ||
                    Mathf.Abs(_cfgNormalBias.Value - 0.60f) < 0.01f ||
                    Mathf.Abs(_cfgNormalBias.Value - 0.25f) < 0.01f)
                    _cfgNormalBias.Value = 0.22f;
                if (Mathf.Abs(_cfgViewBias.Value - 0.05f) < 0.01f ||
                    Mathf.Abs(_cfgViewBias.Value - 0.40f) < 0.01f ||
                    Mathf.Abs(_cfgViewBias.Value - 0.12f) < 0.01f)
                    _cfgViewBias.Value = 0.16f;
                _migratedVoxelBiasV3.Value = true;
            }
            // Put 2.0f first in AcceptableValueList so BepInEx's internal Clamp() upgrades legacy 2.5f/3.0f configs to 2.0f
            _cfgProbeSpacing = Config.Bind("DDGI", "ProbeSpacing", 2.0f, new ConfigDescription("Distance between probes in meters (1.0, 1.5 or 2.0). GI Radius controls coverage.", new AcceptableValueList<float>(2.0f, 1.5f, 1.0f)));
            _migratedProbeSpacingSub2m = Config.Bind("DDGI", "MigratedProbeSpacingSub2m", false, "Internal one-time migration replacing legacy 2.5m/3.0m spacing with 2.0m default.");
            if (!_migratedProbeSpacingSub2m.Value)
            {
                if (_cfgProbeSpacing.Value > 2.01f)
                    _cfgProbeSpacing.Value = 2.0f;
                _migratedProbeSpacingSub2m.Value = true;
            }
            _cfgGiRadius = Config.Bind("DDGI", "GiRadius", 32, new ConfigDescription("Horizontal GI coverage radius in meters around camera focus (snapped to 4m steps: 16..40m; max 32m at 1.0m spacing).", new AcceptableValueRange<int>(16, 40)));
            _cfgProbesPerFrame = Config.Bind("DDGI", "ProbesPerFrame", 384, new ConfigDescription("Round-robin probe updates per frame.", new AcceptableValueList<int>(192, 384, 768)));
            _cfgRaysPerProbe = Config.Bind("DDGI", "RaysPerProbe", 48, new ConfigDescription("Spherical Fibonacci rays traced per updated probe.", new AcceptableValueList<int>(32, 48, 64)));
            _cfgProbeRelocation = Config.Bind("DDGI", "ProbeRelocation", true, "Nudge probes trapped inside solid geometry into open air.");
            _cfgGBufferAlbedo = Config.Bind("DDGI", "GBufferAlbedoFeedback", true, "Sample diffuse color and face-specific light in HDR. Ambient and environment reflections are excluded from the direct light measurement.");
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
            _state.NormalBias = Mathf.Clamp(_cfgNormalBias.Value, 0.05f, 1.00f);
            _state.ViewBias = Mathf.Clamp(_cfgViewBias.Value, 0f, 0.80f);
            _state.ProbeSpacing = Mathf.Clamp(_cfgProbeSpacing.Value, 1.0f, 2.0f);
            _state.GiRadius = GiState.SnapRadius(_cfgGiRadius.Value, _state.ProbeSpacing);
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
                _cfgGiRadius.Value = GiState.SnapRadius(_state.GiRadius, _state.ProbeSpacing);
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

        private void ToggleWindow()
        {
            if (_window == null) return;
            _window.IsOpen = !_window.IsOpen;
            useGUILayout = _window.IsOpen;
        }

        private void LateUpdate()
        {
            HandleHotkey();
            _dockButton?.Tick();
            useGUILayout = _window != null && _window.IsOpen;

            if (_configDirty && Time.unscaledTime >= _nextConfigSaveTime)
            {
                _configDirty = false;
                Config.Save();
            }

            if (_state == null) return;
            bool ready = DdgiRenderer.IsBoardReady(out Camera cam, out BoardPresentation board, out Guid boardId);
            if (!_state.Enabled || !ready || cam.actualRenderingPath != RenderingPath.DeferredShading)
            {
                _state.StatusKind = !_state.Enabled ? GiStatusKind.Disabled :
                    !ready ? GiStatusKind.WaitingForBoard : GiStatusKind.RequiresDeferred;
                _state.ActiveProbeCount = _state.TotalActiveLights = _state.VoxelizedZoneCount = 0;
                _state.NativeLightCount = _state.SceneLightCount = _state.DynamicLightCount = 0;
                _state.DdgiReady = _state.VoxelizerReady = false;
                _renderFailed = false;
                if (_renderer == null) return;
                if (_disposeAt == 0f)
                {
                    _renderer.DetachCamera();
                    _renderer.ForceRebuild();
                    _disposeAt = Time.unscaledTime + 4f;
                }
                if (!ready || Time.unscaledTime >= _disposeAt)
                {
                    _renderer.Dispose();
                    _renderer = null;
                }
                return;
            }

            _disposeAt = 0f;
            if (_renderFailed) return;
            try
            {
                _renderer ??= new DdgiRenderer(Logger, _state);
                if (_renderer.IsReady)
                {
                    _renderer.UpdateFrame(_state, cam, board, boardId);
                    return;
                }
            }
            catch (Exception ex)
            {
                Logger.LogError($"GI update failed. Toggle GI to retry. {ex}");
            }
            _renderer?.Dispose();
            _renderer = null;
            _renderFailed = true;
            _state.DdgiReady = _state.VoxelizerReady = false;
            _state.StatusKind = GiStatusKind.ShaderInitFailed;
        }

        private void TriggerDiagnosticsDump(bool useCursor)
        {
            if (_state == null) return;
            if (_renderer == null || !_renderer.IsReady || !_state.Enabled || !_state.VoxelizerReady)
            {
                _state.DiagStatusMessage = _state.Russian
                    ? "Включите GI на загруженной доске для дампа"
                    : "Enable GI on a loaded board to dump diagnostics";
                _state.DiagStatusUntil = Time.unscaledTime + 5f;
                return;
            }
            _renderer.RequestDiagnosticsDump(useCursor, Input.mousePosition, _state);
        }

        private void HandleHotkey()
        {
            if (Input.GetKeyDown(KeyCode.F9) &&
                (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
                (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) &&
                !IsTypingInUi())
            {
                TriggerDiagnosticsDump(useCursor: true);
                return;
            }

            if (_window == null || _toggleKey == null || _toggleKey.Value == KeyCode.None)
                return;

            if (!Input.GetKeyDown(_toggleKey.Value))
                return;

            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
                Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                return;

            if (IsTypingInUi())
                return;

            ToggleWindow();
        }

        private static Func<bool> ResolveInputFieldActiveGetter()
        {
            try
            {
                var type = AccessTools.TypeByName("TaleSpire.Ui.InputFieldManager") ?? AccessTools.TypeByName("InputFieldManager");
                var method = type != null ? AccessTools.Method(type, "IsInputFieldActive", Type.EmptyTypes) : null;
                if (method != null && method.IsStatic && method.ReturnType == typeof(bool))
                    return (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), method);
            }
            catch
            {
                // Fallback to EventSystem check below
            }
            return null;
        }

        private static bool IsTypingInUi()
        {
            if (GUIUtility.keyboardControl != 0)
                return true;
            if (IsNativeInputFieldActive != null)
            {
                try { if (IsNativeInputFieldActive()) return true; }
                catch { }
            }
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

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus && _state != null)
                _state.HoldBefore = false;
        }

        private void OnDisable()
        {
            if (_state != null)
                _state.HoldBefore = false;
            if (_window != null)
                _window.IsOpen = false;
            useGUILayout = false;
            _renderer?.Dispose();
            _renderer = null;
            _renderFailed = false;
            _disposeAt = 0f;
        }

        private void OnDestroy()
        {
            Config.SettingChanged -= OnConfigSettingChanged;
            if (_configDirty)
            {
                _configDirty = false;
                try { Config.Save(); } catch { }
            }

            _dockButton?.Dispose();
            _dockButton = null;
            _window?.Dispose();
            _window = null;
            _renderer?.Dispose();
            _renderer = null;
            _loginBadge?.Dispose();
            _loginBadge = null;
        }
    }
}

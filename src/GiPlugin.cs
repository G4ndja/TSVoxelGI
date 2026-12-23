using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using TaleSpire.Ui;
using UnityEngine;

namespace TSVoxelGI
{
    /// <summary>Runs after the game's atmosphere and after the other TS mods have updated their lights.</summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInIncompatibility(OldGuid)]
    [DefaultExecutionOrder(1200)]
    public sealed class GiPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.g4ndja.talespire.voxelgi";
        public const string PluginName = "TSVoxelGI";
        public const string PluginVersion = "0.6.1";
        private const string OldGuid = "com.g4ndja.tsvoxelgiprototipe";

        private const float SaveDelay = 0.4f;
        private const float KeepAlive = 4f;     // seconds the renderer survives being switched off

        private readonly GiState _state = new GiState();
        private ConfigEntry<KeyCode> _toggleKey;
        private Action _readConfig, _writeConfig;
        private BoardGi _gi;
        private bool _failed, _writing;
        private float _disposeAt, _saveAt = -1f;
        private GiWindow _window;
        private DockButtonHost _dockButton;
        private LoginModBadge _loginBadge;

        private void Awake()
        {
            AppStateManager.UsingCodeInjection = true;
            _loginBadge = new LoginModBadge(PluginName, PluginVersion, Logger);

            Config.SaveOnConfigSet = false;
            bool firstRun = !File.Exists(Config.ConfigFilePath);
            BindConfig();
            if (firstRun) AdoptOldConfig();
            _readConfig();
            Config.Save();
            Config.SettingChanged += OnSettingChanged;

            _window = new GiWindow(_state, SaveState, () => _gi?.Restart(), () => _gi?.Measure());
            _dockButton = new DockButtonHost(ToggleWindow, () => _state.Russian, Logger);
            useGUILayout = false;
            Logger.LogInfo($"{PluginName} v{PluginVersion} initialized (hotkey: {_toggleKey.Value}).");
        }

        private void BindConfig()
        {
            _toggleKey = Config.Bind("General", "ToggleKey", KeyCode.F8, "Opens and closes the window.");
            var language = Config.Bind("General", "Language", "EN", new ConfigDescription("Window language.", new AcceptableValueList<string>("EN", "RU")));
            _readConfig += () => _state.Russian = language.Value == "RU";
            _writeConfig += () => language.Value = _state.Russian ? "RU" : "EN";

            Float("UI", "WindowX", "Window position. -1: default.", -1f, 10000f, () => _state.WindowX, v => _state.WindowX = v);
            Float("UI", "WindowY", "Window position. -1: default.", -1f, 10000f, () => _state.WindowY, v => _state.WindowY = v);
            Bool("GI", "Enabled", "Show global illumination.", () => _state.Enabled, v => _state.Enabled = v);
            Float("GI", "Intensity", "Brightness of the bounced light.", 0f, 2.5f, () => _state.GiIntensity, v => _state.GiIntensity = v);
            Float("GI", "IndoorDarkness", "How dark closed rooms get without lamps. 0: as bright as without the mod.", 0f, 1f, () => _state.IndoorDarkness, v => _state.IndoorDarkness = v);
            Float("GI", "SkyWeight", "Light from the sky.", 0f, 2f, () => _state.SkyWeight, v => _state.SkyWeight = v);
            Float("GI", "SunBounce", "Bounced sunlight.", 0f, 3f, () => _state.SunBounce, v => _state.SunBounce = v);
            Float("GI", "TorchBounce", "Bounced light of torches and other lamps.", 0f, 3f, () => _state.TorchBounce, v => _state.TorchBounce = v);
            Float("GI", "MultiBounce", "Strength of the second and later bounces.", 0f, 1f, () => _state.MultiBounce, v => _state.MultiBounce = v);
            Float("Probes", "Stability", "Higher is steadier, lower follows changes faster.", 0.6f, 0.97f, () => _state.Stability, v => _state.Stability = v);
            Float("Probes", "NormalBias", "Distance from a surface to its light sample, in metres.", 0.05f, 1f, () => _state.NormalBias, v => _state.NormalBias = v);
            Float("Probes", "ViewBias", "The same towards the camera, in metres.", 0f, 0.8f, () => _state.ViewBias, v => _state.ViewBias = v);
            Float("Probes", "Spacing", "Distance between probes in metres: 1, 1.5 or 2.", 1f, 2f, () => _state.ProbeSpacing, v => _state.ProbeSpacing = Mathf.Round(v * 2f) / 2f);
            Int("Probes", "Radius", "Lit distance around the camera pivot in metres.", 16, 40, () => _state.GiRadius, v => _state.GiRadius = v);
            Int("Probes", "ProbesPerFrame", "Upper limit of probes traced per frame.", 64, 768, () => _state.ProbesPerFrame, v => _state.ProbesPerFrame = v);
            Int("Probes", "RaysPerProbe", "Rays per traced probe.", 16, 64, () => _state.RaysPerProbe, v => _state.RaysPerProbe = v);
            Bool("Probes", "Relocation", "Move probes out of walls.", () => _state.ProbeRelocation, v => _state.ProbeRelocation = v);
            Bool("Probes", "ScreenColors", "Refine surface colors and glow from what the camera sees.", () => _state.ScreenColors, v => _state.ScreenColors = v);
        }

        private void Float(string section, string key, string text, float min, float max, Func<float> get, Action<float> set) =>
            Setting(Config.Bind(section, key, get(), new ConfigDescription(text, new AcceptableValueRange<float>(min, max))), get, set);

        private void Int(string section, string key, string text, int min, int max, Func<int> get, Action<int> set) =>
            Setting(Config.Bind(section, key, get(), new ConfigDescription(text, new AcceptableValueRange<int>(min, max))), get, set);

        private void Bool(string section, string key, string text, Func<bool> get, Action<bool> set) =>
            Setting(Config.Bind(section, key, get(), text), get, set);

        private void Setting<T>(ConfigEntry<T> entry, Func<T> get, Action<T> set)
        {
            _readConfig += () => set(entry.Value);
            _writeConfig += () => entry.Value = get();
        }

        /// <summary>
        /// Before 0.6 the mod had a misspelled name and id. Keeps the hotkey, the language, the window and
        /// the probe grid. Light sliders start fresh, because 0.6 measures light differently.
        /// </summary>
        private void AdoptOldConfig()
        {
            string path = Path.Combine(Paths.ConfigPath, OldGuid + ".cfg");
            if (!File.Exists(path)) return;
            try
            {
                var old = new ConfigFile(path, false) { SaveOnConfigSet = false };
                _toggleKey.Value = old.Bind("General", "ToggleKey", _toggleKey.Value).Value;
                _state.Russian = old.Bind("General", "Language", "EN").Value == "RU";
                _state.WindowX = old.Bind("UI", "WindowX", -1f).Value;
                _state.WindowY = old.Bind("UI", "WindowY", -1f).Value;
                _state.ProbeSpacing = Mathf.Clamp(old.Bind("DDGI", "ProbeSpacing", _state.ProbeSpacing).Value, 1f, 2f);
                _state.GiRadius = Mathf.Clamp(old.Bind("DDGI", "GiRadius", _state.GiRadius).Value, 16, 40);
                _writeConfig();
                Logger.LogInfo("Took over the window and probe settings of TSVoxelGIprototipe.");
            }
            catch (Exception ex) { Logger.LogWarning($"Old settings were not taken over. {ex.Message}"); }
        }

        private void SaveState()
        {
            _writing = true;
            try { _writeConfig(); }
            finally { _writing = false; }
            _saveAt = Time.unscaledTime + SaveDelay;
        }

        private void OnSettingChanged(object sender, SettingChangedEventArgs args)
        {
            if (_writing) return;
            _readConfig();
            _window?.SyncWindowPosFromState();
        }

        private void ToggleWindow() => _window.IsOpen = !_window.IsOpen;

        private void LateUpdate()
        {
            if (Input.GetKeyDown(_toggleKey.Value) && !ModifierHeld() && !Typing()) ToggleWindow();
            _dockButton.Tick();
            useGUILayout = _window.IsOpen;
            if (_saveAt >= 0f && Time.unscaledTime >= _saveAt)
            {
                _saveAt = -1f;
                Config.Save();
            }
            UpdateGi();
        }

        private void UpdateGi()
        {
            Camera camera = null;
            bool ready = BoardSessionManager.InBoard && BoardSessionManager.BoardPresentation != null && CameraController.HasInstance &&
                (camera = CameraController.GetCamera()) != null && camera.isActiveAndEnabled;
            if (!_state.Enabled || !ready || camera.actualRenderingPath != RenderingPath.DeferredShading)
            {
                _state.Status = !_state.Enabled ? GiStatusKind.Disabled : !ready ? GiStatusKind.WaitingForBoard : GiStatusKind.RequiresDeferred;
                _failed = false;
                if (_gi == null) return;
                if (_disposeAt == 0f)
                {
                    _disposeAt = Time.unscaledTime + KeepAlive;
                    _gi.Detach();
                }
                if (!BoardSessionManager.InBoard || Time.unscaledTime >= _disposeAt) StopGi();
                return;
            }
            _disposeAt = 0f;
            if (_failed) return;
            try
            {
                _gi ??= new BoardGi(_state, Logger.LogInfo, Logger.LogWarning);
                _gi.Update(camera, BoardSessionManager.BoardPresentation);
            }
            catch (Exception ex)
            {
                Logger.LogError($"GI stopped. Switch it off and on to try again. {ex}");
                StopGi();
                _failed = true;
                _state.Status = GiStatusKind.Failed;
            }
        }

        private void StopGi()
        {
            _gi?.Dispose();
            _gi = null;
            _disposeAt = 0f;
        }

        private static bool ModifierHeld() =>
            Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.LeftAlt) ||
            Input.GetKey(KeyCode.RightAlt) || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

        private static bool Typing() => GUIUtility.keyboardControl != 0 || InputFieldManager.IsInputFieldActive();

        private void OnGUI()
        {
            if (_window.IsOpen) _window.Draw();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) _state.HoldBefore = false;
        }

        private void OnDisable()
        {
            _state.HoldBefore = false;
            if (_window != null) _window.IsOpen = false;
            StopGi();
            _failed = false;
        }

        private void OnDestroy()
        {
            Config.SettingChanged -= OnSettingChanged;
            if (_saveAt >= 0f) Config.Save();
            _dockButton?.Dispose();
            _window?.Dispose();
            StopGi();
            _loginBadge?.Dispose();
        }
    }
}

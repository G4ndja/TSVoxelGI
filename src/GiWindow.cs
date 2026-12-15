using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TSVoxelGIprototipe
{
    /// <summary>
    /// Compact dark-slate bilingual (EN / RU) settings window for the Voxel-DDGI prototype.
    /// Matches the TaleSpire mod suite palette, supports Esc close, RMB slider reset, and click-through blocking.
    /// </summary>
    internal sealed class GiWindow : IDisposable
    {
        private const int WindowId = 849216;
        private const float WinWidth = 328f;
        private const float DefaultHeight = 520f;
        private const int SliderSlotCount = 9;
        private const string WindowTitle = "TSVoxelGI Prototype v" + GiPlugin.PluginVersion;
        private static readonly string[] RadiusStepLabels = { "16m", "20m", "24m", "28m", "32m", "36m", "40m" };

        private readonly GiState _state;
        private readonly Action _onChanged;
        private readonly Action _onForceRebuild;
        private readonly Action _onDumpDiagnostics;
        private readonly WindowInputBlocker _inputBlocker = new WindowInputBlocker();
        private readonly GUIContent _sliderMeasure = new GUIContent(string.Empty);
        private readonly float[] _sliderCachedVals = new float[SliderSlotCount];
        private readonly string[] _sliderCachedLabels = new string[SliderSlotCount];

        // Cached telemetry footer state (zero per-frame OnGUI string allocations)
        private string _cachedStats = string.Empty;
        private string _cachedDumpBtnLabel = string.Empty;
        private bool _lastDumpBtnRu;
        private bool _lastDumpBtnRec;
        private int _lastDumpBtnFrame = -1;
        private bool _statsInit;
        private bool _lastStatsRu;
        private GiStatusKind _lastStatsKind;
        private int _lastStatsZones;
        private int _lastProbes, _lastRadius, _lastBudget;
        private int _lastStatsTotalLights;
        private int _lastStatsNatLights;
        private int _lastStatsScnLights;
        private int _lastStatsDlLights;

        private Rect _rect = new Rect(24f, 180f, WinWidth, DefaultHeight);
        private bool _rectInitialized;
        private bool _showAdvanced;
        private bool _isOpen;
        private Vector2 _scroll;

        // Skin resources
        private bool _stylesReady;
        private Font _font;
        private Texture2D _texPanel;
        private Texture2D _texSection;
        private Texture2D _texBtn;
        private Texture2D _texBtnHover;
        private Texture2D _texBtnAccent;
        private Texture2D _texBtnAccentHover;
        private Texture2D _texSliderTrack;
        private Texture2D _texSliderThumb;

        private GUIStyle _winStyle;
        private GUIStyle _sectionStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _valueStyle;
        private GUIStyle _mutedStyle;
        private GUIStyle _btnStyle;
        private GUIStyle _btnAccentStyle;
        private GUIStyle _sliderStyle;
        private GUIStyle _thumbStyle;

        public bool IsOpen
        {
            get => _isOpen;
            set
            {
                if (_isOpen == value) return;
                _isOpen = value;
                if (!_isOpen)
                {
                    _state.HoldBefore = false;
                    GUIUtility.hotControl = 0;
                    _inputBlocker.Sync(false, _rect);
                }
            }
        }

        public GiWindow(GiState state, Action onChanged, Action onForceRebuild, Action onDumpDiagnostics)
        {
            _state = state;
            _onChanged = onChanged;
            _onForceRebuild = onForceRebuild;
            _onDumpDiagnostics = onDumpDiagnostics;
            for (int i = 0; i < SliderSlotCount; ++i)
            {
                _sliderCachedVals[i] = float.NaN;
                _sliderCachedLabels[i] = string.Empty;
            }
        }

        public void SyncWindowPosFromState()
        {
            _rectInitialized = false;
        }

        public void Draw()
        {
            if (!_isOpen)
            {
                _inputBlocker.Sync(false, _rect);
                return;
            }

            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                IsOpen = false;
                return;
            }

            EnsureStyles();
            EnsureRectInitialized();

            Rect prev = _rect;
            _rect = GUILayout.Window(WindowId, _rect, DrawWindowContents, GUIContent.none, _winStyle, GUILayout.Width(WinWidth));
            ClampRect();

            if (Mathf.Abs(_rect.x - prev.x) > 0.5f || Mathf.Abs(_rect.y - prev.y) > 0.5f)
            {
                _state.WindowX = _rect.x;
                _state.WindowY = _rect.y;
                _onChanged?.Invoke();
            }

            _inputBlocker.Sync(true, _rect);
        }

        private void EnsureRectInitialized()
        {
            if (_rectInitialized) return;
            _rectInitialized = true;

            float x = _state.WindowX >= 0f ? _state.WindowX : 24f;
            float y = _state.WindowY >= 0f ? _state.WindowY : Mathf.Max(48f, (Screen.height - DefaultHeight) * 0.5f);
            _rect = new Rect(x, y, WinWidth, _rect.height);
            ClampRect();
        }

        private void ClampRect()
        {
            float maxX = Mathf.Max(0f, Screen.width - _rect.width);
            float maxY = Mathf.Max(0f, Screen.height - Mathf.Min(_rect.height, Screen.height));
            _rect.x = Mathf.Clamp(_rect.x, 0f, maxX);
            _rect.y = Mathf.Clamp(_rect.y, 0f, maxY);
        }

        private void DrawWindowContents(int id)
        {
            bool ru = _state.Russian;
            bool changed = false;

            // Header bar (draggable) — always balance BeginHorizontal/EndHorizontal before returning!
            bool closeClicked = false;
            GUILayout.BeginHorizontal();
            GUILayout.Label(WindowTitle, _titleStyle, GUILayout.Height(22f));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(ru ? "RU" : "EN", _btnStyle, GUILayout.Width(34f), GUILayout.Height(22f)))
            {
                _state.Russian = !ru;
                changed = true;
            }
            if (GUILayout.Button("×", _btnStyle, GUILayout.Width(24f), GUILayout.Height(22f)))
            {
                closeClicked = true;
            }
            GUILayout.EndHorizontal();

            if (closeClicked)
            {
                IsOpen = false;
                GUI.DragWindow(new Rect(0, 0, 10000, 26));
                return;
            }

            GUILayout.Space(6f);

            // Master ON/OFF + Hold Before
            GUILayout.BeginHorizontal();
            string toggleLabel = _state.Enabled ? (ru ? "GI: ВКЛ" : "GI: ON") : (ru ? "GI: ВЫКЛ" : "GI: OFF");
            if (GUILayout.Button(toggleLabel, _state.Enabled ? _btnAccentStyle : _btnStyle, GUILayout.Height(26f)))
            {
                _state.Enabled = !_state.Enabled;
                changed = true;
            }

            GUILayout.Space(4f);
            GUILayout.RepeatButton(ru ? "Удерж.: До" : "Hold: Before", _state.HoldBefore ? _btnAccentStyle : _btnStyle, GUILayout.Width(112f), GUILayout.Height(26f));
            Rect holdRect = GUILayoutUtility.GetLastRect();
            if (Event.current.type == EventType.Repaint)
                _state.HoldBefore = Input.GetMouseButton(0) && holdRect.Contains(Event.current.mousePosition);
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            float maxScrollH = Mathf.Clamp(Screen.height - 170f, 240f, 520f);
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.MaxHeight(maxScrollH));

            // Section 1: Lighting Balance
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label(ru ? "Баланс GI" : "GI Lighting", _headerStyle);
            changed |= DrawSlider(0, ru ? "Сила GI" : "GI Intensity", ref _state.GiIntensity, 0f, 2.5f, 1.0f, "F2");
            changed |= DrawSlider(1, ru ? "Замена Ambient" : "Ambient Replace", ref _state.AmbientReplace, 0f, 1.0f, 0.85f, "P0");
            changed |= DrawSlider(2, ru ? "Свет неба" : "Sky GI Weight", ref _state.SkyWeight, 0f, 2.0f, 1.0f, "F2");
            changed |= DrawSlider(3, ru ? "Отскок солнца" : "Sun Bounce", ref _state.SunBounce, 0f, 3.0f, 1.25f, "F2");
            changed |= DrawSlider(4, ru ? "Отскок факелов" : "Torch Bounce", ref _state.TorchBounce, 0f, 3.0f, 1.50f, "F2");
            changed |= DrawSlider(5, ru ? "Мульти-отскок" : "Multi-Bounce", ref _state.MultiBounce, 0f, 0.90f, 0.72f, "P0");
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 2: Debug View & Actions
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label(ru ? "Режим отладки" : "Debug View", _headerStyle);
            GUILayout.BeginHorizontal();
            DrawDebugBtn(ru ? "Итог" : "Final", DebugViewMode.Final);
            DrawDebugBtn(ru ? "Только GI" : "GI Only", DebugViewMode.GiOnly);
            DrawDebugBtn(ru ? "Воксели" : "Voxels", DebugViewMode.Voxels);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            DrawDebugBtn(ru ? "Доверие к GI" : "Confidence", DebugViewMode.Confidence);
            DrawDebugBtn(ru ? "Гео-нормаль" : "Geo Normal", DebugViewMode.GeoNormal);
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(ru ? "Перевокселизировать" : "Re-Voxelize", _btnStyle, GUILayout.Height(24f)))
                _onForceRebuild?.Invoke();
            GUILayout.Space(4f);
            if (GUILayout.Button(ru ? "Сброс всех" : "Reset All", _btnStyle, GUILayout.Width(96f), GUILayout.Height(24f)))
            {
                _state.ResetDefaults();
                _onForceRebuild?.Invoke();
                changed = true;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            bool dumpBusy = _state.DiagRecording;
            string dumpLabel = GetDumpButtonLabel(ru, dumpBusy, _state.DiagTraceFrame, _state.DiagTraceTotal);
            if (GUILayout.Button(dumpLabel, dumpBusy ? _btnAccentStyle : _btnStyle, GUILayout.Height(24f)) && !dumpBusy)
                _onDumpDiagnostics?.Invoke();
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 3: Collapsible Advanced DDGI Tuning
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label(ru ? "Продвинутые (DDGI)" : "Advanced (DDGI)", _headerStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(_showAdvanced ? (ru ? "Скрыть ▴" : "Hide ▴") : (ru ? "Доп ▾" : "Adv ▾"), _btnStyle, GUILayout.Width(64f), GUILayout.Height(20f)))
                _showAdvanced = !_showAdvanced;
            GUILayout.EndHorizontal();

            if (_showAdvanced)
            {
                GUILayout.Space(4f);

                // Probes/frame budget selector
                GUILayout.BeginHorizontal();
                GUILayout.Label(ru ? "Проб/кадр" : "Probes/Frame", _labelStyle, GUILayout.Width(104f));
                changed |= DrawIntChip("192", 192, ref _state.ProbesPerFrame);
                changed |= DrawIntChip("384", 384, ref _state.ProbesPerFrame);
                changed |= DrawIntChip("768", 768, ref _state.ProbesPerFrame);
                GUILayout.EndHorizontal();

                // Rays/probe selector
                GUILayout.BeginHorizontal();
                GUILayout.Label(ru ? "Лучей/проба" : "Rays/Probe", _labelStyle, GUILayout.Width(104f));
                changed |= DrawIntChip("32", 32, ref _state.RaysPerProbe);
                changed |= DrawIntChip("48", 48, ref _state.RaysPerProbe);
                changed |= DrawIntChip("64", 64, ref _state.RaysPerProbe);
                GUILayout.EndHorizontal();

                // Probe spacing selector
                GUILayout.BeginHorizontal();
                GUILayout.Label(ru ? "Шаг проб (м)" : "Spacing (m)", _labelStyle, GUILayout.Width(104f));
                changed |= DrawFloatChip("1.0", 1.0f, ref _state.ProbeSpacing);
                changed |= DrawFloatChip("1.5", 1.5f, ref _state.ProbeSpacing);
                changed |= DrawFloatChip("2.0", 2.0f, ref _state.ProbeSpacing);
                GUILayout.EndHorizontal();

                int maxRad = GiState.MaxRadiusForSpacing(_state.ProbeSpacing);
                if (_state.GiRadius > maxRad)
                {
                    _state.GiRadius = maxRad;
                    changed = true;
                }
                changed |= DrawRadiusSlider(ru ? "Радиус GI (м)" : "GI Radius (m)", ref _state.GiRadius, maxRad);

                changed |= DrawSlider(6, ru ? "Стабильность" : "Stability", ref _state.Hysteresis, 0.60f, 0.97f, 0.97f, "F2");
                changed |= DrawSlider(7, ru ? "Normal Bias" : "Normal Bias", ref _state.NormalBias, 0.05f, 1.00f, 0.22f, "F2");
                changed |= DrawSlider(8, ru ? "View Bias" : "View Bias", ref _state.ViewBias, 0.0f, 0.80f, 0.16f, "F2");

                GUILayout.Space(2f);
                GUILayout.BeginHorizontal();
                string relocLabel = ru
                    ? (_state.ProbeRelocation ? "Релокация: ВКЛ" : "Релокация: ВЫКЛ")
                    : (_state.ProbeRelocation ? "Relocation: ON" : "Relocation: OFF");
                if (GUILayout.Button(relocLabel, _state.ProbeRelocation ? _btnAccentStyle : _btnStyle, GUILayout.Height(22f)))
                {
                    _state.ProbeRelocation = !_state.ProbeRelocation;
                    changed = true;
                }
                GUILayout.Space(4f);
                string cacheLabel = ru
                    ? (_state.GBufferAlbedoFeedback ? "Кэш экрана: ВКЛ" : "Кэш экрана: ВЫКЛ")
                    : (_state.GBufferAlbedoFeedback ? "Screen Cache: ON" : "Screen Cache: OFF");
                if (GUILayout.Button(cacheLabel, _state.GBufferAlbedoFeedback ? _btnAccentStyle : _btnStyle, GUILayout.Height(22f)))
                {
                    _state.GBufferAlbedoFeedback = !_state.GBufferAlbedoFeedback;
                    changed = true;
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();

            GUILayout.EndScrollView();

            // Telemetry footer (cached, zero steady-state GC allocations)
            GUILayout.Space(5f);
            if (!string.IsNullOrEmpty(_state.DiagStatusMessage) && Time.unscaledTime <= _state.DiagStatusUntil)
                GUILayout.Label(_state.DiagStatusMessage, _headerStyle);
            GUILayout.Label(GetFormattedStats(ru), _mutedStyle);
            GUILayout.Label(ru ? "ПКМ по ползунку — сброс | Esc — закрыть" : "RMB on slider = reset | Esc = close", _mutedStyle);

            if (changed)
                _onChanged?.Invoke();

            GUI.DragWindow(new Rect(0, 0, 10000, 26));
        }

        private void DrawDebugBtn(string label, DebugViewMode mode)
        {
            bool active = _state.DebugView == mode;
            if (GUILayout.Button(label, active ? _btnAccentStyle : _btnStyle, GUILayout.Height(22f)))
                _state.DebugView = mode;
        }

        private string GetDumpButtonLabel(bool ru, bool recording, int frame, int total)
        {
            if (_lastDumpBtnRu == ru && _lastDumpBtnRec == recording && _lastDumpBtnFrame == frame && !string.IsNullOrEmpty(_cachedDumpBtnLabel))
                return _cachedDumpBtnLabel;

            _lastDumpBtnRu = ru;
            _lastDumpBtnRec = recording;
            _lastDumpBtnFrame = frame;
            if (recording)
            {
                _cachedDumpBtnLabel = ru
                    ? $"Запись трассы... ({frame}/{total})"
                    : $"Recording trace... ({frame}/{total})";
            }
            else
            {
                _cachedDumpBtnLabel = ru
                    ? "Дамп диагностики (Ctrl+Shift+F9)"
                    : "Dump Diagnostics (Ctrl+Shift+F9)";
            }
            return _cachedDumpBtnLabel;
        }

        private string GetFormattedStats(bool ru)
        {
            if (_statsInit &&
                _lastStatsRu == ru &&
                _lastStatsKind == _state.StatusKind &&
                _lastProbes == _state.ActiveProbeCount && _lastRadius == _state.ActiveRadius &&
                _lastBudget == _state.ProbesPerFrame &&
                _lastStatsZones == _state.VoxelizedZoneCount &&
                _lastStatsTotalLights == _state.TotalActiveLights &&
                _lastStatsNatLights == _state.NativeLightCount &&
                _lastStatsScnLights == _state.SceneLightCount &&
                _lastStatsDlLights == _state.DynamicLightCount)
            {
                return _cachedStats;
            }

            _statsInit = true;
            _lastStatsRu = ru;
            _lastStatsKind = _state.StatusKind;
            _lastProbes = _state.ActiveProbeCount;
            _lastRadius = _state.ActiveRadius;
            _lastBudget = _state.ProbesPerFrame;
            _lastStatsZones = _state.VoxelizedZoneCount;
            _lastStatsTotalLights = _state.TotalActiveLights;
            _lastStatsNatLights = _state.NativeLightCount;
            _lastStatsScnLights = _state.SceneLightCount;
            _lastStatsDlLights = _state.DynamicLightCount;

            string statusText = GetLocalizedStatus(_state.StatusKind, ru);
            _cachedStats = ru
                ? $"{statusText} | Зон {_lastStatsZones} | Свет {_lastStatsTotalLights} (Нат {_lastStatsNatLights} Сц {_lastStatsScnLights} DL {_lastStatsDlLights})"
                : $"{statusText} | Zones {_lastStatsZones} | Lights {_lastStatsTotalLights} (Nat {_lastStatsNatLights} Scn {_lastStatsScnLights} DL {_lastStatsDlLights})";
            if (_lastProbes > 0 && _lastBudget > 0)
            {
                int frames = (_lastProbes + _lastBudget - 1) / _lastBudget;
                _cachedStats += ru
                    ? $"\n{_lastProbes} проб | Радиус {_lastRadius} м | Цикл ~{frames} кадр."
                    : $"\n{_lastProbes} probes | Radius {_lastRadius} m | Cycle ~{frames} frames";
            }
            return _cachedStats;
        }

        private static string GetLocalizedStatus(GiStatusKind kind, bool ru)
        {
            switch (kind)
            {
                case GiStatusKind.ShaderInitFailed: return ru ? "Ошибка шейдера" : "Shader Init Failed";
                case GiStatusKind.Disabled: return ru ? "Выключен" : "Disabled";
                case GiStatusKind.WaitingForBoard: return ru ? "Ожидание доски" : "Waiting for board";
                case GiStatusKind.RequiresDeferred: return ru ? "Нужен Deferred" : "Requires Deferred";
                case GiStatusKind.Voxelizing: return ru ? "Вокселизация..." : "Voxelizing...";
                case GiStatusKind.Active: return ru ? "Активен" : "Active";
                default: return ru ? "Ожидание" : "Idle";
            }
        }

        private bool DrawIntChip(string label, int val, ref int target)
        {
            bool active = target == val;
            if (GUILayout.Button(label, active ? _btnAccentStyle : _btnStyle, GUILayout.Height(20f)))
            {
                if (!active) { target = val; return true; }
            }
            return false;
        }

        private bool DrawFloatChip(string label, float val, ref float target)
        {
            bool active = Mathf.Abs(target - val) < 0.02f;
            if (GUILayout.Button(label, active ? _btnAccentStyle : _btnStyle, GUILayout.Height(20f)))
            {
                if (!active) { target = val; return true; }
            }
            return false;
        }

        private bool DrawSlider(int slot, string label, ref float value, float min, float max, float defaultVal, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _labelStyle, GUILayout.Width(104f));

            Rect sliderRect = GUILayoutUtility.GetRect(_sliderMeasure, _sliderStyle, GUILayout.ExpandWidth(true), GUILayout.Height(18f));
            Event ev = Event.current;
            bool reset = false;
            if (ev.type == EventType.MouseDown && ev.button == 1 && sliderRect.Contains(ev.mousePosition))
            {
                ev.Use();
                if (Mathf.Abs(value - defaultVal) > 0.0005f)
                {
                    value = defaultVal;
                    reset = true;
                }
            }

            float next = GUI.HorizontalSlider(sliderRect, value, min, max, _sliderStyle, _thumbStyle);
            bool modified = reset;
            if (!reset && Mathf.Abs(next - value) > 0.0005f)
            {
                value = next;
                modified = true;
            }

            if (float.IsNaN(_sliderCachedVals[slot]) || Mathf.Abs(value - _sliderCachedVals[slot]) > 0.0005f)
            {
                _sliderCachedVals[slot] = value;
                _sliderCachedLabels[slot] = value.ToString(fmt);
            }

            GUILayout.Label(_sliderCachedLabels[slot], _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();
            return modified;
        }

        private bool DrawRadiusSlider(string label, ref int radius, int maxRad)
        {
            const int defaultRad = 32;
            radius = Mathf.Clamp(((radius + 2) / 4) * 4, 16, maxRad);

            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _labelStyle, GUILayout.Width(104f));

            Rect sliderRect = GUILayoutUtility.GetRect(_sliderMeasure, _sliderStyle, GUILayout.ExpandWidth(true), GUILayout.Height(18f));
            Event ev = Event.current;
            bool reset = false;
            if (ev.type == EventType.MouseDown && ev.button == 1 && sliderRect.Contains(ev.mousePosition))
            {
                ev.Use();
                int targetDefault = Mathf.Min(defaultRad, maxRad);
                if (radius != targetDefault)
                {
                    radius = targetDefault;
                    reset = true;
                }
            }

            float raw = GUI.HorizontalSlider(sliderRect, radius, 16f, maxRad, _sliderStyle, _thumbStyle);
            bool modified = reset;
            if (!reset)
            {
                int snapped = Mathf.Clamp(((Mathf.RoundToInt(raw) + 2) / 4) * 4, 16, maxRad);
                if (snapped != radius)
                {
                    radius = snapped;
                    modified = true;
                }
            }

            int labelIdx = Mathf.Clamp((radius - 16) / 4, 0, RadiusStepLabels.Length - 1);
            GUILayout.Label(RadiusStepLabels[labelIdx], _valueStyle, GUILayout.Width(44f));
            GUILayout.EndHorizontal();
            return modified;
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            _font = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Arial" }, 13);
            _texPanel = MakeBorderTex(new Color32(19, 25, 35, 248), new Color32(46, 60, 78, 255));
            _texSection = MakeBorderTex(new Color32(29, 38, 51, 255), new Color32(44, 57, 74, 255));
            _texBtn = MakeBorderTex(new Color32(36, 48, 64, 255), new Color32(55, 72, 94, 255));
            _texBtnHover = MakeBorderTex(new Color32(48, 64, 86, 255), new Color32(74, 98, 128, 255));
            _texBtnAccent = MakeBorderTex(new Color32(47, 99, 146, 255), new Color32(76, 138, 196, 255));
            _texBtnAccentHover = MakeBorderTex(new Color32(60, 118, 172, 255), new Color32(94, 158, 218, 255));
            _texSliderTrack = MakeSolidTex(new Color32(16, 22, 31, 255));
            _texSliderThumb = MakeSolidTex(new Color32(120, 175, 224, 255));

            _winStyle = new GUIStyle(GUI.skin.window)
            {
                font = _font,
                padding = new RectOffset(10, 10, 8, 8),
                border = new RectOffset(2, 2, 2, 2)
            };
            _winStyle.normal.background = _texPanel;
            _winStyle.onNormal.background = _texPanel;

            _sectionStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(8, 8, 6, 6),
                margin = new RectOffset(0, 0, 2, 2),
                border = new RectOffset(2, 2, 2, 2)
            };
            _sectionStyle.normal.background = _texSection;

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Overflow,
                padding = new RectOffset(0, 0, 0, 2)
            };
            _titleStyle.normal.textColor = new Color32(232, 240, 248, 255);

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 12,
                fontStyle = FontStyle.Bold
            };
            _headerStyle.normal.textColor = new Color32(170, 200, 232, 255);

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 12,
                alignment = TextAnchor.MiddleLeft
            };
            _labelStyle.normal.textColor = new Color32(215, 226, 238, 255);

            _valueStyle = new GUIStyle(_labelStyle)
            {
                alignment = TextAnchor.MiddleRight
            };
            _valueStyle.normal.textColor = new Color32(170, 188, 208, 255);

            _mutedStyle = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 11,
                wordWrap = true
            };
            _mutedStyle.normal.textColor = new Color32(142, 160, 182, 255);

            _btnStyle = new GUIStyle(GUI.skin.button)
            {
                font = _font,
                fontSize = 12,
                border = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(6, 6, 2, 2)
            };
            _btnStyle.normal.background = _texBtn;
            _btnStyle.hover.background = _texBtnHover;
            _btnStyle.active.background = _texBtnAccent;
            _btnStyle.normal.textColor = new Color32(220, 230, 242, 255);
            _btnStyle.hover.textColor = Color.white;
            _btnStyle.active.textColor = Color.white;

            _btnAccentStyle = new GUIStyle(_btnStyle);
            _btnAccentStyle.normal.background = _texBtnAccent;
            _btnAccentStyle.hover.background = _texBtnAccentHover;
            _btnAccentStyle.normal.textColor = Color.white;

            _sliderStyle = new GUIStyle(GUI.skin.horizontalSlider)
            {
                fixedHeight = 8f,
                margin = new RectOffset(4, 4, 6, 4)
            };
            _sliderStyle.normal.background = _texSliderTrack;

            _thumbStyle = new GUIStyle(GUI.skin.horizontalSliderThumb)
            {
                fixedWidth = 10f,
                fixedHeight = 14f
            };
            _thumbStyle.normal.background = _texSliderThumb;
            _thumbStyle.hover.background = _texSliderThumb;
            _thumbStyle.active.background = _texSliderThumb;
        }

        private static Texture2D MakeSolidTex(Color32 c)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point
            };
            tex.SetPixel(0, 0, c);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeBorderTex(Color32 fill, Color32 border)
        {
            var tex = new Texture2D(5, 5, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            for (int y = 0; y < 5; ++y)
                for (int x = 0; x < 5; ++x)
                    tex.SetPixel(x, y, (x == 0 || y == 0 || x == 4 || y == 4) ? border : fill);
            tex.Apply(false, true);
            return tex;
        }

        public void Dispose()
        {
            _inputBlocker.Dispose();
            DestroyTex(ref _texPanel);
            DestroyTex(ref _texSection);
            DestroyTex(ref _texBtn);
            DestroyTex(ref _texBtnHover);
            DestroyTex(ref _texBtnAccent);
            DestroyTex(ref _texBtnAccentHover);
            DestroyTex(ref _texSliderTrack);
            DestroyTex(ref _texSliderThumb);
            if (_font != null) { Object.Destroy(_font); _font = null; }
        }

        private static void DestroyTex(ref Texture2D tex)
        {
            if (tex != null)
            {
                Object.Destroy(tex);
                tex = null;
            }
        }
    }
}

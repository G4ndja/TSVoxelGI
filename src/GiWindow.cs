using System;
using UnityEngine;

namespace TSVoxelGI
{
    /// <summary>The settings window. What a player needs is always visible, the rest is in two folds.</summary>
    internal sealed class GiWindow : IDisposable
    {
        private const int WindowId = 849216;
        private const int Width = 344, Margin = 16;

        // Ids of the controls in TsUi
        private const int IdLanguage = 0, IdClose = 1, IdEnabled = 2, IdHold = 3, IdReset = 4, IdMove = 5, IdSliders = 10,
            IdQuality = 20, IdSpacing = 21, IdProbes = 22, IdRays = 23, IdDebug = 30, IdView = 31, IdRebuild = 32;

        private enum Fold { None, Quality, Debug }

        private static readonly DebugViewMode[] Views =
            { DebugViewMode.Final, DebugViewMode.GiOnly, DebugViewMode.Voxels, DebugViewMode.Confidence, DebugViewMode.GeoNormal };
        private static readonly string[] ViewsEn = { "Final", "GI only", "Voxels", "Reach", "Normals" };
        private static readonly string[] ViewsRu = { "Итог", "Свет", "Воксели", "Охват", "Нормали" };
        private static readonly float[] Spacings = { 1f, 1.5f, 2f };
        private static readonly string[] SpacingsEn = { "1 m", "1.5 m", "2 m" }, SpacingsRu = { "1 м", "1,5 м", "2 м" };
        private static readonly int[] Probes = { 192, 384, 768 }, Rays = { 32, 48, 64 };
        private static readonly string[] ProbesText = { "192", "384", "768" }, RaysText = { "32", "48", "64" };

        private readonly GiState _state;
        private readonly Action _onChanged, _onRebuild;
        private readonly TsUi _ui = new TsUi(new Color32(242, 166, 62, 255));
        private readonly WindowInputBlocker _inputBlocker = new WindowInputBlocker();
        private readonly GUI.WindowFunction _draw;

        private Rect _rect = new Rect(0f, 0f, Width, 480f);
        private bool _placed, _isOpen, _changed;
        private Fold _open;
        private string _status = string.Empty, _details = string.Empty;
        private float _nextStatus;

        public GiWindow(GiState state, Action onChanged, Action onRebuild)
        {
            _state = state;
            _onChanged = onChanged;
            _onRebuild = onRebuild;
            _draw = _ =>
            {
                Contents();
                Vector2 move = _ui.Handle(IdMove, new Rect(0f, 0f, _rect.width, _ui.Px(46)));
                if (move == Vector2.zero) return;
                _rect.position += move;
                KeepOnScreen();
                _state.WindowX = _rect.x;
                _state.WindowY = _rect.y;
                _onChanged?.Invoke();
            };
        }

        public bool IsOpen
        {
            get => _isOpen;
            set
            {
                if (_isOpen == value) return;
                _isOpen = value;
                _nextStatus = 0f;
                if (!value) Release();
            }
        }

        /// <summary>Lets go of everything that is held, also when the game loses the focus.</summary>
        public void Release()
        {
            _state.HoldBefore = false;
            TsUi.Release();
            if (!_isOpen) _inputBlocker.Sync(false, _rect);
        }

        public void SyncWindowPosFromState() => _placed = false;

        public void Draw()
        {
            if (!_isOpen) return;
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                IsOpen = false;
                return;
            }
            Vector2Int screen = TsUi.ScreenSize;
            _ui.Begin(screen.y);
            _rect.width = _ui.Px(Width);
            if (!_placed)
            {
                _placed = true;
                _rect.x = _state.WindowX >= 0f ? _state.WindowX : 24f;
                _rect.y = _state.WindowY >= 0f ? _state.WindowY : (screen.y - _rect.height) * 0.5f;
            }
            KeepOnScreen();
            _ui.Shadow(_rect);
            GUI.Window(WindowId, _rect, _draw, string.Empty, GUIStyle.none);
            _inputBlocker.Sync(true, _rect);
        }

        private void KeepOnScreen()
        {
            Vector2Int screen = TsUi.ScreenSize;
            _rect.x = Mathf.Clamp(_rect.x, 0f, Mathf.Max(0f, screen.x - _rect.width));
            _rect.y = Mathf.Clamp(_rect.y, 0f, Mathf.Max(0f, screen.y - _rect.height));
        }

        /// <summary>Draws the contents at a fixed place without a Unity window. For tests and pictures.</summary>
        internal void DrawAt(Vector2 position, int screenHeight)
        {
            if (!_isOpen) return;
            _ui.Begin(screenHeight);
            _rect.width = _ui.Px(Width);
            _ui.Shadow(new Rect(position, _rect.size));
            GUI.BeginGroup(new Rect(position, _rect.size));
            Contents();
            GUI.EndGroup();
        }

        private string T(string english, string russian) => _state.Russian ? russian : english;

        /// <summary>Everything inside the window, in window coordinates. Returns the height it needs.</summary>
        internal float Contents()
        {
            _changed = false;
            int x = _ui.Px(Margin), w = _ui.Px(Width) - x * 2;
            _ui.Body(new Rect(0f, 0f, _ui.Px(Width), _rect.height));

            float y = _ui.Px(12);
            Header(x, y, w);
            y += _ui.Px(28 + 14);
            y = Master(x, y, w);
            _ui.Strength = _state.Enabled ? 1f : 0.45f;
            y = Sliders(x, y, w);
            _ui.Strength = 1f;
            _ui.Divider(new Rect(x, y, w, 1f));
            y += _ui.Px(6);
            y = Quality(x, y, w);
            y = Debug(x, y, w);
            y += _ui.Px(6);
            _ui.Divider(new Rect(x, y, w, 1f));
            y += _ui.Px(12);
            y = Footer(x, y, w);

            if (Event.current.type == EventType.Repaint) _rect.height = y;
            if (_changed) _onChanged?.Invoke();
            return y;
        }

        private void Header(float x, float y, float w)
        {
            var title = new Rect(x, y, w, _ui.Px(28));
            _ui.Title(title, GiPlugin.PluginName);
            _ui.Note(new Rect(x + _ui.TitleWidth(GiPlugin.PluginName) + _ui.Px(8), y + _ui.Px(8), _ui.Px(60), _ui.Px(18)), GiPlugin.PluginVersion);
            if (_ui.Button(IdLanguage, new Rect(x + w - _ui.Px(74), y, _ui.Px(40), _ui.Px(28)), T("EN", "RU")))
            {
                _state.Russian = !_state.Russian;
                _nextStatus = 0f;
                _changed = true;
            }
            if (_ui.Button(IdClose, new Rect(x + w - _ui.Px(28), y, _ui.Px(28), _ui.Px(28)), TsIcon.Close)) IsOpen = false;
        }

        private float Master(float x, float y, float w)
        {
            float hold = _ui.Px(132), h = _ui.Px(34);
            _changed |= _ui.Toggle(IdEnabled, new Rect(x, y, w - hold - _ui.Px(8), h), T("Bounced light", "Отражённый свет"), ref _state.Enabled);
            _state.HoldBefore = _ui.Hold(IdHold, new Rect(x + w - hold, y, hold, h), TsIcon.Eye, T("Hold: Before", "Держать: до")) && _isOpen;
            return y + h + _ui.Px(16);
        }

        private float Sliders(float x, float y, float w)
        {
            GiState d = GiState.Defaults;
            Slider(0, T("GI Intensity", "Сила GI"), ref _state.GiIntensity, 2.5f, 0.05f, d.GiIntensity, "F2");
            Slider(1, T("Indoor Darkness", "Темнота помещений"), ref _state.IndoorDarkness, 1f, 0.01f, d.IndoorDarkness, "P0");
            Slider(2, T("Sky Light", "Свет неба"), ref _state.SkyWeight, 2f, 0.05f, d.SkyWeight, "F2");
            Slider(3, T("Sun Bounce", "Отскок солнца"), ref _state.SunBounce, 3f, 0.05f, d.SunBounce, "F2");
            Slider(4, T("Torch Bounce", "Отскок факелов"), ref _state.TorchBounce, 5f, 0.05f, d.TorchBounce, "F2");
            Slider(5, T("Multi-Bounce", "Мульти-отскок"), ref _state.MultiBounce, 1f, 0.01f, d.MultiBounce, "P0");
            return y + _ui.Px(6);

            void Slider(int n, string label, ref float value, float max, float step, float standard, string format)
            {
                _changed |= _ui.Slider(IdSliders + n, new Rect(x, y, w, _ui.SliderHeight), label, ref value, 0f, max, step, standard, format);
                y += _ui.SliderHeight + _ui.Px(2);
            }
        }

        private float Quality(float x, float y, float w)
        {
            string[] spacings = _state.Russian ? SpacingsRu : SpacingsEn;
            int spacing = Mathf.Max(0, Array.IndexOf(Spacings, _state.ProbeSpacing));
            y = FoldRow(IdQuality, x, y, w, T("Quality", "Качество"), spacings[spacing], Fold.Quality, false);
            float row = _ui.Px(38), full = row * 3f + _ui.Px(4), shown = _ui.BeginFold(IdQuality, new Rect(0f, y, _ui.Px(Width), full), _open == Fold.Quality);
            if (shown > 0f)
            {
                if (Row(0, IdSpacing, T("Spacing", "Шаг проб"), spacings, ref spacing)) _state.SetSpacing(Spacings[spacing]);
                Pick(1, IdProbes, T("Probes per frame", "Проб за кадр"), Probes, ProbesText, ref _state.ProbesPerFrame);
                Pick(2, IdRays, T("Rays per probe", "Лучей на пробу"), Rays, RaysText, ref _state.RaysPerProbe);
            }
            TsUi.EndFold();
            return y + shown;

            bool Row(int n, int id, string label, string[] options, ref int selected)
            {
                float top = _ui.Px(4) + row * n, choice = _ui.Px(180);
                _ui.Label(new Rect(x, top, w - choice, _ui.Px(30)), label);
                bool changed = _ui.Choice(id, new Rect(x + w - choice, top, choice, _ui.Px(30)), options, ref selected);
                _changed |= changed;
                return changed;
            }

            void Pick(int n, int id, string label, int[] values, string[] options, ref int value)
            {
                int selected = Array.IndexOf(values, value);
                if (Row(n, id, label, options, ref selected)) value = values[selected];
            }
        }

        private float Debug(float x, float y, float w)
        {
            string[] names = _state.Russian ? ViewsRu : ViewsEn;
            int view = Mathf.Max(0, Array.IndexOf(Views, _state.DebugView));
            // A debug view looks broken to someone who forgot about it, so the closed fold names it.
            y = FoldRow(IdDebug, x, y, w, T("Debugging", "Отладка"), view > 0 ? names[view] : string.Empty, Fold.Debug, view > 0);
            float full = _ui.Px(4 + 30 + 10 + 34 + 10 + 34 + 6), shown = _ui.BeginFold(IdDebug, new Rect(0f, y, _ui.Px(Width), full), _open == Fold.Debug);
            if (shown > 0f)
            {
                float top = _ui.Px(4);
                if (_ui.Choice(IdView, new Rect(x, top, w, _ui.Px(30)), names, ref view)) _state.DebugView = Views[view];
                top += _ui.Px(30 + 10);
                if (_ui.Button(IdRebuild, new Rect(x, top, w, _ui.Px(34)), T("Rebuild light", "Пересчитать свет"))) _onRebuild?.Invoke();
                top += _ui.Px(34 + 10);
                _ui.Note(new Rect(x, top, w, _ui.Px(36)), _details);
            }
            TsUi.EndFold();
            return y + shown;
        }

        // One fold at a time keeps the window short enough for a 720p screen.
        private float FoldRow(int id, float x, float y, float w, string label, string note, Fold fold, bool notable)
        {
            if (_ui.Fold(id, new Rect(x, y, w, _ui.Px(32)), label, note, _open == fold, notable)) _open = _open == fold ? Fold.None : fold;
            return y + _ui.Px(32);
        }

        private float Footer(float x, float y, float w)
        {
            if (Time.unscaledTime >= _nextStatus) DescribeStatus();
            float reset = _ui.Px(122), h = _ui.Px(32);
            bool failed = _state.Status == GiStatusKind.Failed || _state.Status == GiStatusKind.RequiresDeferred;
            Color lamp = failed ? TsUi.Warning : _state.Status == GiStatusKind.Active ? _ui.Accent : TsUi.Muted;
            _ui.Lamp(new Vector2(x + _ui.Px(5), y + h * 0.5f), lamp);
            _ui.Note(new Rect(x + _ui.Px(16), y + (h - _ui.Px(17)) * 0.5f, w - reset - _ui.Px(20), _ui.Px(18)), _status,
                failed || _state.DroppedLights > 0 ? TsUi.Warning : TsUi.Muted);
            if (_ui.Button(IdReset, new Rect(x + w - reset, y, reset, h), T("Reset all", "Сбросить всё")))
            {
                _state.ResetDefaults();
                _onRebuild?.Invoke();
                _changed = true;
            }
            return y + h + _ui.Px(14);
        }

        private void DescribeStatus()
        {
            _nextStatus = Time.unscaledTime + 0.5f;
            int lamps = _state.NativeLights + _state.SceneLights + _state.DynamicLights;
            switch (_state.Status)
            {
                case GiStatusKind.Failed: _status = T("Failed, see the log", "Ошибка, см. журнал"); break;
                case GiStatusKind.Disabled: _status = T("Off", "Выключен"); break;
                case GiStatusKind.WaitingForBoard: _status = T("Waiting for a board", "Ожидание доски"); break;
                case GiStatusKind.RequiresDeferred: _status = T("Needs deferred rendering", "Нужен режим Deferred"); break;
                case GiStatusKind.Voxelizing: _status = T("Reading the board", "Чтение доски"); break;
                default:
                    _status = _state.DroppedLights > 0
                        ? T($"Lamps: {lamps}, {_state.DroppedLights} too many", $"Ламп: {lamps}, лишних: {_state.DroppedLights}")
                        : T($"Active, lamps: {lamps}", $"Работает, ламп: {lamps}");
                    break;
            }
            _details = _state.Status != GiStatusKind.Active ? string.Empty : T(
                $"Probes: {_state.VisibleProbes} on screen of {_state.Probes}\nBoard zones: {_state.Zones}, radius: {_state.ActiveRadius} m",
                $"Проб: {_state.VisibleProbes} на экране из {_state.Probes}\nЗон доски: {_state.Zones}, радиус: {_state.ActiveRadius} м");
        }

        public void Dispose()
        {
            _inputBlocker.Dispose();
            _ui.Dispose();
        }
    }
}

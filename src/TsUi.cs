using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TSVoxelGI
{
    internal enum TsIcon { Close, Closed, Open, Reset, Eye }

    /// <summary>
    /// The controls that all TS mods share. The model is a lighting desk: keys that travel when pressed,
    /// faders in grooves, lamps for state. One accent color per mod, so that open windows are easy to tell apart.
    ///
    /// Everything is drawn into rectangles that the caller gives, without GUILayout, so nothing jumps and an open
    /// window allocates nothing per frame. Call only from OnGUI. Every control needs its own id from 0 to 63.
    /// The original of this file is in the talespire-modding skill, assets/ui.
    /// </summary>
    internal sealed class TsUi : IDisposable
    {
        public static readonly Color Panel = Rgb(24, 25, 28), PanelEdge = Rgb(62, 64, 71), Groove = Rgb(12, 13, 15);
        public static readonly Color Key = Rgb(47, 49, 55), KeyHover = Rgb(61, 64, 71), Lip = Rgb(10, 11, 12);
        public static readonly Color Cap = Rgb(226, 222, 212), CapHover = Rgb(246, 243, 236), CapLip = Rgb(128, 124, 115);
        public static readonly Color Text = Rgb(238, 235, 228), Muted = Rgb(170, 167, 159), Warning = Rgb(246, 132, 104);
        private static readonly Color OnAccent = Rgb(24, 18, 10);

        private const int Ids = 128, Seed = 0x7553;
        private const int Hover = 0, Press = 1, Place = 2, Extra = 3;      // animated values of a control

        private readonly float[] _values = new float[Ids * 4];
        private readonly bool[] _known = new bool[Ids * 4];
        private readonly string[] _numbers = new string[Ids];
        private readonly float[] _numberOf = new float[Ids];
        private readonly Texture2D[] _icons = new Texture2D[5];
        private Texture2D _sheen, _shadow;
        private Font _font;
        private GUIStyle _left, _right, _middle, _strongLeft, _strongRight, _strongMiddle, _title, _small, _shadowStyle;
        private float _dragValue, _dragX, _delta;
        private Vector2 _grab;

        public Color Accent { get; }
        public float Scale { get; private set; }

        /// <summary>1 is normal. Less fades everything that is drawn next, for settings without effect.</summary>
        public float Strength = 1f;

        /// <summary>Tests set the time between frames and the size of the screen here.</summary>
        internal static float? FixedDelta = null;
        internal static Vector2Int? FixedScreen = null;
        public static Vector2Int ScreenSize => FixedScreen ?? new Vector2Int(Screen.width, Screen.height);

        public TsUi(Color32 accent) => Accent = accent;

        private static Color Rgb(byte r, byte g, byte b) => new Color32(r, g, b, 255);

        // ---------------------------------------------------------------------------------------
        // Frame
        // ---------------------------------------------------------------------------------------

        /// <summary>Call first in OnGUI. Sizes are for 1080p and 1440p screens and grow on larger ones.</summary>
        public void Begin(int screenHeight)
        {
            float scale = Mathf.Clamp(Mathf.Round(screenHeight / 1440f * 4f) * 0.25f, 1f, 3f);
            if (scale != Scale || _font == null) Build(scale);
            if (Event.current.type == EventType.Repaint) _delta = Mathf.Min(FixedDelta ?? Time.unscaledDeltaTime, 0.05f);
            Strength = 1f;
        }

        public int Px(float size) => Mathf.RoundToInt(size * Scale);

        /// <summary>Forget pressed controls, for example when the window closes or the game loses focus.</summary>
        public static void Release() => GUIUtility.hotControl = 0;

        private static bool Painting => Event.current.type == EventType.Repaint;

        /// <summary>Moves a stored value towards its target. Fast at first, soft at the end.</summary>
        private float Animate(int id, int channel, float target, float seconds)
        {
            int i = id * 4 + channel;
            if (!_known[i]) { _known[i] = true; _values[i] = target; }
            if (!Painting) return _values[i];
            float v = Mathf.Lerp(target, _values[i], Mathf.Exp(-4f * _delta / seconds));
            return _values[i] = Mathf.Abs(v - target) < 0.002f ? target : v;
        }

        // ---------------------------------------------------------------------------------------
        // Drawing
        // ---------------------------------------------------------------------------------------

        public void Fill(Rect r, Color color, float radius)
        {
            if (!Painting) return;
            color.a *= Strength;
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, 0f, radius);
        }

        private void Line(Rect r, Color color, float radius)
        {
            if (!Painting) return;
            color.a *= Strength;
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, 1f, radius);
        }

        private void Sheen(Rect r, float strength, float radius)
        {
            if (Painting) GUI.DrawTexture(r, _sheen, ScaleMode.StretchToFill, true, 0f, new Color(1f, 1f, 1f, strength * Strength), 0f, radius);
        }

        private void Write(Rect r, string text, GUIStyle style, Color color)
        {
            if (!Painting || string.IsNullOrEmpty(text)) return;
            color.a *= Strength;
            Color before = GUI.contentColor;
            GUI.contentColor = color;
            style.Draw(r, text, false, false, false, false);
            GUI.contentColor = before;
        }

        private void Icon(Rect r, TsIcon icon, Color color)
        {
            if (!Painting) return;
            float size = Px(16);
            r = new Rect(Mathf.Round(r.center.x - size * 0.5f), Mathf.Round(r.center.y - size * 0.5f), size, size);
            color.a *= Strength;
            GUI.DrawTexture(r, _icons[(int)icon], ScaleMode.StretchToFill, true, 0f, color, 0f, 0f);
        }

        public void Title(Rect r, string text) => Write(r, text, _title, Text);
        public float TitleWidth(string text) => _title.CalcSize(Temp(text)).x;
        public void Label(Rect r, string text) => Write(r, text, _left, Text);
        public void Note(Rect r, string text) => Write(r, text, _small, Muted);
        public void Note(Rect r, string text, Color color) => Write(r, text, _small, color);
        public void Divider(Rect r) => Fill(r, new Color(1f, 1f, 1f, 0.07f), 0f);
        public void Lamp(Vector2 center, Color color)
        {
            float r = Px(3.5f);
            Fill(new Rect(center.x - r, center.y - r, r * 2f, r * 2f), color, r);
        }

        /// <summary>Under the window, so call it before GUI.Window.</summary>
        public void Shadow(Rect window)
        {
            if (!Painting) return;
            Color before = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            _shadowStyle.Draw(new Rect(window.x - 22f, window.y - 12f, window.width + 44f, window.height + 44f), false, false, false, false);
            GUI.color = before;
        }

        /// <summary>The body of the window. Its GUI.Window needs GUIStyle.none.</summary>
        public void Body(Rect r)
        {
            Fill(r, Panel, Px(10));
            Sheen(new Rect(r.x, r.y, r.width, Px(64)), 0.035f, Px(10));
            Line(r, PanelEdge, Px(10));
        }

        // A key has a lip that shows how far it can travel. Pressed, the face covers the lip.
        private Rect KeyFace(Rect r, Color face, float pressed, float radius)
        {
            float travel = Mathf.Round(Px(3) * pressed);
            Fill(r, Lip, radius);
            r = new Rect(r.x, r.y + travel, r.width, r.height - Px(3));
            Fill(r, Color.Lerp(face, face * new Color(0.82f, 0.82f, 0.82f, 1f), pressed), radius);
            Sheen(r, 0.10f * (1f - pressed), radius);
            Line(r, new Color(1f, 1f, 1f, 0.06f), radius);
            return r;
        }

        // The light cap of faders and switches.
        private void CapFace(Rect r, float hover, float pressed, float radius, bool grip)
        {
            float travel = Mathf.Round(Px(2) * pressed);
            Fill(new Rect(r.x - 1f, r.y + Px(3), r.width + 2f, r.height), new Color(0f, 0f, 0f, 0.35f), radius + 1f);
            Fill(r, CapLip, radius);
            r = new Rect(r.x, r.y + travel, r.width, r.height - Px(2));
            Fill(r, Color.Lerp(Cap, CapHover, Mathf.Max(hover, pressed)), radius);
            if (!grip) return;
            float w = Px(2);
            Fill(new Rect(Mathf.Round(r.center.x - w * 0.5f), r.y + Px(4), w, r.height - Px(8)), Color.Lerp(CapLip, Accent * new Color(0.75f, 0.75f, 0.75f, 1f), pressed), 0f);
        }

        // ---------------------------------------------------------------------------------------
        // Controls
        // ---------------------------------------------------------------------------------------

        // One press: down on the control, up on the control. Down shows at once, up springs back slower.
        private bool Track(int id, Rect r, out bool held, out bool over)
        {
            int control = GUIUtility.GetControlID(Seed + id, FocusType.Passive);
            Event e = Event.current;
            over = r.Contains(e.mousePosition);
            bool clicked = false;
            switch (e.GetTypeForControl(control))
            {
                case EventType.MouseDown when over && e.button == 0:
                    GUIUtility.hotControl = control;
                    e.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    e.Use();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    clicked = over;
                    e.Use();
                    break;
            }
            held = GUIUtility.hotControl == control;
            over &= held || GUIUtility.hotControl == 0;
            return clicked;
        }

        private void Feel(int id, bool held, bool over, out float hover, out float pressed)
        {
            hover = Animate(id, Hover, over ? 1f : 0f, 0.12f);
            pressed = Animate(id, Press, held && over ? 1f : 0f, held ? 0.03f : 0.16f);
        }

        /// <summary>An area that moves its window. Call it after the controls on it. Returns how far to move.</summary>
        public Vector2 Handle(int id, Rect r)
        {
            int control = GUIUtility.GetControlID(Seed + id, FocusType.Passive);
            Event e = Event.current;
            switch (e.GetTypeForControl(control))
            {
                case EventType.MouseDown when r.Contains(e.mousePosition) && e.button == 0:
                    GUIUtility.hotControl = control;
                    _grab = e.mousePosition;
                    e.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    Vector2 move = e.mousePosition - _grab;     // the window follows, so the mouse is back at the grab point
                    e.Use();
                    return move;
                case EventType.MouseUp when GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    e.Use();
                    break;
            }
            return Vector2.zero;
        }

        /// <summary>A key. Returns true when it was clicked.</summary>
        public bool Button(int id, Rect r, string label)
        {
            bool clicked = Track(id, r, out bool held, out bool over);
            Feel(id, held, over, out float hover, out float pressed);
            if (Painting) Write(KeyFace(r, Color.Lerp(Key, KeyHover, hover), pressed, Px(6)), label, _strongMiddle, Text);
            return clicked;
        }

        public bool Button(int id, Rect r, TsIcon icon)
        {
            bool clicked = Track(id, r, out bool held, out bool over);
            Feel(id, held, over, out float hover, out float pressed);
            if (Painting) Icon(KeyFace(r, Color.Lerp(Key, KeyHover, hover), pressed, Px(6)), icon, Color.Lerp(Muted, Text, hover));
            return clicked;
        }

        /// <summary>A key that works only while it is held. It lights up in the accent color.</summary>
        public bool Hold(int id, Rect r, TsIcon icon, string label)
        {
            Track(id, r, out bool held, out bool over);
            Feel(id, held, over || held, out float hover, out float pressed);
            if (Painting)
            {
                Rect face = KeyFace(r, Color.Lerp(Color.Lerp(Key, KeyHover, hover), Accent, pressed), pressed, Px(6));
                Color ink = Color.Lerp(Text, OnAccent, pressed);
                float text = _strongLeft.CalcSize(Temp(label)).x, x = Mathf.Round(face.center.x - (Px(22) + text) * 0.5f);
                Icon(new Rect(x, face.y, Px(16), face.height), icon, ink);
                Write(new Rect(x + Px(22), face.y, text + 2f, face.height), label, _strongLeft, ink);
            }
            return held;
        }

        /// <summary>A switch with its label. The label is part of the target. Returns true when the value changed.</summary>
        public bool Toggle(int id, Rect r, string label, ref bool value)
        {
            bool clicked = Track(id, r, out bool held, out bool over);
            if (clicked) value = !value;
            Feel(id, held, over, out float hover, out float pressed);
            float on = Animate(id, Place, value ? 1f : 0f, 0.18f);
            if (!Painting) return clicked;
            float h = Px(24), w = Px(46), cap = Px(20);
            var track = new Rect(r.x, Mathf.Round(r.center.y - h * 0.5f), w, h);
            Fill(track, Color.Lerp(Groove, Accent, on), h * 0.5f);
            Line(track, new Color(1f, 1f, 1f, 0.10f), h * 0.5f);
            // The cap gets wider under the finger, towards the side it will move to.
            float grow = Px(4) * pressed, x = Mathf.Lerp(track.x + Px(2), track.xMax - cap - Px(2) - grow, on);
            CapFace(new Rect(x, track.y + Px(2), cap + grow, cap), hover, 0f, cap * 0.5f, grip: false);
            Write(new Rect(track.xMax + Px(10), r.y, r.xMax - track.xMax - Px(10), r.height), label, _left, Color.Lerp(Muted, Text, Mathf.Max(on, hover)));
            return clicked;
        }

        public float SliderHeight => Px(44);

        /// <summary>
        /// A fader over the whole width. It snaps lightly to its default value, which has a mark. Shift moves it slowly,
        /// the wheel moves it by one step, and a double click, a right click or the arrow bring the default back.
        /// </summary>
        public bool Slider(int id, Rect row, string label, ref float value, float min, float max, float step, float standard, string format)
        {
            Event e = Event.current;
            float before = value, half = Px(7);
            bool changedFromStandard = Mathf.Abs(value - standard) > step * 0.5f;
            var arrow = new Rect(row.xMax - Px(72), row.y - Px(1), Px(22), Px(20));
            if (Track(id + 64, arrow, out _, out bool overArrow) && changedFromStandard) value = standard;

            int control = GUIUtility.GetControlID(Seed + id, FocusType.Passive);
            var hit = new Rect(row.x, row.y + Px(18), row.width, Px(24));
            float from = hit.x + half, length = hit.width - half * 2f;
            bool over = hit.Contains(e.mousePosition), held = GUIUtility.hotControl == control;
            switch (e.GetTypeForControl(control))
            {
                case EventType.MouseDown when over && (e.button == 1 || e.button == 0 && e.clickCount == 2):
                    value = standard;
                    e.Use();
                    break;
                case EventType.MouseDown when over && e.button == 0:
                    GUIUtility.hotControl = control;
                    held = true;
                    float knob = from + length * Mathf.InverseLerp(min, max, value);
                    if (Mathf.Abs(e.mousePosition.x - knob) > half + 2f)
                        value = Snap(min + (e.mousePosition.x - from) / length * (max - min), min, max, step, standard);
                    _dragValue = value;
                    _dragX = e.mousePosition.x;
                    e.Use();
                    break;
                case EventType.MouseDrag when held:
                    _dragValue += (e.mousePosition.x - _dragX) / length * (max - min) * (e.shift ? 0.2f : 1f);
                    _dragX = e.mousePosition.x;
                    value = Snap(_dragValue, min, max, step, e.shift ? float.NaN : standard);
                    e.Use();
                    break;
                case EventType.MouseUp when held:
                    GUIUtility.hotControl = 0;
                    held = false;
                    e.Use();
                    break;
                case EventType.ScrollWheel when over && e.delta.y != 0f:
                    value = Snap(value - Mathf.Sign(e.delta.y) * step, min, max, step, float.NaN);
                    e.Use();
                    break;
            }
            over &= held || GUIUtility.hotControl == 0;

            float hover = Animate(id, Hover, over || held ? 1f : 0f, 0.12f);
            float pressed = Animate(id, Press, held ? 1f : 0f, held ? 0.03f : 0.16f);
            float place = Animate(id, Place, Mathf.InverseLerp(min, max, value), held ? 0.03f : 0.14f);
            float arrowShown = Animate(id, Extra, changedFromStandard ? 1f : 0f, 0.14f);
            if (Painting)
            {
                Write(new Rect(row.x, row.y, row.width - Px(74), Px(18)), label, _left, Color.Lerp(Text, Color.white, hover));
                Write(new Rect(row.xMax - Px(50), row.y, Px(50), Px(18)), Number(id, value, format), _strongRight, Color.Lerp(Muted, Accent, Mathf.Max(pressed, hover * 0.6f)));
                if (arrowShown > 0.01f)
                {
                    Color ink = overArrow ? Text : Muted;
                    ink.a *= arrowShown;
                    Icon(arrow, TsIcon.Reset, ink);
                }

                var groove = new Rect(row.x, row.y + Px(27), row.width, Px(6));
                float x = from + length * place;
                Fill(groove, Groove, groove.height * 0.5f);
                Line(groove, new Color(1f, 1f, 1f, 0.05f), groove.height * 0.5f);
                Fill(new Rect(groove.x, groove.y, x - groove.x, groove.height), Color.Lerp(Accent * new Color(0.76f, 0.76f, 0.76f, 1f), Accent, hover), groove.height * 0.5f);
                float mark = Mathf.Round(from + length * Mathf.InverseLerp(min, max, standard));
                Fill(new Rect(mark - 1f, groove.yMax + Px(2), Px(2), Px(5)), new Color(1f, 1f, 1f, 0.42f), 0f);
                CapFace(new Rect(Mathf.Round(x - half), row.y + Px(20), half * 2f, Px(20)), hover, pressed, Px(4), grip: true);
            }
            return Mathf.Abs(value - before) > 1e-4f;
        }

        private static float Snap(float v, float min, float max, float step, float standard) =>
            Mathf.Abs(v - standard) < (max - min) * 0.02f ? standard : Mathf.Clamp(Mathf.Round(v / step) * step, min, max);

        private string Number(int id, float value, string format)
        {
            if (_numbers[id] != null && _numberOf[id] == value) return _numbers[id];
            _numberOf[id] = value;
            return _numbers[id] = value.ToString(format);
        }

        /// <summary>One of several. The raised key slides to the choice. Returns true when it changed.</summary>
        public bool Choice(int id, Rect r, string[] labels, ref int selected)
        {
            bool clicked = Track(id, r, out bool held, out bool over);
            float width = (r.width - Px(4)) / labels.Length;
            int under = Mathf.Clamp((int)((Event.current.mousePosition.x - r.x - Px(2)) / width), 0, labels.Length - 1);
            bool changed = clicked && under != selected;
            if (changed) selected = under;
            float pressed = Animate(id, Press, held && over ? 1f : 0f, held ? 0.03f : 0.16f);
            float place = Animate(id, Place, selected, 0.18f);
            if (!Painting) return changed;
            Fill(r, Groove, Px(7));
            Line(r, new Color(1f, 1f, 1f, 0.05f), Px(7));
            var key = new Rect(r.x + Px(2) + width * place, r.y + Px(2), width, r.height - Px(4));
            KeyFace(key, Key, selected == under ? pressed : 0f, Px(5));
            for (int i = 0; i < labels.Length; ++i)
            {
                float near = Mathf.Clamp01(1f - Mathf.Abs(place - i));
                Color ink = Color.Lerp(over && i == under ? Text : Muted, Accent, near);
                Write(new Rect(r.x + Px(2) + width * i, r.y + Px(2), width, r.height - Px(7)), labels[i], near > 0.5f ? _strongMiddle : _middle, ink);
            }
            return changed;
        }

        /// <summary>A row that opens more settings below it. The note on the right sums them up while it is closed.</summary>
        public bool Fold(int id, Rect r, string label, string note, bool open, bool notable = false)
        {
            bool clicked = Track(id, r, out bool held, out bool over);
            Feel(id, held, over, out float hover, out float pressed);
            float turn = Animate(id, Place, open ? 1f : 0f, 0.18f);
            if (!Painting) return clicked;
            Fill(new Rect(r.x - Px(8), r.y, r.width + Px(16), r.height), new Color(1f, 1f, 1f, 0.05f * hover + 0.04f * pressed), Px(6));
            var arrow = new Rect(r.x - Px(2), r.y, Px(16), r.height);
            Color arrowInk = Color.Lerp(Muted, Text, hover);
            Icon(arrow, TsIcon.Closed, arrowInk * new Color(1f, 1f, 1f, 1f - turn));
            Icon(arrow, TsIcon.Open, arrowInk * new Color(1f, 1f, 1f, turn));
            Write(new Rect(r.x + Px(20), r.y, r.width - Px(20), r.height), label, _left, Text);
            Color ink = notable ? Accent : Muted;
            ink.a *= notable ? 1f : 1f - turn;
            Write(new Rect(r.x + r.width * 0.4f, r.y, r.width * 0.6f, r.height), note, _right, ink);
            return clicked;
        }

        /// <summary>Clips the settings of a Fold while it opens and closes. Returns the visible height. Always call EndFold.</summary>
        public float BeginFold(int id, Rect full, bool open)
        {
            float shown = Mathf.Round(full.height * Animate(id, Extra, open ? 1f : 0f, open ? 0.22f : 0.16f));
            GUI.BeginGroup(new Rect(full.x, full.y, full.width, shown));
            return shown;
        }

        public static void EndFold() => GUI.EndGroup();

        // ---------------------------------------------------------------------------------------
        // Resources
        // ---------------------------------------------------------------------------------------

        private static readonly GUIContent Shared = new GUIContent();
        private static GUIContent Temp(string text) { Shared.text = text; return Shared; }

        private void Build(float scale)
        {
            DestroyResources();
            Scale = scale;
            int normal = Px(13);
            // Unity finds only the regular and the bold face of Segoe UI. "Segoe UI Semibold" silently becomes another font.
            _font = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Arial" }, normal);
            _font.hideFlags = HideFlags.HideAndDontSave;
            GUIStyle Style(FontStyle face, int size, TextAnchor anchor)
            {
                // The line box of Segoe UI has more room above the letters than below them.
                var style = new GUIStyle
                {
                    font = _font, fontStyle = face, fontSize = size, alignment = anchor, clipping = TextClipping.Overflow, richText = false,
                    contentOffset = new Vector2(0f, -Mathf.Round(size * 0.12f))
                };
                style.normal.textColor = Color.white;
                return style;
            }
            _left = Style(FontStyle.Normal, normal, TextAnchor.MiddleLeft);
            _middle = Style(FontStyle.Normal, normal, TextAnchor.MiddleCenter);
            _right = Style(FontStyle.Normal, Px(12), TextAnchor.MiddleRight);
            _strongLeft = Style(FontStyle.Bold, normal, TextAnchor.MiddleLeft);
            _strongMiddle = Style(FontStyle.Bold, normal, TextAnchor.MiddleCenter);
            _strongRight = Style(FontStyle.Bold, normal, TextAnchor.MiddleRight);
            _title = Style(FontStyle.Bold, Px(15), TextAnchor.MiddleLeft);
            _small = Style(FontStyle.Normal, Px(12), TextAnchor.UpperLeft);
            _small.wordWrap = true;

            _sheen = Texture(1, 32, (x, y) => new Color(1f, 1f, 1f, y * y));
            _shadow = Texture(96, 96, (x, y) =>
            {
                // Distance to a box of 48 pixels in the middle, blurred.
                float dx = Mathf.Max(0f, Mathf.Abs(x - 0.5f) * 96f - 20f), dy = Mathf.Max(0f, Mathf.Abs(y - 0.5f) * 96f - 20f);
                float d = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy) / 26f);
                return new Color(1f, 1f, 1f, d * d * (3f - 2f * d));
            });
            _shadowStyle = new GUIStyle { border = new RectOffset(40, 40, 40, 40) };
            _shadowStyle.normal.background = _shadow;

            _icons[(int)TsIcon.Close] = Drawn(new[] { 4.2f, 4.2f, 11.8f, 11.8f }, new[] { 11.8f, 4.2f, 4.2f, 11.8f });
            _icons[(int)TsIcon.Closed] = Drawn(new[] { 6.2f, 3.8f, 10.4f, 8f, 6.2f, 12.2f });
            _icons[(int)TsIcon.Open] = Drawn(new[] { 3.8f, 6.2f, 8f, 10.4f, 12.2f, 6.2f });
            _icons[(int)TsIcon.Reset] = Drawn(Arc(8.4f, 8f, 5.2f, 5.2f, -135f, 160f), new[] { 4.72f, 4.32f, 2f, 6.9f }, new[] { 2f, 3.2f, 2f, 6.9f, 5.7f, 6.9f });
            _icons[(int)TsIcon.Eye] = Drawn(Arc(8f, 12.6f, 8.1f, 8.1f, 215f, 325f), Arc(8f, 3.4f, 8.1f, 8.1f, 35f, 145f), Arc(8f, 8f, 1.9f, 1.9f, 0f, 360f));
        }

        private static float[] Arc(float cx, float cy, float rx, float ry, float from, float to)
        {
            const int Steps = 28;
            var points = new float[(Steps + 1) * 2];
            for (int i = 0; i <= Steps; ++i)
            {
                float a = Mathf.Lerp(from, to, i / (float)Steps) * Mathf.Deg2Rad;
                points[i * 2] = cx + Mathf.Cos(a) * rx;
                points[i * 2 + 1] = cy + Mathf.Sin(a) * ry;
            }
            return points;
        }

        /// <summary>An icon from lines on a 16 x 16 grid with y down, all in one stroke width.</summary>
        private Texture2D Drawn(params float[][] lines)
        {
            int size = Px(16);
            return Texture(size, size, (u, v) =>
            {
                var p = new Vector2(u * 16f, (1f - v) * 16f);
                float best = 99f;
                foreach (float[] line in lines)
                    for (int i = 0; i + 3 < line.Length; i += 2)
                    {
                        Vector2 a = new Vector2(line[i], line[i + 1]), ab = new Vector2(line[i + 2], line[i + 3]) - a;
                        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
                        best = Mathf.Min(best, (p - a - ab * t).magnitude);
                    }
                return new Color(1f, 1f, 1f, Mathf.Clamp01((0.8f - best) * size / 16f + 0.5f));
            });
        }

        private static Texture2D Texture(int width, int height, Func<float, float, Color> pixel)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            for (int y = 0; y < height; ++y)
                for (int x = 0; x < width; ++x) texture.SetPixel(x, y, pixel((x + 0.5f) / width, (y + 0.5f) / height));
            texture.Apply(false, true);
            return texture;
        }

        private void DestroyResources()
        {
            Destroy(_font);
            Destroy(_sheen);
            Destroy(_shadow);
            foreach (var icon in _icons) Destroy(icon);
            _font = null;
        }

        private static void Destroy(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }

        public void Dispose() => DestroyResources();
    }
}

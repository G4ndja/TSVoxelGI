using System;
using System.IO;
using System.Linq;
using System.Reflection;
using TSVoxelGI;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TSVoxelGI
{
    // Stand-ins for the parts of the window that need the game.
    internal static class GiPlugin { public const string PluginName = "TSVoxelGI", PluginVersion = "0.0.0"; }
    internal sealed class WindowInputBlocker : IDisposable { public void Sync(bool visible, Rect rect) { } public void Dispose() { } }
}

/// <summary>Runs IMGUI without a window: sends events to a picture and saves what it draws.</summary>
internal sealed class UiRig : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Assembly Gui = typeof(GUI).Assembly;
    private static readonly MethodInfo Begin = typeof(GUIUtility).GetMethod("BeginContainer", Hidden), End = typeof(GUIUtility).GetMethod("EndContainer", Hidden),
        ResetState = typeof(GUIUtility).GetMethod("ResetGlobalState", Hidden),
        BeginLayout = typeof(GUILayoutUtility).GetMethod("BeginContainer", Hidden),
        PushClip = Gui.GetType("UnityEngine.GUIClip").GetMethod("Internal_Push", Hidden),
        PopClip = Gui.GetType("UnityEngine.GUIClip").GetMethod("Internal_Pop", Hidden),
        BeginWindows = typeof(GUI).GetMethod("BeginWindows", Hidden), EndWindows = typeof(GUI).GetMethod("EndWindows", Hidden);

    private readonly object _state = Activator.CreateInstance(Gui.GetType("UnityEngine.ObjectGUIState"), true);
    private readonly object _layout = Activator.CreateInstance(Gui.GetType("UnityEngine.GUILayoutUtility+LayoutCache"),
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new object[] { -1 }, null);
    private readonly RenderTexture _target;
    private readonly Action _draw;
    private Vector2 _delta;
    public readonly int Width, Height;
    public Texture Backdrop;
    public Vector2 Mouse = new Vector2(-50, -50);
    public bool RealWindows;        // for code that calls GUI.Window

    public UiRig(int width, int height, Action draw)
    {
        Width = width;
        Height = height;
        _draw = draw;
        _target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        _target.Create();
    }

    public void Send(EventType type, int button = 0, int clicks = 1, float wheel = 0f, bool shift = false, KeyCode key = KeyCode.None)
    {
        var active = RenderTexture.active;
        RenderTexture.active = _target;
        GL.PushMatrix();
        GL.LoadPixelMatrix(0, Width, Height, 0);
        bool srgb = GL.sRGBWrite;
        GL.sRGBWrite = false;       // like the screen of the game
        var input = new Event
        {
                type = type, mousePosition = Mouse, button = button, clickCount = clicks, delta = wheel != 0f ? new Vector2(0, wheel) : _delta, keyCode = key,
                modifiers = shift ? EventModifiers.Shift : EventModifiers.None
        };
        Begin.Invoke(null, new[] { _state });
        try
        {
            Event.current = input;
            BeginLayout.Invoke(null, new[] { _layout });
            ResetState.Invoke(null, null);
            // Without a real window IMGUI takes the mouse to be at 0, 0. So the coordinates move, and drawing moves back.
            PushClip.Invoke(null, new object[] { new Rect(-Mouse.x, -Mouse.y, Width, Height), Vector2.zero, -Mouse, false });
            if (type == EventType.Repaint)
            {
                GL.Clear(true, true, new Color(0.25f, 0.27f, 0.22f));
                if (Backdrop != null) GUI.DrawTexture(new Rect(0, 0, Width, Height), Backdrop, ScaleMode.ScaleAndCrop);
            }
            if (RealWindows) BeginWindows.Invoke(null, new object[] { 0, 4711 });
            _draw();
            if (RealWindows) EndWindows.Invoke(null, null);
            PopClip.Invoke(null, null);
        }
        finally
        {
            End.Invoke(null, null);
            GL.sRGBWrite = srgb;
            GL.PopMatrix();
            RenderTexture.active = active;
        }
    }

    public void Frames(int count)
    {
        for (int i = 0; i < count; ++i)
        {
            Send(EventType.Layout);
            Send(EventType.Repaint);
        }
    }

    public void Move(float x, float y) => Mouse = new Vector2(x, y);
    public void Down(float x, float y, int button = 0, int clicks = 1) { Move(x, y); Frames(1); Send(EventType.MouseDown, button, clicks); Frames(1); }
    public void Drag(float x, float y, bool shift = false)
    {
        _delta = new Vector2(x, y) - Mouse;
        Move(x, y);
        Send(EventType.MouseDrag, shift: shift);
        _delta = Vector2.zero;
        Frames(1);
    }

    public void Up() { Send(EventType.MouseUp); Frames(1); }
    public void Click(float x, float y) { Down(x, y); Up(); Frames(25); }

    public Color32[] Read()
    {
        var active = RenderTexture.active;
        RenderTexture.active = _target;
        var copy = new Texture2D(Width, Height, TextureFormat.RGBA32, false, true);
        copy.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        var pixels = copy.GetPixels32();
        RenderTexture.active = active;
        Object.DestroyImmediate(copy);
        return pixels;
    }

    public void Save(string name)
    {
        var image = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        image.SetPixels32(Read());
        Directory.CreateDirectory("Out");
        File.WriteAllBytes("Out/" + name + ".png", image.EncodeToPNG());
        Object.DestroyImmediate(image);
    }

    public void Dispose() => Object.DestroyImmediate(_target);
}

/// <summary>Clicks through the window and saves pictures of it to Out.</summary>
public static class UiTests
{
    private static int _checks;

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
        _checks++;
    }

    private static GiState Playing(bool russian) => new GiState
    {
        Russian = russian, Status = GiStatusKind.Active, Probes = 90112, VisibleProbes = 2494, ActiveRadius = 32, Zones = 104, NativeLights = 403, DynamicLights = 7
    };

    /// <summary>Throws when something is wrong. GiTests.All calls this in the build.</summary>
    public static void Run()
    {
        PlayerSettings.colorSpace = ColorSpace.Linear;
        TsUi.FixedDelta = 1f / 60f;
        Pictures();
        Clicks();
        Window();
        Debug.Log($"GITEST window: {_checks} checks");
    }

    public static void All()
    {
        try
        {
            Run();
            Debug.Log("GITEST PASSED");
        }
        catch (Exception ex)
        {
            Debug.Log("GITEST FAILED " + (ex.InnerException ?? ex).Message + "\n" + (ex.InnerException ?? ex).StackTrace);
            EditorApplication.Exit(1);
        }
    }

    private static void Clicks()
    {
        var state = Playing(false);
        int changes = 0, rebuilds = 0;
        using (var window = new GiWindow(state, () => changes++, () => rebuilds++) { IsOpen = true })
        using (var rig = new UiRig(400, 760, () => window.DrawAt(new Vector2(20, 20), 1440)))
        {
            // Window coordinates plus 20. The sliders start at 104 and are 46 apart, their caps are 30 below that.
            float Row(int n) => 20 + 104 + n * 46 + 30;
            const float Left = 20 + 16 + 7, Length = 312 - 14;
            rig.Frames(30);

            rig.Click(60, 90);
            Check(!state.Enabled && changes == 1, "A click does not switch the light off");
            rig.Down(60, 90);
            rig.Drag(60, 300);
            rig.Up();
            Check(!state.Enabled, "A press that slides off the switch still counts");
            rig.Click(60, 90);
            Check(state.Enabled, "The switch does not switch back");

            rig.Down(290, 90);
            Check(state.HoldBefore, "Hold: Before does nothing");
            rig.Drag(390, 700);
            Check(state.HoldBefore, "Hold: Before ends while the button is down");
            rig.Up();
            Check(!state.HoldBefore, "Hold: Before sticks");

            rig.Down(Left + Length * state.GiIntensity / 2.5f, Row(0));
            Check(Mathf.Abs(state.GiIntensity - 1f) < 1e-3f, "Touching a cap moves it");
            rig.Drag(Left + Length * 0.8f, Row(0) + 200);
            Check(Mathf.Abs(state.GiIntensity - 2f) < 0.06f, $"A drag to 2 gives {state.GiIntensity}");
            rig.Drag(Left + Length * 0.41f, Row(0));
            Check(state.GiIntensity == 1f, $"No snap to the default: {state.GiIntensity}");
            rig.Drag(Left + Length * 2f, Row(0));
            Check(state.GiIntensity == 2.5f, "A slider leaves its range");
            rig.Drag(Left + Length * 1.5f, Row(0), shift: true);
            rig.Up();
            rig.Click(Left + Length * 0.2f, Row(1));
            Check(Mathf.Abs(state.IndoorDarkness - 0.2f) < 0.011f, $"A click on the groove gives {state.IndoorDarkness}");
            rig.Move(Left + 40, Row(1));
            rig.Send(EventType.ScrollWheel, wheel: -3f);
            Check(Mathf.Abs(state.IndoorDarkness - 0.21f) < 0.011f, "The wheel is not one step");
            rig.Down(Left + 200, Row(1), 0, 2);
            rig.Up();
            Check(state.IndoorDarkness == GiState.Defaults.IndoorDarkness, "A double click does not reset");
            state.SunBounce = 0.5f;
            rig.Frames(5);
            rig.Click(20 + 16 + 312 - 61, Row(3) - 21);
            Check(state.SunBounce == GiState.Defaults.SunBounce, "The arrow does not reset");
            state.SunBounce = 0.5f;
            rig.Down(Left + 200, Row(3), 1);
            Check(state.SunBounce == GiState.Defaults.SunBounce, "A right click does not reset");

            float folds = 20 + 104 + 6 * 46 + 6 + 6;
            rig.Click(100, folds + 16);
            rig.Click(20 + 16 + 312 - 30, folds + 32 + 4 + 15);
            Check(state.ProbeSpacing == 2f && state.GiRadius == 40, $"Spacing {state.ProbeSpacing}, radius {state.GiRadius}");
            rig.Click(20 + 16 + 312 - 150, folds + 32 + 4 + 38 + 15);
            Check(state.ProbesPerFrame == 192, "Probes per frame");
            float debug = folds + 32 + 38 * 3 + 4;
            rig.Click(100, debug + 16);
            rig.Click(20 + 16 + 312 * 0.3f, folds + 64 + 4 + 15);
            Check(state.DebugView == DebugViewMode.GiOnly, $"Debug view {state.DebugView}");
            rig.Click(100, folds + 64 + 4 + 40 + 17);
            Check(rebuilds == 1, "Rebuild");

            rig.Click(100, folds + 32 + 16);
            rig.Click(20 + 16 + 312 - 60, folds + 64 + 6 + 12 + 16);
            Check(state.ProbeSpacing == 1f && state.GiRadius == 32 && state.GiIntensity == 1f && state.DebugView == DebugViewMode.Final && rebuilds == 2, "Reset all");
            rig.Click(20 + 16 + 312 - 14, 20 + 12 + 14);
            Check(!window.IsOpen, "The cross does not close the window");
        }
    }

    /// <summary>The same through GUI.Window, as in the game: a click, dragging the window by its header, Esc.</summary>
    private static void Window()
    {
        var state = Playing(false);
        state.WindowX = 40f;
        state.WindowY = 30f;
        TsUi.FixedScreen = new Vector2Int(1000, 700);
        int saved = 0;
        using (var window = new GiWindow(state, () => saved++, () => { }) { IsOpen = true })
        using (var rig = new UiRig(1000, 700, window.Draw) { RealWindows = true })
        {
            rig.Frames(30);
            rig.Save("ui_window");
            rig.Click(80, 100);
            Check(!state.Enabled && saved == 1, "A click inside GUI.Window is lost");
            rig.Down(200, 55);
            rig.Drag(300, 85);
            rig.Drag(320, 95);
            rig.Up();
            Check(Mathf.Abs(state.WindowX - 160f) < 1.5f && Mathf.Abs(state.WindowY - 70f) < 1.5f, $"The window went to {state.WindowX}, {state.WindowY}");
            rig.Send(EventType.KeyDown, key: KeyCode.Escape);
            Check(!window.IsOpen, "Esc does not close the window");
        }
    }

    private static void Pictures()
    {
        var backdrop = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/backdrop.png");
        foreach (bool russian in new[] { false, true })
        {
            string language = russian ? "ru" : "en";
            var state = Playing(russian);
            using (var window = new GiWindow(state, () => { }, () => { }) { IsOpen = true })
            using (var rig = new UiRig(400, 720, () => window.DrawAt(new Vector2(28, 20), 1440)) { Backdrop = backdrop })
            {
                rig.Frames(40);
                rig.Save($"ui_{language}_1_calm");
                state.TorchBounce = 1.35f;
                rig.Down(28 + 16 + 7 + 298 * 0.27f, 20 + 104 + 4 * 46 + 30);
                rig.Drag(28 + 16 + 7 + 298 * 0.55f, 20 + 104 + 4 * 46 + 30);
                rig.Frames(20);
                rig.Save($"ui_{language}_2_drag");
                rig.Up();
                rig.Down(298, 90);
                rig.Frames(20);
                rig.Save($"ui_{language}_3_hold");
                rig.Up();
                float folds = 20 + 104 + 6 * 46 + 12;
                rig.Click(100, folds + 16);
                rig.Move(-9, -9);
                rig.Frames(30);
                rig.Save($"ui_{language}_4_quality");
                rig.Click(100, folds + 32 + 38 * 3 + 4 + 16);
                rig.Click(28 + 16 + 312 * 0.3f, folds + 64 + 4 + 15);
                rig.Down(150, folds + 64 + 4 + 40 + 17);
                rig.Frames(10);
                rig.Save($"ui_{language}_5_debug");
                rig.Up();
                state.Enabled = false;
                state.Status = GiStatusKind.Disabled;
                rig.Click(100, folds + 32 + 16);
                rig.Move(-9, -9);
                rig.Frames(60);
                rig.Save($"ui_{language}_6_off");
            }
        }
        var large = Playing(true);
        using (var window = new GiWindow(large, () => { }, () => { }) { IsOpen = true })
        using (var rig = new UiRig(600, 900, () => window.DrawAt(new Vector2(42, 30), 2160)) { Backdrop = backdrop })
        {
            rig.Frames(40);
            rig.Save("ui_4k");
            // Something was really drawn: the panel, the accent and the light caps.
            var pixels = rig.Read();
            Check(pixels.Count(p => p.r > 220 && p.g > 140 && p.g < 190 && p.b < 90) > 800, "No accent color in the picture");
            Check(pixels.Count(p => p.r > 210 && p.g > 205 && p.b > 190) > 1500, "No caps in the picture");
        }
    }
}

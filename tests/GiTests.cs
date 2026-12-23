using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TSVoxelGI;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using Object = UnityEngine.Object;

/// <summary>A small board made of cubes. The camera and the voxelizer see the same meshes.</summary>
internal sealed class TestBoard : IVoxelSource, IDisposable
{
    private readonly GameObject _root = new GameObject("board");
    private readonly List<(MeshRenderer Renderer, Mesh Mesh, Color Color, Texture Texture)> _parts = new List<(MeshRenderer, Mesh, Color, Texture)>();
    private readonly List<Object> _owned = new List<Object>();
    private ComputeBuffer _transforms;
    private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
    public bool Available = true;

    public MeshRenderer Box(Vector3 min, Vector3 max, Color color, Texture texture = null, Color emission = default, float gloss = 0f, bool cutAway = false)
    {
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.transform.SetParent(_root.transform);
        cube.transform.position = (min + max) * 0.5f;
        cube.transform.localScale = max - min;
        var material = new Material(Shader.Find("Standard")) { color = color.gamma, mainTexture = texture };
        material.SetFloat("_Glossiness", gloss);
        material.SetFloat("_SpecularHighlights", 0f);
        if (emission.maxColorComponent > 0f)
        {
            material.EnableKeyword("_EMISSION");
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            material.SetColor("_EmissionColor", emission.gamma);
        }
        _owned.Add(material);
        var renderer = cube.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        // The game hides roofs above the cut plane. They stay in the voxels.
        renderer.enabled = !cutAway;
        cube.GetComponent<Collider>().enabled = !cutAway;
        _parts.Add((renderer, cube.GetComponent<MeshFilter>().sharedMesh, color, texture));
        return renderer;
    }

    public void Remove(MeshRenderer part)
    {
        _parts.RemoveAll(p => p.Renderer == part);
        Object.DestroyImmediate(part.gameObject);
    }

    public bool Prepare(Bounds volume) => Available;

    public void Draw(VoxelVolume volume)
    {
        _transforms?.Release();
        _transforms = new ComputeBuffer(Math.Max(1, _parts.Count), 64);
        _transforms.SetData(_parts.Select(p => p.Renderer.transform.localToWorldMatrix).ToArray());
        volume.Material.SetBuffer("TS_Zone_MasterTransformBuffer", _transforms);
        volume.BeginRaster();
        for (int pass = 0; pass < 3; ++pass)
        {
            volume.SetRasterAxis(pass);
            for (int i = 0; i < _parts.Count; ++i)
            {
                _block.Clear();
                _block.SetInt("TS_Zone_AssetMeshRendererOffset", i);
                Color c = _parts[i].Color;
                _block.SetVector("_TSVGI_MeshAlbedo", new Vector4(c.r, c.g, c.b, _parts[i].Texture ? 1f : 0f));
                _block.SetTexture("_TSVGI_MeshTexture", _parts[i].Texture ? _parts[i].Texture : Texture2D.whiteTexture);
                volume.Raster.DrawMesh(_parts[i].Mesh, Matrix4x4.identity, volume.Material, 0, pass, _block);
            }
        }
        volume.EndRaster();
        Graphics.ExecuteCommandBuffer(volume.Raster);
    }

    public void Dispose()
    {
        _transforms?.Release();
        Object.DestroyImmediate(_root);
        foreach (var o in _owned) Object.DestroyImmediate(o);
    }
}

/// <summary>Runs the renderer of the mod with a real deferred camera and a simulated clock.</summary>
internal sealed class Rig : IDisposable
{
    public readonly TestBoard Board = new TestBoard();
    public readonly GiState State = new GiState();
    public readonly GiRenderer Gi;
    public readonly Camera Camera;
    public readonly List<GiPointLight> Lamps = new List<GiPointLight>();
    private readonly List<GameObject> _lights = new List<GameObject>();
    public Vector3 Focus;
    public bool Free;       // a camera without a pivot, like the free camera of photo mode
    public double Now = 100.0;
    public float Fps = 60f;
    public bool GeometryChanged = true;
    public int Traced;
    public Func<float> LampScale = () => 1f;

    public Rig(int width = 480, int height = 270)
    {
        Gi = new GiRenderer(Find<Shader>("TSVoxelGI.shader"), Find<ComputeShader>("TSVoxelGIVoxel.compute"),
            Find<ComputeShader>("TSVoxelGIDDGI.compute"), State, s => Debug.Log("GITEST warning: " + s));
        Camera = new GameObject("camera").AddComponent<Camera>();
        Camera.renderingPath = RenderingPath.DeferredShading;
        Camera.allowHDR = true;
        Camera.allowMSAA = false;
        Camera.clearFlags = CameraClearFlags.SolidColor;
        Camera.backgroundColor = Color.black;
        Camera.nearClipPlane = 0.1f;
        Camera.farClipPlane = 200f;
        Camera.fieldOfView = 60f;
        Camera.enabled = false;
        Camera.targetTexture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        Camera.targetTexture.Create();
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
        RenderSettings.customReflection = null;
        RenderSettings.reflectionIntensity = 0f;
        RenderSettings.fog = false;
        Sky(Color.black, Color.black, Color.black);
    }

    private static T Find<T>(string name) where T : Object => AssetDatabase.LoadAssetAtPath<T>("Assets/" + name);

    public void Sky(Color sky, Color equator, Color ground)
    {
        RenderSettings.ambientSkyColor = sky.gamma;
        RenderSettings.ambientEquatorColor = equator.gamma;
        RenderSettings.ambientGroundColor = ground.gamma;
        Gi.Lights.Sky = sky;
        Gi.Lights.Equator = equator;
        Gi.Lights.Ground = ground;
    }

    /// <summary>The sky in every glossy surface and the screen-space reflections of the game.</summary>
    public void Reflections()
    {
        _reflection = new Cubemap(16, TextureFormat.RGBAHalf, true);
        var pixels = Enumerable.Repeat(Gi.Lights.Sky, 256).ToArray();
        for (int face = 0; face < 6; ++face) _reflection.SetPixels(pixels, (CubemapFace)face);
        _reflection.Apply(true);
        RenderSettings.customReflection = _reflection;
        RenderSettings.reflectionIntensity = 1f;
        var layer = Camera.gameObject.AddComponent<PostProcessLayer>();
        layer.Init(AssetDatabase.LoadAssetAtPath<PostProcessResources>("Packages/com.unity.postprocessing/PostProcessing/PostProcessResources.asset"));
        layer.volumeLayer = 1;
        layer.volumeTrigger = Camera.transform;
        layer.fog.enabled = false;
        layer.finalBlitToCameraTarget = false;
        var ssr = ScriptableObject.CreateInstance<ScreenSpaceReflections>();
        ssr.enabled.Override(true);
        _volume = PostProcessManager.instance.QuickVolume(0, 100f, ssr);
    }

    private Cubemap _reflection;
    private PostProcessVolume _volume;

    public void Lamp(Vector3 position, float range, Color color, bool onScreen = true)
    {
        Lamps.Add(new GiPointLight
        {
            PositionRange = new Vector4(position.x, position.y, position.z, range),
            ColorIntensity = new Vector4(color.r, color.g, color.b, 1f),
            DirectionCone = new Vector4(0f, -1f, 0f, -2f)
        });
        if (!onScreen) return;
        var light = new GameObject("lamp").AddComponent<Light>();
        light.type = LightType.Point;
        light.transform.position = position;
        light.range = range;
        float strength = color.maxColorComponent;
        light.color = (color / strength).gamma;
        light.intensity = Mathf.LinearToGammaSpace(strength);
        light.shadows = LightShadows.None;
        _lights.Add(light.gameObject);
    }

    public void Look(Vector3 from, Vector3 at)
    {
        Camera.transform.position = from;
        Camera.transform.LookAt(at);
        Focus = GiMath.Focus(from, at);
    }

    public void Frames(int count)
    {
        for (int i = 0; i < count; ++i)
        {
            Now += 1.0 / Fps;
            if (Free) Focus = GiMath.FreeFocus(Camera.transform.position, Camera.transform.forward, Gi.SeenDistance ?? 12f);
            Gi.Update(State, new GiFrame { Camera = Camera, Focus = Focus, Source = Board, GeometryChanged = GeometryChanged }, (float)Now);
            GeometryChanged = false;
            Gi.Lights.Begin();
            float scale = LampScale();
            foreach (var lamp in Lamps)
            {
                var l = lamp;
                l.ColorIntensity.w *= scale;
                Gi.Lights.Add(l, GiLightKind.Native);
            }
            Gi.Render(State, Now);
            Camera.Render();
            Traced += Gi.LastBatch;
            AsyncGPUReadback.WaitAllRequests();
        }
    }

    public Color[] View(DebugViewMode view)
    {
        var before = State.DebugView;
        State.DebugView = view;
        Frames(1);
        State.DebugView = before;
        return Read(Camera.targetTexture);
    }

    public static Color[] Read(RenderTexture source)
    {
        var active = RenderTexture.active;
        RenderTexture.active = source;
        var copy = new Texture2D(source.width, source.height, TextureFormat.RGBAFloat, false, true);
        copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
        var pixels = copy.GetPixels();
        RenderTexture.active = active;
        Object.DestroyImmediate(copy);
        return pixels;
    }

    public void Save(string name, Color[] pixels, float exposure = 1f)
    {
        int w = Camera.targetTexture.width, h = Camera.targetTexture.height;
        var image = new Texture2D(w, h, TextureFormat.RGB24, false);
        image.SetPixels(pixels.Select(c => new Color(Tone(c.r * exposure), Tone(c.g * exposure), Tone(c.b * exposure))).ToArray());
        Directory.CreateDirectory("Out");
        File.WriteAllBytes("Out/" + name + ".png", image.EncodeToPNG());
        Object.DestroyImmediate(image);
    }

    private static float Tone(float v) => Mathf.LinearToGammaSpace(Mathf.Clamp01(v / (1f + v * 0.3f)));

    public void Dispose()
    {
        Gi.Dispose();
        if (_volume != null) RuntimeUtilities.DestroyVolume(_volume, true, true);
        RenderSettings.customReflection = null;
        Object.DestroyImmediate(_reflection);
        Board.Dispose();
        foreach (var l in _lights) Object.DestroyImmediate(l);
        var target = Camera.targetTexture;
        Camera.targetTexture = null;
        Object.DestroyImmediate(Camera.gameObject);
        target.Release();
        Object.DestroyImmediate(target);
    }
}

/// <summary>
/// The right answer: a plain path tracer on the CPU through the same voxels. Shares no code with
/// the shaders. Gray surfaces and white lamps only, where the color softening does nothing.
/// </summary>
internal sealed class Reference
{
    private readonly uint[] _bits = new uint[VoxelVolume.Count / 32];
    private readonly uint[] _albedo = new uint[VoxelVolume.Count];
    private readonly Vector3 _origin;
    private readonly List<GiPointLight> _lamps;
    private readonly LightScene _light;
    private readonly GiState _state;
    private uint _seed = 1;

    public Reference(Rig rig)
    {
        rig.Gi.Volume.Bits.GetData(_bits);
        rig.Gi.Volume.Albedo.GetData(_albedo);
        _origin = rig.Gi.Volume.Origin;
        _lamps = rig.Lamps;
        _light = rig.Gi.Lights;
        _state = rig.State;
    }

    private float Next()
    {
        _seed ^= _seed << 13; _seed ^= _seed >> 17; _seed ^= _seed << 5;
        return (_seed & 0xFFFFFF) / 16777216f;
    }

    private static int Flat(int x, int y, int z) => x + VoxelVolume.X * (z + VoxelVolume.Z * y);

    public bool Solid(Vector3 world)
    {
        Vector3 p = (world - _origin) / VoxelVolume.CellSize;
        return Solid(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), Mathf.FloorToInt(p.z));
    }

    private bool Solid(int x, int y, int z)
    {
        if (x < 0 || y < 0 || z < 0 || x >= VoxelVolume.X || y >= VoxelVolume.Y || z >= VoxelVolume.Z) return false;
        int i = Flat(x, y, z);
        return (_bits[i >> 5] >> (i & 31) & 1u) != 0u;
    }

    private bool Trace(Vector3 from, Vector3 dir, float length, out Vector3 normal, out float distance, out int cell)
    {
        Vector3 p = (from - _origin) / VoxelVolume.CellSize;
        float limit = length / VoxelVolume.CellSize;
        int[] c = { Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), Mathf.FloorToInt(p.z) };
        var next = new float[3];
        var step = new int[3];
        for (int a = 0; a < 3; ++a)
        {
            step[a] = dir[a] >= 0 ? 1 : -1;
            next[a] = Mathf.Abs(dir[a]) < 1e-7f ? 1e9f : ((step[a] > 0 ? c[a] + 1 : c[a]) - p[a]) / dir[a];
        }
        normal = Vector3.zero;
        distance = length;
        cell = 0;
        for (int i = 0; i < 600; ++i)
        {
            int a = next[0] < next[1] && next[0] < next[2] ? 0 : next[1] < next[2] ? 1 : 2;
            float t = next[a];
            if (t >= limit) return false;
            c[a] += step[a];
            next[a] += Mathf.Abs(1f / dir[a]);
            if (c[0] < 0 || c[1] < 0 || c[2] < 0 || c[0] >= VoxelVolume.X || c[1] >= VoxelVolume.Y || c[2] >= VoxelVolume.Z) return false;
            if (!Solid(c[0], c[1], c[2])) continue;
            normal[a] = -step[a];
            distance = t * VoxelVolume.CellSize;
            cell = Flat(c[0], c[1], c[2]);
            return true;
        }
        return false;
    }

    private Vector3 Around(Vector3 n)
    {
        // Cosine-weighted direction.
        float z = 1f - 2f * Next(), a = Next() * 2f * Mathf.PI, r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
        return (n + new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), z) * 0.9999f).normalized;
    }

    private float Arriving(Vector3 pos, Vector3 dir, int bounces)
    {
        if (!Trace(pos, dir, 28f, out Vector3 n, out float d, out int cell))
        {
            float s = Mathf.Clamp01((dir.y + 0.35f) / 0.5f);
            Color sky = Color.Lerp(_light.Equator, dir.y >= 0 ? _light.Sky : _light.Ground, Mathf.Abs(dir.y));
            return sky.r * _state.SkyWeight * Mathf.Lerp(0.18f, 1f, s * s * (3f - 2f * s));
        }
        Vector3 hit = pos + dir * d;
        float c = (_albedo[cell] & 255) / 255f, albedo = Mathf.Min(c * c, 0.85f), sum = 0f;
        Vector3 off = hit + n * 0.075f;
        if (_light.SunActive && Vector3.Dot(n, _light.ToSun) > 0f && !Trace(off, _light.ToSun, 36f, out _, out _, out _))
            sum += albedo * _light.Sun.r * Vector3.Dot(n, _light.ToSun) * _state.SunBounce;
        foreach (var lamp in _lamps)
        {
            Vector3 to = (Vector3)lamp.PositionRange - hit;
            float dist = to.magnitude, x = dist / lamp.PositionRange.w;
            if (x >= 1f) continue;
            to /= dist;
            float wrapT = Mathf.Clamp01((dist - 0.5f) / 0.75f), wrap = 0.28f * (1f - wrapT * wrapT * (3f - 2f * wrapT));
            float cosine = Mathf.Clamp01((Vector3.Dot(n, to) + wrap) / (1f + wrap));
            if (cosine <= 0f || dist > 1.05f && Trace(off, to, dist - 0.875f, out _, out _, out _)) continue;
            sum += albedo * lamp.ColorIntensity.x * cosine / (1f + 25f * x * x) * Mathf.Clamp01((1f - x) * 5f) * _state.TorchBounce;
        }
        if (bounces > 0) sum += albedo * _state.MultiBounce * Arriving(hit + n * 0.001f, Around(n), bounces - 1);
        return sum;
    }

    /// <summary>Average light on a surface, in the units of the GI Only view. Negative: the point is buried in voxels.</summary>
    public float Irradiance(Vector3 surface, Vector3 normal, int paths)
    {
        // A mesh lies somewhere inside its voxel. Step out along the normal.
        Vector3 start = surface;
        for (int i = 0; i < 40 && Solid(start + normal * 0.01f); ++i) start += normal * 0.025f;
        if (Solid(start + normal * 0.01f)) return -1f;
        double sum = 0;
        for (int i = 0; i < paths; ++i) sum += Arriving(start + normal * 0.01f, Around(normal), 5);
        return (float)(sum / paths);
    }
}

public static class GiTests
{
    private static int _checks;

    private static void Log(string text) => Debug.Log("GITEST " + text);

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
        _checks++;
    }

    private static readonly Color Gray = new Color(0.5f, 0.5f, 0.5f);

    /// <summary>Ground, a house with a lamp behind a thin inner wall, a doorway and a window.</summary>
    internal static void House(TestBoard b)
    {
        b.Box(new Vector3(-24, -0.5f, -24), new Vector3(24, 0, 24), new Color(0.3f, 0.3f, 0.3f));
        b.Box(new Vector3(-6.25f, 0, -5.25f), new Vector3(-6, 4, 5.25f), Gray);
        b.Box(new Vector3(6, 0, -5.25f), new Vector3(6.25f, 4, 5.25f), Gray);
        b.Box(new Vector3(-6, 0, 5), new Vector3(6, 4, 5.25f), Gray);
        b.Box(new Vector3(-6, 0, -5.25f), new Vector3(2, 4, -5), Gray);
        b.Box(new Vector3(4, 0, -5.25f), new Vector3(6, 4, -5), Gray);
        b.Box(new Vector3(2, 0, -5.25f), new Vector3(4, 1, -5), Gray);
        b.Box(new Vector3(2, 3, -5.25f), new Vector3(4, 4, -5), Gray);
        b.Box(new Vector3(-6.25f, 4, -5.25f), new Vector3(6.25f, 4.25f, 5.25f), Gray);
        // Inner wall, 15 cm thick, with a doorway at the far end.
        b.Box(new Vector3(0, 0, -5), new Vector3(0.15f, 4, 3), Gray);
        b.Box(new Vector3(0, 2.5f, 3), new Vector3(0.15f, 4, 5), Gray);
        // Furniture.
        b.Box(new Vector3(-4, 0, -2), new Vector3(-2.5f, 0.9f, 1), new Color(0.35f, 0.35f, 0.35f));
        b.Box(new Vector3(3, 0, 1), new Vector3(4, 1.5f, 2), new Color(0.35f, 0.35f, 0.35f));
    }

    private struct Sample { public int Pixel; public float Truth; }

    private static List<Sample> Truth(Rig rig, int step, int paths)
    {
        var reference = new Reference(rig);
        var samples = new List<Sample>();
        int w = rig.Camera.targetTexture.width, h = rig.Camera.targetTexture.height;
        for (int y = step / 2; y < h; y += step)
        for (int x = step / 2; x < w; x += step)
        {
            Ray ray = rig.Camera.ScreenPointToRay(new Vector3(x + 0.5f, y + 0.5f));
            if (!Physics.Raycast(ray, out var hit, 100f)) continue;
            float value = reference.Irradiance(hit.point, hit.normal, paths);
            if (value >= 0f) samples.Add(new Sample { Pixel = x + y * w, Truth = value });
        }
        return samples;
    }

    private static string Compare(List<Sample> truth, Color[] view, out float bias, out float error, out float black)
    {
        float scale = truth.Average(s => s.Truth);
        float sum = 0f, sq = 0f;
        int dark = 0;
        foreach (var s in truth)
        {
            float d = view[s.Pixel].g - s.Truth;
            sum += d;
            sq += Mathf.Abs(d);
            if (view[s.Pixel].g < 0.1f * s.Truth && s.Truth > 0.05f * scale) dark++;
        }
        bias = sum / truth.Count / scale;
        error = sq / truth.Count / scale;
        black = dark / (float)truth.Count;
        return $"n={truth.Count} mean={scale:F4} bias={bias:P1} error={error:P1} black={black:P1}";
    }

    /// <summary>
    /// How much a still picture moves. For every pixel: the average change between looks 0.1 s
    /// apart, relative to its brightness.
    /// </summary>
    private static string Stability(Rig rig, float seconds, out float typical, out float worst)
    {
        rig.State.DebugView = DebugViewMode.GiOnly;
        int every = Mathf.Max(1, Mathf.RoundToInt(rig.Fps * 0.1f)), looks = Mathf.RoundToInt(seconds * 10f);
        float[] sum = null, step = null, last = null;
        for (int i = 0; i <= looks; ++i)
        {
            rig.Frames(every);
            var now = Rig.Read(rig.Camera.targetTexture).Select(c => Mathf.Max(c.r, Mathf.Max(c.g, c.b))).ToArray();
            if (sum == null) { sum = new float[now.Length]; step = new float[now.Length]; }
            else
                for (int p = 0; p < now.Length; ++p) step[p] += Mathf.Abs(now[p] - last[p]);
            for (int p = 0; p < now.Length; ++p) sum[p] += now[p];
            last = now;
        }
        rig.State.DebugView = DebugViewMode.Final;
        float mean = sum.Average() / (looks + 1);
        var relative = new List<float>();
        for (int p = 0; p < sum.Length; ++p)
        {
            float m = sum[p] / (looks + 1);
            if (m > 0.02f * mean) relative.Add(step[p] / looks / m);
        }
        relative.Sort();
        typical = relative[relative.Count / 2];
        worst = relative[(int)(relative.Count * 0.99f)];
        return $"step typical={typical:P2} worst 1%={worst:P2}";
    }

    private static Rig DarkRoom(float spacing)
    {
        var rig = new Rig();
        House(rig.Board);
        rig.State.ProbeSpacing = spacing;
        rig.State.GiRadius = 24;
        rig.State.ScreenColors = false;
        rig.Sky(new Color(0.02f, 0.02f, 0.02f), new Color(0.015f, 0.015f, 0.015f), new Color(0.005f, 0.005f, 0.005f));
        rig.Lamp(new Vector3(-3, 2.6f, -1), 9f, new Color(4, 4, 4));
        rig.Look(new Vector3(4.8f, 3f, -4.2f), new Vector3(0.5f, 1.2f, 2f));
        return rig;
    }

    private static void LookAtLamp(Rig rig) => rig.Look(new Vector3(-5.2f, 3.2f, -4.2f), new Vector3(-1.5f, 1f, 2f));

    private static void Start()
    {
        PlayerSettings.colorSpace = ColorSpace.Linear;
        Physics.autoSyncTransforms = true;
    }

    private static bool _running;

    /// <summary>Builds the shader bundle and runs everything. build.ps1 calls this.</summary>
    public static void All() => Guard(() => { BuildVoxelGiShader.Build(); Logic(); Sources(); Changes(); Quality(); Views(); Furniture(); UiTests.Run(); });

    private static void Guard(Action tests)
    {
        if (_running) { tests(); return; }
        _running = true;
        try { Start(); tests(); Log($"PASSED {_checks} checks"); }
        catch (Exception ex) { Log("FAILED " + ex.Message + "\n" + ex.StackTrace); EditorApplication.Exit(1); }
    }

    private static float At(Rig rig, Color[] pixels, Vector3 world, int channel = 1)
    {
        Vector3 p = rig.Camera.WorldToScreenPoint(world);
        int w = rig.Camera.targetTexture.width, h = rig.Camera.targetTexture.height;
        Check(p.z > 0 && p.x > 3 && p.y > 3 && p.x < w - 3 && p.y < h - 3, $"The test point {world} is off screen");
        float sum = 0f;
        for (int y = -2; y <= 2; ++y)
            for (int x = -2; x <= 2; ++x) sum += pixels[(int)p.x + x + ((int)p.y + y) * w][channel];
        return sum / 25f;
    }

    private static float Gi(Rig rig, Vector3 world, int channel = 1) => At(rig, rig.View(DebugViewMode.GiOnly), world, channel);

    // -------------------------------------------------------------------------------------------
    // Is the light right, and does it stay still?
    // -------------------------------------------------------------------------------------------

    public static void Quality() => Guard(() =>
    {
        foreach (float spacing in new[] { 1f, 1.5f, 2f })
            using (var rig = DarkRoom(spacing))
            {
                rig.Frames(420);
                var view = rig.View(DebugViewMode.GiOnly);
                string text = Compare(Truth(rig, 24, 1000), view, out float bias, out float error, out float black);
                Log($"room next door, {spacing} m: {text} | {Stability(rig, 2f, out float typical, out float worst)}");
                rig.Save($"dark_{spacing}", view, 4f);
                Check(Mathf.Abs(bias) < 0.3f && black < 0.01f, "Light from the next room is wrong");
                Check(typical < 0.015f && worst < 0.05f, "The dark room flickers");

                LookAtLamp(rig);
                rig.Frames(240);
                view = rig.View(DebugViewMode.GiOnly);
                text = Compare(Truth(rig, 24, 400), view, out bias, out error, out black);
                Log($"room with a lamp, {spacing} m: {text} | {Stability(rig, 2f, out typical, out worst)}");
                rig.Save($"lamp_{spacing}", view);
                Check(Mathf.Abs(bias) < 0.12f && error < 0.14f && black < 0.005f, "The lit room is wrong");
                Check(typical < 0.004f && worst < 0.015f, "The lit room flickers");
            }

        using (var rig = DarkRoom(1f))
        {
            // The camera pivot is far behind what the camera looks at, and the frame rate is low.
            rig.Fps = 37f;
            LookAtLamp(rig);
            rig.Focus += new Vector3(11f, 0f, 9f);
            rig.LampScale = () => 1f + 0.2f * Mathf.Sin((float)rig.Now * 5.1f) * Mathf.Cos((float)rig.Now * 2.3f);
            rig.Frames(200);
            string still = Stability(rig, 3f, out float typical, out float worst);
            Log($"flickering torch, pivot 14 m away, 37 fps: {still}, visible {rig.Gi.Scheduler.VisibleCount} of {rig.Gi.ProbeCount}");
            Check(typical < 0.02f && worst < 0.05f, "GI flickers away from the camera pivot");
        }

        // An open field under an even sky must look the same with and without GI.
        using (var rig = new Rig())
        {
            rig.Board.Box(new Vector3(-30, -0.5f, -30), new Vector3(30, 0, 30), Gray);
            rig.State.IndoorDarkness = 1f;
            rig.State.ScreenColors = false;
            rig.Sky(new Color(0.3f, 0.3f, 0.3f), new Color(0.3f, 0.3f, 0.3f), new Color(0.3f, 0.3f, 0.3f));
            rig.Look(new Vector3(0, 6, -6), Vector3.zero);
            rig.Frames(90);
            float before = At(rig, rig.View(DebugViewMode.Before), Vector3.zero), after = At(rig, rig.View(DebugViewMode.Final), Vector3.zero);
            Log($"open field: game {before:F4}, GI {after:F4}");
            Check(Mathf.Abs(after / before - 1f) < 0.12f, "GI changes the brightness of an open field");
        }
    });

    // -------------------------------------------------------------------------------------------
    // Does it follow the board?
    // -------------------------------------------------------------------------------------------

    public static void Changes() => Guard(() =>
    {
        // A closed 15 cm wall keeps light out. Opening it lets light in without a flash elsewhere.
        using (var rig = DarkRoom(1f))
        {
            var door = rig.Board.Box(new Vector3(0, 0, 3), new Vector3(0.15f, 2.5f, 5), Gray);
            rig.Sky(Color.black, Color.black, Color.black);
            var window = rig.Board.Box(new Vector3(2, 1, -5.25f), new Vector3(4, 3, -5), Gray);
            rig.Frames(300);
            var dark = rig.View(DebugViewMode.GiOnly);
            float leak = dark.Max(c => c.g);
            Vector3 lit = new Vector3(-3.2f, 0.92f, -0.5f), next = new Vector3(1.5f, 0f, 3.8f);
            LookAtLamp(rig);
            rig.Frames(120);
            float lampSide = Gi(rig, lit);
            Log($"closed room: brightest leak {leak:F5} against {lampSide:F3} next door");
            Check(leak < 0.01f * lampSide, "Light leaks through a closed wall");

            float low = 1e9f, high = 0f;
            rig.Board.Remove(door);
            rig.GeometryChanged = true;
            for (int i = 0; i < 40; ++i)
            {
                float now = Gi(rig, lit);
                low = Mathf.Min(low, now);
                high = Mathf.Max(high, now);
            }
            Log($"door opens: lit room stays within {low / lampSide:F3}..{high / lampSide:F3}");
            Check(low > 0.9f * lampSide && high < 1.1f * lampSide, "Opening a door flashes the lit room");
            rig.Look(new Vector3(4.8f, 3f, -4.2f), new Vector3(0.5f, 1.2f, 2f));
            rig.Frames(60);
            float early = Gi(rig, next);
            rig.Frames(400);
            float settled = Gi(rig, next);
            Log($"door opens: next room {early:F4} after 1.7 s, {settled:F4} settled");
            Check(settled > 0.004f && early > 0.5f * settled, "Light is late after a door opens");

            // The board is busy: keep the last picture.
            rig.Board.Available = false;
            rig.GeometryChanged = true;
            rig.Frames(3);
            float kept = Gi(rig, next);
            Check(Mathf.Abs(kept / settled - 1f) < 0.1f, "GI disappears while the board is not readable");
            rig.Board.Available = true;

            // Lamp off: light goes away. Lamp on: it comes back.
            LookAtLamp(rig);
            rig.Frames(60);
            rig.LampScale = () => 0f;
            rig.Frames(60);
            float off = Gi(rig, lit);
            rig.LampScale = () => 1f;
            rig.Frames(60);
            float on = Gi(rig, lit);
            Log($"lamp: {off / lampSide:P1} left 1 s after switching off, {on / lampSide:P1} back 1 s after switching on");
            Check(off < 0.1f * lampSide && on > 0.8f * lampSide, "GI follows a switched lamp too slowly");
        }

        // Walking across the board and back.
        using (var rig = DarkRoom(1f))
        {
            LookAtLamp(rig);
            rig.Frames(240);
            Vector3 lit = new Vector3(-3.2f, 0.92f, -0.5f), eye = rig.Camera.transform.position, focus = rig.Focus;
            float before = Gi(rig, lit), least = 1e9f, most = 0f;
            for (int i = 0; i < 60; ++i)
            {
                rig.Focus = focus + Vector3.right * (i * 0.25f);    // the pivot moves, the view does not
                float now = Gi(rig, lit);
                least = Mathf.Min(least, now);
                most = Mathf.Max(most, now);
            }
            Log($"pivot moves 15 m: light stays within {least / before:F3}..{most / before:F3}");
            Check(least > 0.93f * before && most < 1.07f * before, "Moving the camera pivot changes the light");
        }
    });

    // -------------------------------------------------------------------------------------------
    // Lamps, colors, glow
    // -------------------------------------------------------------------------------------------

    public static void Sources() => Guard(() =>
    {
        // The falloff in the shader against the light Unity draws, straight below the lamp.
        foreach (float height in new[] { 1f, 2f, 3.5f, 5f, 7f })
        using (var rig = new Rig(160, 90))
        {
            rig.Board.Box(new Vector3(-30, -0.5f, -30), new Vector3(30, 0, 30), Gray);
            rig.Lamp(new Vector3(0, height, 0), 8f, new Color(2, 2, 2));
            rig.Look(new Vector3(0, 9, -3), Vector3.zero);
            rig.Frames(1);
            float r = height / 8f, expected = 0.5f * 2f / (1f + 25f * r * r) * Mathf.Clamp01((1f - r) * 5f);
            float real = At(rig, rig.View(DebugViewMode.Before), Vector3.zero);
            Log($"falloff at {height} m of 8: Unity {real:F4}, formula {expected:F4}");
            Check(Mathf.Abs(real - expected) < 0.06f * expected + 0.002f, "Lamp falloff does not match the light on screen");
            var lamp = Object.FindObjectOfType<Light>();
            Color c = GiMath.LightColor(lamp.color, lamp.intensity, true, GraphicsSettings.lightsUseLinearIntensity);
            Check(Mathf.Abs(c.g - 2f) < 0.05f, $"Light color {c.g} instead of 2");
        }

        // A surface that was never on screen still bounces the color of its texture.
        using (var rig = new Rig())
        {
            var red = new Texture2D(8, 8, TextureFormat.RGBA32, true, false);
            red.SetPixels32(Enumerable.Repeat(new Color32(200, 40, 40, 255), 64).ToArray());
            red.Apply();
            rig.Board.Box(new Vector3(-8, -0.5f, -8), new Vector3(8, 0, 8), Gray);
            rig.Board.Box(new Vector3(-3, 0, -4), new Vector3(-2.75f, 4, 4), Color.white, red);
            rig.State.ScreenColors = false;
            rig.Lamp(new Vector3(-1.5f, 1.5f, 0), 6f, new Color(3, 3, 3));
            rig.Look(new Vector3(-2, 6, 0.1f), new Vector3(-1.5f, 0, 0));
            rig.Camera.fieldOfView = 25f;
            rig.Frames(120);
            float r = Gi(rig, new Vector3(-2f, 0, 0), 0), g = Gi(rig, new Vector3(-2f, 0, 0));
            Log($"red wall off screen: bounce r={r:F3} g={g:F3}");
            Check(r > 1.5f * g, "The color of an unseen texture is missing");
            Object.DestroyImmediate(red);
        }

        // Glow: a small bright panel must light the floor by its real size, and stay when unseen.
        using (var rig = new Rig())
        {
            rig.Board.Box(new Vector3(-10, -0.5f, -10), new Vector3(10, 0, 10), Gray);
            rig.Board.Box(new Vector3(-0.1f, 1, 2), new Vector3(0.1f, 1.2f, 2.2f), Color.black, null, new Color(6, 6, 6));
            rig.Look(new Vector3(0, 2.2f, -2.5f), new Vector3(0, 0.8f, 2));
            rig.Camera.fieldOfView = 40f;
            rig.Frames(400);
            var cells = new uint[VoxelVolume.Count];
            rig.Gi.Volume.Emission.GetData(cells);
            float strongest = cells.Max(v => { float c = (v >> 8 & 255) / 255f; return c * c * 8f * (v >> 24) / 255f; });
            Log($"glow of a 20 cm panel in a 50 cm voxel: {strongest:F2} (surface 6, covers 16%)");
            Check(strongest > 0.7f && strongest < 2f, "Wrong glow");
            Vector3 floor = new Vector3(0, 0, 1.2f);
            float seen = Gi(rig, floor);
            rig.Look(new Vector3(0, 5, 0.2f), new Vector3(0, 0, 0.6f));
            rig.Camera.fieldOfView = 30f;
            rig.Frames(180);
            float unseen = Gi(rig, floor);
            Log($"floor near the glow: {seen:F4} in view, {unseen:F4} with the panel off screen");
            Check(seen > 0.001f && Mathf.Abs(unseen / seen - 1f) < 0.25f, "Glow depends on what the camera sees");
            rig.GeometryChanged = true;
            rig.Board.Box(new Vector3(6, 0, 6), new Vector3(7, 1, 7), Gray);
            rig.Frames(60);
            float edited = Gi(rig, floor);
            Check(Mathf.Abs(edited / unseen - 1f) < 0.1f, "An edit far away erased a glow");
        }
    });

    // -------------------------------------------------------------------------------------------
    // Bookkeeping without a scene
    // -------------------------------------------------------------------------------------------

    // -------------------------------------------------------------------------------------------
    // Does the light stay the same when only the camera turns?
    // -------------------------------------------------------------------------------------------

    /// <summary>A closed room with a glossy floor under a bright sky. The roof is cut away on screen.</summary>
    private static Rig CutAwayRoom()
    {
        var rig = new Rig();
        rig.Board.Box(new Vector3(-30, -0.5f, -30), new Vector3(30, 0, 30), new Color(0.2f, 0.2f, 0.2f));
        rig.Board.Box(new Vector3(-6, 0, -12), new Vector3(6, 0.5f, 12), new Color(0.1f, 0.1f, 0.1f), gloss: 0.45f);
        rig.Board.Box(new Vector3(-6.5f, 0, -12.5f), new Vector3(-6, 3.5f, 12.5f), Gray);
        rig.Board.Box(new Vector3(6, 0, -12.5f), new Vector3(6.5f, 3.5f, 12.5f), Gray);
        rig.Board.Box(new Vector3(-6, 0, 12), new Vector3(6, 3.5f, 12.5f), Gray);
        rig.Board.Box(new Vector3(-6, 0, -12.5f), new Vector3(6, 3.5f, -12), Gray);
        rig.Board.Box(new Vector3(-6.5f, 3.5f, -12.5f), new Vector3(6.5f, 4, 12.5f), Gray, cutAway: true);
        rig.Board.Box(new Vector3(-6, 0.5f, 3), new Vector3(-5, 2.7f, 8), Gray);   // a cupboard, 80 cm below the ceiling
        rig.Sky(new Color(0.4f, 0.4f, 0.4f), new Color(0.11f, 0.11f, 0.11f), new Color(0.024f, 0.024f, 0.024f));
        rig.Lamp(new Vector3(5.5f, 2, 2), 6f, new Color(1.5f, 1.5f, 1.5f));
        rig.Reflections();
        return rig;
    }

    private static Vector3 Orbit(Vector3 pivot, float distance, float pitch) =>
        pivot + Quaternion.Euler(pitch, 0f, 0f) * Vector3.back * distance;

    /// <summary>A dark long table with chairs, thin things that fill whole voxels. A lamp shines from one side.</summary>
    private static Rig Tavern()
    {
        var rig = new Rig();
        var b = rig.Board;
        for (int i = 1; i <= 4; ++i) b.Box(new Vector3(-8, -0.5f * i, -8), new Vector3(8, 0.5f - 0.5f * i, 8), Gray);   // thick ground
        b.Box(new Vector3(-8.5f, 0, -8), new Vector3(-8, 4, 8), Gray);
        b.Box(new Vector3(8, 0, -8), new Vector3(8.5f, 4, 8), Gray);
        b.Box(new Vector3(-8, 0, 8), new Vector3(8, 4, 8.5f), Gray);
        b.Box(new Vector3(-8, 0, -8.5f), new Vector3(8, 4, -8), Gray);
        b.Box(new Vector3(-8.5f, 4, -8.5f), new Vector3(8.5f, 4.5f, 8.5f), Gray, cutAway: true);
        b.Box(new Vector3(-3, 0.9f, -5), new Vector3(-0.6f, 1.05f, 5), Gray);
        b.Box(new Vector3(-2.9f, 0, -5), new Vector3(-2.7f, 0.9f, 5), Gray);
        for (int i = 0; i < 4; ++i)
        {
            float x = -0.35f, z = -3.6f + i * 1.9f;
            foreach (var leg in new[] { new Vector2(0, 0), new Vector2(0.5f, 0), new Vector2(0, 0.5f), new Vector2(0.5f, 0.5f) })
                b.Box(new Vector3(x + leg.x, 0, z + leg.y), new Vector3(x + leg.x + 0.08f, 0.5f, z + leg.y + 0.08f), Gray);
            b.Box(new Vector3(x, 0.5f, z), new Vector3(x + 0.58f, 0.58f, z + 0.58f), Gray);
            b.Box(new Vector3(x + 0.5f, 0.58f, z), new Vector3(x + 0.58f, 1.2f, z + 0.58f), Gray);
        }
        rig.Lamp(new Vector3(6, 2.4f, 0), 9f, new Color(4, 4, 4));
        rig.State.ScreenColors = false;
        return rig;
    }

    private static bool OnFloor(Rig rig, int x, int y) =>
        Physics.Raycast(rig.Camera.ScreenPointToRay(new Vector3(x + 0.5f, y + 0.5f)), out var hit, 100f) && Mathf.Abs(hit.point.y) < 0.01f;

    /// <summary>
    /// Light on the floor around a chair, from close up while the camera orbits it. The edge of a soft shadow
    /// is smooth at 2 mm per pixel. A jump from one voxel to the next stays a jump.
    /// </summary>
    private static string AroundChair(Rig rig, out float edge, out float turn)
    {
        int w = rig.Camera.targetTexture.width, h = rig.Camera.targetTexture.height;
        var middle = new Vector3(-0.06f, 0f, 0.49f);
        var points = new List<Vector3>();
        for (float x = -0.45f; x <= 0.46f; x += 0.05f)
            for (float z = -0.45f; z <= 0.46f; z += 0.05f) points.Add(middle + new Vector3(x, 0, z));
        var last = new float[points.Count];
        float sum = 0f, count = 0f;
        var steps = new List<float>();
        var turns = new List<float>();
        rig.Camera.fieldOfView = 12f;
        rig.State.DebugView = DebugViewMode.GiOnly;
        for (int yaw = 0; yaw < 360; yaw += 4)
        {
            rig.Look(middle + Quaternion.Euler(50f, yaw, 0f) * Vector3.back * 6f, middle);
            rig.Frames(2);
            var view = Rig.Read(rig.Camera.targetTexture);
            for (int i = 0; i < points.Count; ++i)
            {
                Vector3 eye = rig.Camera.transform.position, p = rig.Camera.WorldToScreenPoint(points[i]);
                bool visible = p.x > 2 && p.y > 2 && p.x < w - 3 && p.y < h - 3 &&
                    Physics.Raycast(eye, points[i] - eye, out var hit, 100f) && Vector3.Distance(hit.point, points[i]) < 0.02f;
                float light = visible ? view[(int)p.x + (int)p.y * w].g : 0f;
                if (visible && last[i] > 0f) turns.Add(Mathf.Abs(light - last[i]));
                last[i] = light;
                sum += light;
                count += visible ? 1f : 0f;
            }
            if (yaw % 40 != 0) continue;
            for (int y = 4; y < h - 4; y += 3)
                for (int x = 4; x < w - 4; ++x)
                {
                    float step = Mathf.Abs(view[y * w + x + 1].g - view[y * w + x].g);
                    // Rays are slow, so only suspicious pixels are checked for being floor, with their neighbours.
                    if (step > 0.02f * sum / count && OnFloor(rig, x, y) && OnFloor(rig, x + 1, y) && OnFloor(rig, x - 2, y) && OnFloor(rig, x + 3, y)) steps.Add(step);
                    else steps.Add(0f);
                }
        }
        rig.State.DebugView = DebugViewMode.Final;
        rig.Camera.fieldOfView = 60f;
        float mean = sum / count;
        steps.Sort();
        turns.Sort();
        edge = steps[(int)(steps.Count * 0.9998f)] / mean;
        turn = turns[(int)(turns.Count * 0.995f)] / mean;
        return $"floor around a chair: jumps between pixels {edge:P1}, change when the camera turns by 4 degrees {turn:P1}";
    }

    public static void Furniture() => Guard(() =>
    {
        using (var rig = Tavern())
            foreach (float spacing in new[] { 1f, 2f })
            {
                rig.State.ProbeSpacing = spacing;
                rig.Look(new Vector3(3, 6, -4), new Vector3(0, 0, -0.5f));
                rig.Frames(250);
                var view = rig.View(DebugViewMode.GiOnly);
                Log($"room with furniture, {spacing} m: " + Compare(Truth(rig, 14, 250), view, out float bias, out float error, out float black));
                Check(error < 0.18f && black < 0.015f, "Light in a room with furniture is wrong");
                Log($"room with furniture, {spacing} m, " + AroundChair(rig, out float edge, out float turn));
                Check(edge < 0.15f, "The floor shows the edges of voxels");
                Check(turn < 0.2f, "Light around furniture jumps when the camera turns");
            }
    });

    private static readonly float[] Pitches = { 18f, 25f, 32f, 40f, 50f, 65f, 85f };

    private static string Tilt(Rig rig, Vector3 point, float distance, DebugViewMode view, out float darkest, out float brightest)
    {
        var seen = new List<float>();
        foreach (float pitch in Pitches)
        {
            rig.Look(Orbit(point, distance, pitch), point);
            rig.Frames(100);
            rig.State.DebugView = view;
            rig.Frames(5);
            seen.Add(At(rig, Rig.Read(rig.Camera.targetTexture), point));
            rig.State.DebugView = DebugViewMode.Final;
        }
        darkest = seen.Min();
        brightest = seen.Max();
        return $"{view}, camera pitch {Pitches[0]} to {Pitches[Pitches.Length - 1]}: {string.Join(" ", seen.Select(v => v.ToString("F4")))}";
    }

    public static void Views() => Guard(() =>
    {
        using (var rig = CutAwayRoom())
        {
            var floor = new Vector3(0, 0.5f, 8.5f);
            Log("room floor, " + Tilt(rig, floor, 10f, DebugViewMode.Before, out float gameLow, out float gameHigh));
            Log("room floor, " + Tilt(rig, floor, 10f, DebugViewMode.GiOnly, out float low, out float high));
            Check(low > 0f && high < low * 1.12f, "GI on a floor depends on the camera pitch");
            Log("room floor, " + Tilt(rig, floor, 10f, DebugViewMode.Final, out low, out high));
            Check(high / low < gameHigh / gameLow * 1.1f, "The mod makes a floor change with the camera pitch");
            Check(low > gameLow * 0.2f, "A room without lamps is pitch black");
            rig.State.IndoorDarkness = 0f;
            Tilt(rig, floor, 10f, DebugViewMode.Final, out low, out high);
            Check(low > gameLow * 0.97f && high < gameHigh * 1.15f, "Zero indoor darkness must keep the light of the game");
            rig.State.IndoorDarkness = 1f;
            // No probe in the room sees the gap above the cupboard. The bright ones above the roof must not fill it.
            foreach (float spacing in new[] { 1f, 1.5f, 2f })
            {
                rig.State.ProbeSpacing = spacing;
                var gap = new Vector3(-5.5f, 2.7f, 5.5f);
                rig.Look(new Vector3(-2, 7, 5.5f), gap);
                rig.Frames(200);
                float light = Gi(rig, gap), right = new Reference(rig).Irradiance(gap, Vector3.up, 3000);
                Log($"gap above a cupboard, spacing {spacing}: {light:F4}, should be {right:F4}, sky 0.4");
                Check(light < right + 0.02f, "The sky shines through the roof");
            }
        }

        // The free camera of photo mode has no pivot, and an upper floor is cut away above the room.
        using (var rig = CutAwayRoom())
        {
            rig.Board.Box(new Vector3(-6.5f, 9, -12.5f), new Vector3(6.5f, 9.5f, 12.5f), Gray, cutAway: true);
            var floor = new Vector3(0, 0.5f, 6);
            rig.Look(Orbit(floor, 24f, 55f), floor);
            rig.Frames(200);
            float pivot = Gi(rig, floor);
            foreach (var (name, distance, pitch, fov) in new[] { ("close", 8f, 40f, 40f), ("high", 24f, 55f, 32f), ("very high", 45f, 80f, 20f), ("map", 300f, 89.9f, 4f) })
            {
                rig.Camera.fieldOfView = fov;
                rig.Camera.farClipPlane = 500f;
                rig.Look(Orbit(floor, distance, pitch), floor);
                rig.Free = true;
                rig.Frames(200);
                float light = Gi(rig, floor);
                Log($"free camera, {name}: sees {rig.Gi.SeenDistance:F1} of {distance} m, floor {light:F4}, with a pivot {pivot:F4}");
                Check(Mathf.Abs(light / pivot - 1f) < 0.1f, "A free camera changes the light");
            }
        }
        using (var rig = new Rig())
        {
            rig.Board.Box(new Vector3(-60, -0.5f, -60), new Vector3(60, 0, 60), Gray);
            rig.Board.Box(new Vector3(4, 0, 4), new Vector3(8, 5, 8), Gray);
            rig.Sky(new Color(0.4f, 0.4f, 0.4f), new Color(0.11f, 0.11f, 0.11f), new Color(0.024f, 0.024f, 0.024f));
            foreach (float spacing in new[] { 1f, 2f })
            {
                rig.State.ProbeSpacing = spacing;
                Log($"ground from 45 m, spacing {spacing}, " + Tilt(rig, Vector3.zero, 45f, DebugViewMode.GiOnly, out float low, out float high));
                Check(low > 0.2f && high < low * 1.05f, "The ground loses light when the camera tilts");
            }
        }
    });

    public static void Logic() => Guard(() =>
    {
        var scheduler = new ProbeScheduler();
        const int count = 64 * 22 * 64;
        scheduler.Configure(count);
        using (var masks = new Unity.Collections.NativeArray<uint>(ProbeScheduler.MaskWords * 3, Unity.Collections.Allocator.Temp))
        {
            var m = masks;
            var random = new System.Random(3);
            var visible = new HashSet<int>();
            var useful = new HashSet<int>();
            while (useful.Count < 15000) useful.Add(random.Next(count));
            foreach (int p in useful.Take(3000)) visible.Add(p);
            foreach (int p in visible) m[p >> 5] |= 1u << (p & 31);
            foreach (int p in useful)
            {
                m[ProbeScheduler.MaskWords + (p >> 5)] |= 1u << (p & 31);
                m[ProbeScheduler.MaskWords * 2 + (p >> 5)] |= 1u << (p & 31);
            }
            scheduler.SetVisible(m);
            scheduler.SetGeometry(m, 10.0);
            Check(scheduler.VisibleCount == visible.Count && scheduler.UsefulCount == useful.Count, "Mask counts");

            var batch = new ActiveProbe[ProbeScheduler.MaxBatch];
            var last = new Dictionary<int, double>();
            double now = 10.0, longest = 0.0;
            int total = 0, quiet = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < 1800; ++f, now += 1.0 / 60.0)
            {
                int n = scheduler.Fill(batch, 384, now, 2.8f);
                var once = new HashSet<uint>();
                for (int i = 0; i < n; ++i)
                {
                    int p = (int)batch[i].Index;
                    Check(once.Add(batch[i].Index), "A probe is traced twice in a frame");
                    Check(useful.Contains(p), "A probe in empty air is traced");
                    Check(last.ContainsKey(p) || batch[i].History == 0f, "A new probe keeps old light");
                    Check(batch[i].History <= 0.985f, "Frozen probe");
                    if (visible.Contains(p) && last.TryGetValue(p, out double t) && f > 120) longest = Math.Max(longest, now - t);
                    last[p] = now;
                }
                total += n;
                if (f >= 1200) quiet += n;
            }
            Log($"scheduler: visible probes wait at most {longest:F2} s, {total / 1800} traces per frame, {quiet / 600} when settled, {clock.Elapsed.TotalMilliseconds / 1800:F3} ms with checks");
            Check(last.Count == useful.Count, "Some probes near geometry never got light");
            Check(longest < 0.3, "Visible probes wait too long");
        }

        using (var lights = new LightScene())
        {
            GiPointLight Lamp(float x, float power, float range = 3f) => new GiPointLight
                { PositionRange = new Vector4(x, 2, 40, range), ColorIntensity = new Vector4(power, power, power, 1), DirectionCone = new Vector4(0, -1, 0, -2) };
            bool Put(params GiPointLight[] all)
            {
                lights.Begin();
                foreach (var l in all) lights.Add(l, GiLightKind.Native);
                return lights.End(Vector3.zero, VoxelVolume.Size);
            }
            Check(Put(Lamp(10, 1), Lamp(20, 1)) && lights.Changes.Count == 0, "First lamps");
            Check(!Put(Lamp(10.05f, 1.3f), Lamp(20, 0.8f)) && lights.Changes.Count == 0, "A flickering flame rebuilds the light grid");
            Check(Put(Lamp(10, 1), Lamp(20, 1), Lamp(30, 1)) && lights.Changes.Count == 1, "New lamp");
            Check(Put(Lamp(10, 1), Lamp(30, 1)) && lights.Changes.Count == 1 && Mathf.Abs(lights.Changes[0].center.x - 20f) < 0.1f, "Removed lamp");
            Put(Lamp(10, 1), Lamp(30, 5));
            Check(lights.Changes.Count == 1, "Lamp turned up");
            Put(Enumerable.Range(0, 90).Select(i => Lamp(10 + i * 0.001f, 1 + i)).ToArray());
            Check(lights.Dropped == 90 - LightScene.MaxPerCluster, $"{lights.Dropped} lamps over the limit are reported");

            // A city: 400 lamps on 45 x 45 m. No place may lose the light of its lamps.
            var random = new System.Random(3);
            float R(float a, float b) => a + (float)random.NextDouble() * (b - a);
            var city = new GiPointLight[400];
            for (int i = 0; i < city.Length; ++i)
            {
                float power = R(0.5f, 3f);
                city[i] = new GiPointLight
                {
                    PositionRange = new Vector4(R(20, 65), R(1, 6), R(20, 65), R(4, 9)),
                    ColorIntensity = new Vector4(power, power, power, i % 5 == 0 ? -1f : 1f),
                    DirectionCone = new Vector4(0, -1, 0, -2)
                };
            }
            Put(city);
            var counts = new uint[32 * 4 * 32];
            var indices = new uint[counts.Length * LightScene.MaxPerCluster];
            lights.ClusterCounts.GetData(counts);
            lights.ClusterIndices.GetData(indices);
            float worst = 1f;
            for (int i = 0; i < 3000; ++i)
            {
                var place = new Vector3(R(12, 73), R(0, 7), R(12, 73));
                float Light(GiPointLight l) => l.ColorIntensity.x * GiMath.Falloff(Vector3.Distance(place, l.PositionRange), l.PositionRange.w, l.ColorIntensity.w < 0f);
                int cell = (int)(place.x / 3f) + 32 * ((int)(place.z / 3f) + 32 * (int)(place.y / 8f));
                float all = city.Sum(Light), kept = 0f;
                for (int k = 0; k < counts[cell]; ++k) kept += Light(city[indices[cell * LightScene.MaxPerCluster + k]]);
                if (all > 0.02f) worst = Mathf.Min(worst, kept / all);
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 1; i <= 30; ++i) { city[0].PositionRange.x = 20 + i; Put(city); }
            Log($"city of 400 lamps: every place keeps at least {worst:P1} of its light, {lights.Dropped} over the limit, {clock.Elapsed.TotalMilliseconds / 30:F2} ms when a lamp moves");
            Check(worst > 0.95f, "Lamps are lost on a board with many of them");
        }

        foreach (Vector4 q in ProbeScheduler.BuildRotations()) Check(Mathf.Abs(q.magnitude - 1f) < 1e-4f, "Rotation");
        Check(GiMath.History(0, 1, 2.8f) == 0f && GiMath.History(255, 60, 2.8f) == 0.9f && GiMath.History(255, 0.001, 2.8f) == 0.985f, "History limits");
        foreach (float angle in new[] { 30f, 90f, 140f })
        {
            float side = Mathf.Tan(angle * 0.5f * Mathf.Deg2Rad) * 5f;
            Vector4 cone = GiMath.NativeCone(Matrix4x4.TRS(Vector3.one, Quaternion.Euler(20, 30, 40), new Vector3(side, side, 5f)), 5f);
            Check(Mathf.Abs(cone.w - Mathf.Cos(angle * 0.5f * Mathf.Deg2Rad)) < 1e-3f, "Spot angle");
        }
        Check(GiMath.NativeCone(Matrix4x4.TRS(Vector3.one, Quaternion.identity, Vector3.one * 10f), 5f).w == -2f, "Point light");
    });
}

/// <summary>Numbers and pictures for tuning. Not part of the build.</summary>
public static class GiLab
{
    private static void Log(string text) => Debug.Log("GITEST " + text);

    internal static void Village(Rig rig)
    {
        var random = new System.Random(5);
        rig.Board.Box(new Vector3(-40, -0.5f, -40), new Vector3(40, 0, 40), new Color(0.16f, 0.2f, 0.08f));
        rig.Board.Box(new Vector3(-40, 0, -2), new Vector3(40, 0.1f, 2), new Color(0.35f, 0.3f, 0.25f));
        for (int i = 0; i < 14; ++i)
        {
            float x = -30 + i % 7 * 9, z = i < 7 ? 4 : -12, h = 3 + random.Next(3);
            Color wall = new Color(0.5f, 0.45f, 0.35f), wood = new Color(0.25f, 0.13f, 0.06f), roof = new Color(0.4f, 0.08f, 0.05f);
            rig.Board.Box(new Vector3(x, 0, z), new Vector3(x + 6, h, z + 0.25f), wall);
            rig.Board.Box(new Vector3(x, 0, z + 7.75f), new Vector3(x + 6, h, z + 8), wall);
            rig.Board.Box(new Vector3(x, 0, z), new Vector3(x + 0.25f, h, z + 8), wood);
            rig.Board.Box(new Vector3(x + 5.75f, 0, z), new Vector3(x + 6, h, z + 8), wood);
            rig.Board.Box(new Vector3(x - 0.5f, h, z - 0.5f), new Vector3(x + 6.5f, h + 0.5f, z + 8.5f), roof);
            rig.Lamp(new Vector3(x + 3, 1.6f, i < 7 ? 3.4f : -3.4f), 5f, new Color(9, 3.2f, 0.4f));
        }
        for (int i = 0; i < 300; ++i)
        {
            float x = (float)random.NextDouble() * 60 - 30, z = (float)random.NextDouble() * 5 - 2.5f, s = 0.2f + (float)random.NextDouble() * 0.6f;
            rig.Board.Box(new Vector3(x, 0, z), new Vector3(x + s, s, z + s), new Color(0.3f, 0.2f, 0.12f));
        }
        rig.Sky(new Color(0.07f, 0.075f, 0.11f), new Color(0.1f, 0.1f, 0.1f), new Color(0.025f, 0.025f, 0.025f));
    }

    public static void Cost()
    {
        PlayerSettings.colorSpace = ColorSpace.Linear;
        try
        {
            foreach (float fps in new[] { 150f, 30f })
            foreach (float spacing in new[] { 1f, 1.5f, 2f })
                using (var rig = new Rig(2560, 1440))
                {
                    Village(rig);
                    rig.State.ProbeSpacing = spacing;
                    rig.Fps = fps;
                    rig.Look(new Vector3(-6, 14, -16), new Vector3(0, 0, 1));
                    rig.Frames(300);
                    double Time(Action frame, int n)
                    {
                        Rig.Read(rig.Camera.targetTexture);
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        for (int i = 0; i < n; ++i) frame();
                        AsyncGPUReadback.Request(rig.Camera.targetTexture, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
                        return clock.Elapsed.TotalMilliseconds / n;
                    }
                    int before = rig.Traced;
                    double with = Time(() => rig.Frames(1), 200);
                    int traced = (rig.Traced - before) / 200;
                    rig.Gi.Detach();
                    double without = Time(() => rig.Camera.Render(), 200);
                    Log($"2560x1440 at {fps} fps, {spacing} m: GI adds {with - without:F2} ms per frame ({without:F2} -> {with:F2}), {rig.Gi.Scheduler.VisibleCount} probes on screen of {rig.Gi.ProbeCount}, {traced} traced per frame");
                }
            using (var rig = new Rig(1280, 720))
            {
                Village(rig);
                rig.State.ProbeSpacing = 1f;
                rig.Look(new Vector3(-6, 9, -11), new Vector3(0, 0, 1));
                rig.Frames(400);
                rig.Save("village_before", rig.View(DebugViewMode.Before), 3f);
                rig.Save("village_after", rig.View(DebugViewMode.Final), 3f);
                rig.Save("village_gi", rig.View(DebugViewMode.GiOnly), 3f);
                rig.Save("village_voxels", rig.View(DebugViewMode.Voxels), 1.5f);
            }
            Log("LAB DONE");
        }
        catch (Exception ex) { Log("FAILED " + ex); EditorApplication.Exit(1); }
    }
}

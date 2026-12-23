using System;
using System.IO;
using BepInEx;
using UnityEngine;
using UnityEngine.Rendering;

namespace TSVoxelGI
{
    /// <summary>
    /// Answers "does the light flicker?" with a number. Watches GI alone for ten seconds with a still
    /// camera, then saves a map of the places that moved, pictures of every view and a report.
    /// </summary>
    internal sealed class StabilityMeter : IDisposable
    {
        private const int Width = 320, Height = 180;
        private const float Seconds = 10f, Interval = 0.1f;
        private const int PassComposite = 3;
        private static readonly int IdDebugParams = Shader.PropertyToID("_TSVGI_DebugParams");
        private static readonly DebugViewMode[] Views =
            { DebugViewMode.Final, DebugViewMode.Before, DebugViewMode.GiOnly, DebugViewMode.Voxels, DebugViewMode.Confidence, DebugViewMode.GeoNormal };

        private readonly GiRenderer _renderer;
        private readonly GiState _state;
        private readonly Action<string> _info;
        private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        private readonly Action<AsyncGPUReadbackRequest> _onLook;
        private RenderTexture _look, _picture;
        private float[] _sum, _change, _last;
        private int _looks, _traced, _frames;
        private float _started, _nextLook;
        private Vector3 _eye;
        private Quaternion _gaze;
        private bool _moved;
        private int _view = -1;
        private string _folder;

        public StabilityMeter(GiRenderer renderer, GiState state, Action<string> info)
        {
            _renderer = renderer;
            _state = state;
            _info = info;
            _onLook = OnLook;
            renderer.CompositeRecorded += Record;
        }

        public void Start()
        {
            if (_state.Measuring || !_renderer.Volume.Valid) return;
            _look = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _sum = new float[Width * Height];
            _change = new float[Width * Height];
            _last = null;
            _looks = _traced = _frames = 0;
            _started = Time.unscaledTime;
            _nextLook = 0f;
            _moved = false;
            _view = -1;
            _folder = Path.Combine(Paths.ConfigPath, "TSVoxelGI", "Reports", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            _state.Measuring = true;
            Say(_state.Russian ? "Замер 10 секунд. Не двигайте камеру" : "Measuring for 10 seconds. Keep the camera still", Seconds + 1f);
            _renderer.RecordAgain();
        }

        // Appends an extra composite that draws one view into a texture instead of the screen.
        private void Record(CommandBuffer cmd, Vector2Int screen)
        {
            RenderTexture target = _view >= 0 ? _picture : _look;
            if (!_state.Measuring || target == null) return;
            _block.SetVector(IdDebugParams, new Vector4((int)(_view >= 0 ? Views[_view] : DebugViewMode.GiOnly), _renderer.HasAmbientCopy ? 1f : 0f, 0f, 0f));
            cmd.SetRenderTarget(target);
            cmd.DrawProcedural(Matrix4x4.identity, _renderer.Material, PassComposite, MeshTopology.Triangles, 6, 1, _block);
            cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        }

        public void AfterRender(Camera camera)
        {
            if (!_state.Measuring) return;
            if (_view >= 0) { SavePicture(camera); return; }
            _frames++;
            _traced += _renderer.LastBatch;
            if (_frames == 1)
            {
                _eye = camera.transform.position;
                _gaze = camera.transform.rotation;
                return;     // the pass above is not in the command buffer yet
            }
            _moved |= Vector3.Distance(_eye, camera.transform.position) > 0.01f || Quaternion.Angle(_gaze, camera.transform.rotation) > 0.1f;
            float now = Time.unscaledTime;
            if (now >= _nextLook)
            {
                _nextLook = now + Interval;
                AsyncGPUReadback.Request(_look, 0, TextureFormat.RGBAHalf, _onLook);
            }
            if (now - _started < Seconds) return;
            _view = 0;
            _picture = new RenderTexture(Mathf.Min(1280, camera.pixelWidth), Mathf.Min(1280, camera.pixelWidth) * camera.pixelHeight / camera.pixelWidth,
                0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _renderer.RecordAgain();
        }

        private void OnLook(AsyncGPUReadbackRequest request)
        {
            if (!_state.Measuring || request.hasError || _sum == null) return;
            var pixels = request.GetData<ushort>();
            var now = new float[_sum.Length];
            for (int i = 0; i < now.Length; ++i)
            {
                now[i] = Mathf.Max(Mathf.HalfToFloat(pixels[i * 4]), Mathf.Max(Mathf.HalfToFloat(pixels[i * 4 + 1]), Mathf.HalfToFloat(pixels[i * 4 + 2])));
                _sum[i] += now[i];
                if (_last != null) _change[i] += Mathf.Abs(now[i] - _last[i]);
            }
            _last = now;
            _looks++;
        }

        private bool _pictureReady;

        private void SavePicture(Camera camera)
        {
            // The first frame records the view, the second one has drawn it.
            _pictureReady = !_pictureReady;
            if (_pictureReady) return;
            try
            {
                Directory.CreateDirectory(_folder);
                var pixels = ReadPixels(_picture);
                for (int i = 0; i < pixels.Length; ++i) pixels[i] = Display(pixels[i]);
                Save($"{_view + 1}_{Views[_view]}.png", pixels, _picture.width, _picture.height);
                if (++_view < Views.Length) { _renderer.RecordAgain(); return; }
                Finish(camera);
            }
            catch (Exception ex) { Say((_state.Russian ? "Отчёт не сохранён: " : "Report not saved: ") + ex.Message, 8f); }
            Stop();
        }

        private void Finish(Camera camera)
        {
            float mean = 0f;
            foreach (float v in _sum) mean += v;
            mean /= _sum.Length;
            var steps = new System.Collections.Generic.List<float>();
            var map = new Color[_sum.Length];
            for (int i = 0; i < _sum.Length; ++i)
            {
                float step = _sum[i] > 0.02f * mean && _looks > 1 ? _change[i] / (_looks - 1) * _looks / _sum[i] : 0f;
                if (_sum[i] > 0.02f * mean) steps.Add(step);
                // Black: still. Yellow: 5% every 0.1 s. White: 10% and more.
                map[i] = new Color(step * 20f, step * 20f - 0.3f, step * 20f - 1f);
            }
            steps.Sort();
            float typical = steps.Count > 0 ? steps[steps.Count / 2] : 0f, worst = steps.Count > 0 ? steps[(int)(steps.Count * 0.99f)] : 0f;
            Save("0_Flicker.png", map, Width, Height);
            var lights = _renderer.Lights;
            File.WriteAllText(Path.Combine(_folder, "report.txt"), FormattableString.Invariant(
$@"TSVoxelGI {typeof(StabilityMeter).Assembly.GetName().Version}, {SystemInfo.graphicsDeviceName}, {camera.pixelWidth}x{camera.pixelHeight}
Average change of GI in 0.1 s: typical {typical:P2}, worst 1% of the screen {worst:P2}{(_moved ? "  (the camera moved, so the numbers are too high)" : "")}
Frames per second: {_frames / Seconds:F0}
Probes: {_renderer.ProbeCount} in the grid, {_renderer.Scheduler.UsefulCount} near geometry, {_renderer.Scheduler.VisibleCount} on screen, {_traced / Mathf.Max(1, _frames)} traced per frame
Lights: {lights.CountOf(GiLightKind.Native)} board, {lights.CountOf(GiLightKind.Scene)} scene, {lights.CountOf(GiLightKind.Dynamic)} TSDynamicLights, {lights.Dropped} over the limit
Sun {lights.Sun}, direction {lights.ToSun}. Sky {lights.Sky}, equator {lights.Equator}, ground {lights.Ground}
Camera {camera.transform.position}, probe origin {_renderer.ProbeOrigin}, voxel origin {_renderer.Volume.Origin}
Settings: GI {_state.GiIntensity}, ambient {_state.AmbientReplace}, sky {_state.SkyWeight}, sun {_state.SunBounce}, lamps {_state.TorchBounce}, bounces {_state.MultiBounce}, stability {_state.Stability}, spacing {_state.ProbeSpacing}, radius {_state.GiRadius}, probes {_state.ProbesPerFrame}, rays {_state.RaysPerProbe}
"));
            GUIUtility.systemCopyBuffer = _folder;
            _info($"Flicker report: typical {typical:P2}, worst 1% {worst:P2}. {_folder}");
            Say(_state.Russian
                ? $"Мерцание: обычно {typical:P1}, худшие места {worst:P1}. Путь скопирован"
                : $"Flicker: typical {typical:P1}, worst places {worst:P1}. Path copied", 12f);
        }

        private void Say(string text, float seconds)
        {
            _state.Message = text;
            _state.MessageUntil = Time.unscaledTime + seconds;
        }

        private static Color[] ReadPixels(RenderTexture source)
        {
            var active = RenderTexture.active;
            RenderTexture.active = source;
            var copy = new Texture2D(source.width, source.height, TextureFormat.RGBAFloat, false, true);
            copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            Color[] pixels = copy.GetPixels();
            RenderTexture.active = active;
            GiUtil.Destroy(copy);
            return pixels;
        }

        private static Color Display(Color c) => new Color(Curve(c.r), Curve(c.g), Curve(c.b));

        private static float Curve(float v) => Mathf.LinearToGammaSpace(Mathf.Clamp01(v * 1.3f / (1f + v * 0.6f)));

        private void Save(string name, Color[] pixels, int width, int height)
        {
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.SetPixels(pixels);
            File.WriteAllBytes(Path.Combine(_folder, name), image.EncodeToPNG());
            GiUtil.Destroy(image);
        }

        private void Stop()
        {
            _state.Measuring = false;
            _view = -1;
            _pictureReady = false;
            GiUtil.Destroy(_look);
            GiUtil.Destroy(_picture);
            _look = _picture = null;
            _sum = _change = _last = null;
            _renderer.RecordAgain();
        }

        public void Dispose()
        {
            _renderer.CompositeRecorded -= Record;
            if (_state.Measuring) Stop();
        }
    }
}

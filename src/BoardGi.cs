using System;
using System.IO;
using UnityEngine;

namespace TSVoxelGI
{
    /// <summary>Connects the GI renderer to a TaleSpire board. Exists only while GI is shown.</summary>
    internal sealed class BoardGi : IDisposable
    {
        private const string BundleResource = "TSVoxelGI.Shader";

        private readonly GiState _state;
        private readonly GiRenderer _renderer;
        private readonly BoardGeometry _geometry;
        private readonly BoardLights _lights;
        private readonly StabilityMeter _meter;
        private readonly AssetBundle _bundle;
        private Camera _camera;

        public BoardGi(GiState state, Action<string> info, Action<string> warn)
        {
            _state = state;
            try
            {
                _bundle = LoadBundle();
                _renderer = new GiRenderer(_bundle.LoadAsset<Shader>("Assets/TSVoxelGI.shader"),
                    _bundle.LoadAsset<ComputeShader>("Assets/TSVoxelGIVoxel.compute"),
                    _bundle.LoadAsset<ComputeShader>("Assets/TSVoxelGIDDGI.compute"), state, warn);
                _geometry = new BoardGeometry(warn);
                _lights = new BoardLights(_renderer.Lights, warn);
                _meter = new StabilityMeter(_renderer, state, info);
                Camera.onPreRender += PreRender;
                Camera.onPostRender += PostRender;
                info($"GI started: {_renderer.ProbeGrid.x}x{_renderer.ProbeGrid.y}x{_renderer.ProbeGrid.z} probes, radius {_renderer.Radius} m.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static AssetBundle LoadBundle()
        {
            using var stream = typeof(BoardGi).Assembly.GetManifestResourceStream(BundleResource)
                ?? throw new InvalidDataException("The shader bundle is not embedded in the DLL.");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return AssetBundle.LoadFromMemory(memory.ToArray()) ?? throw new InvalidDataException("Unity cannot read the shader bundle.");
        }

        public void Update(Camera camera, BoardPresentation board)
        {
            _camera = camera;
            float now = Time.unscaledTime;
            bool changed = _geometry.Poll(board, now, out bool newBoard);
            if (changed) _lights.BoardChanged();
            _renderer.Update(_state, new GiFrame
            {
                Camera = camera,
                Focus = FocusPoint(camera),
                Source = _geometry,
                GeometryChanged = changed,
                NewBoard = newBoard
            }, now);

            var scene = _renderer.Lights;
            _state.Status = _renderer.Volume.Valid ? GiStatusKind.Active : GiStatusKind.Voxelizing;
            _state.Probes = _renderer.ProbeCount;
            _state.VisibleProbes = _renderer.Scheduler.VisibleCount;
            _state.ActiveRadius = _renderer.Radius;
            _state.Zones = _geometry.ZoneCount;
            _state.NativeLights = scene.CountOf(GiLightKind.Native);
            _state.SceneLights = scene.CountOf(GiLightKind.Scene);
            _state.DynamicLights = scene.CountOf(GiLightKind.Dynamic);
            _state.DroppedLights = scene.Dropped;
        }

        private void PreRender(Camera camera)
        {
            if (camera != _camera || !_renderer.Attached) return;
            if (_renderer.Volume.Valid) _lights.Collect(_renderer.Volume.Bounds, Time.unscaledTime);
            _renderer.Render(_state, Time.unscaledTimeAsDouble);
        }

        private void PostRender(Camera camera)
        {
            if (camera == _camera) _meter.AfterRender(camera);
        }

        /// <summary>The place the player looks at. Probes are laid out around it.</summary>
        private static Vector3 FocusPoint(Camera camera)
        {
            Transform eye = camera.transform;
            Vector3 ahead = eye.position + eye.forward * 12f;
            // The free camera of photo mode has no pivot and reports zero.
            if (PhotoModeBoardTool.IsEnabled || CameraController.GetCurrentMode() is FreeFlyCameraMode) return ahead;
            Vector3 pivot = CameraController.ControllerPosition;
            float distance = Vector3.Distance(pivot, eye.position);
            if (!(distance < 75f)) return ahead;
            // With a low camera the pivot can be behind the next house. Center on what is in between.
            return Vector3.Lerp(eye.position, pivot, Mathf.Clamp(14f / Mathf.Max(distance, 1f), 0.7f, 1f));
        }

        public void Restart()
        {
            _renderer.Restart();
            _lights.BoardChanged();
        }

        public void Measure() => _meter.Start();

        public void Detach()
        {
            _camera = null;
            _renderer.Detach();
        }

        public void Dispose()
        {
            Camera.onPreRender -= PreRender;
            Camera.onPostRender -= PostRender;
            _meter?.Dispose();
            _renderer?.Dispose();
            _geometry?.Dispose();
            if (_bundle != null) _bundle.Unload(true);
        }
    }
}

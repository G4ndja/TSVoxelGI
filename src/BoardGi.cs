using System;
using System.IO;
using Bouncyrock.Physics;
using Unity.Physics;
using UnityEngine;

namespace TSVoxelGI
{
    /// <summary>Connects the GI renderer to a TaleSpire board. Exists only while GI is shown.</summary>
    internal sealed class BoardGi : IDisposable
    {
        private const string BundleResource = "TSVoxelGI.Shader";
        private readonly CollisionFilter _surfaces = BouncePhysicsLayers.GetQueryFilterByLayerNames("Tile", "Props", "Board Mat");

        private readonly GiState _state;
        private readonly GiRenderer _renderer;
        private readonly BoardGeometry _geometry;
        private readonly BoardLights _lights;
        private readonly StabilityMeter _meter;
        private readonly AssetBundle _bundle;
        private Camera _camera;
        private Vector3? _freeFocus;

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
        private Vector3 FocusPoint(Camera camera)
        {
            Transform eye = camera.transform;
            if (!PhotoModeBoardTool.IsEnabled && CameraController.GetCurrentMode() is RootTargetCameraMode)
            {
                _freeFocus = null;
                return GiMath.Focus(eye.position, CameraController.ControllerPosition);
            }
            // Free cameras have no pivot. Take the surface in the middle of the screen.
            Vector3 target = eye.position + eye.forward * LookAhead(eye);
            Vector3 way = target - eye.position;
            way.y = 0f;
            if (way.magnitude > 24f) target -= way * (1f - 24f / way.magnitude);
            Vector3 focus = GiMath.Focus(eye.position, target);
            // Glancing over a table edge must not throw the probe grid back and forth.
            if (_freeFocus is Vector3 last && Vector3.Distance(last, focus) < 25f)
                focus = Vector3.Lerp(last, focus, 1f - Mathf.Exp(-4f * Time.unscaledDeltaTime));
            _freeFocus = focus;
            return focus;
        }

        private float LookAhead(Transform eye)
        {
            const float Reach = 80f, Nothing = 12f;
            if (!PhysicsEngine.TryGetDefaultEngine(out PhysicsEngine engine) || !engine.PhysicsWorld.IsCreated) return Nothing;
            var ray = new RaycastInput { Start = eye.position, End = eye.position + eye.forward * Reach, Filter = _surfaces };
            return engine.PhysicsWorld.CastRay(ray, out Unity.Physics.RaycastHit hit) ? hit.Fraction * Reach : Nothing;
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

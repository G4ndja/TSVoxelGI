using System;
using System.Collections.Generic;
using System.Reflection;
using Bounce.ManagedCollections;
using Bouncyrock.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace TSVoxelGI
{
    /// <summary>
    /// Feeds the tiles and props of a TaleSpire board to the voxel volume and notices edits.
    /// Instances stay on the GPU: the game's own zone buffers are culled into indirect draws.
    /// </summary>
    internal sealed class BoardGeometry : IVoxelSource, IDisposable
    {
        private const float EditDelay = 0.1f;           // edits come in groups
        private const float RebuildInterval = 0.25f;    // while a board streams in, every frame brings something
        private const float StreamPollInterval = 0.25f;
        private const float LongestRetry = 8f;

        private struct Entry
        {
            public Mesh Mesh;
            public int Submesh;
            public Vector4 Color;       // a = 1 when Texture holds the color
            public Texture Texture;
            public bool Known, Drawable;
        }

        private static readonly FieldInfo ZonesField =
            typeof(BoardPresentation).GetField("_zonePresentations", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly int IdMasterTransforms = Shader.PropertyToID("TS_Zone_MasterTransformBuffer");
        private static readonly int IdDrawArgs = Shader.PropertyToID("TS_Zone_Draw_IndirectArgsBuffer");
        private static readonly int IdOffsets = Shader.PropertyToID("TS_Zone_AssetMeshRendererOffsetBuffer");
        private static readonly int IdShaderState = Shader.PropertyToID("TS_Zone_ShaderStateBuffer");
        private static readonly int IdMeshOffset = Shader.PropertyToID("TS_Zone_AssetMeshRendererOffset");
        private static readonly int IdMaxMeshCount = Shader.PropertyToID("_TSVGI_MaxMeshCount");
        private static readonly int IdCullMin = Shader.PropertyToID("_TSVGI_CullMin");
        private static readonly int IdCullMax = Shader.PropertyToID("_TSVGI_CullMax");
        private static readonly int IdMeshAlbedo = Shader.PropertyToID("_TSVGI_MeshAlbedo");
        private static readonly int IdMeshTexture = Shader.PropertyToID("_TSVGI_MeshTexture");
        private static readonly int IdMainTex = Shader.PropertyToID("_MainTex");
        private static readonly int IdColor = Shader.PropertyToID("_Color");
        private static readonly int IdBaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly Vector4 Stone = new Vector4(0.28f, 0.25f, 0.22f, 0f);

        private readonly Action<string> _warn;
        private readonly List<ZoneGpuState> _visible = new List<ZoneGpuState>(64);
        private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        private BoardPresentation _board;
        private BList<ZonePresentation> _zones;
        private Bounds _volume;

        private int[] _counts = Array.Empty<int>(), _drawnCounts = Array.Empty<int>(), _offsets = Array.Empty<int>();
        private Entry[] _entries = Array.Empty<Entry>();
        private IndirectInstancingArgs[] _args = Array.Empty<IndirectInstancingArgs>();
        private ComputeBuffer _offsetBuffer, _transforms;
        private GraphicsBuffer _argsTemplate, _argsBuffer;
        private int _meshes, _drawnMeshes, _instances;
        private bool _layoutDirty = true, _incomplete;

        private ulong _lastGlobalId;
        private uint _lastLocalId;
        private int _lastSignature, _lastMeshCount = -1;
        private float _nextPoll, _nextRebuild, _changeAt = -1f, _retryDelay = StreamPollInterval;

        public int ZoneCount => _visible.Count;

        public BoardGeometry(Action<string> warn) => _warn = warn;

        /// <summary>Returns true when the voxels should be rebuilt. The lights of the board may have changed as well.</summary>
        public bool Poll(BoardPresentation board, float now, out bool newBoard)
        {
            newBoard = !ReferenceEquals(board, _board);
            if (newBoard) SetBoard(board);
            if (_board == null) return false;
            _zones ??= (ZonesField?.GetValue(_board) is object map ? map.GetType().GetField("List")?.GetValue(map) : null) as BList<ZonePresentation>;
            if (_zones == null) return false;

            if (EditedSinceLastFrame() || StreamedSince(now)) Schedule(now + EditDelay);
            if (_incomplete && _changeAt < 0f)
            {
                // A mesh that is still loading becomes drawable later. Ask again, but ever less often:
                // some assets never load.
                Schedule(now + _retryDelay);
                _retryDelay = Mathf.Min(_retryDelay * 2f, LongestRetry);
            }
            if (!newBoard && (_changeAt < 0f || now < _changeAt || now < _nextRebuild)) return false;
            _changeAt = -1f;
            _nextRebuild = now + RebuildInterval;
            return true;
        }

        private void Schedule(float time)
        {
            if (_changeAt < 0f || time < _changeAt) _changeAt = time;
        }

        private void SetBoard(BoardPresentation board)
        {
            if (_board != null) _board.OnZoneHasPresented -= ZonePresented;
            _board = board;
            _zones = null;
            _visible.Clear();
            _lastMeshCount = -1;
            _nextPoll = 0f;
            _changeAt = -1f;
            Forget();
            if (_board != null) _board.OnZoneHasPresented += ZonePresented;
        }

        private void Forget()
        {
            // Asset indices can point to other meshes after content was loaded.
            Array.Clear(_entries, 0, _entries.Length);
            _layoutDirty = true;
            _incomplete = false;
            _retryDelay = StreamPollInterval;
        }

        private void ZonePresented(ZonePresentation zone)
        {
            if (zone == null || !_volume.Intersects(zone.ZoneBoundsWithOverlap)) return;
            _layoutDirty = true;
            Schedule(Time.unscaledTime + EditDelay);
        }

        private bool EditedSinceLastFrame()
        {
            var board = BoardSessionManager.Board;
            if (board == null) return false;
            ulong globalId = board.MostRecentGlobalId;
            uint localId = board.LocalOps?.MostRecentlyEnqueuedLocalId ?? 0u;
            if (globalId == _lastGlobalId && localId == _lastLocalId) return false;
            _lastGlobalId = globalId;
            _lastLocalId = localId;
            return true;
        }

        private bool StreamedSince(float now)
        {
            if (now < _nextPoll) return false;
            _nextPoll = now + StreamPollInterval;
            var zones = _zones.GetBufferUnsafe(out int count);
            int signature = count;
            for (int i = 0; i < count; ++i)
            {
                var gpu = zones[i]?.ZoneGpuState;
                if (gpu != null)
                    signature = unchecked((signature * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(gpu)) * 31 + gpu.MostRecentTotalInstanceCount);
            }
            int meshes = PlaceableManager.AssetMeshRendererCount;
            bool first = _lastMeshCount < 0;
            if (meshes != _lastMeshCount) Forget();
            bool changed = !first && (signature != _lastSignature || meshes != _lastMeshCount);
            _lastSignature = signature;
            _lastMeshCount = meshes;
            return changed;
        }

        // ---------------------------------------------------------------------------------------
        // IVoxelSource
        // ---------------------------------------------------------------------------------------

        public bool Prepare(Bounds volume)
        {
            _volume = volume;
            _meshes = PlaceableManager.AssetMeshRendererCount;
            if (_zones == null || _meshes <= 0) return false;
            Reserve(_meshes);
            Array.Clear(_counts, 0, _meshes);
            _visible.Clear();
            _instances = 0;

            var zones = _zones.GetBufferUnsafe(out int zoneCount);
            for (int z = 0; z < zoneCount; ++z)
            {
                var zone = zones[z];
                if (zone == null || !volume.Intersects(zone.ZoneBoundsWithOverlap)) continue;
                int before = _instances;
                var batches = zone.TsBatches;
                for (int b = 0; b < batches.Length; ++b)
                {
                    int mesh = batches[b].MeshRendererIndex.AsInt;
                    if ((uint)mesh >= (uint)_meshes) return false;
                    _counts[mesh] += batches[b].InstanceCount;
                    _instances += batches[b].InstanceCount;
                }
                var gpu = zone.ZoneGpuState;
                if (gpu != null && gpu.MostRecentTotalInstanceCount > 0) _visible.Add(gpu);
                else if (_instances != before) return false;    // the zone is being presented right now
            }
            if (_instances > 0 && (_transforms == null || _transforms.count < _instances))
            {
                _transforms?.Release();
                _transforms = new ComputeBuffer((_instances + 1023) / 1024 * 1024, 64);
                _layoutDirty = true;
            }
            return true;
        }

        public void Draw(VoxelVolume volume)
        {
            if (_instances == 0) return;
            if (LayoutChanged()) RecordDraws(volume);

            Graphics.CopyBuffer(_argsTemplate, _argsBuffer);
            _board.ShaderStateManager.GetGpuStateInternals(out var shaderState);
            ComputeShader shader = volume.Compute;
            int kernel = volume.CullKernel;
            shader.SetBuffer(kernel, IdMasterTransforms, _transforms);
            shader.SetBuffer(kernel, IdDrawArgs, _argsBuffer);
            shader.SetBuffer(kernel, IdOffsets, _offsetBuffer);
            shader.SetBuffer(kernel, IdShaderState, shaderState);
            shader.SetInt(IdMaxMeshCount, _meshes);
            shader.SetVector(IdCullMin, _volume.min);
            shader.SetVector(IdCullMax, _volume.max);
            foreach (var zone in _visible) zone.Cull(kernel, shader, null);
            volume.Material.SetBuffer(IdMasterTransforms, _transforms);
            Graphics.ExecuteCommandBuffer(volume.Raster);
        }

        private void Reserve(int meshes)
        {
            if (meshes < _offsets.Length) return;
            int size = (meshes / 64 + 1) * 64;
            _counts = new int[size];
            _drawnCounts = new int[size];
            _offsets = new int[size];
            _args = new IndirectInstancingArgs[size];
            Array.Resize(ref _entries, size);
            ReleaseDrawBuffers();
            int stride = GraphicsBuffer.IndirectDrawIndexedArgs.size;
            _offsetBuffer = new ComputeBuffer(size, sizeof(int));
            _argsTemplate = new GraphicsBuffer(GraphicsBuffer.Target.CopySource, size, stride);
            _argsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, size, stride);
            _layoutDirty = true;
        }

        private bool LayoutChanged()
        {
            if (_layoutDirty || _incomplete || _meshes != _drawnMeshes) return true;
            for (int i = 0; i < _meshes; ++i)
                if (_counts[i] != _drawnCounts[i] || _counts[i] > 0 && _entries[i].Drawable && _entries[i].Mesh == null) return true;
            return false;
        }

        private void RecordDraws(VoxelVolume volume)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            int offset = 0;
            _incomplete = false;
            for (int i = 0; i < _meshes; ++i)
            {
                _offsets[i] = offset;
                _args[i] = default;
                if (_counts[i] == 0) continue;
                ref Entry entry = ref _entries[i];
                if (!entry.Known || entry.Drawable && entry.Mesh == null) entry = Describe(i, linear);
                _incomplete |= !entry.Known;
                if (!entry.Drawable) continue;
                offset += _counts[i];
                _args[i] = new IndirectInstancingArgs(entry.Mesh, entry.Submesh);
            }
            _offsets[_meshes] = offset;
            _argsTemplate.SetData(_args, 0, 0, _meshes);
            _offsetBuffer.SetData(_offsets, 0, 0, _meshes + 1);

            volume.BeginRaster();
            for (int pass = 0; pass < 3; ++pass)
            {
                volume.SetRasterAxis(pass);
                for (int i = 0; i < _meshes; ++i)
                {
                    if (_counts[i] == 0 || !_entries[i].Drawable) continue;
                    ref Entry entry = ref _entries[i];
                    _block.Clear();
                    _block.SetInt(IdMeshOffset, _offsets[i]);
                    _block.SetVector(IdMeshAlbedo, entry.Color);
                    _block.SetTexture(IdMeshTexture, entry.Texture != null ? entry.Texture : Texture2D.whiteTexture);
                    volume.Raster.DrawMeshInstancedIndirect(entry.Mesh, entry.Submesh, volume.Material, pass, _argsBuffer,
                        i * GraphicsBuffer.IndirectDrawIndexedArgs.size, _block);
                }
            }
            volume.EndRaster();
            Array.Copy(_counts, _drawnCounts, _meshes);
            _drawnMeshes = _meshes;
            _layoutDirty = false;
        }

        private static Entry Describe(int index, bool linear)
        {
            var renderer = PlaceableManager.GetAssetMeshRendererByGlobalIndex(index);
            if (renderer == null) return default;
            if (renderer.CastShadows == ShadowCastingMode.Off) return new Entry { Known = true };
            Mesh mesh = renderer.Mesh != null ? renderer.Mesh : renderer.OccluderMesh;
            if (mesh == null || mesh.subMeshCount <= 0) return default;
            int submesh = renderer.SubMeshIndex;
            if ((uint)submesh >= (uint)mesh.subMeshCount)
            {
                if (mesh.subMeshCount != 1) return new Entry { Known = true };
                submesh = 0;
            }

            var entry = new Entry { Mesh = mesh, Submesh = submesh, Color = Stone, Known = true, Drawable = true };
            Material material = renderer.Material;
            if (material == null) return entry;
            if (material.HasProperty(IdMainTex) && material.GetTexture(IdMainTex) is Texture2D texture)
            {
                entry.Texture = texture;
                entry.Color.w = 1f;
                return entry;
            }
            int id = material.HasProperty(IdBaseColor) ? IdBaseColor : material.HasProperty(IdColor) ? IdColor : 0;
            if (id == 0) return entry;
            Color c = material.GetColor(id);
            if (linear) c = c.linear;
            if (Mathf.Min(c.r, Mathf.Min(c.g, c.b)) < 0.85f) entry.Color = new Vector4(c.r, c.g, c.b, 0f);
            return entry;
        }

        private void ReleaseDrawBuffers()
        {
            _offsetBuffer?.Release();
            _argsTemplate?.Dispose();
            _argsBuffer?.Dispose();
            _offsetBuffer = null;
            _argsTemplate = _argsBuffer = null;
        }

        public void Dispose()
        {
            SetBoard(null);
            ReleaseDrawBuffers();
            _transforms?.Release();
            _transforms = null;
        }
    }
}

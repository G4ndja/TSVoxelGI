using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TSVoxelGI
{
    /// <summary>Supplies the meshes of the board.</summary>
    internal interface IVoxelSource
    {
        /// <summary>Collects the meshes inside the volume. False: not available now, keep the old voxels.</summary>
        bool Prepare(Bounds volume);

        /// <summary>
        /// Draws them with passes 0, 1 and 2 of the pipeline material. BeginRaster
        /// binds the voxels as write targets.
        /// </summary>
        void Draw(VoxelVolume volume);
    }

    /// <summary>
    /// 192x64x192 voxels of 0.5 m. Each solid voxel knows its color and its glow. Colors come from
    /// the textures of the meshes. What the camera sees refines them. Neither is lost when the
    /// volume moves or when another part of the board is edited.
    /// </summary>
    internal sealed class VoxelVolume : IDisposable
    {
        public const int X = 192, Y = 64, Z = 192;
        public const int Count = X * Y * Z;
        public const float CellSize = 0.5f;
        public static readonly Vector3 Size = new Vector3(X, Y, Z) * CellSize;

        private const int CoarseX = X / 4, CoarseY = Y / 4, CoarseZ = Z / 4;
        // Two samples per voxel and axis. Without conservative rasterization thin walls get holes.
        private const int RasterWidth = X * 2, RasterHeight = Z * 2, RasterHeightY = Y * 2;
        private const int PassFeedback = 4;
        private const float ResolveInterval = 1f / 12f;

        private static readonly int IdBitsRW = Shader.PropertyToID("_TSVGI_VoxelBitsRW");
        private static readonly int IdBitsRO = Shader.PropertyToID("_TSVGI_VoxelBitsRO");
        private static readonly int IdPrevious = Shader.PropertyToID("_TSVGI_PreviousBits");
        private static readonly int IdCoarseRW = Shader.PropertyToID("_TSVGI_CoarseGridRW");
        private static readonly int IdAlbedoRW = Shader.PropertyToID("_TSVGI_VoxelAlbedoRW");
        private static readonly int IdEmissionRW = Shader.PropertyToID("_TSVGI_VoxelEmissionRW");
        private static readonly int IdColorCandidates = Shader.PropertyToID("_TSVGI_ColorCandidates");
        private static readonly int IdEmissionCandidates = Shader.PropertyToID("_TSVGI_EmissionCandidates");
        private static readonly int IdShiftSource = Shader.PropertyToID("_TSVGI_ShiftSource");
        private static readonly int IdShiftTarget = Shader.PropertyToID("_TSVGI_ShiftTarget");
        private static readonly int IdShift = Shader.PropertyToID("_TSVGI_VolumeShift");
        private static readonly int IdForget = Shader.PropertyToID("_TSVGI_ForgetColors");
        private static readonly int IdGridOriginSize = Shader.PropertyToID("_TSVGI_GridOriginSize");
        private static readonly int IdFeedbackParams = Shader.PropertyToID("_TSVGI_FeedbackParams");
        private static readonly int IdFeedbackTarget = Shader.PropertyToID("_TSVGI_FeedbackTarget");
        private static readonly int IdSolidity = Shader.PropertyToID("_TSVGI_Solidity");
        private static readonly int IdSolidityRW = Shader.PropertyToID("_TSVGI_SolidityRW");

        // Order of the 16 pixels of a 4x4 block. Every four frames touch all its quarters.
        private static readonly byte[] PixelOrder = { 0, 10, 2, 8, 5, 15, 7, 13, 1, 11, 3, 9, 4, 14, 6, 12 };

        private readonly Material _material;
        private readonly int _clear, _copy, _shift, _resolve, _merge;
        private readonly CommandBuffer _raster = new CommandBuffer { name = "TSVoxelGI Voxelize" };
        private readonly ComputeBuffer _previousBits, _colorCandidates, _emissionCandidates;
        private readonly RenderTexture _rasterTarget, _solidity;
        private readonly int[] _shiftInts = new int[4];
        private int _frame;
        private float _nextResolve;

        public ComputeShader Compute { get; }
        public int CullKernel { get; }
        public Material Material => _material;
        public CommandBuffer Raster => _raster;
        public ComputeBuffer Bits { get; }
        public ComputeBuffer Coarse { get; }
        public ComputeBuffer Albedo { get; }
        public ComputeBuffer Emission { get; }
        public Vector3 Origin { get; private set; }
        public bool Valid { get; private set; }
        public Bounds Bounds => new Bounds(Origin + Size * 0.5f, Size);

        public VoxelVolume(ComputeShader shader, Material material)
        {
            _material = material;
            try
            {
                Compute = Object.Instantiate(shader);
                _clear = Compute.FindKernel("CSClearVoxels");
                _copy = Compute.FindKernel("CSCopyCells");
                _shift = Compute.FindKernel("CSShiftCells");
                _resolve = Compute.FindKernel("CSResolveFeedback");
                _merge = Compute.FindKernel("CSMergeVoxels");
                CullKernel = Compute.FindKernel("CSCullToVoxelVolume");

                Bits = new ComputeBuffer(Count / 32, sizeof(uint));
                _previousBits = new ComputeBuffer(Count / 32, sizeof(uint));
                Coarse = new ComputeBuffer(CoarseX * CoarseY * CoarseZ, sizeof(uint));
                Albedo = new ComputeBuffer(Count, sizeof(uint));
                Emission = new ComputeBuffer(Count, sizeof(uint));
                _colorCandidates = new ComputeBuffer(Count, sizeof(uint));
                _emissionCandidates = new ComputeBuffer(Count, sizeof(uint));
                _rasterTarget = new RenderTexture(RasterWidth, RasterHeight, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
                {
                    name = "TSVoxelGI Raster",
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!_rasterTarget.Create()) throw new InvalidOperationException("Cannot create the voxel raster target.");
                _solidity = new RenderTexture(X, Y, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
                {
                    name = "TSVoxelGI Solidity",
                    dimension = TextureDimension.Tex3D,
                    volumeDepth = Z,
                    enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!_solidity.Create()) throw new InvalidOperationException("Cannot create the voxel texture.");
                Compute.SetTexture(_merge, IdSolidityRW, _solidity);
                material.SetTexture(IdSolidity, _solidity);

                Bind(_clear, IdBitsRW, Bits); Bind(_clear, IdPrevious, _previousBits); Bind(_clear, IdCoarseRW, Coarse);
                Bind(_clear, IdAlbedoRW, Albedo); Bind(_clear, IdEmissionRW, Emission);
                Bind(_clear, IdColorCandidates, _colorCandidates); Bind(_clear, IdEmissionCandidates, _emissionCandidates);
                Bind(_resolve, IdAlbedoRW, Albedo); Bind(_resolve, IdEmissionRW, Emission);
                Bind(_resolve, IdColorCandidates, _colorCandidates); Bind(_resolve, IdEmissionCandidates, _emissionCandidates);
                Bind(_merge, IdBitsRO, Bits); Bind(_merge, IdPrevious, _previousBits); Bind(_merge, IdCoarseRW, Coarse);
                Bind(_merge, IdAlbedoRW, Albedo); Bind(_merge, IdEmissionRW, Emission); Bind(_merge, IdColorCandidates, _colorCandidates);
                Bind(_merge, IdEmissionCandidates, _emissionCandidates);
                Clear(forgetColors: true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void Bind(int kernel, int id, ComputeBuffer buffer) => Compute.SetBuffer(kernel, id, buffer);

        private void Clear(bool forgetColors)
        {
            Compute.SetInt(IdForget, forgetColors ? 1 : 0);
            Compute.Dispatch(_clear, (Count + 255) / 256, 1, 1);
        }

        /// <summary>
        /// Rebuilds the voxels at an origin that is a multiple of four cells away from the last one.
        /// On failure the previous volume stays usable.
        /// </summary>
        public bool Rebuild(IVoxelSource source, Vector3 origin, bool forgetColors)
        {
            if (!_rasterTarget.IsCreated() && !_rasterTarget.Create() || !_solidity.IsCreated() && !_solidity.Create()) return false;
            if (!source.Prepare(new Bounds(origin + Size * 0.5f, Size))) return false;

            Vector3Int shift = Valid ? Vector3Int.RoundToInt((origin - Origin) / CellSize) : Vector3Int.zero;
            forgetColors |= !Valid || Math.Abs(shift.x) >= X || Math.Abs(shift.y) >= Y || Math.Abs(shift.z) >= Z;
            _shiftInts[0] = shift.x;
            _shiftInts[1] = shift.y;
            _shiftInts[2] = shift.z;
            Compute.SetInts(IdShift, _shiftInts);
            if (!forgetColors && shift != Vector3Int.zero)
            {
                Shift(Albedo);
                Shift(Emission);
            }
            Clear(forgetColors);

            Origin = origin;
            _material.SetVector(IdGridOriginSize, new Vector4(origin.x, origin.y, origin.z, CellSize));
            var active = RenderTexture.active;
            try { source.Draw(this); }
            finally
            {
                Graphics.ClearRandomWriteTargets();
                RenderTexture.active = active;
                GL.Viewport(new Rect(0f, 0f, Screen.width, Screen.height));
            }
            Compute.Dispatch(_merge, CoarseX / 4, CoarseY / 4, CoarseZ / 4);
            Valid = true;
            return true;
        }

        private void Shift(ComputeBuffer cells)
        {
            Bind(_copy, IdShiftSource, cells);
            Bind(_copy, IdShiftTarget, _colorCandidates);
            Compute.Dispatch(_copy, (Count + 255) / 256, 1, 1);
            Bind(_shift, IdShiftSource, _colorCandidates);
            Bind(_shift, IdShiftTarget, cells);
            Compute.Dispatch(_shift, X / 8, Y / 4, Z / 8);
        }

        /// <summary>Starts a command buffer that draws into the voxels.</summary>
        public void BeginRaster()
        {
            _raster.Clear();
            _raster.SetRenderTarget(_rasterTarget);
            _raster.ClearRandomWriteTargets();
            _raster.SetRandomWriteTarget(1, Bits, false);
            _raster.SetRandomWriteTarget(2, _colorCandidates, false);
            _raster.SetRandomWriteTarget(3, _emissionCandidates, false);
        }

        public void SetRasterAxis(int pass) =>
            _raster.SetViewport(new Rect(0f, 0f, RasterWidth, pass == 2 ? RasterHeight : RasterHeightY));

        public void EndRaster() => _raster.ClearRandomWriteTargets();

        /// <summary>Folds what the screen showed into the stored colors.</summary>
        public void ResolveFeedback(float now)
        {
            if (!Valid || now < _nextResolve) return;
            _nextResolve = now + ResolveInterval;
            Compute.Dispatch(_resolve, (Count + 255) / 256, 1, 1);
        }

        public void SetFeedbackUniforms(int screenWidth, int screenHeight, bool learnColors)
        {
            _frame++;
            int pixel = PixelOrder[_frame & 15];
            _material.SetVector(IdFeedbackParams, new Vector4(
                ((pixel & 3) - 1.5f) / screenWidth, ((pixel >> 2) - 1.5f) / screenHeight, _frame & 0xFFFF, learnColors ? 1f : 0f));
        }

        public void RecordFeedback(CommandBuffer cmd, int screenWidth, int screenHeight, ComputeBuffer probeMasks)
        {
            cmd.GetTemporaryRT(IdFeedbackTarget, (screenWidth + 3) / 4, (screenHeight + 3) / 4, 0, FilterMode.Point,
                RenderTextureFormat.R8, RenderTextureReadWrite.Linear);
            cmd.SetRenderTarget(IdFeedbackTarget);
            cmd.ClearRandomWriteTargets();
            cmd.SetRandomWriteTarget(1, _colorCandidates, false);
            cmd.SetRandomWriteTarget(2, _emissionCandidates, false);
            cmd.SetRandomWriteTarget(3, probeMasks, false);
            cmd.DrawProcedural(Matrix4x4.identity, _material, PassFeedback, MeshTopology.Triangles, 6, 1);
            cmd.ClearRandomWriteTargets();
            cmd.ReleaseTemporaryRT(IdFeedbackTarget);
        }

        public void Dispose()
        {
            _raster.Release();
            Bits?.Release();
            _previousBits?.Release();
            Coarse?.Release();
            Albedo?.Release();
            Emission?.Release();
            _colorCandidates?.Release();
            _emissionCandidates?.Release();
            GiUtil.Destroy(_rasterTarget);
            GiUtil.Destroy(_solidity);
            GiUtil.Destroy(Compute);
        }
    }
}

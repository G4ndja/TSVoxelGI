using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class BuildVoxelGiShader
{
    public static void Build()
    {
        const string shaderPath = "Assets/TSVoxelGI.shader";
        const string voxelComputePath = "Assets/TSVoxelGIVoxel.compute";
        const string ddgiComputePath = "Assets/TSVoxelGIDDGI.compute";

        var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
        if (shader == null || ShaderUtil.ShaderHasError(shader) || shader.passCount < 6)
            throw new InvalidOperationException("TSVoxelGI.shader could not be compiled.");

        var voxelCompute = AssetDatabase.LoadAssetAtPath<ComputeShader>(voxelComputePath);
        if (voxelCompute == null ||
            !voxelCompute.HasKernel("CSClearVoxels") ||
            !voxelCompute.HasKernel("CSCopySurface") ||
            !voxelCompute.HasKernel("CSReprojectSurface") ||
            !voxelCompute.HasKernel("CSExpireDirectRad") ||
            !voxelCompute.HasKernel("CSCullToVoxelVolume") ||
            !voxelCompute.HasKernel("CSBuildCoarseGrid"))
            throw new InvalidOperationException("TSVoxelGIVoxel.compute could not be compiled.");

        var ddgiCompute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ddgiComputePath);
        if (ddgiCompute == null ||
            !ddgiCompute.HasKernel("CSClearProbes") ||
            !ddgiCompute.HasKernel("CSRelocateActiveProbes") ||
            !ddgiCompute.HasKernel("CSRayTraceProbes") ||
            !ddgiCompute.HasKernel("CSBlendIrradianceAndRelocate") ||
            !ddgiCompute.HasKernel("CSBlendDistance"))
            throw new InvalidOperationException("TSVoxelGIDDGI.compute could not be compiled.");

        var asset = new AssetBundleBuild
        {
            assetBundleName = "tsvoxelgi.bundle",
            assetNames = new[] { shaderPath, voxelComputePath, ddgiComputePath }
        };
        string output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Build");
        Directory.CreateDirectory(output);
        if (BuildPipeline.BuildAssetBundles(output, new[] { asset }, BuildAssetBundleOptions.ChunkBasedCompression,
                BuildTarget.StandaloneWindows64) == null)
            throw new InvalidOperationException("TSVoxelGI shader bundle was not built.");
    }
}

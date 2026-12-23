using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class BuildVoxelGiShader
{
    public static void Build()
    {
        string[] assets = { "Assets/TSVoxelGI.shader", "Assets/TSVoxelGIVoxel.compute", "Assets/TSVoxelGIDDGI.compute" };
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(assets[0]);
        if (shader == null || ShaderUtil.ShaderHasError(shader)) throw new InvalidOperationException(assets[0] + " does not compile.");
        for (int i = 1; i < assets.Length; ++i)
        {
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(assets[i]);
            if (compute == null || ShaderUtil.GetComputeShaderMessageCount(compute) > 0) throw new InvalidOperationException(assets[i] + " does not compile cleanly.");
        }
        Directory.CreateDirectory("Build");
        var bundle = new AssetBundleBuild { assetBundleName = "tsvoxelgi.bundle", assetNames = assets };
        if (BuildPipeline.BuildAssetBundles("Build", new[] { bundle }, BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64) == null)
            throw new InvalidOperationException("The shader bundle was not built.");
    }
}

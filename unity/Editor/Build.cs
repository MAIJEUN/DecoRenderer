using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using ShaderCompilerMessageSeverity = UnityEditor.Rendering.ShaderCompilerMessageSeverity;

/// <summary>DecoRenderer 셰이더 번들 빌드. build.ps1이 배치 모드로 부른다.</summary>
public static class DecoRendererBuild
{
    const string Version = "6000.3.25f1";   // 게임과 같은 엔진 버전이어야 한다
    static readonly string[] Assets =
    {
        "Assets/Shaders/DecoDraw.shader",
        "Assets/Shaders/DecoEval.compute",
        "Assets/Shaders/StencilProbe.shader",
    };

    public static void Run()
    {
        int exit = 0;
        try
        {
            if (Application.unityVersion != Version) throw new Exception("wrong Unity version: " + Application.unityVersion);
            // 게임은 D3D11. D3D12·Vulkan으로 켜는 사용자도 있으므로 같이 넣는다.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Direct3D12, GraphicsDeviceType.Vulkan });
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
            foreach (var path in Assets)
            {
                var obj = AssetDatabase.LoadMainAssetAtPath(path);
                if (obj == null) throw new Exception("missing asset " + path);
                if (obj is Shader s && ShaderUtil.ShaderHasError(s)) throw new Exception("shader compile errors: " + path);
                if (obj is ComputeShader cs)
                    foreach (var m in ShaderUtil.GetComputeShaderMessages(cs))
                        if (m.severity == ShaderCompilerMessageSeverity.Error) throw new Exception("compute error: " + m.message + " line " + m.line);
            }
            var output = Path.GetFullPath(Path.Combine(Application.dataPath, "../bundle"));
            Directory.CreateDirectory(output);
            var build = new AssetBundleBuild { assetBundleName = "decorenderer.bundle", assetNames = Assets };
            var result = BuildPipeline.BuildAssetBundles(output, new[] { build },
                BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.ChunkBasedCompression,
                BuildTarget.StandaloneWindows64);
            if (result == null) throw new Exception("bundle build failed");
            Debug.Log("DECORENDERER_BUNDLE_OK " + output);
        }
        catch (Exception ex) { Debug.LogException(ex); exit = 1; }
        EditorApplication.Exit(exit);
    }
}

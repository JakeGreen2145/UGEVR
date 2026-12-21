using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildFixture
{
    public static void Build()
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (Application.unityVersion != "6000.0.64f1") throw new Exception("Unexpected editor");
        PlayerSettings.productName = "UGEVR D3D12 OpenVR Fixture";
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D12 });
        if (GraphicsSettings.defaultRenderPipeline != null || QualitySettings.renderPipeline != null)
            throw new Exception("Expected an empty Built-in project");
        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrUnityD3D12.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(target, true);
        plugin.SetPlatformData(target, "CPU", "x86_64");
        plugin.isPreloaded = true;
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("D3D12 allocation fixture").AddComponent<FixtureEntry>();
        const string scenePath = "Assets/Fixture.unity";
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new Exception("Scene save failed");
        var result = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/D3D12OpenVRFixture.exe",
                                               target, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded) throw new Exception("Fixture build failed");
    }
}

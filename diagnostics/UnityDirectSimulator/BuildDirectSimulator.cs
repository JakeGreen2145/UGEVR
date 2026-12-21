using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildDirectSimulator
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1") throw new InvalidOperationException("Unexpected Unity editor");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        if (GraphicsSettings.renderPipelineAsset != null) throw new InvalidOperationException("Built-in pipeline required");
        PlayerSettings.productName = "UGEVR Direct Simulator";
        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrDirectSimulator.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(target, true);
        plugin.SetPlatformData(target, "CPU", "x86_64");
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Direct Simulator").AddComponent<DirectSimulatorEntry>();
        if (!EditorSceneManager.SaveScene(scene, "Assets/DirectSimulator.unity")) throw new InvalidOperationException("SaveScene failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/DirectSimulator.unity" },
            "Player/DirectSimulator.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Fixture build failed");
    }
}

using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildRegistry
{
    public static void Build()
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Unexpected editor");
        PlayerSettings.productName = "UGEVR Registry Probe";
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D12 });
        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrRegistry.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(target, true);
        plugin.SetPlatformData(target, "CPU", "x86_64");
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Registry observer").AddComponent<RegistryProbe>();
        if (!EditorSceneManager.SaveScene(scene, "Assets/Registry.unity")) throw new Exception("Scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Registry.unity" },
            "Player/UnityRegistryProbe.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Registry build failed");
    }
}

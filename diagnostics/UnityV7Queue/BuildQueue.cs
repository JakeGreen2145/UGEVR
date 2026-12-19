using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildQueue
{
    public static void Build()
    {
        if (Application.unityVersion != "6000.0.64f1") throw new Exception("Unexpected editor");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "UGEVR V7Queue";
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D12 });
        // Only the disposable Win64 project. Do not inherit Split Jobs defaults.
        PlayerSettings.graphicsJobs = false;
        PlayerSettings.MTRendering = true;
        bool jobs = PlayerSettings.graphicsJobs;
        bool threaded = PlayerSettings.MTRendering;
        Debug.Log("V7_BUILD graphicsJobs=" + jobs + " MTRendering=" + threaded);
        if (jobs || !threaded) throw new Exception("Unexpected player threading settings");
        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrV7Queue.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(target, true);
        plugin.SetPlatformData(target, "CPU", "x86_64");
        plugin.isPreloaded = true;
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Queue observer").AddComponent<QueueProbe>();
        if (!EditorSceneManager.SaveScene(scene, "Assets/Queue.unity")) throw new Exception("Scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Queue.unity" },
            "Player/V7Queue.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Build failed");
    }
}

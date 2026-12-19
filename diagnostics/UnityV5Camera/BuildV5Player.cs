using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildV5Player
{
    public static void Build()
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Unexpected editor");
        PlayerSettings.productName = "UGEVR V5Player Probe";
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D12 });
        var path = "Assets/Plugins/x86_64/";
        var name = System.IO.File.Exists(path + "UgevrV5Transport.dll") ? "UgevrV5Transport.dll" : "UgevrV5Player.dll";
        var plugin = (PluginImporter)AssetImporter.GetAtPath(path + name);
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(target, true);
        plugin.SetPlatformData(target, "CPU", "x86_64");
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var observer = new GameObject("V5 camera observer").AddComponent<V5PlayerProbe>();
        var chart = GameObject.CreatePrimitive(PrimitiveType.Quad);
        chart.transform.position = new Vector3(0, 0, 1);
        chart.transform.localScale = new Vector3(.25f, .25f, 1);
        var material = new Material(Shader.Find("Unlit/Color"));
        material.color = Color.white;
        AssetDatabase.CreateAsset(material, "Assets/Chart.mat");
        chart.GetComponent<Renderer>().sharedMaterial = material;
        observer.chart = chart;
        if (!EditorSceneManager.SaveScene(scene, "Assets/V5Player.unity")) throw new Exception("Scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/V5Player.unity" },
            "Player/UnityV5PlayerProbe.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("V5Player build failed");
    }
}

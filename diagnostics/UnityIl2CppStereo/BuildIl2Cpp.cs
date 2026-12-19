using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildIl2Cpp
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Wrong editor");
        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "UGEVR IL2CPP Stereo";
        PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(group, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        foreach (var file in new[] { "UgevrCamera.dll", "UGEVR.OpenXR.dll", "openxr_loader.dll" })
        {
            var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/" + file);
            plugin.SetCompatibleWithAnyPlatform(false);
            plugin.SetCompatibleWithEditor(false);
            plugin.SetCompatibleWithPlatform(target, true);
            plugin.SetPlatformData(target, "CPU", "x86_64");
            plugin.SaveAndReimport();
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var scenario = new GameObject("Stereo").AddComponent<StereoScenario>();
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            throw new Exception("Stereo build requires a D3D11 editor");
        var shader = Shader.Find("Unlit/Color");
        if (!shader || !shader.isSupported) throw new Exception("Unlit/Color unavailable in editor");
        var material = new Material(shader) { color = Color.white };
        AssetDatabase.CreateAsset(material, "Assets/StereoMarker.mat");
        scenario.marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        scenario.marker.transform.localScale = new Vector3(.08f, .08f, .01f);
        scenario.marker.GetComponent<Renderer>().sharedMaterial = material;
        if (!EditorSceneManager.SaveScene(scene, "Assets/Stereo.unity"))
            throw new Exception("Scene save failed");
        var next = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        if (!EditorSceneManager.SaveScene(next, "Assets/Next.unity"))
            throw new Exception("Replacement scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Stereo.unity", "Assets/Next.unity" },
            "Player/Il2CppCamera.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.IL2CPP)
            throw new Exception("IL2CPP build failed");
    }
}

using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildOpenVrIl2Cpp
{
    public static void Build() { BuildScene("Built-in"); }

    internal static void BuildScene(string pipeline, Type settings = null, Action verifyPackages = null)
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        if (!Application.isBatchMode || Application.unityVersion != "2019.4.31f1" ||
            EditorUserBuildSettings.activeBuildTarget != target ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || SrpEyePass.Identify(GraphicsSettings.renderPipelineAsset) != pipeline)
            throw new InvalidOperationException("Expected the pinned D3D11 editor and selected pipeline");
        PlayerSettings.productName = "UGEVR IL2CPP OpenVR Fixture";
        PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(group, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        foreach (string file in new[] { "UnityVRRenderBridge.dll", "openvr_api.dll" })
        {
            var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/" + file);
            plugin.SetCompatibleWithAnyPlatform(false);
            plugin.SetCompatibleWithEditor(false);
            plugin.SetCompatibleWithPlatform(target, true);
            plugin.SetPlatformData(target, "CPU", "x86_64");
            plugin.SaveAndReimport();
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var fixture = new GameObject("IL2CPP OpenVR Stereo").AddComponent<OpenVrScene>();
        var camera = new GameObject("Desktop", typeof(Camera));
        camera.tag = "MainCamera";
        fixture.desktop = camera.GetComponent<Camera>();
        fixture.pipeline = pipeline;
        if (settings != null) fixture.settings = (MonoBehaviour)fixture.gameObject.AddComponent(settings);
        var shader = Shader.Find(pipeline == "HDRP" ? "HDRP/Unlit" :
                                     pipeline == "URP" ? "Universal Render Pipeline/Unlit" : "Unlit/Color");
        if (!shader || !shader.isSupported) throw new InvalidOperationException("Pipeline unlit shader unavailable");
        var material = new Material(shader) { color = Color.white };
        if (pipeline == "HDRP") material.SetColor("_UnlitColor", Color.white);
        if (pipeline == "URP") material.SetColor("_BaseColor", Color.white);
        AssetDatabase.CreateAsset(material, "Assets/Marker.mat");
        var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        marker.transform.position = new Vector3(.03f, .02f, .75f);
        marker.transform.localScale = new Vector3(.25f, .18f, .015f);
        marker.GetComponent<Renderer>().sharedMaterial = material;
        const string path = "Assets/OpenVrStereo.unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new InvalidOperationException("Scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { path }, "Player/Il2CppOpenVr.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.IL2CPP)
            throw new InvalidOperationException("IL2CPP scene build failed");
        if (verifyPackages != null) {
            Debug.Log("UGEVR_SRP_BUILD_SUCCESS pipeline=" + pipeline + " backend=IL2CPP api=D3D11");
            verifyPackages();
        }
    }
}

using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildDirectIl2Cpp
{
    const BuildTarget Target = BuildTarget.StandaloneWindows64;
    const BuildTargetGroup Group = BuildTargetGroup.Standalone;

    public static void Build()
    {
        if (!Application.isBatchMode || Application.unityVersion != "2019.4.31f1" ||
            EditorUserBuildSettings.activeBuildTarget != Target || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null ||
            Array.FindAll(Environment.GetCommandLineArgs(), a => a == "-nographics").Length != 1 ||
            GraphicsSettings.renderPipelineAsset != null || File.ReadAllText("Packages/manifest.json").Trim() != "{\"dependencies\":{}}")
            throw new InvalidOperationException("Expected the private Null Unity 2019.4.31f1 Win64 Built-in project");

        PlayerSettings.productName = "UGEVR IL2CPP Direct OpenXR D3D11";
        PlayerSettings.SetScriptingBackend(Group, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(Group, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetUseDefaultGraphicsAPIs(Target, false);
        PlayerSettings.SetGraphicsAPIs(Target, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 640;
        PlayerSettings.defaultScreenHeight = 480;
        PlayerSettings.allowFullscreenSwitch = false;
        PlayerSettings.resizableWindow = false;
        PlayerSettings.runInBackground = true;
        Readback("pre");

        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrDirectSimulator.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(Target, true);
        plugin.SetPlatformData(Target, "CPU", "x86_64");
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("IL2CPP Direct Simulator").AddComponent<DirectSimulatorEntry>();
        const string scenePath = "Assets/DirectIl2Cpp.unity";
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new InvalidOperationException("Cannot save fixture scene");
        var result = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/DirectIl2Cpp.exe", Target, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("IL2CPP build failed");
        Readback("post");
    }

    static void Readback(string phase)
    {
        var apis = PlayerSettings.GetGraphicsAPIs(Target);
        if (PlayerSettings.GetScriptingBackend(Group) != ScriptingImplementation.IL2CPP ||
            PlayerSettings.GetManagedStrippingLevel(Group) != ManagedStrippingLevel.Low || !PlayerSettings.stripEngineCode ||
            PlayerSettings.GetUseDefaultGraphicsAPIs(Target) || apis.Length != 1 || apis[0] != GraphicsDeviceType.Direct3D11 ||
            PlayerSettings.colorSpace != ColorSpace.Gamma || PlayerSettings.fullScreenMode != FullScreenMode.Windowed ||
            PlayerSettings.defaultScreenWidth != 640 || PlayerSettings.defaultScreenHeight != 480 ||
            PlayerSettings.allowFullscreenSwitch || PlayerSettings.resizableWindow || !PlayerSettings.runInBackground ||
            GraphicsSettings.renderPipelineAsset != null)
            throw new InvalidOperationException("Direct IL2CPP profile changed");
        Debug.Log("UGEVR_DIRECT_IL2CPP_BUILD " + phase + " backend=IL2CPP pipeline=Built-in api=D3D11 window=640x480");
    }
}

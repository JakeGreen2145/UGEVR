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

    public static void Build() { BuildScene("Built-in"); }

    internal static void BuildScene(string pipeline, Type settings = null, Action verifyPackages = null)
    {
        if (!Application.isBatchMode || Application.unityVersion != "2019.4.31f1" ||
            EditorUserBuildSettings.activeBuildTarget != Target || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null ||
            Array.FindAll(Environment.GetCommandLineArgs(), a => a == "-nographics").Length != 1 ||
            !MatchesPipeline(pipeline))
            throw new InvalidOperationException("Expected the private Null Unity 2019.4.31f1 Win64 project");
        if (pipeline == "Built-in" && File.ReadAllText("Packages/manifest.json").Trim() != "{\"dependencies\":{}}")
            throw new InvalidOperationException("Expected an empty Built-in package manifest");

        PlayerSettings.productName = "UGEVR IL2CPP Direct OpenXR D3D11";
        PlayerSettings.SetScriptingBackend(Group, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(Group, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetUseDefaultGraphicsAPIs(Target, false);
        PlayerSettings.SetGraphicsAPIs(Target, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.colorSpace = pipeline == "HDRP" ? ColorSpace.Linear : ColorSpace.Gamma;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 640;
        PlayerSettings.defaultScreenHeight = 480;
        PlayerSettings.allowFullscreenSwitch = false;
        PlayerSettings.resizableWindow = false;
        PlayerSettings.runInBackground = true;
        Readback("pre", pipeline);

        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrDirectSimulator.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(Target, true);
        plugin.SetPlatformData(Target, "CPU", "x86_64");
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var gameObject = new GameObject("IL2CPP Direct Simulator");
#if UGEVR_DIRECT_SRP
        var player = gameObject.AddComponent<DirectSimulatorEntry>();
        if (settings == null || !typeof(IAuthoredEyeSettings).IsAssignableFrom(settings))
            throw new InvalidOperationException("Missing exact typed eye configuration");
        player.pipeline = pipeline;
        player.eyeSettings = (MonoBehaviour)gameObject.AddComponent(settings);
        var shader = Shader.Find(pipeline == "HDRP" ? "HDRP/Unlit" : "Universal Render Pipeline/Unlit");
        if (!shader) throw new InvalidOperationException("Missing authored pipeline shader");
        player.marker = new Material(shader);
        AssetDatabase.CreateAsset(player.marker, "Assets/DirectSrpMarker.mat");
#else
        gameObject.AddComponent<DirectSimulatorEntry>();
#endif
        const string scenePath = "Assets/DirectIl2Cpp.unity";
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new InvalidOperationException("Cannot save fixture scene");
        var result = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/DirectIl2Cpp.exe", Target, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("IL2CPP build failed");
        if (verifyPackages != null)
        {
            Debug.Log("UGEVR_SRP_BUILD_SUCCESS pipeline=" + pipeline + " backend=IL2CPP api=D3D11");
            verifyPackages();
        }
        Readback("post", pipeline);
    }

    static bool MatchesPipeline(string pipeline)
    {
#if UGEVR_DIRECT_SRP
        return (pipeline == "URP" || pipeline == "HDRP") &&
            SrpEyePass.Identify(GraphicsSettings.renderPipelineAsset) == pipeline;
#else
        return pipeline == "Built-in" && GraphicsSettings.renderPipelineAsset == null;
#endif
    }

    static void Readback(string phase, string pipeline)
    {
        var apis = PlayerSettings.GetGraphicsAPIs(Target);
        if (PlayerSettings.GetScriptingBackend(Group) != ScriptingImplementation.IL2CPP ||
            PlayerSettings.GetManagedStrippingLevel(Group) != ManagedStrippingLevel.Low || !PlayerSettings.stripEngineCode ||
            PlayerSettings.GetUseDefaultGraphicsAPIs(Target) || apis.Length != 1 || apis[0] != GraphicsDeviceType.Direct3D11 ||
            PlayerSettings.colorSpace != (pipeline == "HDRP" ? ColorSpace.Linear : ColorSpace.Gamma) ||
            PlayerSettings.fullScreenMode != FullScreenMode.Windowed ||
            PlayerSettings.defaultScreenWidth != 640 || PlayerSettings.defaultScreenHeight != 480 ||
            PlayerSettings.allowFullscreenSwitch || PlayerSettings.resizableWindow || !PlayerSettings.runInBackground ||
            !MatchesPipeline(pipeline))
            throw new InvalidOperationException("Direct IL2CPP profile changed");
        Debug.Log("UGEVR_DIRECT_IL2CPP_BUILD " + phase + " backend=IL2CPP pipeline=" + pipeline + " api=D3D11 window=640x480");
    }
}

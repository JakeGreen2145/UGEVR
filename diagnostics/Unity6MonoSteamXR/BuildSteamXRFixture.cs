using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildSteamXRFixture
{
    public static void Build()
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (!Application.isBatchMode || Application.unityVersion != "6000.0.64f1" ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null ||
            EditorUserBuildSettings.activeBuildTarget != target || GraphicsSettings.defaultRenderPipeline != null)
            throw new InvalidOperationException("Expected the Unity 6 Null Built-in build");
        PlayerSettings.productName = "UGEVR Mono D3D12 SteamXR";
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, ManagedStrippingLevel.Disabled);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[]{ GraphicsDeviceType.Direct3D12 });
        PlayerSettings.graphicsJobs = false;
        PlayerSettings.MTRendering = true;
        PlayerSettings.runInBackground = true;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 640;
        PlayerSettings.defaultScreenHeight = 480;
        PlayerSettings.resizableWindow = false;

        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrUnityD3D12.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(target, true);
        plugin.SetPlatformData(target, "CPU", "x86_64");
        plugin.isPreloaded = true;
        plugin.SaveAndReimport();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Mono D3D12 SteamXR").AddComponent<SteamXRFixtureEntry>();
        const string scenePath = "Assets/SteamXRFixture.unity";
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new InvalidOperationException("Cannot save fixture scene");
        var result = BuildPipeline.BuildPlayer(new[]{ scenePath }, "Player/DirectSimulator.exe", target, BuildOptions.None);
        if (result.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            throw new InvalidOperationException("SteamXR fixture Player build failed");
        Debug.Log("UGEVR_STEAMXR_D3D12_BUILD backend=Mono pipeline=Built-in api=D3D12");
    }
}

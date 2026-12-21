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
        BuildPlayer(false);
    }

    public static void BuildIl2Cpp()
    {
        BuildPlayer(true);
    }

    static void BuildPlayer(bool il2cpp)
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (!Application.isBatchMode || Application.unityVersion != "6000.0.64f1" ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null ||
            EditorUserBuildSettings.activeBuildTarget != target || GraphicsSettings.defaultRenderPipeline != null)
            throw new InvalidOperationException("Expected the Unity 6 Null Built-in build");
        string backend = il2cpp ? "IL2CPP" : "Mono";
        PlayerSettings.productName = "UGEVR " + backend + " D3D12 SteamXR";
        var scripting = il2cpp ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x;
        var stripping = il2cpp ? ManagedStrippingLevel.Low : ManagedStrippingLevel.Disabled;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, scripting);
        PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, stripping);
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
        new GameObject(backend + " D3D12 SteamXR").AddComponent<SteamXRFixtureEntry>().ConfigureBackend(il2cpp);
        const string scenePath = "Assets/SteamXRFixture.unity";
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new InvalidOperationException("Cannot save fixture scene");
        var player = il2cpp ? "Player/DirectIl2Cpp.exe" : "Player/DirectSimulator.exe";
        var result = BuildPipeline.BuildPlayer(new[]{ scenePath }, player, target, BuildOptions.None);
        if (result.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            throw new InvalidOperationException("SteamXR fixture Player build failed");
        if (PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone) != scripting ||
            PlayerSettings.GetManagedStrippingLevel(NamedBuildTarget.Standalone) != stripping)
            throw new InvalidOperationException("SteamXR scripting backend or stripping changed during build");
        Debug.Log("UGEVR_STEAMXR_D3D12_BUILD backend=" + backend + " pipeline=Built-in api=D3D12");
    }
}

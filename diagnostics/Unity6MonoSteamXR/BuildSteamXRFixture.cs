using System;
using System.Reflection;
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
        var pipelineName = Environment.GetEnvironmentVariable("UGEVR_D3D12_SRP_PIPELINE");
        RenderPipelineAsset pipeline = null;
        Material marker = null;
        if (!String.IsNullOrEmpty(pipelineName))
        {
            if (pipelineName != "URP" && pipelineName != "HDRP")
                throw new InvalidOperationException("Unexpected SRP fixture");
            PlayerSettings.colorSpace = ColorSpace.Linear;
            pipeline = MakePipeline(pipelineName);
            var shader = Shader.Find(pipelineName == "URP" ? "Universal Render Pipeline/Unlit" : "HDRP/Unlit");
            if (!shader) throw new InvalidOperationException("Missing authored SRP unlit shader");
            marker = new Material(shader);
            AssetDatabase.CreateAsset(marker, "Assets/SteamXRSrpMarker.mat");
        }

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
        var fixture = new GameObject("Mono D3D12 SteamXR").AddComponent<SteamXRFixtureEntry>();
        if (pipeline) fixture.ConfigureSrp(pipelineName, pipeline, marker);
        const string scenePath = "Assets/SteamXRFixture.unity";
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new InvalidOperationException("Cannot save fixture scene");
        var result = BuildPipeline.BuildPlayer(new[]{ scenePath }, "Player/DirectSimulator.exe", target, BuildOptions.None);
        if (result.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            throw new InvalidOperationException("SteamXR fixture Player build failed");
        if (pipeline && GraphicsSettings.defaultRenderPipeline != pipeline)
            throw new InvalidOperationException("Authored SRP changed during build");
        Debug.Log("UGEVR_STEAMXR_D3D12_BUILD backend=Mono pipeline=" + (pipelineName ?? "Built-in") + " api=D3D12");
    }

    static RenderPipelineAsset MakePipeline(string pipeline)
    {
        var universal = pipeline == "URP";
        var ns = universal ? "UnityEngine.Rendering.Universal." : "UnityEngine.Rendering.HighDefinition.";
        var assembly = universal ? "Unity.RenderPipelines.Universal.Runtime" : "Unity.RenderPipelines.HighDefinition.Runtime";
        var name = universal ? "UniversalRenderPipeline" : "HDRenderPipeline";
        Type Resolve(string type) => Type.GetType(ns + type + ", " + assembly, throwOnError: true);
        var assetType = Resolve(name + "Asset");
        RenderPipelineAsset asset;
        if (universal)
        {
            var rendererType = Resolve("ScriptableRendererData");
            var renderer = ScriptableObject.CreateInstance(Resolve("UniversalRendererData"));
            AssetDatabase.CreateAsset(renderer, "Assets/SteamXRForward.asset");
            var create = assetType.GetMethod("Create", BindingFlags.Static | BindingFlags.Public,
                null, new[] { rendererType }, null);
            asset = (RenderPipelineAsset)create.Invoke(null, new object[] { renderer });
        }
        else asset = (RenderPipelineAsset)ScriptableObject.CreateInstance(assetType);
        if (!asset) throw new InvalidOperationException("Missing authored pipeline asset");
        AssetDatabase.CreateAsset(asset, "Assets/SteamXRPipeline.asset");
        GraphicsSettings.defaultRenderPipeline = asset;
        QualitySettings.renderPipeline = asset;
        var ensure = Resolve(name + "GlobalSettings").GetMethod("Ensure", BindingFlags.Static | BindingFlags.NonPublic,
            null, new[] { typeof(bool) }, null);
        if (ensure == null || !(ensure.Invoke(null, new object[] { true }) is UnityEngine.Object global) || !global)
            throw new InvalidOperationException("Missing authored pipeline global settings");
        AssetDatabase.SaveAssets();
        return asset;
    }
}

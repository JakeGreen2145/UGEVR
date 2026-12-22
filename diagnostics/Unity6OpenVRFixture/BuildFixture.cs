using System;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildFixture
{
    public static void Build()
    {
        BuildPlayer(false, false);
    }

    public static void BuildIl2Cpp()
    {
        BuildPlayer(true, false);
    }

    public static void BuildUrp() { BuildPlayer(false, true); }
    public static void BuildIl2CppUrp() { BuildPlayer(true, true); }
    public static void BuildHdrp() { BuildPlayer(false, false, true); }
    public static void BuildIl2CppHdrp() { BuildPlayer(true, false, true); }

    static void BuildPlayer(bool il2cpp, bool urp, bool hdrp = false)
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (Application.unityVersion != "6000.0.64f1") throw new Exception("Unexpected editor");
        if ((il2cpp || urp || hdrp) && (!Application.isBatchMode || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null ||
                      EditorUserBuildSettings.activeBuildTarget != target))
            throw new InvalidOperationException("Expected a Win64 build in a Null batch editor");
        PlayerSettings.productName = "UGEVR D3D12 OpenVR Fixture";
        var backend = il2cpp ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, backend);
        if (il2cpp)
            PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, ManagedStrippingLevel.Low);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D12 });
        if (GraphicsSettings.defaultRenderPipeline != null || QualitySettings.renderPipeline != null)
            throw new Exception("Expected an empty fixture project");
        if (hdrp) PlayerSettings.colorSpace = ColorSpace.Linear;
        var pipeline = hdrp ? CreateHdrp() : urp ? CreateUrp() : null;
        var plugin = (PluginImporter)AssetImporter.GetAtPath("Assets/Plugins/x86_64/UgevrUnityD3D12.dll");
        plugin.SetCompatibleWithAnyPlatform(false);
        plugin.SetCompatibleWithEditor(false);
        plugin.SetCompatibleWithPlatform(target, true);
        plugin.SetPlatformData(target, "CPU", "x86_64");
        plugin.isPreloaded = true;
        plugin.SaveAndReimport();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var fixture = new GameObject("D3D12 allocation fixture").AddComponent<FixtureEntry>();
        fixture.ConfigureBackend(il2cpp);
        if (pipeline)
        {
            var camera = new GameObject(hdrp ? "OpenVR HDRP fixture camera" : "OpenVR URP fixture camera").AddComponent<Camera>();
            camera.cullingMask = 0;
            fixture.ConfigurePipeline(pipeline, camera, hdrp);
        }
        const string scenePath = "Assets/Fixture.unity";
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new Exception("Scene save failed");
        var result = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/D3D12OpenVRFixture.exe",
                                               target, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded) throw new Exception("Fixture build failed");
        if (PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone) != backend)
            throw new InvalidOperationException("Fixture scripting backend changed during build");
        if (pipeline && (GraphicsSettings.defaultRenderPipeline != pipeline || QualitySettings.renderPipeline != pipeline))
            throw new InvalidOperationException("Authored render pipeline asset changed during build");
        if (hdrp && PlayerSettings.colorSpace != ColorSpace.Linear)
            throw new InvalidOperationException("HDRP color space changed during build");
    }

    static RenderPipelineAsset CreateUrp()
    {
        Type Resolve(string name) => Type.GetType("UnityEngine.Rendering.Universal." + name +
            ", Unity.RenderPipelines.Universal.Runtime", throwOnError: true);
        var assetType = Resolve("UniversalRenderPipelineAsset");
        var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(assetType.Assembly);
        if (package == null || package.name != "com.unity.render-pipelines.universal" || package.version != "17.0.4" ||
            package.source != UnityEditor.PackageManager.PackageSource.BuiltIn)
            throw new InvalidOperationException("Expected the editor's built-in URP 17.0.4");
        var renderer = ScriptableObject.CreateInstance(Resolve("UniversalRendererData"));
        AssetDatabase.CreateAsset(renderer, "Assets/OpenVRForward.asset");
        var create = assetType.GetMethod("Create", BindingFlags.Static | BindingFlags.Public, null,
            new[] { Resolve("ScriptableRendererData") }, null);
        var pipeline = create?.Invoke(null, new object[] { renderer }) as RenderPipelineAsset;
        if (!pipeline) throw new InvalidOperationException("Could not create the authored URP asset");
        return InstallPipeline(pipeline, FixtureEntry.UrpAssetName, Resolve("UniversalRenderPipelineGlobalSettings"));
    }

    static RenderPipelineAsset CreateHdrp()
    {
        Type Resolve(string name) => Type.GetType("UnityEngine.Rendering.HighDefinition." + name +
            ", Unity.RenderPipelines.HighDefinition.Runtime", throwOnError: true);
        var assetType = Resolve("HDRenderPipelineAsset");
        var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(assetType.Assembly);
        if (package == null || package.name != "com.unity.render-pipelines.high-definition" || package.version != "17.0.4" ||
            package.source != UnityEditor.PackageManager.PackageSource.BuiltIn)
            throw new InvalidOperationException("Expected the editor's built-in HDRP 17.0.4");
        var pipeline = ScriptableObject.CreateInstance(assetType) as RenderPipelineAsset;
        if (!pipeline) throw new InvalidOperationException("Could not create the authored HDRP asset");
        return InstallPipeline(pipeline, FixtureEntry.HdrpAssetName, Resolve("HDRenderPipelineGlobalSettings"));
    }

    static RenderPipelineAsset InstallPipeline(RenderPipelineAsset pipeline, string assetName, Type globalSettings)
    {
        pipeline.name = assetName;
        AssetDatabase.CreateAsset(pipeline, "Assets/" + assetName + ".asset");
        GraphicsSettings.defaultRenderPipeline = pipeline;
        QualitySettings.renderPipeline = pipeline;
        var ensure = globalSettings.GetMethod("Ensure",
            BindingFlags.Static | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null);
        if (!(ensure?.Invoke(null, new object[] { true }) is UnityEngine.Object settings) || !settings)
            throw new InvalidOperationException("Missing authored render pipeline global settings");
        AssetDatabase.SaveAssets();
        return pipeline;
    }
}

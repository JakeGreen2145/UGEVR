using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildPanelNavigation
{
    public static void Build()
    {
        const string scenePath = "Assets/PanelNavigation.unity";
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var fixture = new GameObject("Panel navigation fixture").AddComponent<PanelNavigationScenario>();
        fixture.PanelShader = Shader.Find("Unlit/Texture");
        fixture.HudBlendShader = Shader.Find("UI/Default");
        fixture.CaptureCoverageShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/ScreenCameraCoverage.shader");
        if (!fixture.PanelShader || !fixture.HudBlendShader || !fixture.CaptureCoverageShader || !EditorSceneManager.SaveScene(scene, scenePath))
            throw new InvalidOperationException("Could not save the standalone fixture scene.");
        PlayerSettings.productName = "UGEVR Panel Navigation Fixture";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
#pragma warning disable 618
        PlayerSettings.SetVirtualRealitySupported(BuildTargetGroup.Standalone, false);
#pragma warning restore 618
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/PanelNavigation.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Panel navigation fixture build failed.");
    }
}

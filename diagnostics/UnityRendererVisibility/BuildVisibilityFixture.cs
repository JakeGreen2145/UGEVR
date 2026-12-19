using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildVisibilityFixture
{
    public static void Build()
    {
        const string scenePath = "Assets/Visibility.unity";
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var host = new GameObject("Visibility fixture").AddComponent<VisibilityPlayerHost>();
        host.Unlit = Shader.Find("Unlit/Color");
        host.Lit = Shader.Find("Standard");
        if (!host.Unlit || !host.Lit || !EditorSceneManager.SaveScene(scene, scenePath))
            throw new InvalidOperationException("Could not prepare private visibility scene.");

        PlayerSettings.productName = "UGEVR I59 Visibility Fixture";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/I59Visibility.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Private visibility player build failed.");
    }
}

using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildDepthFixture
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1")
            throw new Exception("Unsupported Unity editor version: " + Application.unityVersion);
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var fixture = new GameObject("Matched depth fixture").AddComponent<DepthFixture>();
        fixture.copyShader = Shader.Find("Hidden/UGEVR/MatchedDepth");
        fixture.chartShader = Shader.Find("Hidden/UGEVR/DepthChart");
        if (!fixture.copyShader || !fixture.chartShader ||
            !EditorSceneManager.SaveScene(scene, "Assets/DepthFixture.unity"))
            throw new Exception("Cannot prepare matched depth fixture");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/DepthFixture.unity" },
            "Player/MatchedDepth.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded)
            throw new Exception("Cannot build matched depth fixture");
    }
}

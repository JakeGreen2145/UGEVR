using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildHeadContactGraphics
{
    public static void Build()
    {
        const string path = "Assets/HeadContactGraphics.unity";
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var fixture = new GameObject("Head contact graphics fixture").AddComponent<HeadContactGraphicsScenario>();
        fixture.PanelShader = Shader.Find("Unlit/Texture");
        fixture.WorldShader = Shader.Find("Unlit/Color");
        fixture.FadeShader = Shader.Find("Hidden/UGEVR/HeadContactWorldFade");
        if (!fixture.PanelShader || !fixture.WorldShader || !fixture.FadeShader)
            throw new InvalidOperationException("Required fixture shaders were not imported.");
        if (!EditorSceneManager.SaveScene(scene, path)) throw new InvalidOperationException("Scene save failed.");
        PlayerSettings.productName = "UGEVR Head Contact Graphics Fixture";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
#pragma warning disable 618 // Unity 2019 Built-in legacy VR setting. This fixture imports no XR package.
        PlayerSettings.SetVirtualRealitySupported(BuildTargetGroup.Standalone, false);
#pragma warning restore 618
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { path }, "Player/HeadContactGraphics.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Player build failed.");
    }
}

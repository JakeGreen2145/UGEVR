using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildExternal
{
    public static void Build()
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Unexpected editor");
        PlayerSettings.productName = "UGEVR V5 external";
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D12 });
        PlayerSettings.colorSpace = ColorSpace.Linear;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var probe = new GameObject("External projection witness").AddComponent<ExternalProbe>();
        probe.grid = AssetDatabase.LoadAssetAtPath<Shader>("Assets/FrameGrid.shader");
        if (!probe.grid || probe.grid.name != "Hidden/UGEVR/FrameGrid" ||
            !EditorSceneManager.SaveScene(scene, "Assets/External.unity")) throw new Exception("External scene");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/External.unity" },
            "Player/V5Mono.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("External build failed");
    }
}

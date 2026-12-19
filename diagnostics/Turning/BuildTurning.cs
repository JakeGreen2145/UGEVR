using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildTurning
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1" || !Application.isBatchMode
            || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            throw new InvalidOperationException("Expected Unity 2019.4.31f1 batchmode with Null graphics.");
        const string scenePath = "Assets/Turning.unity";
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Turning fixture").AddComponent<TurningScenario>();
        if (!EditorSceneManager.SaveScene(scene, scenePath))
            throw new InvalidOperationException("Could not save turning scene.");
        PlayerSettings.productName = "UGEVR Turning Fixture";
#pragma warning disable 618 // The pinned editor uses the built-in VR setting.
        PlayerSettings.SetVirtualRealitySupported(BuildTargetGroup.Standalone, false);
#pragma warning restore 618
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/Turning.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Could not build turning player.");
    }
}

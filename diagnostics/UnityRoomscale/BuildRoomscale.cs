using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildRoomscale
{
    public static void Build()
    {
        const string scenePath = "Assets/Roomscale.unity";
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Roomscale fixture").AddComponent<RoomscaleScenario>();
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new Exception("Scene save failed.");
        PlayerSettings.productName = "UGEVR Roomscale Fixture";
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/Roomscale.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Player build failed.");
    }
}

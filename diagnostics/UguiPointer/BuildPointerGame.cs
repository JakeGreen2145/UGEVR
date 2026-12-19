using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildPointerGame
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Unexpected editor");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Synthetic tests").AddComponent<PointerGame>();
        if (!EditorSceneManager.SaveScene(scene, "Assets/Pointer.unity")) throw new Exception("Scene save failed");
        PlayerSettings.productName = "UguiPointerFixture";
        PlayerSettings.runInBackground = true;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Pointer.unity" },
            "Player/Pointer.exe", BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Player build failed");
    }
}

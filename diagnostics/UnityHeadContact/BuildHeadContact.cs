using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildHeadContact
{
    public static void Build()
    {
        const string path = "Assets/HeadContact.unity";
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Head contact fixture").AddComponent<HeadContactScenario>();
        if (!EditorSceneManager.SaveScene(scene, path)) throw new Exception("Scene save failed.");
        PlayerSettings.productName = "UGEVR Head Contact Fixture";
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { path }, "Player/HeadContact.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Player build failed.");
    }
}

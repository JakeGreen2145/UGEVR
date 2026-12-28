using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildFrameScene
{
    public static void Build()
    {
        const string path = "Assets/FrameScene.unity";
        if (System.IO.Directory.Exists("Player") || System.IO.File.Exists(path))
            throw new System.InvalidOperationException("Use a fresh fixture project.");
        PlayerSettings.companyName = "UGEVR";
        PlayerSettings.productName = "FrameScene";
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 960;
        PlayerSettings.defaultScreenHeight = 540;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        Camera.main.transform.position = Vector3.zero;
        var root = new GameObject("Target");
        root.transform.position = new Vector3(0, 0, 3);
        root.AddComponent<FrameScene>();
        if (!EditorSceneManager.SaveScene(scene, path) ||
            BuildPipeline.BuildPlayer(new[] { path }, "Player/FrameScene.exe",
                BuildTarget.StandaloneWindows64, BuildOptions.None).summary.result != BuildResult.Succeeded)
            throw new System.Exception("Frame fixture build failed.");
    }
}

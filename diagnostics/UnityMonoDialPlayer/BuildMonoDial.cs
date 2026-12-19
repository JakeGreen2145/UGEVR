using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UGEVR.Examples;

public static class BuildMonoDial
{
    public static void Build()
    {
        const string scenePath = "Assets/MonoDriver.unity";
        if (File.ReadAllText("MonoDialFixture.txt").Trim() != "UGEVR-private-mono-dial-v1" ||
            Directory.Exists("Player") || File.Exists(scenePath) ||
            Application.unityVersion != "2019.4.31f1")
            throw new Exception("Expected a fresh private Mono dial project");

        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        PlayerSettings.productName = "UGEVR Mono Dial";
        PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.Mono2x);
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var root = new GameObject("Mono dial driver");
        root.AddComponent<MonoDialProbe>();
        root.AddComponent<MonoDialPlayer>();
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new Exception("Cannot save driver scene");

        var result = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/MonoDial.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.Mono2x)
            throw new Exception("Mono dial build failed");
    }
}

using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UGEVR.Examples;

// Staged under Assets/Editor only in a new disposable fixture project.
public static class BuildDial
{
    public static void Build()
    {
        if (File.ReadAllText("DialFixture.txt").Trim() != "UGEVR-private-dial-v1" ||
            Directory.Exists("Player") || File.Exists("Assets/Driver.unity"))
            throw new Exception("Expected a fresh staged fixture");
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Wrong editor");
        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "UGEVR IL2CPP Dial";
        PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(group, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Dial fixture driver").AddComponent<DialPlayer>();
        const string path = "Assets/Driver.unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new Exception("Failed to save driver scene");
        var result = BuildPipeline.BuildPlayer(new[] { path }, "Player/DialProbe.exe", target, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.IL2CPP ||
            PlayerSettings.GetManagedStrippingLevel(group) != ManagedStrippingLevel.Low ||
            !PlayerSettings.stripEngineCode) throw new Exception("IL2CPP fixture build failed");
    }
}

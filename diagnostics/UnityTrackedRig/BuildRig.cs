using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UGEVR.Examples;

public static class BuildRig
{
    public static void Build()
    {
        const string scenePath = "Assets/Driver.unity";
        if (File.ReadAllText("RigFixture.txt").Trim() != "UGEVR-private-rig-v1" ||
            Application.unityVersion != "2019.4.31f1" || File.Exists(scenePath) || Directory.Exists("Player"))
            throw new Exception("Expected a fresh private rig project");
        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        PlayerSettings.productName = "UGEVR Cooperative Rig";
        PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.Mono2x);
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var driver = new GameObject("Private rig driver");
        driver.AddComponent<RigProbe>();
        driver.AddComponent<RigPlayer>();
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new Exception("Cannot save driver");
        var build = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/Rig.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (build.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.Mono2x)
            throw new Exception("Mono rig build failed");
    }
}

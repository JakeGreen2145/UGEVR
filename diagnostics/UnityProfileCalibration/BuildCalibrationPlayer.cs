using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildCalibrationPlayer
{
    public static void Build()
    {
        const string scenePath = "Assets/ProfileCalibration.unity";
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Profile calibration fixture").AddComponent<CalibrationPlayer>();
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new InvalidOperationException("Scene save failed.");
        PlayerSettings.productName = "UGEVR Profile Calibration Fixture";
        PlayerSettings.runInBackground = true;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var report = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/ProfileCalibration.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Calibration build failed.");
    }
}

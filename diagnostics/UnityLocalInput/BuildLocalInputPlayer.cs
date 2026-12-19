using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;

public static class BuildLocalInputPlayer
{
    public static void Build()
    {
        if (PlayerSettings.GetApiCompatibilityLevel(BuildTargetGroup.Standalone) != ApiCompatibilityLevel.NET_4_6)
            throw new InvalidOperationException("Local input fixture requires the .NET 4.x API compatibility profile");

        var settings = ScriptableObject.CreateInstance<InputSettings>();
        settings.updateMode = InputSettings.UpdateMode.ProcessEventsInDynamicUpdate;
        settings.supportedDevices = new[] { LocalInputProbe.DisabledNativeLayout };
        settings.defaultDeadzoneMin = .125f;
        settings.defaultDeadzoneMax = .875f;
        AssetDatabase.CreateAsset(settings, "Assets/LocalInputSettings.asset");
        InputSystem.settings = settings;
        AssetDatabase.SaveAssets();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Local input probe").AddComponent<LocalInputProbe>();
        if (!EditorSceneManager.SaveScene(scene, "Assets/LocalInput.unity"))
            throw new InvalidOperationException("Unable to save local input fixture scene");

        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var result = BuildPipeline.BuildPlayer(new[] { "Assets/LocalInput.unity" },
            "Player/LocalInput.exe", BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Local input player build failed");
    }
}

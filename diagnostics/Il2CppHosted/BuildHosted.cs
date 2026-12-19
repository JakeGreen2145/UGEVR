using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildHosted
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Editor mismatch");
        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "Hosted Camera";
        PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(group, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
        string[] scenes = { "Assets/Initial.unity", "Assets/Next.unity" };
        for (int i = 0; i < scenes.Length; ++i)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var parent = new GameObject("Parent");
            parent.transform.position = new Vector3(10, 0, 0);
            var obj = new GameObject("Controlled camera");
            obj.tag = "MainCamera";
            obj.transform.parent = parent.transform;
            obj.transform.localPosition = new Vector3(i == 0 ? 1 : 27, 2, -3);
            obj.transform.rotation = Quaternion.Euler(0, 90, 0);
            var camera = obj.AddComponent<Camera>();
            if (i == 0) new GameObject("Scenario").AddComponent<Scenario>().original = camera;
            if (!EditorSceneManager.SaveScene(scene, scenes[i])) throw new Exception("Scene save failed");
        }
        var report = BuildPipeline.BuildPlayer(scenes, "Player/HostedCamera.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.IL2CPP)
            throw new Exception("IL2CPP build failed");
    }
}

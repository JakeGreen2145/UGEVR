using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildStackPlayer
{
    public static void Build()
    {
        BuildScene(false);
    }

    public static void BuildScene(bool universal, bool highDefinition = false)
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var probe = new GameObject("Stack probe").AddComponent<StackProbe>();
        probe.universal = universal;
        probe.highDefinition = highDefinition;
        probe.shader = Shader.Find(highDefinition ? "HDRP/Unlit" :
            universal ? "Universal Render Pipeline/Unlit" : "Unlit/Color");
        if (!probe.shader || !EditorSceneManager.SaveScene(scene, "Assets/Stack.unity"))
            throw new System.Exception("Unable to prepare camera stack scene");
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        var result = BuildPipeline.BuildPlayer(new[] {"Assets/Stack.unity"}, "Player/Stack.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded)
            throw new System.Exception("Camera stack player build failed");
    }
}

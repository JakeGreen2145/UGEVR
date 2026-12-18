using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildOpenXRProbe
{
    public static void Build()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var probe = new GameObject("OpenXR controlled probe").AddComponent<OpenXRProbe>();
        probe.shader = Shader.Find("Unlit/Color");
        if (!probe.shader || !EditorSceneManager.SaveScene(scene, "Assets/Probe.unity"))
            throw new System.Exception("Cannot prepare controlled scene");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var result = BuildPipeline.BuildPlayer(new[] { "Assets/Probe.unity" }, "Player/Probe.exe",
            target, BuildOptions.None);
        if (result.summary.result != BuildResult.Succeeded)
            throw new System.Exception("Controlled player build failed");
    }
}

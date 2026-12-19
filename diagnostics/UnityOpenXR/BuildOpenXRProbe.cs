using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildOpenXRProbe
{
    public static void Build()
    {
        var args = System.Environment.GetCommandLineArgs();
        bool depth = System.Array.IndexOf(args, "-ugevrBuildDepth") >= 0;
        if (depth && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            throw new System.InvalidOperationException("Matched depth requires a graphical D3D11 editor.");
        int color = System.Array.IndexOf(args, "-ugevrBuildColor");
        if (color >= 0)
        {
            string space = args[color + 1];
            if (space != "Linear" && space != "Gamma") throw new System.Exception("Bad probe color space");
            PlayerSettings.colorSpace = space == "Linear" ? ColorSpace.Linear : ColorSpace.Gamma;
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var probe = new GameObject("OpenXR controlled probe").AddComponent<OpenXRProbe>();
        probe.shader = Shader.Find(color >= 0 ? "Hidden/UGEVR/ProbeColor" : "Unlit/Color");
        if (depth) probe.CheckDepthShader();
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

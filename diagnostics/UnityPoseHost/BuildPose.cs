using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildPose
{
    public static void Build()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Pose SDK").AddComponent<PoseProbe>();
        if (!EditorSceneManager.SaveScene(scene, "Assets/Probe.unity"))
            throw new System.Exception("Cannot save probe");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "UGEVR Pose Probe";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Probe.unity" }, "Player/PoseProbe.exe",
            target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new System.Exception("Build failed");
    }
}

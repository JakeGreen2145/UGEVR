using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildAlternatingEyes
{
    public static void Build()
    {
        System.IO.Directory.CreateDirectory("Assets/Resources");
        var shader = Shader.Find("Unlit/Color");
        if (!shader) throw new System.Exception("Cannot find marker shader");
        var marker = new Material(shader) { color = Color.red };
        AssetDatabase.CreateAsset(marker, "Assets/Resources/AlternatingMarker.mat");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Alternating eye readback").AddComponent<AlternatingEyesProbe>();
        if (!EditorSceneManager.SaveScene(scene, "Assets/Probe.unity"))
            throw new System.Exception("Cannot save probe");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "UGEVR Alternating Eyes Probe";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Probe.unity" }, "Player/AlternatingEyesProbe.exe",
            target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new System.Exception("Build failed");
    }
}

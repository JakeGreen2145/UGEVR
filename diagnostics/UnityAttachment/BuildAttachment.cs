using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildAttachment
{
    public static void Build()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var probe = new GameObject("Probe").AddComponent<AttachmentProbe>();
        probe.shader = Shader.Find("Unlit/Color");
        if (!probe.shader || !EditorSceneManager.SaveScene(scene, "Assets/Attachment.unity"))
            throw new System.Exception("Cannot prepare fixture");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "UGEVR Attachment Probe";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Attachment.unity" }, "Player/AttachmentProbe.exe",
            target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new System.Exception("Build failed");
    }
}

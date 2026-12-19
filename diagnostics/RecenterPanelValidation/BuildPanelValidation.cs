using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildPanelValidation
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Editor version mismatch");
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "PanelValidation";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.runInBackground = true;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var camera = new GameObject("Validation camera").AddComponent<Camera>();
        camera.tag = "MainCamera";
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        camera.allowHDR = false;
        camera.allowMSAA = false;
        var game = new GameObject("Independent gameplay input").AddComponent<PanelValidationGame>();
        var shader = Shader.Find("Unlit/Texture");
        if (!shader) throw new Exception("Unlit/Texture missing in editor");
        game.shaderReference = new Material(shader);
        AssetDatabase.CreateAsset(game.shaderReference, "Assets/PanelShaderReference.mat");
        if (!EditorSceneManager.SaveScene(scene, "Assets/PanelValidation.unity"))
            throw new Exception("Scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/PanelValidation.unity" },
            "Player/PanelValidation.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Player build failed");
    }
}

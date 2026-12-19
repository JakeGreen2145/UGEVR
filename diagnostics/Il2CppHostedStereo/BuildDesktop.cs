using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildDesktop
{
    public static void Build()
    {
        if (Application.unityVersion != "2019.4.31f1" ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            throw new Exception("Requires the 2019.4.31f1 D3D11 editor");
        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "Desktop Color Chart";
        PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(group, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var desktop = new GameObject("Desktop").AddComponent<Camera>();
        desktop.tag = "MainCamera";
        desktop.clearFlags = CameraClearFlags.SolidColor;
        desktop.backgroundColor = Color.black;
        desktop.nearClipPlane = .05f;
        desktop.farClipPlane = 10;
        desktop.allowHDR = desktop.allowMSAA = false;
        var shader = Shader.Find("Unlit/Color");
        if (!shader || !shader.isSupported) throw new Exception("Unlit/Color unavailable");
        var material = new Material(shader) { color = Color.white };
        AssetDatabase.CreateAsset(material, "Assets/White.mat");
        var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        marker.name = "White square";
        marker.transform.position = new Vector3(0, 0, .4f);
        marker.transform.localScale = new Vector3(.08f, .08f, .01f);
        marker.GetComponent<Renderer>().sharedMaterial = material;
        var check = desktop.gameObject.AddComponent<DesktopCheck>();
        check.square = marker.transform;
        if (!EditorSceneManager.SaveScene(scene, "Assets/Chart.unity"))
            throw new Exception("Scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Chart.unity" },
            "Player/HostedCamera.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.IL2CPP)
            throw new Exception("IL2CPP build failed");
    }
}

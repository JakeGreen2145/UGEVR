using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildAlternatingEyes
{
    public static void Build()
    {
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            throw new InvalidOperationException("The alternating-eye fixture requires a D3D11 editor build.");
        var shader = Shader.Find("Unlit/Color");
        if (!shader || !shader.isSupported)
            throw new InvalidOperationException("The editor cannot compile the marker shader.");

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var material = new Material(shader) { color = Color.red };
        if (material.passCount <= 0)
            throw new InvalidOperationException("The editor marker material has no passes.");
        AssetDatabase.CreateAsset(material, "Assets/AlternatingMarker.mat");
        var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        marker.name = "Serialized moving marker";
        marker.transform.localScale = new Vector3(0.2f, 0.25f, 0.2f);
        marker.GetComponent<Renderer>().sharedMaterial = material;
        var probe = new GameObject("Alternating eye readback").AddComponent<AlternatingEyesProbe>();
        var serialized = new SerializedObject(probe);
        serialized.FindProperty("marker").objectReferenceValue = marker;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        if (!EditorSceneManager.SaveScene(scene, "Assets/Probe.unity"))
            throw new InvalidOperationException("Cannot save probe");
        Debug.Log("ALT_BUILD_SHADER " + SystemInfo.graphicsDeviceType + " " + shader.name + " " + material.passCount);
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.productName = "UGEVR Alternating Eyes Probe";
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D11 });
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Probe.unity" }, "Player/AlternatingEyesProbe.exe",
            target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Build failed");
    }
}

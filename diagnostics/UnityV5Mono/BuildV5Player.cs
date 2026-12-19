using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildV5Player
{
    public static void Build()
    {
        const BuildTarget target = BuildTarget.StandaloneWindows64;
        if (Application.unityVersion != "2019.4.31f1") throw new Exception("Unexpected editor");
        PlayerSettings.productName = "UGEVR V5 Mono";
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, new[] { GraphicsDeviceType.Direct3D12 });
        PlayerSettings.colorSpace = ColorSpace.Linear;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var observer = new GameObject("V5 camera observer").AddComponent<V5PlayerProbe>();
        var chart = GameObject.CreatePrimitive(PrimitiveType.Quad);
        chart.transform.position = new Vector3(0, 0, 1);
        chart.transform.localScale = new Vector3(.25f, .25f, 1);
        var args = Environment.GetCommandLineArgs();
        bool msaa = Array.IndexOf(args, "-v5FixtureMSAA4x") >= 0 ||
                    Array.IndexOf(args, "-v5FixtureMSAA4xRecovery") >= 0;
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Resolve4x.shader");
        if (msaa != (shader != null) || (msaa && shader.name != "Hidden/UGEVR/Resolve4x"))
            throw new Exception("Unexpected sample shader profile");
        var material = new Material(msaa ? shader : Shader.Find("Unlit/Color"));
        if (!msaa) material.color = Color.white;
        AssetDatabase.CreateAsset(material, "Assets/Chart.mat");
        chart.GetComponent<Renderer>().sharedMaterial = material;
        observer.chart = chart;
        bool small = Array.IndexOf(args, "-v5FixtureGrid75") >= 0;
        bool large = Array.IndexOf(args, "-v5FixtureGrid125") >= 0;
        observer.uprightScene = Array.IndexOf(args, "-v5FixtureUpright") >= 0;
        bool symmetric = Array.IndexOf(args, "-v5FixtureOptics") >= 0;
        if (symmetric && observer.uprightScene) throw new Exception("Mixed optics profile");
        observer.opticsScene = symmetric || observer.uprightScene;
        if (observer.opticsScene)
        {
            if (small || large || msaa) throw new Exception("Mixed optics profile");
            // World-space quads. The nearer center shows twice the IPD disparity.
            var centers = new[] { new Vector3(0, 0, .5f), new Vector3(-.8125f, 0, 1),
                new Vector3(.8125f, 0, 1), new Vector3(0, -.4375f, 1), new Vector3(0, .4375f, 1) };
            // Only the upper quad moves. Keep the historical Optics scene symmetric.
            if (observer.uprightScene) centers[4].x = .1875f;
            for (int i = 0; i < centers.Length; ++i)
            {
                var marker = i == 0 ? chart : UnityEngine.Object.Instantiate(chart);
                marker.transform.position = centers[i];
                float size = centers[i].z / 16;
                marker.transform.localScale = new Vector3(size, size, 1);
            }
        }
        if (small || large)
        {
            if (msaa || (small && large)) throw new Exception("Mixed grid profile");
            observer.gridScaleMilli = small ? 750 : 1250;
            // At unit depth all strip edges land on exact pixel boundaries.
            for (int i = -5; i <= 5; ++i)
            {
                var strip = i == -5 ? chart : UnityEngine.Object.Instantiate(chart);
                strip.transform.position = new Vector3(i * .25f + .0625f, 0, 1);
                strip.transform.localScale = new Vector3(.0625f, 1, 1);
            }
            for (int i = 0; i < 6; ++i)
            {
                var strip = UnityEngine.Object.Instantiate(chart);
                strip.transform.position = new Vector3(0, .46875f - i * .1875f, 1);
                strip.transform.localScale = new Vector3(3, .0625f, 1);
            }
        }
        if (!EditorSceneManager.SaveScene(scene, "Assets/V5Player.unity")) throw new Exception("Scene save failed");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/V5Player.unity" },
            "Player/V5Mono.exe", target, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("V5Player build failed");
    }
}

using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UGEVR.Examples;

public static class BuildRig
{
    public static void Build() { Create(false); }
    public static void BuildIl2Cpp() { Create(true); }

    static void Create(bool aot)
    {
        const string scenePath = "Assets/Driver.unity";
        string marker = aot ? "UGEVR-private-rig-il2cpp-v1" : "UGEVR-private-rig-v1";
        if (File.ReadAllText("RigFixture.txt").Trim() != marker ||
            File.Exists("Assets/PoseClient.cs") != aot || File.Exists("Assets/Plugins/UGEVR.Pose.dll") == aot ||
            Application.unityVersion != "2019.4.31f1" || File.Exists(scenePath) || Directory.Exists("Player"))
            throw new Exception("Expected a fresh private rig project");
        const BuildTargetGroup group = BuildTargetGroup.Standalone;
        PlayerSettings.productName = "UGEVR Cooperative Rig";
        var backend = aot ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x;
        PlayerSettings.SetScriptingBackend(group, backend);
        if (aot) {
            PlayerSettings.SetManagedStrippingLevel(group, ManagedStrippingLevel.Low);
            PlayerSettings.stripEngineCode = true;
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var driver = new GameObject("Private rig driver");
        driver.AddComponent<RigProbe>();
        driver.AddComponent<RigPlayer>();
        if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new Exception("Cannot save driver");
        var build = BuildPipeline.BuildPlayer(new[] { scenePath }, "Player/Rig.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (build.summary.result != BuildResult.Succeeded ||
            PlayerSettings.GetScriptingBackend(group) != backend ||
            (aot && (PlayerSettings.GetManagedStrippingLevel(group) != ManagedStrippingLevel.Low ||
                     !PlayerSettings.stripEngineCode)))
            throw new Exception("Rig build failed or backend settings changed");
    }
}

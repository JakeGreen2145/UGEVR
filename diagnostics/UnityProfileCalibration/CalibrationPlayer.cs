using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public sealed class CalibrationPlayer : MonoBehaviour
{
    CalibrationScenario fixture;
    bool cleanQuitRequested;

    void Awake()
    {
        try
        {
            if (!Application.isBatchMode || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                throw new InvalidOperationException("Run the calibration fixture as a batch player with -nographics.");
        }
        catch (Exception error) { Fail(error); }
    }

    void Update()
    {
        try
        {
            if (fixture == null)
            {
                var scene = gameObject.scene;
                if (!scene.IsValid() || !scene.isLoaded) return;
                fixture = new CalibrationScenario(CreateCamera, camera => DestroyImmediate(camera.gameObject),
                    Application.unityVersion);
            }
            if (!fixture.Tick())
            {
                cleanQuitRequested = true;
                enabled = false;
                Application.Quit(0);
            }
        }
        catch (Exception error) { Fail(error); }
    }

    Camera CreateCamera()
    {
        var root = new GameObject("Owned calibration camera");
        if (root.scene != gameObject.scene) SceneManager.MoveGameObjectToScene(root, gameObject.scene);
        var camera = root.AddComponent<Camera>();
        camera.enabled = true;
        return camera;
    }

    void Fail(Exception error)
    {
        enabled = false;
        cleanQuitRequested = false;
        Debug.LogException(error);
        Application.Quit(2);
    }

    void OnDestroy()
    {
        if (fixture == null) return;
        if (cleanQuitRequested) fixture.Complete();
        else fixture.Dispose();
    }
}

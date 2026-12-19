using System;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class CalibrationProducer
{
    static Camera CreateCamera()
    {
        var camera = new Camera { enabled = true };
        camera.gameObject.scene = new Scene { handle = 1, Valid = true, isLoaded = true };
        return camera;
    }

    internal static void Run()
    {
        using var fixture = new CalibrationScenario(CreateCamera, camera => UnityEngine.Object.Destroy(camera), "offline-calibration");
        while (fixture.Tick()) Thread.Sleep(50);
    }
}

using System;
using System.IO;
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
        var directory = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY");
        if (!File.Exists(Path.Combine(directory, "missing-completion"))) fixture.Complete();
        if (File.Exists(Path.Combine(directory, "late-failure"))) Environment.ExitCode = 17;
    }
}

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
        Camera pending = null;
        int creates = 0;
        using var fixture = new CalibrationScenario(() =>
        {
            var camera = CreateCamera();
            if (++creates == 1)
            {
                pending = camera;
                pending.enabled = false;
                pending.gameObject.scene = new Scene { handle = 1, Valid = true, isLoaded = false };
            }
            return camera;
        }, camera => UnityEngine.Object.Destroy(camera), "offline-calibration");
        var directory = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY");
        void RequirePending()
        {
            if (!fixture.Tick() || creates != 1 || File.Exists(Path.Combine(directory, "injector-status.yaml")) ||
                File.Exists(Path.Combine(directory, "calibration-views.tsv")))
                throw new InvalidOperationException("An unavailable first camera cannot publish a view or readiness.");
        }
        RequirePending();
        if (!File.ReadAllText(Path.Combine(directory, "first-camera-wait.txt")).Contains("sceneLoaded=False"))
            throw new InvalidOperationException("The first unavailable camera state was not retained.");
        pending.enabled = true;
        RequirePending(); // Enabled camera, scene still loading.
        pending.gameObject.scene = new Scene { handle = 1, Valid = true, isLoaded = true };
        while (fixture.Tick()) Thread.Sleep(50);
        if (!File.Exists(Path.Combine(directory, "missing-completion"))) fixture.Complete();
        if (File.Exists(Path.Combine(directory, "late-failure"))) Environment.ExitCode = 17;
    }
}

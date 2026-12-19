using System;
using UnityEngine;
using UnityEngine.Rendering;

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
            fixture = new CalibrationScenario(
                () => new GameObject("Owned calibration camera").AddComponent<Camera>(),
                camera => DestroyImmediate(camera.gameObject), Application.unityVersion);
        }
        catch (Exception error) { Fail(error); }
    }

    void Update()
    {
        try
        {
            if (fixture != null && !fixture.Tick())
            {
                cleanQuitRequested = true;
                enabled = false;
                Application.Quit(0);
            }
        }
        catch (Exception error) { Fail(error); }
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

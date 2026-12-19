using System;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class CalibrationPlayer : MonoBehaviour
{
    CalibrationScenario fixture;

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
            if (fixture != null && !fixture.Tick()) Application.Quit(0);
        }
        catch (Exception error) { Fail(error); }
    }

    void Fail(Exception error)
    {
        enabled = false;
        Debug.LogException(error);
        Application.Quit(2);
    }

    void OnDestroy()
    {
        if (fixture != null) fixture.Dispose();
    }
}

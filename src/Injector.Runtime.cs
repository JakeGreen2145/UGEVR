using System;
using System.Collections;
using Ugevr;
using UnityEngine;

// Unity owns the callback cadence. Each adapter owns its native resources
// and supplies the retirement operation for this activation.
public partial class Injector
{
    readonly EngineCallbacks callbacks = new EngineCallbacks();
    string launchId, launchDirectory;

    void Awake()
    {
        try
        {
            foveatedRendering = Config.Bind("Rendering", "FoveatedRendering", FoveatedRenderingPreset.Off,
                FoveatedRenderingConfig.Description).Value;
            eyeTracked = Config.Bind("FoveatedRendering", "EyeTracked", true,
                "Use OpenXR eye gaze when foveated rendering is enabled. Falls back to centered fixed shading. Restart required.").Value;
            gazeDirtyThreshold = Config.Bind("FoveatedRendering", "DirtyThreshold", FoveatedRenderingConfig.DefaultDirtyThreshold,
                "Minimum UV distance from the last shading-rate image center before updating it (0 to 0.1).").Value;
            launchId = RuntimeSettings.Read("UGEVR_SESSION_ID");
            launchDirectory = RuntimeSettings.Read("UGEVR_SESSION_DIRECTORY");
            frameTimeMetricsPath = RuntimeSettings.Read(FrameTimeTracker.MetricsPathEnvironmentKey);
            var args = Environment.GetCommandLineArgs();
            eyeFarClip = EyeFarClipLimit.Parse(args);
            singleViewScript = SingleViewScript.Parse(args);
            StartRuntime(args, RuntimePacing.Requested(args));
        }
        catch (Exception error) { Logger.LogError(error); }
    }

    void Update()
    {
        if (!callbacks.Update() || !callbacks.EnterWork()) return;
        try
        {
            PrepareDesktop();
            if (openXRRequested)
            {
                if (!stopXR && openXR != null) ReadOpenXrKeyboard();
            }
            else UpdateOpenVr();
        }
        catch (Exception error)
        {
            if (openXRRequested) FailStandalone(error);
            else Fail(error);
        }
        finally { callbacks.LeaveWork(); }
    }

    void LateUpdate()
    {
        D3D11VrsCamera.PumpPendingCleanup();
        if (callbacks.Running) ObserveFrameTime();
        if (openXRRequested) { PumpOpenXR(); return; }
        if (!callbacks.EnterWork()) return;
        try
        {
            TryEarlyPose();
            if (desktopSuppression == null || !desktopSuppression.Pending) return;
            // Check once without waiting or advancing the pose scheduler.
            if (!active || !runtimeReady || tracking.Paused || draining || quitting ||
                (phase != 1 && (phase != 2 || !TryReadCompletedSubmit(out _))))
                desktopSuppression.Restore();
            else desktopSuppression.BeforeDesktop(SelectCamera(), displayTransitions != null && displayTransitions.Flat);
        }
        catch (Exception error) { Fail(error); }
        finally { callbacks.LeaveWork(); }
    }

    IEnumerator EndFrames(long epoch)
    {
        var end=new WaitForEndOfFrame();
        while (callbacks.Running)
        {
            yield return end;
            if (!callbacks.EndFrame(epoch) || !callbacks.EnterWork()) yield break;
            try { Tick(); }
            catch (Exception ex) { Fail(ex); }
            finally { callbacks.LeaveWork(); }
        }
    }

    void OnApplicationPause(bool paused)
    {
        try { desktopSuppression?.SetPaused(paused); }
        catch(Exception error) { Logger.LogError(error); }
        if (!openXRRequested && dynamicEyes != null && paused)
        {
            frameTimeTracker.ResetVrPairClock();
            DisposePerformancePresets();
            resumePerformance = true;
        }
        performancePaused = paused;
    }

    void OnApplicationQuit()
    {
        try
        {
            if(orderedCloudShutdown && cloudGuard!=null) cloudGuard.PrepareForQuit();
        }
        catch(Exception error) { Logger.LogError("Ordered Outer Wilds shutdown failed: "+error); }
        finally { StopOwnedWork(); }
    }
    void OnDestroy() { StopOwnedWork(); }
    void OnEnable()
    {
        // Only a suspended OpenVR session may resume. Standalone stops
        // are terminal, even if the render thread still owes a fence.
        if (!callbacks.Resume() || !callbacks.EnterWork()) return;
        try
        {
            StartOpenVrServices();
            if (runtimeReady) StartCoroutine(EndFrames(callbacks.Epoch));
            Publish(true);
        }
        catch (Exception error) { Fail(error); }
        finally { callbacks.LeaveWork(); }
    }

    void OnDisable()
    {
        if (openXRRequested) StopOpenXR();
        else StopOpenVr(false);
    }

    void StopOpenVr(bool final)
    {
        if (callbacks.Running)
        {
            active = false;
            ClosePoseHost();
        }
        if (final) callbacks.Stop();
        else callbacks.Suspend();
    }

    void StopOwnedWork()
    {
        if (openXRRequested) StopOpenXR();
        else StopOpenVr(true);
        if (!FrameTimeTracker.DrainAsyncWrites(2000))
            Logger.LogWarning("Frame time async write pending at shutdown.");
    }
}

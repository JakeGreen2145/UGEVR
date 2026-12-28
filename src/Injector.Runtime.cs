using System;
using System.Collections;
using BepInEx.Configuration;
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
            launchId = RuntimeSettings.Read("UGEVR_SESSION_ID");
            launchDirectory = RuntimeSettings.Read("UGEVR_SESSION_DIRECTORY");
            frameTimeMetricsPath = RuntimeSettings.Read(FrameTimeTracker.MetricsPathEnvironmentKey);
            var args = Environment.GetCommandLineArgs();
            eyeFarClip = EyeFarClipLimit.Parse(args);
            singleViewScript = SingleViewScript.Parse(args);
            StartRuntime(args);
        }
        catch (Exception error) { Logger.LogError(error); }
    }

    ResolvedSession resolved;

    partial void ResolveFeatures()
    {
        var foveatedRendering = Config.Bind("Rendering", "FoveatedRendering", FoveatedRenderingPreset.Off,
            FoveatedRenderingConfig.Description).Value;
        bool eyeTracked = Config.Bind("FoveatedRendering", "EyeTracked", true,
            "Use OpenXR eye gaze when foveated rendering is enabled. Falls back to centered fixed shading. Restart required.").Value;
        float gazeDirtyThreshold = Config.Bind("FoveatedRendering", "DirtyThreshold", FoveatedRenderingConfig.DefaultDirtyThreshold,
            "Minimum UV distance from the last shading-rate image center before updating it (0 to 0.1).").Value;
        resolved = new ResolvedSession(launch, BindSrpSettings(), foveatedRendering, eyeTracked, gazeDirtyThreshold);
    }

    SrpCoordinatorConfig BindSrpSettings()
    {
        bool reuse = Config.Bind("Rendering", "EnableSrpStereoReuse", false,
            "Opt into URP/HDRP culling and shadow reuse. UGEVR_SRP_STEREO_REUSE=0 disables both.").Value;
        return SrpCoordinatorConfig.Resolve(
            Config.Bind("Rendering", "EnableSrpCoordinator", false,
                "Opt-in unified SRP stereo coordinator (dispatch chokepoint, Post-FX neutralization, shared culling, shadow reuse). Off by default.").Value,
            Config.Bind("Rendering", "SrpNeutralizePostFx", true,
                "Neutralize VR-breaking full-screen post-FX while EnableSrpCoordinator is active.").Value,
            reuse || Config.Bind("Rendering", "SrpSharedStereoCulling", false,
                "Requires a cull bridge. UGEVR_SRP_STEREO_REUSE=1 requests both reuse paths with the coordinator enabled.").Value,
            reuse || Config.Bind("Rendering", "SrpStereoShadowReuse", false,
                "Requires a shadow handoff and generation-only suppressor.").Value);
    }

    bool QuickSettingsEnabled()
    {
        return RuntimeSettings.OptIn(GamePreset.QuickSettingsEnvironmentKey) ||
            Config.Bind("Input", "EnableQuickSettings", false,
                "Open Quick Settings with F10, both OpenXR primary buttons or OpenVR left stick click + right menu.").Value;
    }

    EyeClipLimits BindEyeClips(string requested, bool gamePreset, out string report)
    {
        float configured = Config.Bind("Rendering", "EyeNearClipLimitMeters", 0f,
            "Optional upper limit for the eye near clip in meters. Zero keeps the game's plane. Smaller distances can reduce depth precision.").Value;
        return new EyeClipLimits(EyeClipLimit.Select(requested, gamePreset, configured, out report),
            eyeFarClip == null ? 0 : eyeFarClip.Meters);
    }

    ConfigEntry<float> trackingScale;
    ConfigEntry<bool> trackingTilt;

    void BindTracking()
    {
        trackingScale = Config.Bind("Tracking", "UnitsPerMeter", 1f, "Game world units per physical meter.");
        trackingTilt = Config.Bind("Tracking", "RetainGamePitchAndRoll", openXRRequested,
            "Keep game camera pitch and roll in the tracking anchor.");
        unitsPerMeter = trackingScale.Value;
        retainGameTilt = trackingTilt.Value;
        if (!(unitsPerMeter > 0 && unitsPerMeter <= float.MaxValue))
            throw new ArgumentException("UnitsPerMeter must be finite and greater than zero.");
    }

    CameraViewport BindViewport()
    {
        return CameraViewport.Parse(Config.Bind("Rendering","CameraViewport","",
            "Optional exact display,x,y,width,height in normalized desktop coordinates. Empty uses automatic selection. Restart required.").Value,
            Config.Bind("Rendering","CameraStack","",
            "Optional scene,viewmodel camera names. Requires CameraViewport and a depth-only child. Restart required.").Value);
    }

    SrpCameraPass BindCameraPass()
    {
        bool urp = Config.Bind("Rendering", "UseUniversalCameraPass", false,
            "Experimental Unity 2019.4.31f1 URP 7 base camera. Requires CameraViewport, no post-processing.").Value;
        bool hdrp = Config.Bind("Rendering", "UseHighDefinitionCameraPass", false,
            "Experimental Unity 2019.4.31f1 HDRP 7. Requires one CameraViewport and separate history cameras.").Value;
        if (!urp && !hdrp && launch.Name == SessionRoute.OpenVr) return null;
        string refusal = SessionRoute.CameraPassRefusal(launch.Name, urp, hdrp, viewport != null,
            viewport != null && viewport.Stacked, overlaySettings.CaptureOverlayCanvases || useEyeCullingMatrix ||
            restoreBorrowedCameraCurrent || useDesktopJitter || outerTaa != null);
        if (refusal.Length != 0) throw new InvalidOperationException(refusal);
        viewport.UniversalStack = urp;
        if (urp) return new UniversalCameraPass();
        return new HighDefinitionCameraPass
        {
            ResetHistoryOnFrameGap = Config.Bind("Rendering","ResetHdrpHistoryOnFrameGap",false,
                "Restart HDRP post-processing histories on private TAA cameras after missed Unity frames. Can reduce temporal smoothing and reset exposure.").Value
        };
    }

    void BindStereoHud()
    {
        overlaySettings.CaptureScreenCameraCanvases=Config.Bind("UI","CaptureScreenCameraCanvases",false,
            "Project screen-camera and overlay Canvas roots in an isolated Built-in stereo HUD pass.").Value;
        overlaySettings.OverlayPlaneMeters=Config.Bind("UI","OverlayPlaneDistanceMeters",2f,"Experimental overlay camera plane distance in physical meters; bounded by game camera clipping.").Value;
        overlaySettings.OverlayWidthMeters=Config.Bind("UI","OverlayPanelWidthMeters",1.8f,"Experimental common physical panel width; desktop aspect/layout retained independently of game FOV.").Value;
        if (openXRRequested && !overlaySettings.CaptureScreenCameraCanvases) return;
        overlaySettings.OverlayIsolationLayer=Config.Bind("UI","OverlayIsolationLayer",-1,"-1 selects an unused unnamed layer. Explicit 8..31 may borrow a named layer only while no loaded scene object, including inactive objects, occupies it.").Value;
        overlaySettings.OverlaySceneScanLimit=Config.Bind("UI","OverlaySceneScanLimit",OverlayLayerInventory.DefaultScanLimit,"Per-query object inspection bound for UI layer inventory and exclusivity. Explicit range 100000..1000000; incomplete inventories reject borrowing. Unity still allocates each complete query result.").Value;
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

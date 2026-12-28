using System;
using System.IO;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;

public partial class Injector
{
    OpenXRBuiltInOwner openXR;
    SessionRoute launch;
    bool openXRRequested { get { return launch != null && launch.Name != SessionRoute.OpenVr; } }
    bool pumpingXR, stopXR, drainingXR, restartedXR;
    ulong confirmedOpenXrGeneration, confirmedOpenXrFrame;
    static OpenXRBuiltInOwner retainedXR;
    partial void SelectFrameRuntime(string loader, string directory);
    partial void BindOpenXrPipeline(ref IOpenXRSrpEyes pipeline, ref float near, ref float far);
    partial void ValidateOpenXrHooks();
    partial void RecordFrameSubmission();
    partial void PublishFrameStatus(bool activePair, string error, bool closing);
    partial void SelectPairedActions(string[] args);
    partial void StartPairedActions();
    partial void CheckLocalActionOwner();
    partial void DeliverPairedActions(OpenXRD3D11Scheduler.Pass pass);
    partial void ClosePairedActions(bool replacing);

    // Resolve the route once. Invalid explicit OpenXR options must never
    // fall through to OpenVR, even before a native owner can be created.
    void StartRuntime(string[] args)
    {
        if (callbacks.ThreadId != 0) return;
        try
        {
            launch = new SessionRoute(args);
#if !UGEVR_V5_MONO
            SelectFrameRuntime(launch.PathToLoader, launchDirectory);
            SelectPairedActions(args);
#endif
        }
        catch (Exception error)
        {
            FailStandalone(error, true);
            ClosePairedActions(false);
            PublishFrameStatus(false, null, true);
            return;
        }
        Action<bool> retire = openXRRequested ? new Action<bool>(RetireOpenXR) : RetireOpenVr;
        if (!callbacks.BeginSession(openXRRequested, retire))
        {
            Logger.LogWarning("UGEVR duplicate startup refused. Keep one injector installation and restart the player.");
            return;
        }
        try
        {
#if UGEVR_V5_MONO
            StartV5Mono();
#else
            if (openXRRequested) StartOpenXR();
            else StartOpenVr();
#endif
        }
        catch (Exception error)
        {
            if (openXRRequested) FailStandalone(error, true);
            else Fail(error, true);
        }
        finally { callbacks.LeaveWork(); }
    }

    void StartOpenXR()
    {
        string loader = launch.PathToLoader;
        RequireStandalone(loader, Path.Combine(Path.GetDirectoryName(Application.dataPath), "UGEVR.OpenXR.dll"));
        ExistingXr.RequireInactive();
        BindPoseHost();
        IOpenXRSrpEyes pipeline = null;
        float near = 0, far = 0;
        BindOpenXrPipeline(ref pipeline, ref near, ref far);
        BindStandalonePresentation(launch.RequestPacing);
#if UGEVR_OPENXR_DEPTH
        bool warp = OpenXRSpaceWarp.Enabled(Config.Bind("Rendering", "OpenXrSpaceWarp", false,
            "Experimental OpenXR Application SpaceWarp for Built-in D3D11. Restart required.").Value,
            Environment.GetEnvironmentVariable("UGEVR_OPENXR_SPACE_WARP"));
        if (warp && (pipeline != null || !SystemInfo.supportsMotionVectors))
        {
            Logger.LogInfo("OPENXR_SPACE_WARP unavailable on this pipeline or device");
            warp = false;
        }
        openXR = new OpenXRBuiltInOwner(loader, OwnsOpenXR, 1.0, true, pipeline, launch.Depth, warp);
#else
        openXR = new OpenXRBuiltInOwner(loader, OwnsOpenXR, 1.0, true, pipeline, launch.Depth);
#endif
        openXR.CoordinatorHost = srpCoordinator;
        openXR.NearLimitMeters = near;
        openXR.FarLimitMeters = far;
        openXR.HiddenArea = BindHiddenArea(true);
        StartOpenXRServices();
        Logger.LogInfo("OpenXR D3D11 selected. Pipeline=" + (pipeline == null ? "Built-in" : "SRP") + ".");
        PublishFrameStatus(false, null, false);
    }

    void FailStandalone(Exception error, bool startup = false)
    {
        stopXR = true;
#if UGEVR_V5_MONO
        Logger.LogError((startup ? "UGEVR_V5_MONO refused " : "UGEVR_V5_MONO failed ") + error);
#else
        Logger.LogError((startup ? "OpenXR startup refused. " : "OpenXR stopped. ") + error);
#endif
        PublishFrameStatus(false, error.Message, false);
        StopOpenXR();
    }

    void RequireStandalone(string loader, string plugin)
    {
        if (retainedXR != null) throw new InvalidOperationException("Previous OpenXR drain incomplete.");
        if (IntPtr.Size != 8 || Application.platform != RuntimePlatform.WindowsPlayer ||
            Type.GetType("Mono.Runtime") == null || Application.isEditor || !String.IsNullOrEmpty(launchId))
            throw new NotSupportedException("OpenXR requires a standalone Windows x64 Mono player without an OpenVR controller session.");
        if (!File.Exists(loader) || !File.Exists(plugin))
            throw new FileNotFoundException("Missing explicit OpenXR loader or packaged runtime host.");
    }

    void BindStandalonePresentation(bool requestPacing)
    {
        BindRuntimePacing(requestPacing);
        BindDesktopSuppression();
        InitializeSrpCoordinator();
    }

    HiddenAreaMeshPass BindHiddenArea(bool xr)
    {
        var pipeline = highDefinition != null ? HiddenAreaMeshPass.Pipeline.HighDefinition :
            universal != null ? HiddenAreaMeshPass.Pipeline.Universal : HiddenAreaMeshPass.Pipeline.BuiltIn;
        return new HiddenAreaMeshPass(xr, Config.Bind("Rendering", "HiddenAreaMesh", true,
            "Pre-fill depth in lens-hidden regions when the runtime supplies an occlusion mesh. Restart required.").Value,
            message => Logger.LogInfo(message), pipeline);
    }

    void BindDesktopSuppression(bool? profile = null)
    {
        desktopSuppression = DesktopRenderSuppression.Bind((section, key, fallback, description) =>
            Config.Bind(section, key, fallback, description).Value, profile);
    }

    void BindRuntimePacing(bool requested, bool steadyState = true, int waitMs = 0, Action<bool> ownership = null)
    {
        bool automatic = Config.Bind("Rendering", "RuntimePacing", true,
            "Release desktop VSync and frame cap during stereo submission. OpenVR requires steady-state tracking unless explicitly requested.").Value;
        if (RuntimePacing.Enabled(requested, steadyState, automatic))
            runtimePacing = new RuntimePacing(waitMs,
                () => Application.targetFrameRate, value => Application.targetFrameRate = value,
                () => QualitySettings.vSyncCount, value => QualitySettings.vSyncCount = value, ownership);
    }

    void ReleasePresentation()
    {
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        ReleasePacing();
    }

    // Update can be skipped. Restore before camera ranking and CopyFrom.
    void PrepareDesktop()
    {
        if (desktopSuppression != null) desktopSuppression.BeforeUpdate();
        if (runtimePacing != null && runtimePacing.Observe())
            Logger.LogWarning("Runtime pacing yielded to a game edit until VR is re-enabled.");
    }

    bool OwnsOpenXR()
    {
        return openXRRequested && callbacks.Running && !stopXR && isActiveAndEnabled && system == null && !runtimeReady;
    }

    static bool SessionLost(Host.Status status)
    {
        // Restart.Session also covers protocol errors and lost events. Require
        // XR_SESSION_STATE_LOSS_PENDING or an explicit frame loss result.
        const int stateStage = 9, frameStage = 14; // OpenXRD3D11Session.h
        const int lossPending = 7, sessionLossPending = 3, sessionLost = -17;
        return status.RequiredRestart == Host.Restart.Session && status.LoaderError == 0 &&
            status.Generation == 0 &&
            ((status.Stage == stateStage && status.SessionState == lossPending && status.Failure == int.MinValue) ||
             (status.Stage == frameStage && (status.Failure == sessionLost || status.Failure == sessionLossPending)));
    }

    void VerifyReplacement(Host.Status loss, Host.Status status)
    {
        LogCleanup(status);
        if (!SessionLost(status) ||
            status.Stage != loss.Stage || status.Failure != loss.Failure ||
            status.SessionState != loss.SessionState || status.Tick != loss.Tick)
            throw new InvalidOperationException("OpenXR replacement refused. Restart the player.");
        ExistingXr.RequireInactive();
    }

    // Each service can request a stop, including during a pending frame.
    void TickOpenXRServices(OpenXRD3D11Scheduler.Pass pass)
    {
        if (!stopXR) DeliverPairedActions(pass);
        if (!stopXR) TickOpenXrNativeInputHost();
        if (!stopXR && openXrDepthHost != null) openXrDepthHost.Tick();
    }

    OpenXRD3D11Scheduler.Pass PumpOpenXREyes(Camera camera)
    {
        var work = new StereoFrameWork(stopXR ? null : vrsPolicy);
        try
        {
            var pass = openXR.Pump(camera);
            if (pass == OpenXRD3D11Scheduler.Pass.Submitted && !stopXR) work.Submitted();
            return pass;
        }
        finally { work.Dispose(); }
    }

    void PumpOpenXR()
    {
        if (pumpingXR || drainingXR) return;
#if UGEVR_V5_MONO
        if (v5 == null) return;
        if (stopXR) { if (v5CleanupTicks < 60) DrainOpenXR(); return; }
#else
        if (stopXR || openXR == null) return;
#endif
        if (!callbacks.EnterWork()) return;
        pumpingXR = true;
        try
        {
            PrepareDesktop();
            RefreshPerformancePresets();
#if UGEVR_V5_MONO
            PumpV5Mono();
#else
            PumpD3D11();
#endif
        }
        catch (Exception error)
        {
            if (!stopXR) FailStandalone(error);
        }
        finally
        {
            try { FinishPerformancePair(); }
            finally { pumpingXR = false; callbacks.LeaveWork(); }
        }
    }

    void PumpD3D11()
    {
        CheckLocalActionOwner();
        if (stopXR) return;
        ExistingXr.RequireInactive();
        Host.Status status;
        if (!openXR.Read(out status, true))
        {
            // Keep paired-action validation and focus-loss input neutralization
            // running even when the previous render tick wait times out.
            TickOpenXRServices(OpenXRD3D11Scheduler.Pass.Pending);
            if (runtimePacing != null) runtimePacing.Suspend();
            PublishFrameStatus(false, null, false);
            if (!stopXR && vrsPolicy != null) vrsPolicy.Tick();
            return;
        }
        if (status.State != Host.Phase.Failed)
        {
            ValidateOpenXrHooks();
            var camera = SelectCamera();
            try
            {
                // Capture prior submission identity BEFORE Pump overwrites SubmittedCamera/SubmittedSelection,
                // and confirm any asynchronously completed prior submission without suppressing yet.
                Camera priorCamera = openXR.SubmittedCamera;
                long priorSelection = openXR.SubmittedSelection;
                bool confirmedPrior = ConfirmOpenXrSubmission(status);
                var pass = PumpOpenXREyes(camera);
                TickOpenXRServices(pass);
                if (pass == OpenXRD3D11Scheduler.Pass.Submitted && !stopXR)
                {
                    PublishOpenXRPose();
                    if (stopXR) return;
                    Host.Status postStatus;
                    bool available = openXR.Read(out postStatus, false);
                    bool postRead = available && postStatus.State != Host.Phase.Failed;
                    bool confirmedCurrent = postRead && ConfirmOpenXrSubmission(postStatus);
                    bool currentOutcomeHealthy = postRead &&
                        (postStatus.LastOutcome == Host.Outcome.Submitted ||
                         postStatus.LastOutcome == Host.Outcome.Predicted);
                    // VISIBLE may render behind a dashboard. Leave desktop pacing
                    // and the desktop camera alone until focus returns.
                    const int focusedState = 5; // XR_SESSION_STATE_FOCUSED
                    bool focused = postRead && postStatus.SessionState == focusedState;
                    bool priorWhileBusy = !available && confirmedPrior &&
                        status.Generation == openXR.LastScheduled.Generation;
                    if (runtimePacing != null)
                    {
                        if ((focused && currentOutcomeHealthy) || (priorWhileBusy && status.SessionState == focusedState))
                            runtimePacing.OnValidPose();
                        else runtimePacing.Suspend();
                    }
                    PublishFrameStatus(confirmedCurrent || priorWhileBusy || (confirmedPrior && currentOutcomeHealthy), null, false);
                    if (focused && confirmedCurrent)
                    {
                        TrySuppressOpenXrDesktop(camera, postStatus.Generation);
                    }
                    else if (focused && confirmedPrior && currentOutcomeHealthy &&
                             ReferenceEquals(priorCamera, camera) &&
                             priorSelection == openXR.SubmittedSelection &&
                             status.Generation == openXR.LastScheduled.Generation)
                    {
                        TrySuppressOpenXrDesktop(camera, status.Generation);
                    }
                }
                else if (!stopXR && pass != OpenXRD3D11Scheduler.Pass.Pending)
                {
                    if (runtimePacing != null) runtimePacing.Suspend();
                    PublishFrameStatus(confirmedPrior, null, false);
                }
                if (!stopXR && vrsPolicy != null) vrsPolicy.Tick();
                return;
            }
            catch (OpenXRBuiltInOwner.ResizeRequired)
            {
                ReplaceOpenXR(status, true);
                return;
            }
            catch (OpenXRD3D11Scheduler.HostFailed failure)
            {
                status = failure.Snapshot;
            }
        }
        ReplaceOpenXR(status);
    }

    bool ConfirmOpenXrSubmission(Host.Status status)
    {
        if (openXR == null || status.State == Host.Phase.Failed || status.LastOutcome != Host.Outcome.Submitted)
            return false;
        var scheduled = openXR.LastScheduled;
        if (scheduled.Generation == 0 || scheduled.Number == 0 ||
            status.Generation != scheduled.Generation || status.Finished != scheduled.Number)
            return false;
        if (confirmedOpenXrGeneration == status.Generation && confirmedOpenXrFrame == status.Finished)
            return false;
        confirmedOpenXrGeneration = status.Generation;
        confirmedOpenXrFrame = status.Finished;
        ObserveVrPair(scheduled.DisplayTime);
        RecordFrameSubmission();
        return true;
    }

    void TrySuppressOpenXrDesktop(Camera currentCamera, ulong generation)
    {
        if (stopXR || openXR == null || desktopSuppression == null || !ViewmodelPass.BuiltIn || generation == 0)
            return;
        if (currentCamera == null || !ReferenceEquals(currentCamera, openXR.SubmittedCamera))
            return;
        desktopSuppression.AfterPair(currentCamera, openXR.SubmittedSelection, generation);
    }

    // Separate method so the lambda capturing `status` does not hoist a closure
    // display class allocation to the entry of PumpOpenXR() on every frame.
    void ReplaceOpenXR(Host.Status status, bool resize = false)
    {
        if (stopXR || restartedXR || (resize ? !openXR.ResizePending : !SessionLost(status)))
            throw new InvalidOperationException("OpenXR restart refused. Restart the player. " + status);
        restartedXR = true;
        StopOpenXRServices(true);
        PublishFrameStatus(false, null, false);
        Logger.LogInfo((resize ? "OpenXR eye size changed." : "OpenXR session lost.") + " Attempting one replacement. " + status);
        openXR = openXR.Replace(FlushOpenXR, final => {
            if (!resize) VerifyReplacement(status, final);
            else
            {
                LogCleanup(final);
                if (final.RequiredRestart != Host.Restart.None || final.LoaderError != 0 || final.Failure != int.MinValue)
                    throw new InvalidOperationException("OpenXR resize interrupted by runtime failure.");
                ExistingXr.RequireInactive();
            }
        });
        InitializePerformancePresets();
        StartOpenXRServices();
    }

    void StartOpenXRServices()
    {
        openXR.SelectTargets = SelectOpenXrTargets;
        if (desktopSuppression != null) openXR.OnCameraRelease(desktopSuppression.Restore);
        StartPairedActions();
        // An active host survives a handoff. A replaced motion transport
        // starts fresh after its action source is installed.
        InitializeOpenXrNativeInputHost();
        InitializeOpenXrDepthMotionHost();
        StartD3D11Vrs();
        StartOpenXRPoseHost();
    }

    void StopOpenXRServices(bool replacing)
    {
        confirmedOpenXrGeneration = confirmedOpenXrFrame = 0;
        DisposePerformancePresets();
        if (!replacing) FlushFrameTimeBaseline(System.Diagnostics.Stopwatch.GetTimestamp(), true);
        ReleasePresentation();
#if UGEVR_V5_MONO
        ShutdownNativeInputHost("v5_mono_stop");
        openXrInputSource = null;
#else
        StopOpenXrNativeInputHost(replacing);
        ShutdownOpenXrDepthMotionHost(replacing ? "openxr_replace" : "openxr_stop");
        StopD3D11Vrs();
        ClosePairedActions(replacing);
        if (replacing) ClosePoseHost();
#endif
    }

    void StopOpenXR()
    {
        if (callbacks.Running)
        {
            stopXR = true;
            // Revoke new SDK registrations immediately. Close lets a current
            // borrow finish before the callback gate retires the native owner.
            try { ClosePoseHost(); }
            finally { callbacks.Stop(); }
        }
        else if (callbacks.CanRetryDrain)
        {
            // A later Unity teardown may be our last chance to confirm a
            // pending native release. Never restart services or repeat a stop.
#if UGEVR_V5_MONO
            if (v5 != null) DrainOpenXR();
#else
            if (openXR != null && retainedXR == openXR) DrainOpenXR();
#endif
        }
    }

    void RetireOpenXR(bool final)
    {
        // Component disable is terminal for standalone transports. Cleanup
        // runs after any active eye, including a stop requested by a client.
        try { StopOpenXRServices(false); }
        catch (Exception error) { Logger.LogError("OpenXR service cleanup failed. " + error); }
        finally { DrainOpenXR(); }
    }

    void DrainOpenXR()
    {
        if (pumpingXR || drainingXR) return;
        drainingXR = true;
        try
        {
#if UGEVR_V5_MONO
            DrainV5Mono();
#else
            DrainD3D11();
#endif
        }
        finally { drainingXR = false; }
    }

    void DrainD3D11()
    {
        PublishFrameStatus(false, null, true);
        // A failed successor allocation can leave the previous owner drained.
        // The managed hooks still belong to this injector in that case.
        if (openXR == null || openXR.Drained)
        {
            DisposeSrpCoordinator();
            return;
        }
        // Disable/destroy may be the last callback. Keep the lease rooted if
        // the render thread cannot acknowledge shutdown before the player exits.
        retainedXR = openXR;
        try
        {
            if (!openXR.TryDrain())
            {
                FlushOpenXR();
                if (!openXR.TryDrain()) throw new InvalidOperationException("Render drain not acknowledged.");
            }
            OpenXRD3D11Host.Status status;
            if (!openXR.Read(out status)) throw new InvalidOperationException("Missing final host status.");
            retainedXR = null;
            LogCleanup(status);
        }
        catch (Exception error) { Logger.LogError("OpenXR cleanup failed. " + error); }
        finally
        {
            // Unpatch managed rendering even if native custody must be retained.
            openXR.CoordinatorHost = null;
            DisposeSrpCoordinator();
        }
    }

    void LogCleanup(Host.Status status)
    {
        Logger.LogInfo("OpenXR cleanup " + status + " color=" + status.DestroyColor +
            " space=" + status.DestroySpace + " session=" + status.DestroySession + " instance=" + status.DestroyInstance);
    }

    // A synchronous one-pixel readback orders the stop event before retirement.
    // Never spin on a render callback that Unity may still be buffering.
    static void FlushOpenXR()
    {
        var previous = RenderTexture.active;
        var target = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32);
        Texture2D pixel = null;
        try
        {
            RenderTexture.active = target;
            pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
        }
        finally
        {
            RenderTexture.active = previous;
            if (pixel) Destroy(pixel);
            RenderTexture.ReleaseTemporary(target);
        }
    }
}

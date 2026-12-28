using System;
using System.IO;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;

public partial class Injector
{
    OpenXRBuiltInOwner openXR;
    bool openXRRequested, pumpingXR, stopXR, drainingXR, restartedXR;
    ulong confirmedOpenXrGeneration, confirmedOpenXrFrame;
    static OpenXRBuiltInOwner retainedXR;
    partial void SelectFrameRuntime(string loader);
    partial void BindOpenXrPipeline(ref IOpenXRSrpEyes pipeline, ref float near, ref float far);
    partial void ValidateOpenXrHooks();
    partial void RecordFrameSubmission();
    partial void PublishFrameStatus(bool activePair, string error, bool closing);
    partial void SelectPairedActions(string loader);
    partial void StartPairedActions();
    partial void CheckLocalActionOwner();
    partial void DeliverPairedActions(OpenXRD3D11Scheduler.Pass pass);
    partial void ClosePairedActions(bool replacing);

    bool TryOpenXR(bool requestPacing = false)
    {
#if UGEVR_V5_MONO
        if (TryV5Mono()) return true;
#endif
        openXRRequested = true;
        try
        {
            string loader = OpenXRStartup.Loader(Environment.GetCommandLineArgs());
            SelectFrameRuntime(loader);
            SelectPairedActions(loader);
            if (loader == null)
            {
                openXRRequested = false;
                return false;
            }
            if (retainedXR != null) throw new InvalidOperationException("Previous OpenXR drain incomplete.");
            if (IntPtr.Size != 8 || Application.platform != RuntimePlatform.WindowsPlayer ||
                Type.GetType("Mono.Runtime") == null || Application.isEditor ||
                !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")))
                throw new NotSupportedException("OpenXR requires a standalone Windows x64 Mono player without an OpenVR controller session.");
            if (!File.Exists(loader) || !File.Exists(Path.Combine(Path.GetDirectoryName(Application.dataPath), "UGEVR.OpenXR.dll")))
                throw new FileNotFoundException("Missing explicit OpenXR loader or packaged D3D11 host.");
            ExistingXr.RequireInactive();
            BindPoseHost();
            IOpenXRSrpEyes pipeline = null;
            float near = 0, far = 0;
            BindOpenXrPipeline(ref pipeline, ref near, ref far);
            InitializeSrpCoordinator();
            openXR = new OpenXRBuiltInOwner(loader, OwnsOpenXR, 1.0, true, pipeline)
            {
                CoordinatorHost = srpCoordinator, NearLimitMeters = near, FarLimitMeters = far
            };
            openXR.HiddenArea = new HiddenAreaMeshPass(true, Config.Bind("Rendering", "HiddenAreaMesh", true,
                "Pre-fill depth in lens-hidden regions when the runtime supplies an occlusion mesh. Restart required.").Value,
                message => Logger.LogInfo(message));
            bool automatic = Config.Bind("Rendering", "RuntimePacing", true,
                "Release desktop VSync and frame cap during OpenXR D3D11 stereo submission. The runtime pacing switch overrides this setting.").Value;
            if (requestPacing || automatic)
                runtimePacing = new RuntimePacing(0,
                    () => Application.targetFrameRate, value => Application.targetFrameRate = value,
                    () => QualitySettings.vSyncCount, value => QualitySettings.vSyncCount = value);
            desktopSuppression = DesktopRenderSuppression.Bind((section, key, fallback, description) =>
                Config.Bind(section, key, fallback, description).Value);
            if (desktopSuppression != null)
                openXR.OnCameraRelease(desktopSuppression.Restore);
            StartOpenXRServices(replacing: false);
            Logger.LogInfo("OpenXR D3D11 selected. Pipeline=" + (pipeline == null ? "Built-in" : "SRP") + ", one unit per metre.");
            PublishFrameStatus(false, null, false);
        }
        catch (Exception error)
        {
            Logger.LogError("OpenXR startup refused. " + error);
            PublishFrameStatus(false, error.Message, false);
            StopOpenXR();
        }
        return true;
    }

    bool OwnsOpenXR()
    {
        return openXRRequested && !stopXR && isActiveAndEnabled && system == null && !runtimeReady;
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
#if UGEVR_V5_MONO
        if (v5Selected) { PumpV5Mono(); return; }
#endif
        if (stopXR || openXR == null || pumpingXR) return;
        pumpingXR = true;
        try
        {
            // Update can be skipped. Restore before camera ranking and CopyFrom.
            if (desktopSuppression != null) desktopSuppression.BeforeUpdate();
            if (runtimePacing != null && runtimePacing.Observe())
                Logger.LogWarning("OpenXR pacing yielded to a game edit.");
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
        catch (Exception error)
        {
            stopXR = true;
            Logger.LogError("OpenXR stopped. " + error);
            PublishFrameStatus(false, error.Message, false);
        }
        finally
        {
            pumpingXR = false;
            if (stopXR) StopOpenXR();
        }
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
        if (currentCamera == null || !ReferenceEquals(currentCamera, openXR.SubmittedCamera) ||
            !CameraLifetime.DesktopCandidate(currentCamera) || !ReferenceEquals(currentCamera, SelectCamera()))
            return;
        desktopSuppression.AfterPair(currentCamera, openXR.SubmittedSelection, generation);
        desktopSuppression.BeforeDesktop(currentCamera, false);
    }

    // Separate method so the lambda capturing `status` does not hoist a closure
    // display class allocation to the entry of PumpOpenXR() on every frame.
    void ReplaceOpenXR(Host.Status status, bool resize = false)
    {
        if (stopXR || restartedXR || (resize ? !openXR.ResizePending : !SessionLost(status)))
            throw new InvalidOperationException("OpenXR restart refused. Restart the player. " + status);
        restartedXR = true;
        confirmedOpenXrGeneration = 0;
        confirmedOpenXrFrame = 0;
        DisposePerformancePresets();
        RestoreDesktopSuppressionSafely();
        ReleasePacing();
        frameTimeTracker.ResetVrPairClock();
        if (openXrInputSource != null) openXrInputSource.Clear();
        ShutdownOpenXrDepthMotionHost("openxr_replace");
        StopD3D11Vrs();
        ClosePairedActions(true);
        ClosePoseHost();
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
        if (desktopSuppression != null) openXR.OnCameraRelease(desktopSuppression.Restore);
        StartOpenXRServices(replacing: true);
    }

    void StartOpenXRServices(bool replacing)
    {
        StartPairedActions();
        // Replacement keeps the input host, with the old action snapshot cleared.
        if (!replacing) InitializeOpenXrNativeInputHost();
        InitializeOpenXrDepthMotionHost();
        StartD3D11Vrs();
        StartOpenXRPoseHost();
    }

    void StopOpenXR()
    {
        confirmedOpenXrGeneration = 0;
        confirmedOpenXrFrame = 0;
        DisposePerformancePresets();
        FlushFrameTimeBaseline(System.Diagnostics.Stopwatch.GetTimestamp(), true);
        frameTimeTracker.ResetVrPairClock();
#if UGEVR_V5_MONO
        if (v5Selected) { StopV5Mono(); return; }
#endif
        stopXR = true;
        RestoreDesktopSuppressionSafely();
        ReleasePacing();
        ShutdownNativeInputHost("openxr_stop");
        openXrInputSource = null;
        ShutdownOpenXrDepthMotionHost("openxr_stop");
        StopD3D11Vrs();
        ClosePairedActions(false);
        ClosePoseHost();
        if (pumpingXR || drainingXR) return;
        PublishFrameStatus(false, null, true);
        // A failed successor allocation can leave the previous owner drained.
        // The managed hooks still belong to this injector in that case.
        if (openXR == null || openXR.Drained)
        {
            DisposeSrpCoordinator();
            return;
        }
        drainingXR = true;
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
            drainingXR = false;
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

using System;
using System.IO;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;

public partial class Injector
{
    OpenXRBuiltInOwner openXR;
    ResolvedSession resolved;
    bool openXRRequested { get { return resolved != null && resolved.Route.Name != SessionRoute.OpenVr; } }
    bool stopXR, restartedXR;
#if UGEVR_OPENXR_DEPTH
    int loggedOpenXrWarpState = int.MinValue;
#endif
    bool pumpingXR { get { return callbacks.Busy; } }
#if !UGEVR_V5_MONO
    static OpenXRBuiltInOwner retainedXR;
#endif
    partial void SelectFrameRuntime();
    partial void BindOpenXrPortal(ref DepthSettings depth);
    partial void StartOpenXrPortal();
    partial void StopPredictedPortal();
    partial void BindOpenXrPipeline(ref IOpenXRSrpEyes pipeline, ref EyeClipLimits clips);
    partial void InitializeOpenXrHdrpProfile(IOpenXRSrpEyes pipeline, bool preserveMotionVectors);
    partial void RestoreOpenXrHdrpSessionQuality();
    partial void DisposeOpenXrHdrpProfile();
    partial void ValidatePipeline();
    partial void RecordFrameSubmission();
    partial void PublishFrameStatus(bool activePair, string error, bool closing);
    partial void SelectPairedActions(string[] args);
    partial void StartPairedActions();
    partial void CheckLocalActionOwner();
    partial void DeliverPairedActions(OpenXRD3D11Scheduler.Pass pass);
    partial void ClosePairedActions(bool replacing);

#if !UGEVR_V5_MONO
    string[] RuntimeArguments(string[] args)
    {
        // Preserve the existing parser's strict validation of explicit paths,
        // duplicate flags, depth and action options.
        int flag = Array.FindIndex(args, 1, arg => arg.StartsWith(RuntimeDiscovery.Option, StringComparison.OrdinalIgnoreCase));
        if (flag >= 0 && (!args[flag].Equals(RuntimeDiscovery.Option, StringComparison.OrdinalIgnoreCase) ||
            (flag + 1 < args.Length && !args[flag + 1].StartsWith("-", StringComparison.Ordinal)))) return args;

        string requested = flag >= 0 ? "openxr" : Environment.GetEnvironmentVariable("UGEVR_RUNTIME");
        if (String.IsNullOrEmpty(requested))
        {
            if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")) ||
                Environment.GetEnvironmentVariable("UGEVR_FRAME_STANDALONE") == "1") return args;
            requested = Config.Bind("Rendering", "Runtime", "auto",
                "Runtime selection at startup: auto, openxr or openvr. Restart required.").Value;
        }
#if UGEVR_UNITY51
        if (flag < 0 && requested == "auto") requested = "openvr";
#endif
        string root = Path.GetDirectoryName(Application.dataPath);
        string loader = RuntimeDiscovery.Resolve(requested, root, SystemInfo.graphicsDeviceType.ToString() == "Direct3D12", null, Application.dataPath);
        if (loader == null) return args;
        var selected = new System.Collections.Generic.List<string>(args);
        if (flag < 0) selected.Add(RuntimeDiscovery.Option);
        selected.Insert(flag < 0 ? selected.Count : flag + 1, loader);
        return selected.ToArray();
    }
#endif

    // Resolve the route once. Invalid explicit OpenXR options must never
    // fall through to OpenVR, even before a native owner can be created.
    void StartRuntime(string[] args)
    {
        if (callbacks.ThreadId != 0) return;
        try
        {
#if !UGEVR_V5_MONO
            args = RuntimeArguments(args);
#endif
            var route = new SessionRoute(args);
            bool standalone = route.Name != SessionRoute.OpenVr;
#if UGEVR_UNITY51
            if (standalone) throw new NotSupportedException("Unity before 5.2 supports the D3D11 OpenVR route only.");
#endif
            Action<bool> retire = standalone ? new Action<bool>(RetireOpenXR) : RetireOpenVr;
            Func<bool> drain = standalone ? new Func<bool>(DrainOpenXR) : null;
#if UGEVR_MONO_D3D12
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D12)
            {
                retire = RetireD3D12;
                drain = DrainD3D12;
            }
#endif
            if (!callbacks.BeginSession(retire, drain, delegate {
                resolved = ResolveSession(route);
#if !UGEVR_V5_MONO
                SelectFrameRuntime();
                SelectPairedActions(args);
#endif
            }))
            {
                Logger.LogWarning("UGEVR duplicate startup refused. Keep one injector installation and restart the player.");
                return;
            }
        }
        catch (Exception error)
        {
            FailStandalone(error, true);
            ClosePairedActions(false);
            PublishFrameStatus(false, null, true);
            return;
        }
        try
        {
#if UGEVR_V5_MONO
            StartV5Mono();
#else
            if (SystemInfo.graphicsDeviceType.ToString() == "Direct3D12")
#if UGEVR_LEGACY_UNITY
                throw new NotSupportedException("Monolithic Unity players require D3D11.");
#else
                SelectD3D12();
#endif
            else if (openXRRequested) StartOpenXR();
            else StartOpenVr();
#endif
        }
        catch (Exception error)
        {
#if UGEVR_MONO_D3D12
            if (mono12 != null) FailD3D12(error, true);
            else
#endif
            if (openXRRequested) FailStandalone(error, true);
            else Fail(error, true);
        }
        finally { callbacks.LeaveWork(); }
    }

    void StartOpenXR()
    {
        string loader = resolved.Route.PathToLoader;
        RequireStandalone(loader, Path.Combine(Path.GetDirectoryName(Application.dataPath), RuntimeDiscovery.Host));
        ExistingXr.RequireInactive();
        BindPoseHost();
        IOpenXRSrpEyes pipeline = null;
        var clips = default(EyeClipLimits);
        var depth = resolved.Route.Depth;
        BindOpenXrPortal(ref depth);
        BindOpenXrPipeline(ref pipeline, ref clips);
        BindStandalonePresentation();
#if UGEVR_OPENXR_DEPTH
        string configuredWarp = Config.Bind("Rendering", "OpenXrSpaceWarp", OpenXRSpaceWarp.DefaultConfigValue,
            OpenXRSpaceWarp.ConfigDescription).Value;
        var warpMode = resolved.ResolveSpaceWarp(configuredWarp, OpenXRBuiltInOwner.SupportsWarp(pipeline), SystemInfo.supportsMotionVectors);
        InitializeOpenXrHdrpProfile(pipeline, warpMode != OpenXrSpaceWarpMode.Off);
        openXR = new OpenXRBuiltInOwner(loader, OwnsOpenXR, 1.0, true, pipeline, depth, callbacks,
            resolved.SpaceWarpConfiguredMode, resolved.SpaceWarpUnavailableReason)
        {
            CoordinatorHost = srpCoordinator, BuiltInShadows = builtInShadowReuse, ClipLimits = clips
        };
        Logger.LogInfo("OPENXR_SPACE_WARP_INIT " + openXR.ReadSpaceWarpDiagnostics().FormatSummary());
#else
        InitializeOpenXrHdrpProfile(pipeline, false);
        openXR = new OpenXRBuiltInOwner(loader, OwnsOpenXR, 1.0, true, pipeline, depth, callbacks, false)
        {
            CoordinatorHost = srpCoordinator, BuiltInShadows = builtInShadowReuse, ClipLimits = clips
        };
#endif
        openXR.HiddenArea = BindHiddenArea();
        StartOpenXRServices();
#if UGEVR_OPENXR_DEPTH
        loggedOpenXrWarpState = -1;
#endif
        Logger.LogInfo("OpenXR D3D11 selected. Pipeline=" + (pipeline == null ? "Built-in" : "SRP") + ".");
        PublishFrameStatus(false, null, false);
    }

    void FailStandalone(Exception error, bool startup = false)
    {
        stopXR = true;
        if (resolved != null) resolved.Failure(startup, error);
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
#if UGEVR_V5_MONO
        if (retainedV5 != null)
#else
        if (retainedXR != null)
#endif
            throw new InvalidOperationException("Previous OpenXR drain incomplete.");
        if (IntPtr.Size != 8 || Application.platform != RuntimePlatform.WindowsPlayer ||
            Type.GetType("Mono.Runtime") == null || Application.isEditor || !String.IsNullOrEmpty(resolved.LaunchId))
            throw new NotSupportedException("OpenXR requires a standalone Windows x64 Mono player without an OpenVR controller session.");
        if (!File.Exists(loader) || !File.Exists(plugin))
            throw new FileNotFoundException("Missing OpenXR loader or packaged runtime host.");
    }

    bool OwnsOpenXR()
    {
        return callbacks.OwnsStandalone && !stopXR && isActiveAndEnabled && system == null && !runtimeReady;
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
    }

    OpenXRD3D11Scheduler.Pass PumpOpenXREyes(Camera camera)
    {
        var work = new StereoFrameWork(stopXR ? null : vrsPolicy);
        try
        {
            var pass = openXR.Pump(camera);
            if (pass == OpenXRD3D11Scheduler.Pass.Submitted && !stopXR)
            {
                var frame = openXR.LastScheduled;
                QueueStereoPair(frame.Generation, frame.Number, ref work, frame.DisplayTime);
            }
            else if (pass == OpenXRD3D11Scheduler.Pass.Skipped) submission.Discard();
            return pass;
        }
        finally { work.Dispose(); }
    }

    void PumpOpenXR()
    {
#if UGEVR_V5_MONO
        if (v5 == null) return;
        if (stopXR) { if (v5CleanupTicks < 60) callbacks.RetryDrain(); return; }
#else
        if (stopXR || openXR == null) return;
#endif
        if (!callbacks.EnterWork()) return;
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
            finally { callbacks.LeaveWork(); }
        }
    }

#if UGEVR_OPENXR_DEPTH
    internal enum PostSubmitWarpAction { None, Pause, Fault }

    internal static PostSubmitWarpAction ClassifyPostSubmitSpaceWarp(
        bool appFocused, Host.Status preStatus, bool postAvailable, Host.Status postStatus)
    {
        const int focusedState = 5; // XR_SESSION_STATE_FOCUSED
        if (postAvailable && postStatus.State == Host.Phase.Failed)
            return PostSubmitWarpAction.Fault;
        if (!appFocused)
            return PostSubmitWarpAction.Pause;
        if (postAvailable)
            return postStatus.SessionState == focusedState ? PostSubmitWarpAction.None : PostSubmitWarpAction.Pause;
        // Normal async submission in flight: native host is busy executing the
        // stereo pair. Preserve hysteresis unless the last confirmed runtime
        // session state was already unfocused.
        return preStatus.SessionState == focusedState ? PostSubmitWarpAction.None : PostSubmitWarpAction.Pause;
    }
#endif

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
#if UGEVR_OPENXR_DEPTH
            openXR.NotifySpaceWarpPaused("frame_pending");
#endif
            if (runtimePacing != null) runtimePacing.Suspend();
            PublishFrameStatus(false, null, false);
            if (!stopXR && vrsPolicy != null) vrsPolicy.Tick();
            return;
        }
        if (status.State != Host.Phase.Failed)
        {
            ValidatePipeline();
            var camera = SelectCamera();
            try
            {
                // Capture prior submission identity BEFORE Pump overwrites SubmittedCamera/SubmittedSelection,
                // and confirm any asynchronously completed prior submission without suppressing yet.
                Camera priorCamera = openXR.SubmittedCamera;
                long priorSelection = openXR.SubmittedSelection;
                bool confirmedPrior = ConfirmOpenXrSubmission(status);
                var pass = PumpOpenXREyes(camera);
#if UGEVR_OPENXR_DEPTH
                ReportOpenXrD3D11WarpState();
#endif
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
#if UGEVR_OPENXR_DEPTH
                    var warpAction = ClassifyPostSubmitSpaceWarp(Application.isFocused, status, available, postStatus);
                    if (warpAction == PostSubmitWarpAction.Fault)
                        openXR.NotifySpaceWarpFault("host_failed");
                    else if (warpAction == PostSubmitWarpAction.Pause)
                        openXR.NotifySpaceWarpPaused("session_unfocused");
#endif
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
#if UGEVR_OPENXR_DEPTH
                    openXR.NotifySpaceWarpPaused("frame_skipped");
#endif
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

    void ReportOpenXrD3D11WarpState()
    {
#if UGEVR_OPENXR_DEPTH
        if (openXR == null || !openXR.WarpRequested) return;
        int state = openXR.WarpState;
        if (state < 0 || state == loggedOpenXrWarpState) return;
        loggedOpenXrWarpState = state;
        Logger.LogInfo(state == 0
            ? "OPENXR_SPACEWARP route=d3d11 requested=1 runtimeEnabled=0 active=0"
            : state == 1
                ? "OPENXR_SPACEWARP route=d3d11 requested=1 runtimeEnabled=1 active=0"
                : "OPENXR_SPACEWARP route=d3d11 requested=1 runtimeEnabled=1 active=1");
#endif
    }

    bool ConfirmOpenXrSubmission(Host.Status status)
    {
        if (stopXR || openXR == null || status.State == Host.Phase.Failed) return false;
        // A post-pump read can still describe the previous command buffer.
        if (status.LastOutcome != Host.Outcome.Submitted)
        {
            if (status.LastOutcome != Host.Outcome.Predicted && status.LastOutcome != Host.Outcome.Inactive)
            {
#if UGEVR_OPENXR_DEPTH
                openXR.NotifySpaceWarpFault("submission_fault");
#endif
                if (submission.Matches(status.Generation, status.Finished)) submission.Discard();
            }
            return false;
        }
        if (!CommitStereoPair(status.Generation, status.Finished)) return false;
#if UGEVR_OPENXR_DEPTH
        openXR.PollSpaceWarpOutcome();
#endif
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
        StartOpenXRServices();
#if UGEVR_OPENXR_DEPTH
        loggedOpenXrWarpState = openXR.WarpRequested ? -1 : -2;
#endif
    }

    void StartOpenXRServices()
    {
        StartOpenXrPortal();
        openXR.SelectTargets = SelectOpenXrTargets;
        openXR.SelectSubRect = SelectOpenXrSubRect;
        if (desktopSuppression != null) openXR.OnCameraRelease(desktopSuppression.Restore);
        StartPairedActions();
        // An active host survives a handoff. A replaced motion transport
        // starts fresh after its action source is installed.
        StartFrameServices(InitializeOpenXrNativeInputHost);
        StartAgentXr();
        StartOpenXRPoseHost();
    }

    void StopOpenXRServices(bool replacing)
    {
        StopPredictedPortal();
        if (!replacing) FlushFrameTimeBaseline(System.Diagnostics.Stopwatch.GetTimestamp(), true);
        if (replacing) RestoreOpenXrHdrpSessionQuality();
        else DisposeOpenXrHdrpProfile();
        StopAgentContext();
        RetireFrameServices();
#if UGEVR_V5_MONO
        ShutdownNativeInputHost("v5_mono_stop");
#else
        StopOpenXrNativeInputHost(replacing);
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
        else callbacks.RetryDrain();
    }

    void RetireOpenXR(bool final)
    {
        // Component disable is terminal for standalone transports. Cleanup
        // runs after any active eye, including a stop requested by a client.
        try { StopOpenXRServices(false); }
        catch (Exception error) { Logger.LogError("OpenXR service cleanup failed. " + error); }
    }

#if !UGEVR_V5_MONO
    bool DrainOpenXR()
    {
        PublishFrameStatus(false, null, true);
        // A failed successor allocation can leave the previous owner drained.
        // The managed hooks still belong to this injector in that case.
        if (openXR == null || openXR.Drained)
        {
            DisposeOpenXrHdrpProfile();
            DisposeSrpCoordinator();
            return true;
        }
        // Disable/destroy may be the last callback. Keep the lease rooted if
        // the render thread cannot acknowledge shutdown before the player exits.
        retainedXR = openXR;
        try
        {
            var status = openXR.DrainWithFlush(FlushOpenXR);
            retainedXR = null;
            LogCleanup(status);
            return true;
        }
        catch (Exception error)
        {
            Logger.LogError("OpenXR cleanup failed. " + error);
            return false;
        }
        finally
        {
            // Unpatch managed rendering even if native custody must be retained.
            openXR.CoordinatorHost = null;
            openXR.BuiltInShadows = null;
            DisposeOpenXrHdrpProfile();
            DisposeSrpCoordinator();
        }
    }
#endif

    void LogCleanup(Host.Status status)
    {
        Logger.LogInfo("OpenXR cleanup " + status + " color=" + status.DestroyColor +
            " space=" + status.DestroySpace + " session=" + status.DestroySession + " instance=" + status.DestroyInstance);
#if UGEVR_OPENXR_DEPTH
        if (openXR != null)
            Logger.LogInfo("OPENXR_SPACE_WARP_SUMMARY " + openXR.ReadSpaceWarpDiagnostics().FormatSummary());
#endif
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

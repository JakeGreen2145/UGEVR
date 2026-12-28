using System;
using System.IO;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;

public partial class Injector
{
    OpenXRBuiltInOwner openXR;
    OpenXrNativeInputControllerSource openXrInputSource;
    internal IOpenXrHapticsOutput OpenXrHapticsOutput { get; set; }
    internal ISixDofPoseSource OpenXrSixDofPoseFeed { get; set; }
    OpenXrDepthMotionRuntimeHost openXrDepthHost;
    D3D12FoveatedVrsRuntimeHost openXrVrsHost;
    SrpVrsPolicyWiring openXrVrsPolicyWiring;
    bool openXRRequested, pumpingXR, stopXR, drainingXR, restartedXR;
    static OpenXRBuiltInOwner retainedXR;
    partial void SelectPairedActions(string loader);
    partial void StartPairedActions();
    partial void CheckLocalActionOwner();
    partial void DeliverPairedActions(OpenXRD3D11Scheduler.Pass pass);
    partial void ClosePairedActions(bool replacing);

    bool TryOpenXR()
    {
#if UGEVR_V5_MONO
        if (TryV5Mono()) return true;
#endif
        openXRRequested = true;
        try
        {
            string loader = OpenXRStartup.Loader(Environment.GetCommandLineArgs());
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
            InitializeSrpCoordinator();
            openXR = new OpenXRBuiltInOwner(loader, OwnsOpenXR, 1.0, true) { CoordinatorHost = srpCoordinator };
            StartPairedActions();
            InitializeOpenXrNativeInputHost();
            InitializeOpenXrDepthMotionHost();
            InitializeOpenXrVrsHost();
            InitializeOpenXrVrsPolicyWiring();
            StartOpenXRPoseHost();
            Logger.LogInfo("OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre.");
        }
        catch (Exception error)
        {
            Logger.LogError("OpenXR startup refused. " + error);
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

    void PumpOpenXR()
    {
#if UGEVR_V5_MONO
        if (v5Selected) { PumpV5Mono(); return; }
#endif
        if (stopXR || openXR == null || pumpingXR) return;
        pumpingXR = true;
        try
        {
            CheckLocalActionOwner();
            if (stopXR) return;
            ExistingXr.RequireInactive();
            Host.Status status;
            if (!openXR.Read(out status)) return; // The render callback still owns the host.
            if (status.State != Host.Phase.Failed)
            {
                var camera = SelectCamera();
                try
                {
                    if (!stopXR && openXrVrsPolicyWiring != null) openXrVrsPolicyWiring.BeginStereoFrameWork();
                    var pass = openXR.Pump(camera);
                    if (pass == OpenXRD3D11Scheduler.Pass.Submitted) ObserveVrPair();
                    if (!stopXR) DeliverPairedActions(pass);
                    if (!stopXR) TickOpenXrNativeInputHost();
                    if (!stopXR && openXrDepthHost != null) openXrDepthHost.Tick();
                    if (!stopXR && openXrVrsPolicyWiring != null)
                    {
                        if (pass == OpenXRD3D11Scheduler.Pass.Submitted)
                            openXrVrsPolicyWiring.CompleteStereoFrameWork();
                        else
                            openXrVrsPolicyWiring.CancelStereoFrameWork();
                        openXrVrsPolicyWiring.Tick();
                    }
                    if (!stopXR && openXrVrsHost != null) openXrVrsHost.Tick();
                    if (pass == OpenXRD3D11Scheduler.Pass.Submitted && !stopXR)
                        PublishOpenXRPose();
                    return;
                }
                catch (OpenXRD3D11Scheduler.HostFailed failure)
                {
                    if (openXrVrsPolicyWiring != null) openXrVrsPolicyWiring.CancelStereoFrameWork();
                    status = failure.Snapshot;
                }
            }
            ReplaceOpenXR(status);
        }
        catch (Exception error)
        {
            stopXR = true;
            Logger.LogError("OpenXR stopped. " + error);
        }
        finally
        {
            pumpingXR = false;
            if (stopXR) StopOpenXR();
        }
    }

    // Separate method so the lambda capturing `status` does not hoist a closure
    // display class allocation to the entry of PumpOpenXR() on every frame.
    void ReplaceOpenXR(Host.Status status)
    {
        if (stopXR || restartedXR || !SessionLost(status))
            throw new InvalidOperationException("OpenXR restart refused. Restart the player. " + status);
        restartedXR = true;
        frameTimeTracker.ResetVrPairClock();
        if (openXrInputSource != null) openXrInputSource.Clear();
        ShutdownOpenXrDepthMotionHost("openxr_replace");
        ShutdownOpenXrVrsHost("openxr_replace");
        ClosePairedActions(true);
        ClosePoseHost();
        Logger.LogInfo("OpenXR session lost. Attempting one replacement. " + status);
        openXR = openXR.Replace(FlushOpenXR, final => VerifyReplacement(status, final));
        StartPairedActions();
        InitializeOpenXrDepthMotionHost();
        InitializeOpenXrVrsHost();
        InitializeOpenXrVrsPolicyWiring();
        StartOpenXRPoseHost();
    }

    void StopOpenXR()
    {
        FlushFrameTimeBaseline(System.Diagnostics.Stopwatch.GetTimestamp(), true);
        frameTimeTracker.ResetVrPairClock();
#if UGEVR_V5_MONO
        if (v5Selected) { StopV5Mono(); return; }
#endif
        stopXR = true;
        ShutdownNativeInputHost("openxr_stop");
        openXrInputSource = null;
        ShutdownOpenXrDepthMotionHost("openxr_stop");
        ShutdownOpenXrVrsHost("openxr_stop");
        ClosePairedActions(false);
        ClosePoseHost();
        if (openXR == null || pumpingXR || drainingXR || openXR.Drained) return;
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
            if (openXR != null) openXR.CoordinatorHost = null;
            DisposeSrpCoordinator();
            LogCleanup(status);
        }
        catch (Exception error) { Logger.LogError("OpenXR cleanup failed. " + error); }
        finally { drainingXR = false; }
    }

    void LogCleanup(Host.Status status)
    {
        Logger.LogInfo("OpenXR cleanup " + status + " color=" + status.DestroyColor +
            " space=" + status.DestroySpace + " session=" + status.DestroySession + " instance=" + status.DestroyInstance);
    }

    void InitializeOpenXrNativeInputHost()
    {
        if (nativeInputHost != null && !nativeInputHost.Active)
            ShutdownNativeInputHost("openxr_resume_retry");
        if (nativeInputHost != null) return;
        string configured = Config.Bind("Input", "NativeInputRouting", "disabled",
            "Opt-in universal native VR input fallback routing (disabled|gamepad|kbm|hybrid). Overridden by UGEVR_NATIVE_INPUT_ROUTING. Off by default.").Value;
        var routing = NativeInputRoutingConfig.Resolve(configured);
        if (!routing.Enabled) return;
        bool hasActionRoute = openXR != null && openXR.ActionRoute != null;
        var candidateSource = new OpenXrNativeInputControllerSource();
        NativeInputHapticsRouter hapticsRouter = null;
        if (NativeInputHapticsRouter.IsEnvOptInEnabled())
        {
            hapticsRouter = NativeInputHapticsWiring.TryCreateOpenXrRouter(
                true,
                hasActionRoute,
                OpenXrHapticsOutput,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg));
        }
        NativeInputSixDofPoseProvider sixDofProvider = null;
        if (NativeInputSixDofPoseProvider.IsEnvOptInEnabled())
        {
            sixDofProvider = NativeInputSixDofWiring.TryCreateOpenXrProvider(
                true,
                hasActionRoute,
                OpenXrSixDofPoseFeed,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg));
        }
        nativeInputHost = OpenXrNativeInputControllerSource.TryStartHost(
            routing,
            hasActionRoute,
            candidateSource,
            null,
            hapticsRouter,
            sixDofProvider,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
        openXrInputSource = nativeInputHost != null ? candidateSource : null;
        if (nativeInputHost != null)
        {
            terminalPointerRayState = default(NativeInputPointerRayState);
            ResolveControllerProfile("openxr", null);
            AttachComfortController("openxr");
            AttachWeaponMountController("openxr");
            AttachHeightCalibrator("openxr");
            AttachPointerRayRouter("openxr");
        }
    }

    void TickOpenXrNativeInputHost()
    {
        if (nativeInputHost == null || !nativeInputHost.Active) return;
        ActionPair snap;
        if (openXR != null && openXR.ActionRoute != null && openXR.ActionRoute.TryReadLatestSnapshot(out snap))
        {
            openXrInputSource.UpdateFromActionValues(
                true,
                snap.DisplayTime,
                true, snap.Left.X, snap.Left.Y, snap.Left.Trigger, snap.Left.Squeeze, snap.Left.Primary,
                true, snap.Right.X, snap.Right.Y, snap.Right.Trigger, snap.Right.Squeeze, snap.Right.Primary);
        }
        else if (openXrInputSource != null)
        {
            openXrInputSource.Clear();
        }
        bool activeFocused = !stopXR && isActiveAndEnabled && Application.isFocused;
        nativeInputHost.Tick(Time.unscaledDeltaTime, activeFocused, NativeInputSixDofFlags.None);
    }

    void InitializeOpenXrDepthMotionHost()
    {
        if (openXrDepthHost != null) return;
        if (!OpenXrDepthMotionBridge.IsEnvOptInEnabled()) return;
        // Built-in D3D11 OpenXR does not yet expose a raw ID3D11Device* or
        // SpaceWarp extension negotiation to managed code; pass honest
        // prerequisites so TryStart fails closed with an explicit diagnostic.
        var prerequisites = new OpenXrDepthMotionPrerequisites
        {
            BackendApi = OpenXrDepthBackendApi.D3D11,
            NativeDevice = IntPtr.Zero,
            DepthExtensionEnabled = false,
            SpaceWarpExtensionEnabled = false,
            ExpectedWidth = 0u,
            ExpectedHeight = 0u,
            MinSceneDrawCalls = 2u,
        };
        openXrDepthHost = OpenXrDepthMotionRuntimeHost.TryStart(
            true,
            prerequisites,
            null,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void ShutdownOpenXrDepthMotionHost(string reason)
    {
        if (openXrDepthHost == null) return;
        if (openXrDepthHost.TryShutdown(1000u, reason) || !openXrDepthHost.Draining)
        {
            openXrDepthHost = null;
        }
    }

    void InitializeOpenXrVrsHost()
    {
        if (openXrVrsHost != null) return;
        if (!D3D12FoveatedVrsBridge.IsEnvOptInEnabled()) return;
        // Built-in OpenXR runs on D3D11 and does not yet expose an ID3D12Device*
        // to managed code; pass honest prerequisites so TryStart fails closed
        // with an explicit diagnostic until a D3D12 device provider is wired.
        var prerequisites = new D3D12FoveatedVrsPrerequisites
        {
            D3D12Device = IntPtr.Zero,
            Preset = 2u, // Balanced
        };
        openXrVrsHost = D3D12FoveatedVrsRuntimeHost.TryStart(
            true,
            prerequisites,
            null,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void InitializeOpenXrVrsPolicyWiring()
    {
        if (openXrVrsPolicyWiring != null) return;
        if (!SrpVrsPolicyWiring.IsEnvOptInEnabled()) return;
        openXrVrsPolicyWiring = SrpVrsPolicyWiring.TryCreate(
            true,
            srpCoordinator,
            openXrVrsHost,
            "openxr",
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void ShutdownOpenXrVrsPolicyWiring()
    {
        if (openXrVrsPolicyWiring == null) return;
        openXrVrsPolicyWiring.Dispose();
        openXrVrsPolicyWiring = null;
    }

    void ShutdownOpenXrVrsHost(string reason)
    {
        ShutdownOpenXrVrsPolicyWiring();
        if (openXrVrsHost == null) return;
        if (openXrVrsHost.TryShutdown(reason) || !openXrVrsHost.Draining)
        {
            openXrVrsHost = null;
        }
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

using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx;
using UnityEngine;
using Valve.VR;
using Ugevr;

[BepInPlugin("dev.codex.unityvrinjector", "Unity VR injector proof of concept", "0.2.0")]
public partial class Injector : BaseUnityPlugin
{
    [StructLayout(LayoutKind.Sequential)]
    struct NativeFrameDiagnostics
    {
        public uint Size;
        public uint Version;
        public ulong Generation;
        public ulong Frame;
        public ulong TextureRevision;
        public ulong CompletedPoseGeneration;
        public ulong CompletedPoseFrame;
        public ulong CompletedSubmitGeneration;
        public ulong CompletedSubmitFrame;
        public ulong CompletedDrainGeneration;
        public ulong SubmittedPairs;
        public ulong RejectedEvents;
        public int Status;
        public int PoseWaitError;
        public int LeftSubmitError;
        public int RightSubmitError;
    }

    static readonly uint NativeFrameDiagnosticsSize = (uint)Marshal.SizeOf(typeof(NativeFrameDiagnostics));

    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern void SetEyeTextures(IntPtr left, IntPtr right);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern void SetFrameState(ulong generation, ulong frameId);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern IntPtr GetRenderEventFunc();
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern IntPtr GetEyeTimingEventFunc();
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern ulong ReadEyeGpuTiming(ulong generation,[Out] double[] ms,uint length);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int GetNativeFrameDiagnostics(out NativeFrameDiagnostics output, uint size);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int WaitForPoseCompletion(ulong generation,ulong frame,int timeoutMs);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int ClaimNextPose(ulong generation,ulong frame,int timeoutMs);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern ulong GetCompletedDrainGeneration();
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern ulong BeginDeferredMirrorCapture(string left,string right,ulong generation,ulong frame);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int SetPresentHookPacingEnabled(int enabled);

    CVRSystem system;
    CVRCompositor compositor;
    sealed class TargetSet
    {
        public readonly RenderTexture[] Eyes=new RenderTexture[2];
        public readonly RenderTexture[] BeforeUi=new RenderTexture[2];
        public readonly RenderTexture[] Uncropped=new RenderTexture[2];
        public RenderTexture Opaque;
    }
    EyeTargetRecovery<TargetSet> targets;
    HiddenAreaMeshPass hiddenArea;
    IntPtr waitedLeft,waitedRight;
    float nextSizeCheck;
    RenderTexture[] eyes { get { return targets.Current.Eyes; } }
    RenderTexture[] beforeUiEyes { get { return targets.Current.BeforeUi; } }
    RenderTexture[] uncroppedUiEyes { get { return targets.Current.Uncropped; } }
    RenderTexture opaqueLeft { get { return targets.Current.Opaque; } }
    bool captureBeforeUi;
    bool captureUncroppedUi;
    bool captureEyeHierarchy;
    readonly PanelCoverage[] copiedPanels={new PanelCoverage(),new PanelCoverage()};
    readonly PanelCoverage panelCheck=new PanelCoverage();
    bool captureNearbyRenderers;
    bool captureOpaqueLeft;
    string renderScale;
    readonly OverlayCanvasScope.RectBuffer overlayRects=new OverlayCanvasScope.RectBuffer();
    readonly CameraState pairCameraState=new CameraState();
    readonly CameraFieldOfViewScope pairEyeFov=new CameraFieldOfViewScope();
    readonly EyeCaptureWriter captureWriter = new EyeCaptureWriter();
    const int SubmitAndWaitForNextPose=6;
    bool earlyPose,mirrorQueued,steadyStatePose,handoffQueued,claimHandoff;
    int handoffUnityFrame;
    long handoffQueuedAt;
    bool poseWaitSpent;
    int poseCompletionWaitMs;
    RuntimePacing runtimePacing;
    int poseWaitAttempts,poseWaitHits;
    double poseWaitTotalMs;
    int poseRequestFrame;
    readonly TrackedDevicePose_t[] poses=new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    readonly TrackedDevicePose_t[] gamePoses=new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    TrackingOrigin origin { get { return poseCommands.Origin; } }
    CameraOffset[] cameraSlots;
    BaseCameraMotion baseMotion;
    readonly TrackingReacquisition tracking=new TrackingReacquisition(5);
    InjectorSession session;
    KeyboardEProbe inputProbe;
    HierarchyInventoryProbe hierarchyProbe;
    string cameraSnapshot;
    System.Threading.Thread cameraSnapshotOwner;
    string cameraSnapshotDirectory;

    void SnapshotCamera(Camera camera)
    {
        string request = cameraSnapshot;
        cameraSnapshot = null;
        try
        {
            var identity = request.Split('|');
            if (identity.Length != 2) throw new FormatException("Invalid snapshot identity.");
            var browser = new AuthoringBrowser(cameraSnapshotOwner, true);
            string yaml;
            var status = browser.Snapshot(new[] { camera.gameObject }, identity[0], identity[1], out yaml);
            if (status == AuthoringStatus.Complete)
            {
                string path = Path.Combine(cameraSnapshotDirectory, "camera-objects.yaml");
                string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                try
                {
                    using (file)
                    {
                        byte[] data = System.Text.Encoding.ASCII.GetBytes(yaml);
                        file.Write(data, 0, data.Length);
                    }
                    File.Move(staging, path);
                }
                finally { if (File.Exists(staging)) File.Delete(staging); }
            }
            Logger.LogInfo("CAMERA_SNAPSHOT " + status);
        }
        catch (Exception error) { Logger.LogWarning("CAMERA_SNAPSHOT failed " + error.GetType().Name); }
    }
    EngineEInputExperiment engineInputExperiment;
    GamepadDiagnosticBinding gamepadBinding;
    bool allowDualResume;
    string gamepadDiagnosticProfile;
    RewiredInputDiagnostic rewiredDiagnostic;
    RewiredFiveInputDiagnostic rewiredFiveDiagnostic;
    string rewiredDiagnosticProfile;
    Func<RewiredPairSample, bool, bool> firewatchPanelReservation;
    string rewiredStartCamera;
    string rewiredResumeCamera,rewiredLoadingCamera,rewiredConfirmCamera;
    double rewiredResumeAfter;
    bool waitForRewiredCamera, waitOnRewiredResume;
    bool gameplayGamepad;
    bool allowRewiredResume, recoverRewiredExpiry;
    long pendingCamera;
    double nextRewiredReport;
    RewiredSourceObservation rewiredSourceObservation;
    double nextRewiredSourceReport;
    bool captureRewiredSourceDetails;
    RewiredPairSourceObservation rewiredPairSourceObservation;
    double nextRewiredPairSourceReport;
    bool captureRewiredPairSourceDetails;
    bool captureRewiredPairSourceReadiness;
    RewiredPairSourceReadiness rewiredPairSourceReadiness;
    double nextPairReadinessReport;
    CameraRestorationPoseDiagnostics cameraPoseDiagnostics;
    GuardedCameraFailureDiagnostics guardedFailureDiagnostics;
    CameraPoseCaptureRequests cameraPoseCaptureRequests;
    string cameraPoseAdmissionError;
    bool captureDeleteWarning;
    bool captureInputIdentityDetails;
    ControllerIdentityCapture inputIdentityCapture;
    double nextInputReport;
    int? gamepadPauseUpdate;
    SessionCommand pending;
    Func<KeyCode, bool> getKeyDownCode;
    Func<string, bool> getKeyDown;
    Camera[] fallbackCameras = new Camera[8];
    readonly RigidPose[] pairActualEyes = new RigidPose[2];
    readonly Matrix4x4[] pairBeforeRenderProjection = new Matrix4x4[2];
    string captureRequestPath;
    IntPtr renderEvent;
    IntPtr timingEvent;
    double[] gpuTimes;
    // Main-thread observations, including scheduling between Unity callbacks.
    // A submit acknowledgement can be observed later than the native return.
    struct PairTiming
    {
        public long Start,PoseQueued,PoseObserved,Prepared,Rendered,Restored,Submitted;
        public long InventoryTicks,PanelTicks;
        public OverlayWallTiming Overlay;
        public int PoseUnityFrame,RenderUnityFrame;
        public string Report(ulong generation,ulong frame)
        {
            long observed=Stopwatch.GetTimestamp();
            double ms=1000.0/Stopwatch.Frequency;
            return "PAIR_WALL generation="+generation+" frame="+frame+
                " unityFrames="+(RenderUnityFrame-PoseUnityFrame)+
                " poseTexturesMs="+Number((PoseQueued-Start)*ms)+
                " poseToTickMs="+Number((PoseObserved-PoseQueued)*ms)+
                " prepareMs="+Number((Prepared-PoseObserved)*ms)+
                " eyesMs="+Number((Rendered-Prepared)*ms)+
                " restoreMs="+Number((Restored-Rendered)*ms)+
                " submitTexturesMs="+Number((Submitted-Restored)*ms)+
                " ackMs="+Number((observed-Submitted)*ms)+
                (Overlay==null?"":" inventoryMs="+Number(InventoryTicks*ms)+
                    " panelMs="+Number(PanelTicks*ms)+
                    " sceneWallMs="+Number(Overlay.SceneTicks*ms)+
                    " uiWallMs="+Number(Overlay.UiTicks*ms)+
                    " rectRestoreMs="+Number(Overlay.RectRestoreTicks*ms)+
                    " rectVerifyMs="+Number(Overlay.RectVerifyTicks*ms)+
                    " panelRebuildMs="+Number(Overlay.PanelRebuildTicks*ms)+
                    " restoreRebuildMs="+Number(Overlay.RestoreRebuildTicks*ms)+
                    " desktopRebuildMs="+Number(Overlay.DesktopRebuildTicks*ms));
        }
    }
    PairTiming pairTiming;
    readonly FrameTimeTracker frameTimeTracker = new FrameTimeTracker();
    string frameTimeMetricsPath;
    bool frameTimeFinalFlushed;
    ulong generation=1, frameId;
    // 0 idle, 1 waiting for render-thread pose, 2 waiting for submit callback.
    int phase, updateCount, rendered;
    readonly EngineCallbacks callbacks=new EngineCallbacks();
    int uiFailureCaptures;
    bool active=true, runtimeReady, draining, quitting;
    OuterCloudGuard cloudGuard;
    bool orderedCloudShutdown;
    readonly RenderActivity renderActivity=new RenderActivity();
    bool ownsBackground, oldBackground;
    bool capturesEnabled, retainGameTilt, disableOcclusionCulling, useEyeCullingMatrix, matchEyeFov;
    bool useDesktopJitter;
    OuterTaaAdapter outerTaa;
    bool loggedTaa;
    CameraTransformRestoration cameraTransformRestoration;
    bool allowEngineInputExperiment;
    bool captureOverlayCanvases,includeOverlayLayers;
    bool overlayAfterImageEffects;
    bool lightweightUi;
    bool loggedUiSettings;
    UiPanelClipping panelClipping;
    bool copyPanelOnly;
    bool depthSlice;
    readonly Vector3[] panelCorners=new Vector3[4];
    readonly Position[] panelPixels=new Position[4];
    int skippedSkewedPairs;
    int overlayIsolationLayer=-1,layerFailureCaptures;
    int overlaySceneScanLimit=OverlayLayerInventory.DefaultScanLimit;
    bool captureLayoutInputs;
    bool captureNativeUiState;
    bool captureUiGraphicDetails;
    int nativeUiRendererLimit=NativeUiStateDiagnostics.DefaultRendererLimit;
    bool compareHierarchyInventory;
    bool flushDesktopLayoutBeforeBorrow;
    bool restoreBorrowedCameraCurrent;
    string layoutInputRootRectIds;
    Camera overlayCamera;
    double overlayPlaneMeters;
    double overlayWidthMeters;
    EyeBodyFilter eyeBodyFilter;
    bool refineEyePosition, refineEyeView;
    float eyeNearClipLimitMeters;
    EyeFarClipLimit eyeFarClip;
    SingleViewScript singleViewScript;
    bool farClipReported;
    EyeShadowDistance eyeShadows;
    EyeHdrOverride eyeHdr;
    EyeJitterScope eyeJitter;
    RootEyeCamera rootEye;
    string fullViewCanvas;
    double unitsPerMeter;
    string bitmapDir;
    string evidenceDir, trackingDiagnostic;
    readonly PoseCommands poseCommands=new PoseCommands();
    float phaseStarted, nextReport, lastSubmittedAt;
    CameraLifetime cameras;
    DesktopRenderSuppression desktopSuppression;
    CameraViewport viewport;
    UniversalCameraPass universal;
    HighDefinitionCameraPass highDefinition;
    SrpCoordinatorRuntimeHost srpCoordinator;
    SrpStereoReuseInstaller srpStereoReuse;
    NativeInputRuntimeHost nativeInputHost;
    NativeInputPointerRayState terminalPointerRayState;
    NativeInputControllerBindingsProfile controllerProfileCatalog;
    NativeInputControllerProfileState controllerProfileState;
    OpenVrSixDofPoseAdapter openVrSixDofAdapter;
    D3D11VrsCamera openVrVrsHost;
    SrpVrsPolicyWiring openVrVrsPolicyWiring;
    ulong submittedPairs;
    readonly SpectatorOutput spectator = new SpectatorOutput();
    BepInEx.Configuration.ConfigEntry<SpectatorEye> desktopEye;
    BepInEx.Configuration.ConfigEntry<SpectatorSource> desktopOrientation;
    SpectatorStatus desktopStatus;
    bool desktopFailed;
    SpectatorEye profileEye;
    SpectatorSource profileOrientation;

    void InitializeSrpCoordinator()
    {
        if (srpCoordinator != null) return;
        bool enableSrpStereoReuse = SrpStereoReuseInstaller.ResolveReuseEnabled(
            Config.Bind("Rendering", "EnableSrpStereoReuse", false,
                "Opt-in automatic URP/HDRP Harmony stereo reuse hooks (shadow pass suppression & single-context shared culling). Overridden by UGEVR_SRP_STEREO_REUSE=1/0.").Value);
        var srpConfig = SrpCoordinatorConfig.Resolve(
            Config.Bind("Rendering", "EnableSrpCoordinator", false,
                "Opt-in unified SRP stereo coordinator (dispatch chokepoint, Post-FX neutralization, shared culling, shadow reuse). Off by default.").Value,
            Config.Bind("Rendering", "SrpNeutralizePostFx", true,
                "Neutralize VR-breaking full-screen post-FX while EnableSrpCoordinator is active.").Value,
            enableSrpStereoReuse || Config.Bind("Rendering", "SrpSharedStereoCulling", false,
                "Requires a cull bridge. UGEVR_SRP_STEREO_REUSE=1 requests both reuse paths with the coordinator enabled.").Value,
            enableSrpStereoReuse || Config.Bind("Rendering", "SrpStereoShadowReuse", false,
                "Requires a shadow handoff and generation-only suppressor.").Value);
        if (srpConfig.Enabled)
        {
            bool isStacked = viewport!=null && viewport.Stacked;
            srpStereoReuse = SrpStereoReuseInstaller.TryInstall(
                srpConfig,
                enableSrpStereoReuse,
                isStacked,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg));
            srpCoordinator = SrpCoordinatorRuntimeHost.CreateForInjector(
                srpConfig,
                msg => Logger.LogWarning(msg),
                msg => Logger.LogInfo(msg), isStacked);
            if (highDefinition != null) highDefinition.CoordinatorHost = srpCoordinator;
            Logger.LogInfo("SRP_COORDINATOR_ENABLED postFx=" + srpConfig.NeutralizePostFx +
                " sharedCulling=" + srpConfig.SharedStereoCulling +
                " shadowReuse=" + srpConfig.StereoShadowReuse +
                " cullBridgeReady=" + srpCoordinator.CullBridgeReady +
                " shadowBridgeReady=" + srpCoordinator.ShadowBridgeReady +
                " lockDynamicRes=" + srpConfig.EnableDynamicResolutionGuard +
                " overlayStereo=" + srpConfig.EnableOverlayStackStereo);
        }
        InitializePerformancePresets();
    }

    void DisposeSrpCoordinator()
    {
        DisposePerformancePresets();
        try { ShutdownOpenVrVrsPolicyWiring(); }
        catch (Exception error) { Logger.LogError("OpenVR VRS policy shutdown failed: " + error); }
        try { ShutdownOpenXrVrsPolicyWiring(); }
        catch (Exception error) { Logger.LogError("OpenXR VRS policy shutdown failed: " + error); }
        if (highDefinition != null) highDefinition.CoordinatorHost = null;
        var coordinatorToDispose = srpCoordinator;
        srpCoordinator = null;
        if (coordinatorToDispose != null)
        {
            try
            {
                SrpCoordinatorDiagnostics diag;
                if (coordinatorToDispose.TryReadDiagnostics(out diag))
                    Logger.LogInfo(SrpCoordinatorDiagnostics.FormatLine(diag));
            }
            catch (Exception error) { Logger.LogError("SRP coordinator diagnostics read failed: " + error); }
            try { coordinatorToDispose.Dispose(); }
            catch (Exception error) { Logger.LogError("SRP coordinator disposal failed: " + error); }
        }
        var reuseToDispose = srpStereoReuse;
        srpStereoReuse = null;
        if (reuseToDispose != null)
        {
            try { reuseToDispose.Dispose(); }
            catch (Exception error) { Logger.LogError("SRP stereo reuse hooks disposal failed: " + error); }
        }
    }

    void InitializeNativeInputHost()
    {
        if (nativeInputHost != null && !nativeInputHost.Active)
            ShutdownNativeInputHost("resume_retry");
        if (nativeInputHost != null || !NativeInputRouteGuard.AllowsOpenVrInput(openXRRequested)) return;
        string configured = Config.Bind("Input", "NativeInputRouting", "disabled",
            "Opt-in universal native VR input fallback routing (disabled|gamepad|kbm|hybrid). Overridden by UGEVR_NATIVE_INPUT_ROUTING. Off by default.").Value;
        var routing = NativeInputRoutingConfig.Resolve(configured);
        if (!routing.Enabled) return;
        var bridge = new NativeInputCoordinatorBridge(true, null);
        NativeInputHapticsRouter hapticsRouter = null;
        if (system != null && NativeInputHapticsRouter.IsEnvOptInEnabled())
        {
            hapticsRouter = NativeInputHapticsWiring.TryCreateOpenVrRouter(
                true,
                system,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg));
        }
        NativeInputSixDofPoseProvider sixDofProvider = null;
        openVrSixDofAdapter = null;
        if (system != null && NativeInputSixDofPoseProvider.IsEnvOptInEnabled())
        {
            sixDofProvider = NativeInputSixDofWiring.TryCreateOpenVrProvider(
                true,
                system,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg),
                out openVrSixDofAdapter);
        }
        nativeInputHost = new NativeInputRuntimeHost(
            routing,
            bridge,
            new OpenVrNativeInputControllerSource(),
            hapticsRouter,
            sixDofProvider,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
        nativeInputHost.Start();
        terminalPointerRayState = default(NativeInputPointerRayState);
        ResolveControllerProfile("openvr", system);
        AttachComfortController("openvr");
        if (system != null)
        {
            AttachWeaponMountController("openvr");
            AttachHeightCalibrator("openvr");
            AttachPointerRayRouter("openvr");
        }
    }

    internal Transform WeaponMountTarget { get; set; }
    internal string ControllerProfilePath { get; set; }

    internal bool ControllerProfilesEnabled
    {
        get { return nativeInputHost != null && nativeInputHost.Active && controllerProfileState.Enabled; }
    }

    internal NativeInputControllerFamily ActiveControllerProfileFamily
    {
        get { return ControllerProfilesEnabled ? controllerProfileState.ActiveFamily : NativeInputControllerFamily.Unknown; }
    }

    void ResolveControllerProfile(string route, CVRSystem vrSystem)
    {
        if (nativeInputHost == null || !nativeInputHost.Active) return;
        if (!NativeInputControllerBindingsProfile.IsEnvOptInEnabled()) return;
        string effectivePath = !string.IsNullOrEmpty(ControllerProfilePath)
            ? ControllerProfilePath
            : (vrSystem != null ? NativeInputControllerProfileWiring.TryReadOpenVrRightHandControllerType(vrSystem) : null);
        if (NativeInputControllerProfileWiring.TryResolveAndBind(
                ref controllerProfileState,
                ref controllerProfileCatalog,
                true,
                route,
                effectivePath,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg)) &&
            nativeInputHost.ComfortController != null)
        {
            nativeInputHost.ComfortController.UpdateConfig(
                NativeInputControllerProfileWiring.ResolveComfortConfig(
                    ref controllerProfileState,
                    controllerProfileCatalog,
                    NativeInputTurnMode.Snap));
        }
    }

    internal bool TryRecenterPlayspace()
    {
        return nativeInputHost != null && nativeInputHost.Active && nativeInputHost.TryRecenterPlayspace();
    }

    internal bool TryRecalibrateHeight()
    {
        return nativeInputHost != null && nativeInputHost.Active && nativeInputHost.TryRecalibrateHeight();
    }

    internal bool SetStandingMode(bool standing)
    {
        return nativeInputHost != null && nativeInputHost.Active && nativeInputHost.SetStandingMode(standing);
    }

    internal bool ComfortEnabled
    {
        get { return nativeInputHost != null && nativeInputHost.Active && nativeInputHost.ComfortEnabled; }
    }

    internal NativeInputComfortOutput LastComfortOutput
    {
        get { return ComfortEnabled ? nativeInputHost.LastComfortOutput : default(NativeInputComfortOutput); }
    }

    internal bool PointerRayEnabled
    {
        get { return nativeInputHost != null && nativeInputHost.Active && nativeInputHost.PointerRayEnabled; }
    }

    internal NativeInputPointerRayState LastPointerRayState
    {
        get { return NativeInputPointerRayWiring.ReadPointerRayState(nativeInputHost, ref terminalPointerRayState); }
    }

    void AttachPointerRayRouter(string route)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.PointerRayRouter != null) return;
        if (!NativeInputPointerRayRouter.IsEnvOptInEnabled()) return;
        var ptrCfg = NativeInputControllerProfileWiring.ResolvePointerRayConfig(
            ref controllerProfileState,
            controllerProfileCatalog,
            NativeInputMountHand.Right);
        if (NativeInputPointerRayWiring.TryAttachPointerRayRouter(
                nativeInputHost,
                true,
                route,
                ptrCfg,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg)))
        {
            terminalPointerRayState = default(NativeInputPointerRayState);
        }
    }

    void AttachComfortController(string route)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.ComfortController != null) return;
        if (!NativeInputLocomotionComfortController.IsEnvOptInEnabled()) return;
        var comfortCfg = NativeInputControllerProfileWiring.ResolveComfortConfig(
            ref controllerProfileState,
            controllerProfileCatalog,
            NativeInputTurnMode.Snap);
        NativeInputComfortWiring.TryAttachComfortController(
            nativeInputHost,
            true,
            route,
            comfortCfg,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void AttachWeaponMountController(string route)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.WeaponMountController != null) return;
        if (!NativeInputWeaponMountController.IsEnvOptInEnabled()) return;
        var mountCfg = NativeInputControllerProfileWiring.ResolveWeaponMountConfig(
            ref controllerProfileState,
            controllerProfileCatalog,
            NativeInputMountHand.Right);
        NativeInputWeaponMountWiring.TryAttachWeaponMount(
            nativeInputHost,
            true,
            route,
            mountCfg,
            WeaponMountTarget,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void AttachHeightCalibrator(string route)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.HeightCalibrator != null) return;
        if (!NativeInputSeatedStandingHeightCalibrator.IsEnvOptInEnabled()) return;
        NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(
            nativeInputHost,
            true,
            route,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void AttachOpenVrHapticsRouter(CVRSystem vrSystem)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.HapticsRouter != null) return;
        if (!NativeInputHapticsRouter.IsEnvOptInEnabled()) return;
        NativeInputHapticsWiring.TryAttachOpenVrRouter(
            nativeInputHost,
            true,
            vrSystem,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void AttachOpenVrSixDofProvider(CVRSystem vrSystem)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.SixDofProvider != null) return;
        if (!NativeInputSixDofPoseProvider.IsEnvOptInEnabled()) return;
        OpenVrSixDofPoseAdapter adapter;
        if (NativeInputSixDofWiring.TryAttachOpenVrProvider(
                nativeInputHost,
                true,
                vrSystem,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg),
                out adapter))
        {
            openVrSixDofAdapter = adapter;
        }
    }

    void TickNativeInputHost()
    {
        if (nativeInputHost == null || !nativeInputHost.Active) return;
        bool vrActiveAndFocused = !quitting && active && runtimeReady && !draining && !tracking.Paused && Application.isFocused;
        if (openVrSixDofAdapter != null && system != null && runtimeReady)
        {
            uint leftIndex = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand);
            uint rightIndex = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            ulong tsNs = (ulong)(Stopwatch.GetTimestamp() * (1000000000.0 / (double)Stopwatch.Frequency));
            openVrSixDofAdapter.UpdateFromTrackedPoses(poses, leftIndex, rightIndex, tsNs);
        }
        NativeInputSixDofFlags sixDof = NativeInputSixDofFlags.None;
        if (panelReader != null && PanelRegistrationEligible() && PanelFresh(InputClock()))
            sixDof |= NativeInputSixDofFlags.UiPointerActive;
        nativeInputHost.Tick(Time.unscaledDeltaTime, vrActiveAndFocused, sixDof);
    }

    void ShutdownNativeInputHost(string reason)
    {
        if (openVrSixDofAdapter != null)
        {
            openVrSixDofAdapter.Clear();
            openVrSixDofAdapter = null;
        }
        if (nativeInputHost != null)
        {
            NativeInputPointerRayWiring.TryShutdownHostPreservingPointerRelease(
                ref nativeInputHost,
                ref terminalPointerRayState,
                reason,
                msg => Logger.LogWarning(msg));
        }
        if (nativeInputHost == null || !nativeInputHost.Active)
        {
            NativeInputControllerProfileWiring.Reset(ref controllerProfileState, ref controllerProfileCatalog);
        }
    }

    void InitializeOpenVrVrsHost()
    {
        if (openVrVrsHost != null || openXRRequested) return;
        openVrVrsHost = CreateD3D11VrsCamera(universal != null || highDefinition != null);
    }

    void InitializeOpenVrVrsPolicyWiring()
    {
        if (openVrVrsPolicyWiring != null || openXRRequested) return;
        openVrVrsPolicyWiring = CreateVrsPolicy(openVrVrsHost, "openvr");
    }

    void ShutdownOpenVrVrsPolicyWiring()
    {
        if (openVrVrsPolicyWiring == null) return;
        openVrVrsPolicyWiring.Dispose();
        openVrVrsPolicyWiring = null;
    }

    void TickOpenVrVrsHost()
    {
        if (openVrVrsPolicyWiring != null) openVrVrsPolicyWiring.Tick();
    }

    void ShutdownOpenVrVrsHost(string reason)
    {
        ShutdownOpenVrVrsPolicyWiring();
        if (openVrVrsHost == null) return;
        openVrVrsHost.Dispose();
        openVrVrsHost = null;
    }

    SpectatorEye DesktopSource { get { return session.SpectatorMode == null ? desktopEye.Value : profileEye; } }

    bool PresentDesktop(ulong pairGeneration, ulong pairFrame)
    {
        var eye = DesktopSource;
        if (desktopFailed) return false;
        if (eye == SpectatorEye.Off) return true;
        var orientation = session.SpectatorMode == null ? desktopOrientation.Value : profileOrientation;
        var result = spectator.Present(generation, pairGeneration, pairFrame,
            eyes[0], eyes[1], eye, orientation);
        if (result.Failure != null || result.TargetRestoreFailure != null || result.ColorRestoreFailure != null)
        {
            desktopFailed = true;
            Logger.LogWarning("SPECTATOR_DISABLED draw=" + result.Failure +
                " targetRestore=" + result.TargetRestoreFailure + " colorRestore=" + result.ColorRestoreFailure);
        }
        else if (desktopStatus != result.Status)
        {
            desktopStatus = result.Status;
            Logger.LogInfo("SPECTATOR status=" + desktopStatus + " eye=" + eye +
                " orientation=" + orientation + " crop=center");
        }
        return !desktopFailed && result.Status == SpectatorStatus.BlitIssued;
    }

    void Awake()
    {
        bool disableEyeHdr;
        bool requestPacing;
        try
        {
            foveatedRendering = Config.Bind("Rendering", "FoveatedRendering", FoveatedRenderingPreset.Off,
                FoveatedRenderingConfig.Description).Value;
            var args=Environment.GetCommandLineArgs();
            disableEyeHdr=EyeHdrOverride.Requested(args);
            requestPacing=RuntimePacing.Requested(args);
            eyeFarClip=EyeFarClipLimit.Parse(args);
            singleViewScript=SingleViewScript.Parse(args);
        }
        catch(Exception error) { Logger.LogError(error); return; }
        frameTimeMetricsPath = Environment.GetEnvironmentVariable(FrameTimeTracker.MetricsPathEnvironmentKey);
        if(TryOpenXR(requestPacing)) return;
        if(!callbacks.StartInjector())
        {
            Logger.LogWarning("UGEVR duplicate startup refused. Keep one injector installation and restart the player.");
            return;
        }
        Logger.LogInfo("BOOT Unity="+Application.unityVersion+" game="+Application.productName+" graphics="+SystemInfo.graphicsDeviceType);
        try
        {
            session=new InjectorSession(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),
                Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY"),Process.GetCurrentProcess().Id);
            session.Callbacks=callbacks;
            session.EnableCalibrationReporting();
            cameras=new CameraLifetime(renderActivity);
            session.ApplyStartupSpectator();
            hiddenArea=new HiddenAreaMeshPass(false, Config.Bind("Rendering","HiddenAreaMesh",true,
                "Pre-fill depth in lens-hidden regions when the headset supplies an occlusion mesh. Restart required.").Value);
            desktopSuppression=DesktopRenderSuppression.Bind((section,key,fallback,description)=>
                Config.Bind(section,key,fallback,description).Value,session.ApplyStartupDesktopSuppression());
            if(desktopSuppression!=null)
                cameras.Releasing+=desktopSuppression.Restore;
            viewport=CameraViewport.Parse(Config.Bind("Rendering","CameraViewport","",
                "Optional exact display,x,y,width,height in normalized desktop coordinates. Empty uses automatic selection. Restart required.").Value,
                Config.Bind("Rendering","CameraStack","",
                "Optional scene,viewmodel camera names. Requires CameraViewport and a depth-only child. Restart required.").Value);
            session.UseBackgroundFiles();
            if(session.Available) Application.logMessageReceived+=OnUnityLog;
            origin.Offset=session.AppliedCamera;
            string launchScale=session.Available?Environment.GetEnvironmentVariable(EyeTargetSize.EnvironmentKey):null;
            renderScale=EyeTargetSize.ValidateScale(launchScale ?? Config.Bind("Rendering","RenderScale","auto",
                "Per-axis multiplier of the runtime recommendation (0.25 to 2). 1 uses native recommendation. auto retains the 1400-pixel cap. Restart required.").Value);
            if (IntPtr.Size!=8 || SystemInfo.graphicsDeviceType.ToString()!="Direct3D11")
                throw new InvalidOperationException("This adapter requires Windows x64 D3D11. No native texture pointers were passed to the bridge. Select -force-d3d11 or use a supported adapter.");
            ExistingXr.RequireInactive();
            if(Config.Bind("Extensions","EnableControlledRecenterPanel",false,
                "Built-in OpenVR only. Allow a trusted in-process host to open the panel with its own exclusive pointer. No automatic activation or device binding.").Value)
                panelThread=System.Threading.Thread.CurrentThread;
            BindPoseHost();
            capturesEnabled=Config.Bind("Diagnostics","CaptureImages",false,"Allow explicitly requested eye and compositor images.").Value;
            if(Config.Bind("Diagnostics","MeasureEyeGpuTime",false,
                "Sample D3D11 eye intervals and main-thread frame stages every 15th pose. May affect timing.").Value)
                gpuTimes=new double[7];
            captureBeforeUi=Config.Bind("Diagnostics","CaptureBeforeUi",false,"Capture the same eyes before the isolated UI pass. Requires CaptureImages, controller session and isolated after-effects UI.").Value && capturesEnabled && session.Available;
            captureNearbyRenderers=Config.Bind("Diagnostics","CaptureNearbyRenderers",false,"Scan active renderer bounds on image capture and record up to 64 candidates within one meter of the restored camera. May stall the frame.").Value && capturesEnabled;
            captureEyeHierarchy=Config.Bind("Diagnostics","CaptureEyeHierarchy",false,"Record up to 32 camera-to-root local transforms per eye on requested captures. Requires CaptureImages and a controller session.").Value && capturesEnabled && session.Available;
            captureUncroppedUi=Config.Bind("Diagnostics","CaptureUncroppedUi",false,"Save both full UI scratch targets and panel coverage for comparison. Requires CaptureBeforeUi and CopyPanelOnly.").Value && captureBeforeUi;
            captureOpaqueLeft=Config.Bind("Diagnostics","CaptureOpaqueLeft",false,"Also sample the left camera at BeforeImageEffectsOpaque. Requires CaptureBeforeUi. The camera event can change rendering behavior.").Value && captureBeforeUi;
            desktopEye = Config.Bind("Spectator", "Eye", SpectatorEye.Off,
                "Primary desktop eye. Off skips the copy. Disable SuppressRedundantDesktopRender for normal desktop draws.");
            desktopOrientation = Config.Bind("Spectator", "SourceOrientation", SpectatorSource.Unspecified,
                "Specify Upright or UpsideDown for the eye texture. Unspecified skips the desktop copy.");
            bool captureGuardedFailures=Config.Bind("Diagnostics","CaptureGuardedCameraFailures",false,"Save up to eight private cached transform failure records with guarded-local restoration, CaptureImages and a controller session. Does not limit ordinary image requests.").Value;
            bool captureCameraRestorationPose=Config.Bind("Diagnostics","CaptureCameraRestorationPoseDetails",false,"Private passive transform evidence for at most eight capture requests admitted before an eye pair. Requires CaptureImages and a controller session; late requests defer to the next pair and exhausted capacity preserves requests without image capture. Also emits at most eight cached guarded-failure records without a capture request. Records world/local pose and parent instance identity; does not change restoration or its aggregate comparison.").Value && capturesEnabled;
            captureNativeUiState=Config.Bind("Diagnostics","CaptureNativeUiState",false,"Opt-in cached CanvasRenderer cull/clipping/alpha and render-context observations only for capture requests admitted before the eye pair. No native UI state is restored; requires CaptureImages.").Value && capturesEnabled;
            nativeUiRendererLimit=Config.Bind("Diagnostics","NativeUiRendererLimit",NativeUiStateDiagnostics.DefaultRendererLimit,"Explicit native UI diagnostic renderer bound 1024..8192; default 1024. Identity-query occurrences are bounded to eight times this limit. Validated only when CaptureNativeUiState and CaptureImages are enabled.").Value;
            nativeUiRendererLimit=NativeUiStateDiagnostics.ResolveRendererLimit(captureNativeUiState,capturesEnabled,nativeUiRendererLimit);
            captureUiGraphicDetails=Config.Bind("Diagnostics","CaptureUiGraphicDetails",false,"Additional bounded geometry/asset identity observations on already admitted borrowed UI renderers. Requires CaptureImages, CaptureNativeUiState and a pre-pair request; no draw attribution or rendering writes.").Value && captureNativeUiState;
            compareHierarchyInventory=Config.Bind("Diagnostics","CompareHierarchyInventory",false,"Diagnostic only: permit at most two explicitly requested sequential Resources-versus-scene hierarchy comparisons before an eye pair. Requires CaptureImages and controller session identity; does not replace layer guards.").Value && capturesEnabled;
            allowEngineInputExperiment=Config.Bind("Diagnostics","AllowEngineInputExperiment",false,"Explicitly allow at most two fixed E 500ms synthetic engine keyboard experiments per session. Requires CaptureImages; this is not physical forwarding or gameplay gate evidence.").Value && capturesEnabled;
            bool allowGamepad=Config.Bind("Input","AllowOpenVrGamepadDiagnostic",false,"Explicit code activation for one bounded owned InputSystem gamepad experiment per launch. Never changes physical keyboard state; game consumption requires observation.").Value;
            string inputProfile=Config.Bind("Input","DiagnosticProfile","none","Select outer-1.4.1-dual-hand-a-west-b-east-sticks-v1 to add observed right B to East with exact source model/signature guards. Select outer-1.4.1-dual-hand-a-west-trigger-south-sticks-v1 for additional right axis1 trigger click to South. Dual profiles require exactly 3 neutral pair reads. Select outer-1.4.1-dual-hand-a-west-sticks-v1 for left movement/right look/right A to West. Select outer-1.4.1-right-a-west-axis0-leftstick-v1 for single-hand original wake/interact or outer-1.4.1-right-a-south-axis0-leftstick-v1 for menu confirm/jump. The restricted outer-1.4.1-deckardmp-right-a-west-button-only-v1 maps no axes; restricted raw axis mapping requires outer-1.4.1-deckardmp-right-a-west-observed-axis0-leftstick-v1. Explicit test profiles, not general game bindings.").Value;
            string inputConflict=Config.Bind("Input","CurrentGamepadConflictPolicy","refuse","refuse leaves an existing current gamepad untouched. prefer-owned explicitly permits the owned diagnostic pad to become current, with conditional restoration.").Value;
            float inputSeconds=Config.Bind("Input","DiagnosticDurationSeconds",15f,"Bounded 5..300 second diagnostic window, starting only with a neutral valid right controller and focused active VR.").Value;
            float inputDeadzone=Config.Bind("Input","DiagnosticDeadzone",0.2f,"Explicit radial left-stick deadzone, 0.1..0.8.").Value;
            captureInputIdentityDetails=Config.Bind("Input","CaptureIdentityDetails",false,"Explicit private diagnostic: capture bounded raw controller serial/model SDK results in this controller-owned session evidence directory. Never include raw IDs in public reports.").Value;
            captureRewiredSourceDetails=Config.Bind("Input","CaptureRewiredSourceDetails",false,"Private passive OpenVR observation only, independent of Rewired input admission. A fresh run-id/request-id file in controller-owned UnityVR-evidence requests 15 seconds, at most 300 samples at 20Hz and three windows per launch. Raw identities stay private; no input is authorized.").Value;
            captureRewiredPairSourceDetails=Config.Bind("Input","CaptureRewiredPairSourceDetails",false,"Private passive two-hand SDK observation only. A fresh rewired-pair-source-request in the controller-owned UnityVR-evidence requests 15 seconds, at most 300 paired records at 20Hz and three windows per launch. Records preserve independent before/after identity and raw SDK results; no input is authorized.").Value;
            captureRewiredPairSourceReadiness=Config.Bind("Input","CaptureRewiredPairSourceReadiness",false,"Explicit read-only one-shot pair-ready.req in owned UnityVR-evidence: retain one unqualified primer and three fresh neutral identity verifications, at most 20Hz within one second. Separate pair-ready.yaml never qualifies a strict window or authorizes/creates input. Independent of separately activated input routes; overlapping strict requests refuse.").Value;
            int inputNeutralReads=Config.Bind("Input","DiagnosticNeutralReads",3,"Single-hand profiles require 1..10 consecutive valid neutral reads; the dual-hand profile requires exactly 3 stable neutral pair reads before creating the first owned device.").Value;
            bool allowRewired=Config.Bind("Input","AllowRewiredInputDiagnostic",false,"Explicit code activation for one bounded owned public Rewired custom-controller window. Requires CaptureImages, a controller session and exact Firewatch profile; no private game callback is invoked.").Value;
            string rewiredProfile=Config.Bind("Input","RewiredDiagnosticProfile","none","Select firewatch-2017-rewired-right-stick-trigger-v1 for a uniquely declared trigger, or firewatch-2017-rewired-right-stick-observed-trigger-axis1-v1 for the inspected Oculus application view and observed finger-trigger axis1. Select firewatch-2017-rewired-dual-sticks-observed-trigger-axis1-v1, which additionally feeds normal Move actions29/30 from the independently observed left hand. Select firewatch-2017-rewired-dual-sticks-declared-trigger-v1 for two controllers declaring only joystick0 and trigger1. Existing right profiles feed actions31/32/36.").Value;
            string rewiredConflict=Config.Bind("Input","RewiredConflictPolicy","refuse","Only refuse is supported. Existing custom definitions/devices or physical Rewired joysticks reject this prototype; game additions to owned content are preserved.").Value;
            float rewiredSeconds=Config.Bind("Input","RewiredDurationSeconds",15f,"Explicit bounded 5..300 seconds after fresh neutral admission. Source expires after 500ms without a refreshed valid sample.").Value;
            float rewiredDeadzone=Config.Bind("Input","RewiredStickDeadzone",0.2f,"Explicit radial stick deadzone .1...8. The trigger remains an analog axis for the game's ordinary threshold logic.").Value;
            bool rewiredReadback=Config.Bind("Input","CaptureRewiredActionReadback",false,"Optional bounded fixed public Rewired readbacks at most once per second during the owned input window: enabled state, owned raw axes, system-player raw actions and last-active reference agreement. No names or hardware identity are logged; action aggregation is not game consumption.").Value;
            string gameplayProfile=Config.Bind("Input","GameplayInputProfile","none","Explicit session-long paired input profile. Select a supported dual-stick gamepad or five-channel Rewired profile with both input diagnostic switches off. Stops on focus loss, disable or source failure.").Value;
            string gameName=session.Available?Environment.GetEnvironmentVariable(GamePreset.EnvironmentKey):null;
            GamePreset game=String.IsNullOrEmpty(gameName)?null:GamePreset.Parse(gameName);
            var compatibility=game==null?null:new GameCompatibility(game);
            if(GamePreset.AllowsFirewatchQuickSettings(game,session.QuickProfiles!=null) &&
                (Environment.GetEnvironmentVariable(GamePreset.FirewatchQuickSettingsEnvironmentKey)=="1" ||
                 Config.Bind("Input","EnableFirewatchQuickSettings",false,
                    "Allow the owned Firewatch VR input route to open Quick Settings with right stick click and select with right trigger.").Value))
            {
                firewatchPanelReservation=ReserveFirewatchPanelInput;
                ReleaseProductionPanelInput=ReleaseFirewatchPanelInput;
            }
            if(game!=null)
            {
                if(allowGamepad || allowRewired || allowEngineInputExperiment)
                    throw new InvalidOperationException("Game presets cannot run alongside input experiments.");
                gameplayProfile=compatibility.InputProfile;
                inputNeutralReads=3;
                inputDeadzone=rewiredDeadzone=0.2f;
                inputConflict=compatibility.InputConflict;
                rewiredConflict="refuse";
                if(compatibility.UsesRewired) rewiredSeconds=5f;
                else inputSeconds=5f;
            }
            var route=GameplayInput.Select(gameplayProfile,session.Available,allowGamepad,allowRewired,allowEngineInputExperiment);
            if(route==GameplayRoute.Refused)
            {
                allowGamepad=false;allowRewired=false;
                Logger.LogWarning("GAMEPLAY_INPUT refused: requires an owned session, a supported pair profile and no simultaneous input experiments.");
            }
            else if(route==GameplayRoute.Gamepad)
            {
                allowGamepad=true; inputProfile=gameplayProfile;
            }
            else if(route==GameplayRoute.Rewired)
            {
                allowRewired=true; rewiredProfile=gameplayProfile;
            }
            if(allowRewired)
            {
                try
                {
                    if((!capturesEnabled && route!=GameplayRoute.Rewired) || !session.Available || allowGamepad || allowEngineInputExperiment || !PublicOwnedRewiredInput.SupportsProfile(rewiredProfile))
                        throw new InvalidOperationException("Rewired diagnostic requires images/session/profile and no simultaneous gamepad or E experiment.");
                    rewiredDiagnosticProfile=rewiredProfile;
                    rewiredStartCamera=Config.Bind("Input","RewiredStartCamera","","Optional exact camera name. Wait for two seconds of stable stereo submissions on that camera before opening the single Rewired diagnostic window. Does not affect camera selection.").Value;
                    if(game!=null) rewiredStartCamera="";
                    if(PublicOwnedRewiredInput.IsPairProfile(rewiredProfile))
                    {
                        // Loading cameras can disappear immediately after the
                        // first few neutral reads, consuming the session device.
                        waitForRewiredCamera=waitOnRewiredResume=route==GameplayRoute.Rewired;
                        allowRewiredResume=Config.Bind("Input","ResumeRewiredPairOnce",false,"Allow one fresh neutral admission of the same Rewired pair after explicit disable and enable within the original duration.").Value;
                        rewiredResumeCamera=rewiredStartCamera;
                        rewiredFiveDiagnostic=new RewiredFiveInputDiagnostic(
                            ()=>PublicOwnedRewiredInput.CreatePair(rewiredProfile),rewiredSeconds,rewiredDeadzone,rewiredConflict,rewiredReadback,rewiredProfile,route==GameplayRoute.Rewired);
                    }
                    else rewiredDiagnostic=new RewiredInputDiagnostic(PublicOwnedRewiredInput.Create,rewiredSeconds,rewiredDeadzone,rewiredConflict,rewiredReadback);
                    if(route==GameplayRoute.Rewired) Logger.LogWarning("GAMEPLAY_INPUT session Rewired profile="+rewiredProfile);
                    else Logger.LogWarning("EXPLICIT_REWIRED_DIAGNOSTIC profile="+rewiredProfile+" duration="+rewiredSeconds+" conflict="+rewiredConflict+"; normal game action consumption remains unobserved.");
                }
                catch(Exception error) {Logger.LogWarning("REWIRED_DIAGNOSTIC unavailable: "+error.Message);}
            }
            if(allowGamepad)
            {
                try
                {
                    gamepadBinding=GamepadDiagnosticBinding.Create(allowGamepad,session.Available,allowRewired,allowEngineInputExperiment,inputProfile,inputSeconds,inputDeadzone,inputConflict,inputNeutralReads,delegate {return system;},route==GameplayRoute.Gamepad);
                    gamepadDiagnosticProfile=inputProfile;
                    gameplayGamepad=route==GameplayRoute.Gamepad;
                    allowDualResume=Config.Bind("Input","ResumeDualGamepadOnce",false,"Allow one neutral re-admission of the same dual-stick pair after explicit session disable and enable, within the original diagnostic duration.").Value;
                    if(captureInputIdentityDetails && !gamepadBinding.SupportsIdentityCapture) Logger.LogWarning("INPUT_DIAGNOSTIC CaptureIdentityDetails is unsupported for the dual-hand profile. The separate opt-in passive Rewired source observer remains available.");
                    if(route==GameplayRoute.Gamepad) Logger.LogWarning("GAMEPLAY_INPUT session gamepad profile="+inputProfile+" currentConflict="+inputConflict);
                    else Logger.LogWarning("EXPLICIT_INPUT_DIAGNOSTIC profile="+inputProfile+" currentConflict="+inputConflict+" duration="+inputSeconds+"; synthetic owned gamepad, game consumption unknown.");
                }
                catch(Exception inputError) {Logger.LogWarning("INPUT_DIAGNOSTIC unavailable: "+inputError.Message);}
            }
            if(game!=null && (compatibility.UsesRewired?rewiredFiveDiagnostic==null:gamepadBinding==null || gamepadBinding.Dual==null))
                throw new InvalidOperationException("Game preset paired input binding unavailable.");
            if(Config.Bind("Input","ResumeGameplayInput",false,"Allow fresh neutral admission after each explicit disable and enable of a paired gameplay session. Requires confirmed cleanup.").Value || game!=null)
            {
                if(route==GameplayRoute.Gamepad && gamepadBinding!=null && gamepadBinding.Dual!=null)
                    allowDualResume=gamepadBinding.Dual.RepeatResume=true;
                else if(route==GameplayRoute.Rewired && rewiredFiveDiagnostic!=null)
                    allowRewiredResume=rewiredFiveDiagnostic.RepeatResume=true;
                else Logger.LogWarning("ResumeGameplayInput unavailable. Select a paired gameplay profile.");
            }
            string loadingCamera=Config.Bind("Input","RewiredLoadingCamera","","Optional exact loading camera name. Release paired gameplay input before scene teardown, then wait for a stable non-loading camera and fresh neutral input. Requires ResumeGameplayInput.").Value;
            if(game!=null) loadingCamera=compatibility.LoadingCamera;
            if(!String.IsNullOrEmpty(loadingCamera))
            {
                if(rewiredFiveDiagnostic!=null && rewiredFiveDiagnostic.RepeatResume && loadingCamera!=rewiredResumeCamera)
                    rewiredLoadingCamera=loadingCamera;
                else Logger.LogWarning("RewiredLoadingCamera requires repeated gameplay admission and a distinct start camera.");
            }
            string confirmCamera=Config.Bind("Input","RewiredReleaseOnConfirmCamera","","Exact menu camera name. Release the owned controller after a Confirm update before scene teardown. Requires the Confirm profile, ResumeGameplayInput and a loading camera.").Value;
            if(game!=null) confirmCamera=compatibility.ConfirmCamera;
            if(!String.IsNullOrEmpty(confirmCamera))
            {
                if(rewiredLoadingCamera!=null && confirmCamera!=rewiredLoadingCamera && PublicOwnedRewiredInput.HasConfirm(rewiredDiagnosticProfile))
                    rewiredConfirmCamera=confirmCamera;
                else Logger.LogWarning("RewiredReleaseOnConfirmCamera requires a distinct loading camera and paired Confirm gameplay.");
            }
            if(Config.Bind("Input","RecoverRewiredExpiryOnce",false,"After a paired gameplay source timeout, allow one clean replacement per VR activation after stable rendering and fresh neutral reads. Requires ResumeGameplayInput.").Value || (game!=null && compatibility.UsesRewired))
            {
                recoverRewiredExpiry=rewiredFiveDiagnostic!=null && rewiredFiveDiagnostic.RepeatResume;
                if(!recoverRewiredExpiry) Logger.LogWarning("RecoverRewiredExpiryOnce requires paired Rewired gameplay and ResumeGameplayInput.");
            }
            bool cameraShortcuts=Config.Bind("Input","CameraShortcuts",false,"Reserve right ApplicationMenu and sticks for viewpoint selection and adjustment on session gameplay profiles. Requires saved profile launch.").Value || game!=null;
            bool rightTriggerShortcuts=Config.Bind("Input","CameraShortcutsUseRightTrigger",false,"Replace ApplicationMenu with right trigger pressure on the paired analog gamepad profile. Reserves right trigger from gameplay.").Value;
            if (rightTriggerShortcuts && !cameraShortcuts)
                throw new InvalidOperationException("CameraShortcutsUseRightTrigger requires CameraShortcuts.");
            if(cameraShortcuts)
            {
                string slots=Environment.GetEnvironmentVariable(CameraOffset.SlotsKey);
                bool dual=route==GameplayRoute.Gamepad && gamepadBinding!=null && gamepadBinding.Dual!=null;
                bool five=route==GameplayRoute.Rewired && rewiredFiveDiagnostic!=null;
                if (rightTriggerShortcuts && (!session.Available || slots==null || !dual ||
                    !gamepadBinding.Dual.SupportsRightTriggerShortcuts))
                    throw new InvalidOperationException("RT CameraShortcuts requires saved viewpoints and generic paired analog gameplay without menu-trigger Confirm.");
                if(session.Available && slots!=null && (dual || five))
                {
                    cameraSlots=CameraOffset.ReadSlots(slots);
                    var shortcuts=new CameraShortcuts(AdjustCamera,RequestShortcutRecenter,rightTriggerShortcuts);
                    if(dual) gamepadBinding.Dual.Shortcuts=shortcuts;
                    else rewiredFiveDiagnostic.Shortcuts=shortcuts;
                    session.CameraShortcutCount=0;
                }
                else Logger.LogWarning("CameraShortcuts unavailable. Select a saved profile and paired gameplay input.");
            }
            captureLayoutInputs=Config.Bind("Diagnostics","CaptureLayoutInputs",false,"Opt-in bounded cached text/layout input snapshots for UI restoration mismatches. Requires CaptureImages; no preferred-size, generator or game getters are queried.").Value && capturesEnabled;
            layoutInputRootRectIds=Config.Bind("Diagnostics","LayoutInputRootRectIds","","Optional comma-separated runtime RectTransform IDs selecting diagnostic subtrees plus up to eight ancestors. Empty retains full coverage. Runtime IDs require observed name/parent validation each launch.").Value;
            refineEyeView=Config.Bind("Rendering","RefineEyeView",false,"Reduce rounding errors up to two millimeters in eye view translation. Record pre-render view matrices in captures.").Value;
            refineEyePosition=Config.Bind("Rendering","RefineEyePosition",false,"Correct small measured eye position errors through the parent linear transform. Only accepts improvements up to two millimeters.").Value;
            string bodySelector=Config.Bind("Rendering","EyeBodyFilter","","Optional exact camera/parent/mesh names with optional /accessoryParent/accessory under that parent for a nearby skinned body rendered as shadows only during the stereo pair. Empty disables filtering.").Value;
            if(game!=null)
            {
                refineEyeView=refineEyePosition=true;
                bodySelector=compatibility.BodySelector;
            }
            if(!String.IsNullOrEmpty(bodySelector)) eyeBodyFilter=new EyeBodyFilter(bodySelector);
            float shadowMeters=Config.Bind("Rendering","EyeShadowDistanceMeters",0f,
                "Experimental shadow range cap in meters (1 to 10000). Zero preserves game settings. Affects nested cameras during each scene eye render.").Value;
            float rightShadowMeters=Config.Bind("Rendering","BuiltInRightEyeShadowDistanceMeters",0f,
                "Experimental Built-in right-eye shadow cap (1 to 10000 meters, 0 off). May cause stereo mismatch. Includes nested cameras.").Value;
            if(game!=null) shadowMeters=rightShadowMeters=0;
            if(shadowMeters!=0 || rightShadowMeters!=0) eyeShadows=new EyeShadowDistance(shadowMeters,rightShadowMeters);
            eyeNearClipLimitMeters=Config.Bind("Rendering","EyeNearClipLimitMeters",0f,"Optional upper limit for the eye near clip in meters. Zero keeps the game's plane. Smaller distances can reduce depth precision.").Value;
            eyeNearClipLimitMeters=EyeClipLimit.Select(session.Available,game!=null,eyeNearClipLimitMeters,
                out session.EyeNearClipLimitMeters);
            string preset=session.Available?Environment.GetEnvironmentVariable(RenderPreset.EnvironmentKey):null;
            lightweightUi=Config.Bind("UI","LightweightOverlayCamera",false,"Experimental: omit scene depth textures, HDR and MSAA on the private after-effects UI camera. Custom shaders may depend on these settings.").Value;
            bool profileTracking=session.ApplyStartupTracking(ref unitsPerMeter,ref retainGameTilt);
            if(profileTracking && session.BaseMotion!=null)
            {
                var ms=session.BaseMotion;
                baseMotion=new BaseCameraMotion(ms[0],ms[1],ms[2],ms[3]);
            }
            if(game!=null)
            {
                // A preset requires a controller-supplied, validated eye scale.
                // The controller checks the applied value and dimensions at startup.
                if(!profileTracking || preset!=game.Render || launchScale==null || session.CameraShortcutCount!=0)
                    throw new InvalidOperationException("Incomplete game preset launch settings.");
                lightweightUi=false;
            }
            if(preset==null)
            {
                if(!session.Available)
                {
                    const string motionHelp="Manual OpenVR base camera half-life in ms. 0 follows the game, -1 freezes at selection, 1 to 10000 smooths. Head tracking remains live.";
                    int x=Config.Bind("Tracking","BaseXHalfLifeMs",0,motionHelp).Value;
                    int y=Config.Bind("Tracking","BaseYHalfLifeMs",0,motionHelp).Value;
                    int z=Config.Bind("Tracking","BaseZHalfLifeMs",0,motionHelp).Value;
                    int yaw=Config.Bind("Tracking","BaseYawHalfLifeMs",0,motionHelp).Value;
                    if(x!=0 || y!=0 || z!=0 || yaw!=0)
                    {
                        baseMotion=new BaseCameraMotion(x,y,z,yaw);
                        Logger.LogInfo("BASE_CAMERA_HALF_LIFE_MS x="+x+" y="+y+" z="+z+" yaw="+yaw);
                    }
                }
                poseCompletionWaitMs=Config.Bind("Rendering","PoseCompletionWaitMs",0,
                    "Experimental end-of-frame pose callback wait in milliseconds (0-15). Can delay the game thread. Zero keeps asynchronous polling.").Value;
                earlyPose=Config.Bind("Rendering","EarlyPose",false,"Request the next render-thread pose during Update or LateUpdate after an acknowledged submission. Experimental.").Value;
                if(!profileTracking)
                {
                    unitsPerMeter=Config.Bind("Tracking","UnitsPerMeter",1f,"Game world units per physical meter.").Value;
                    retainGameTilt=Config.Bind("Tracking","RetainGamePitchAndRoll",false,"Keep game camera pitch and roll in the tracking anchor.").Value;
                }
                disableOcclusionCulling=Config.Bind("Rendering","DisableOcclusionCulling",false,"Explicit fidelity remedy: disable the selected camera's occlusion culling only during eye rendering.").Value;
                useEyeCullingMatrix=Config.Bind("Rendering","UseEyeCullingMatrix",false,"Explicit fidelity remedy: replace a fixed desktop culling matrix with Unity's automatic per-eye frustum during stereo rendering.").Value;
                useDesktopJitter=Config.Bind("Rendering","UseDesktopJitter",false,"Experimental Built-in perspective projection correction. Preserve one measured desktop jitter sample across both eyes. Does not separate effect histories.").Value;
                captureOverlayCanvases=Config.Bind("UI","CaptureOverlayCanvases",false,"Experimental: borrow active screen overlay canvases during eye rendering and restore desktop state.").Value;
                flushDesktopLayoutBeforeBorrow=Config.Bind("UI","FlushDesktopLayoutBeforeBorrow",false,"Explicit experimental fallback: flush pending desktop canvas layout once before current camera selection and all state snapshots. Runs game canvas callbacks; requires CaptureOverlayCanvases.").Value;
                cameraTransformRestoration=CameraLocalRestoration.Parse(Config.Bind("Rendering","CameraTransformRestoration","world","World retains legacy restoration. Explicit guarded-local restores canonical local pose only under unchanged finite sampled context and exact raw eye ownership; conflicts preserve foreign pose, attempt other camera field cleanup and prevent pair submission. local-with-world-fallback retains the earlier explicit experiment and its ownership limits. Default unchanged; guarded-local requires runtime validation.").Value);
                restoreBorrowedCameraCurrent=Config.Bind("Rendering","RestoreBorrowedCameraCurrent",false,"Explicit experiment: restore a live selected Camera.current after manual eye renders only from null or an owned rendered-camera context. Foreign current is preserved and reported; desktop fidelity remains unvalidated.").Value;
                includeOverlayLayers=Config.Bind("UI","IncludeOverlayLayers",false,"Explicitly include selected overlay canvas renderer layers in the borrowed camera mask; may also reveal other geometry on those layers.").Value;
                overlayPlaneMeters=Config.Bind("UI","OverlayPlaneDistanceMeters",2f,"Experimental overlay camera plane distance in physical meters; bounded by game camera clipping.").Value;
                overlayWidthMeters=Config.Bind("UI","OverlayPanelWidthMeters",1.8f,"Experimental common physical panel width; desktop aspect/layout retained independently of game FOV.").Value;
                overlayAfterImageEffects=Config.Bind("UI","OverlayAfterImageEffects",false,"Experimental opt-in: render selected overlay UI in an isolated no-effect pass after the game eye's effects. Requires explicit overlay capture activation.").Value;
                panelClipping=UiPanelClipScope.Parse(Config.Bind("UI","PanelClipping","none","Explicit experimental canonical-ugui-default-root-v1 crop, or none. Requires CaptureOverlayCanvases and OverlayAfterImageEffects. Only inspected canonical default-material Image/Text roots without masks, nested/inactive descendants or existing clips are admitted. Cleanup verifies the original false clip flag; foreign rectangle replacement is unobservable.").Value);
                copyPanelOnly=Config.Bind("UI","CopyPanelOnly",false,"Experimental: composite only the visible common panel rectangle. Requires isolated after-effects UI, matching projected panel coverage and texture copy support.").Value;
                depthSlice=Config.Bind("UI","DepthSlice",false,"Experimental after-effects UI without layer borrowing. Geometry intersecting the thin UI camera volume may show through. Parallel eyes only.").Value;
                overlayIsolationLayer=Config.Bind("UI","OverlayIsolationLayer",-1,"-1 selects an unused unnamed layer. Explicit 8..31 may borrow a named layer only while no loaded scene object, including inactive objects, occupies it.").Value;
                overlaySceneScanLimit=Config.Bind("UI","OverlaySceneScanLimit",OverlayLayerInventory.DefaultScanLimit,"Per-query object inspection bound for UI layer inventory and exclusivity. Explicit range 100000..1000000; incomplete inventories reject borrowing. Unity still allocates each complete query result.").Value;
            }
            else
            {
                RenderPreset.Validate(preset);
                // Set runtime fields only. Do not persist a preset to the game's config.
                earlyPose=true;
                if(!profileTracking) { unitsPerMeter=1; retainGameTilt=true; }
                disableOcclusionCulling=false;
                cameraTransformRestoration=CameraTransformRestoration.GuardedLocal;
                restoreBorrowedCameraCurrent=false;
                captureOverlayCanvases=true;
                overlayAfterImageEffects=true;
                includeOverlayLayers=false;
                overlayPlaneMeters=2;
                overlayWidthMeters=3.6f;
                panelClipping=UiPanelClipping.None;
                depthSlice=true;
                matchEyeFov=preset==RenderPreset.CopyEyeFov;
                copyPanelOnly=preset==RenderPreset.Copy || matchEyeFov;
                flushDesktopLayoutBeforeBorrow=preset==RenderPreset.Flush;
                overlayIsolationLayer=-1;
                overlaySceneScanLimit=OverlayLayerInventory.DefaultScanLimit;
            }
            BindDisplayTransitions();
            fullViewCanvas=Config.Bind("UI","FullViewCanvasName","","Optional exact root overlay canvas name for a dedicated fullscreen fade. Requires DepthSlice without CopyPanelOnly.").Value;
            if(game!=null) fullViewCanvas=compatibility.FullViewCanvas;
            if(!String.IsNullOrEmpty(fullViewCanvas) && (!depthSlice || copyPanelOnly))
                throw new ArgumentException("FullViewCanvasName requires DepthSlice without CopyPanelOnly.");
            if(panelClipping!=UiPanelClipping.None&&(!captureOverlayCanvases||!overlayAfterImageEffects))throw new ArgumentException("UI.PanelClipping requires CaptureOverlayCanvases and OverlayAfterImageEffects.");
            if(captureUncroppedUi && !copyPanelOnly)
                throw new ArgumentException("CaptureUncroppedUi requires CopyPanelOnly.");
            if(captureBeforeUi && (!captureOverlayCanvases || !overlayAfterImageEffects ||
                (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic)==0))
                throw new ArgumentException("CaptureBeforeUi requires isolated after-effects UI and basic texture copy support.");
            if(copyPanelOnly && (!captureOverlayCanvases || !overlayAfterImageEffects || panelClipping!=UiPanelClipping.None ||
                (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic)==0))
                throw new ArgumentException("CopyPanelOnly requires isolated after-effects UI, PanelClipping=none and basic texture copy support.");
            if(depthSlice && (!captureOverlayCanvases || !overlayAfterImageEffects || panelClipping!=UiPanelClipping.None))
                throw new ArgumentException("DepthSlice requires overlay capture, after-effects UI and PanelClipping=none.");
            if(overlayIsolationLayer!=-1 && (overlayIsolationLayer<8 || overlayIsolationLayer>31)) throw new ArgumentOutOfRangeException("OverlayIsolationLayer","Use -1 or 8 through 31.");
            OverlayLayerInventory.ValidateScanLimit(overlaySceneScanLimit);
            if (Double.IsNaN(unitsPerMeter) || Double.IsInfinity(unitsPerMeter) || unitsPerMeter<=0)
                throw new ArgumentException("UnitsPerMeter must be finite and greater than zero.");
            if(preset!=null)
            {
                session.AppliedRenderPreset=preset;
                Logger.LogInfo("RENDER_PRESET "+preset+" earlyPose="+earlyPose+" retainGameTilt="+retainGameTilt+
                    " depthSlice="+depthSlice+" copyPanelOnly="+copyPanelOnly+" flushDesktopLayout="+flushDesktopLayoutBeforeBorrow);
            }
            if (disableOcclusionCulling) Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY DisableOcclusionCulling=true; game culling is restored after the eye pair.");
            if (useEyeCullingMatrix) Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY UseEyeCullingMatrix=true; scene culling follows the eye view and projection for this pair.");
            if (useDesktopJitter) Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY UseDesktopJitter=true; both eyes share a desktop pixel offset. Effect histories remain game-owned.");
            if (captureOverlayCanvases) Logger.LogWarning("EXPERIMENTAL_UI_ADAPTER CaptureOverlayCanvases=true; only active root overlay canvases are borrowed; IncludeOverlayLayers="+includeOverlayLayers+". Layout, canvas callbacks and headset readability require validation.");
            if(captureOverlayCanvases && flushDesktopLayoutBeforeBorrow) Logger.LogInfo("EXPLICIT_UI_FALLBACK FlushDesktopLayoutBeforeBorrow=true; pending desktop layout is flushed before fresh camera selection and state snapshots.");
            if(restoreBorrowedCameraCurrent) Logger.LogWarning("EXPLICIT_CAMERA_CONTEXT_EXPERIMENT RestoreBorrowedCameraCurrent=true; conditional current-camera restoration, desktop fidelity unknown.");
            string directory=Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY");
            if (session.Available)
            {
                cameraSnapshot = Environment.GetEnvironmentVariable("UGEVR_SNAPSHOT_CAMERA");
                cameraSnapshotOwner = System.Threading.Thread.CurrentThread;
                cameraSnapshotDirectory = directory;
            }
            evidenceDir=Path.Combine(String.IsNullOrEmpty(directory)?Paths.GameRootPath:directory,"UnityVR-evidence");
            if (String.IsNullOrEmpty(frameTimeMetricsPath) && (!String.IsNullOrEmpty(directory) || capturesEnabled))
                frameTimeMetricsPath = Path.Combine(evidenceDir, FrameTimeTracker.DefaultMetricsFileName);
            captureRequestPath=Path.Combine(evidenceDir,"capture-request");
            if (capturesEnabled)
            {
                Directory.CreateDirectory(evidenceDir);
                try
                {
                    string local=Environment.GetEnvironmentVariable("LOCALAPPDATA");
                    if(String.IsNullOrEmpty(local)) local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if(String.IsNullOrEmpty(local)) throw new IOException("Cannot locate local bitmap settings.");
                    bitmapDir=RawBitmapStorage.Configure(evidenceDir,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),
                        Path.Combine(Path.Combine(local,"UGEVR"),"raw-bmp-root.txt"));
                }
                catch(Exception ex) { Logger.LogWarning("RAW_BMP_DISABLED "+ex.Message); }
            }
            if(captureInputIdentityDetails && gamepadBinding!=null && gamepadBinding.SupportsIdentityCapture && session.Available) inputIdentityCapture=new ControllerIdentityCapture(evidenceDir);
            if(captureCameraRestorationPose && session.Available)
            {
                cameraPoseDiagnostics=new CameraRestorationPoseDiagnostics(evidenceDir);
                cameraPoseCaptureRequests=new CameraPoseCaptureRequests(evidenceDir);
            }
            string rootSelector=Config.Bind("Rendering","RootEyeCamera","",
                "Experimental exact camera/parent. Temporarily renders the camera at scene root to avoid parent rounding. Requires guarded-local restoration. Triggers hierarchy callbacks.").Value;
            if(game!=null) rootSelector=compatibility.RootSelector;
            if(!String.IsNullOrEmpty(rootSelector))
            {
                if(cameraTransformRestoration!=CameraTransformRestoration.GuardedLocal)
                    throw new ArgumentException("RootEyeCamera requires guarded-local camera restoration");
                rootEye=new RootEyeCamera(rootSelector);
            }
            if(cameraTransformRestoration==CameraTransformRestoration.GuardedLocal)
                guardedFailureDiagnostics=GuardedCameraFailureDiagnostics.Create(capturesEnabled,captureCameraRestorationPose,
                    session.Available,evidenceDir,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),captureGuardedFailures);
            if(captureRewiredSourceDetails && session.Available)
            {
                try {rewiredSourceObservation=new RewiredSourceObservation(directory,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),Process.GetCurrentProcess().Id,Stopwatch.Frequency,delegate {return RewiredSourceReader.Read(system);});}
                catch(Exception error) {Logger.LogWarning("REWIRED_SOURCE_OBSERVATION unavailable: "+error.GetType().FullName);}
            }
            if(game!=null) session.AppliedGamePreset=game.Name;
            if(captureRewiredPairSourceDetails && session.Available)
            {
                try {rewiredPairSourceObservation=new RewiredPairSourceObservation(directory,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),Process.GetCurrentProcess().Id,Stopwatch.Frequency,delegate {return RewiredPairSourceReader.Read(system);});}
                catch(Exception error) {Logger.LogWarning("REWIRED_PAIR_SOURCE_OBSERVATION unavailable: "+error.GetType().FullName);}
            }
            if(captureRewiredPairSourceReadiness && session.Available)
            {
                try
                {
                    rewiredPairSourceReadiness=new RewiredPairSourceReadiness(directory,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),Process.GetCurrentProcess().Id,Stopwatch.Frequency,delegate {return RewiredPairSourceReader.Read(system);},Stopwatch.GetTimestamp,delegate {return generation;});
                }
                catch(Exception error){Logger.LogWarning("REWIRED_PAIR_SOURCE_READINESS unavailable: "+error.GetType().FullName);}
            }
            Logger.LogInfo("REWIRED_PAIR_SOURCE_READINESS initialization optIn="+captureRewiredPairSourceReadiness+" sessionAvailable="+session.Available+" created="+(rewiredPairSourceReadiness!=null));
            if (capturesEnabled && session.Available)
                inputProbe=new KeyboardEProbe(directory,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),Process.GetCurrentProcess().Id,Stopwatch.Frequency,PublicKeyboardEReader.Create);
            if(compareHierarchyInventory && session.Available)
                hierarchyProbe=new HierarchyInventoryProbe(directory,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),Process.GetCurrentProcess().Id);
            if(allowEngineInputExperiment && session.Available)
                engineInputExperiment=new EngineEInputExperiment(directory,Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),Process.GetCurrentProcess().Id,Stopwatch.Frequency,PublicEngineEKeyboard.Create,Stopwatch.GetTimestamp);
            var inputType=Type.GetType("UnityEngine.Input, UnityEngine.InputLegacyModule",false) ??
                Type.GetType("UnityEngine.Input, UnityEngine.InputModule",false) ?? Type.GetType("UnityEngine.Input, UnityEngine",false);
            if (inputType!=null)
            {
                var getKeyDownCodeMethod=inputType.GetMethod("GetKeyDown",new[] { typeof(KeyCode) });
                if (getKeyDownCodeMethod!=null)
                    getKeyDownCode=Delegate.CreateDelegate(typeof(Func<KeyCode, bool>),getKeyDownCodeMethod,false) as Func<KeyCode, bool>;
                if (getKeyDownCode==null)
                {
                    var getKeyDownMethod=inputType.GetMethod("GetKeyDown",new[] { typeof(string) });
                    if (getKeyDownMethod!=null)
                        getKeyDown=Delegate.CreateDelegate(typeof(Func<string, bool>),getKeyDownMethod,false) as Func<string, bool>;
                }
            }
            if(Config.Bind("Compatibility","OuterWildsDestroyedCloudGuard",false,
                "Outer Wilds test build only. Skip QuantumMoon.OnDisable when its detached cloud has already been destroyed.").Value)
            {
                GameCompatibility.RequireCloudGuardSupport(game);
                orderedCloudShutdown=Config.Bind("Compatibility","OuterWildsOrderedCloudShutdown",false,
                    "On application quit only, disable the verified QuantumMoon before scene teardown.").Value;
                cloudGuard=OuterCloudGuard.Install(()=>active && runtimeReady && !draining && !quitting && isActiveAndEnabled,
                    message=>Logger.LogInfo(message));
            }
            if(Config.Bind("Compatibility","OuterWildsSeparateTaaHistory",false,
                "Experimental, inspected Outer Wilds build only. Keep separate temporal anti-aliasing components for each eye when desktop TAA is active.").Value)
            {
                if(useDesktopJitter || useEyeCullingMatrix || (game!=null && game.Firewatch))
                    throw new InvalidOperationException("Outer Wilds TAA requires its own projection callback without desktop jitter or eye culling overrides.");
                outerTaa=new OuterTaaAdapter();
                Logger.LogInfo("OUTER_TAA selected; waiting for an active desktop history.");
            }
            if(viewport!=null && viewport.Stacked && (useDesktopJitter || outerTaa!=null || restoreBorrowedCameraCurrent))
                throw new InvalidOperationException("CameraStack requires unjittered eyes without the Camera.current experiment.");
            if(viewport!=null && viewport.Stacked && captureOverlayCanvases && !overlayAfterImageEffects)
                throw new InvalidOperationException("CameraStack requires OverlayAfterImageEffects when borrowing overlay canvases.");
            if (session.SpectatorMode != null)
                SpectatorSettings.Decode(session.SpectatorMode, out profileEye, out profileOrientation);
            poseCompletionWaitMs=session.ApplyStartupPoseWait(poseCompletionWaitMs);
            steadyStatePose=Config.Bind("Rendering","SteadyStatePose",true,
                "On successful OpenVR submission, wait for the next pose on the render thread. Disable to use separate pose callbacks.").Value;
            bool autoPacing=Config.Bind("Rendering","RuntimePacing",true,
                "Release desktop VSync and frame cap during steady-state OpenVR tracking. The explicit runtime pacing switch overrides this setting.").Value;
            if(RuntimePacing.Enabled(requestPacing,steadyStatePose,autoPacing))
            {
                runtimePacing=new RuntimePacing(poseCompletionWaitMs,
                    ()=>Application.targetFrameRate, value=>Application.targetFrameRate=value,
                    ()=>QualitySettings.vSyncCount, value=>QualitySettings.vSyncCount=value,
                    SyncNativePresentPacing);
                Logger.LogWarning("Runtime pacing enabled. A valid OpenVR pose releases the desktop frame cap and VSync. GPU load and tearing may increase.");
            }
            else
            {
                SyncNativePresentPacing(false);
            }
            if(Config.Bind("Rendering","UseUniversalCameraPass",false,
                "Experimental Unity 2019.4.31f1 URP 7 base camera. Requires CameraViewport, no post-processing.").Value)
            {
                if(viewport==null || captureOverlayCanvases || useEyeCullingMatrix ||
                   restoreBorrowedCameraCurrent || useDesktopJitter || outerTaa!=null)
                    throw new InvalidOperationException("UseUniversalCameraPass requires CameraViewport without UI, culling, current-camera or jitter adapters.");
                universal=new UniversalCameraPass();
                viewport.UniversalStack=true;
            }
            if(Config.Bind("Rendering","UseHighDefinitionCameraPass",false,
                "Experimental Unity 2019.4.31f1 HDRP 7. Requires one CameraViewport and separate history cameras.").Value)
            {
                if(universal!=null || viewport==null || viewport.Stacked || captureOverlayCanvases || useEyeCullingMatrix ||
                   restoreBorrowedCameraCurrent || useDesktopJitter || outerTaa!=null)
                    throw new InvalidOperationException("UseHighDefinitionCameraPass requires one CameraViewport without URP, stack, UI, culling, current-camera or jitter adapters.");
                highDefinition=new HighDefinitionCameraPass();
                highDefinition.ResetHistoryOnFrameGap=Config.Bind("Rendering","ResetHdrpHistoryOnFrameGap",false,
                    "Restart HDRP post-processing histories on private TAA cameras after missed Unity frames. Can reduce temporal smoothing and reset exposure.").Value;
            }
            InitializeSrpCoordinator();
            InitializeNativeInputHost();
            InitializeOpenVrVrsHost();
            InitializeOpenVrVrsPolicyWiring();
            if(highDefinition!=null) highDefinition.CoordinatorHost=srpCoordinator;
            if(singleViewScript!=null)
            {
                singleViewScript.RequireRoute(game!=null || preset!=null,viewport!=null && viewport.Stacked,
                    captureOverlayCanvases,universal!=null || highDefinition!=null,useDesktopJitter || outerTaa!=null);
                Logger.LogWarning("Single-view remedy requested. Selected camera scripts will be disabled only during scene eye draws.");
            }
            if(eyeFarClip!=null)
            {
                eyeFarClip.RequireRoute(game!=null || preset!=null,viewport!=null && viewport.Stacked,
                    captureOverlayCanvases,universal!=null || highDefinition!=null,useDesktopJitter || outerTaa!=null);
                Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY EyeFarClipMeters="+eyeFarClip.Meters.ToString("R",CultureInfo.InvariantCulture)+
                    " Built-in OpenVR scene eyes only. Distant geometry and effects may disappear.");
            }
            BindOverlayPresentation();
            if(disableEyeHdr)
            {
                eyeHdr=new EyeHdrOverride(game!=null || preset!=null,viewport!=null && viewport.Stacked,
                    universal!=null || highDefinition!=null,useDesktopJitter || outerTaa!=null);
                Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY DisableEyeHDR: Built-in OpenVR scene draws only. Temporarily clear Camera.allowHDR per eye. Highlights and HDR-dependent effects may change.");
            }
            Publish(true);
            InitializeRuntime();
            if(!isActiveAndEnabled) OnDisable();
            else if(runtimeReady) StartCoroutine(EndFrames(callbacks.Epoch));
        }
        catch (Exception ex) { Fail(ex,true); }
    }

    TargetSet AllocateTargets(EyeTargetSize size)
    {
        var set=new TargetSet();
        try
        {
            for (int i=0;i<2;++i)
            {
                set.Eyes[i]=new RenderTexture(size.Width,size.Height,24,RenderTextureFormat.ARGB32);
                set.Eyes[i].antiAliasing=1;
                if (!set.Eyes[i].Create() || set.Eyes[i].width!=size.Width || set.Eyes[i].height!=size.Height)
                    throw new InvalidOperationException("Eye texture allocation did not match the requested dimensions.");
                if(captureBeforeUi)
                {
                    var copy=set.BeforeUi[i]=new RenderTexture(size.Width,size.Height,0,set.Eyes[i].format,
                        set.Eyes[i].sRGB?RenderTextureReadWrite.sRGB:RenderTextureReadWrite.Linear);
                    copy.antiAliasing=1;
                    if(!copy.Create() || copy.width!=size.Width || copy.height!=size.Height || copy.sRGB!=set.Eyes[i].sRGB)
                        throw new InvalidOperationException("Before-UI texture allocation did not match the eye.");
                    if(captureUncroppedUi)
                    {
                        var full=set.Uncropped[i]=new RenderTexture(copy);
                        if(!full.Create() || full.width!=size.Width || full.height!=size.Height || full.sRGB!=set.Eyes[i].sRGB)
                            throw new InvalidOperationException("Uncropped UI texture allocation did not match the eye.");
                    }
                }
            }
            if(captureOpaqueLeft)
            {
                set.Opaque=new RenderTexture(size.Width,size.Height,0,RenderTextureFormat.ARGB32);
                if(!set.Opaque.Create()) throw new InvalidOperationException("Opaque capture allocation failed.");
            }
            return set;
        }
        catch
        {
            // No render event or native texture handoff has occurred yet.
            foreach (var eye in set.Eyes) if (eye!=null) { eye.Release(); Destroy(eye); }
            foreach (var copy in set.BeforeUi) if (copy!=null) { copy.Release(); Destroy(copy); }
            foreach (var copy in set.Uncropped) if (copy!=null) { copy.Release(); Destroy(copy); }
            if(set.Opaque!=null) { set.Opaque.Release(); Destroy(set.Opaque); }
            throw;
        }
    }

    void InitializeRuntime()
    {
        EVRInitError error=EVRInitError.None;
        try
        {
            system=OpenVR.Init(ref error,EVRApplicationType.VRApplication_Scene);
            if (system==null || error!=EVRInitError.None) throw new InvalidOperationException("OpenVR initialization failed: "+error);
            compositor=OpenVR.Compositor;
            if (compositor==null) throw new InvalidOperationException("OpenVR compositor is unavailable.");
            compositor.SetTrackingSpace(ETrackingUniverseOrigin.TrackingUniverseStanding);
            uint width=0,height=0;
            system.GetRecommendedRenderTargetSize(ref width,ref height);
            var size=new EyeTargetSize(width,height,renderScale,SystemInfo.maxTextureSize);
            renderEvent=GetRenderEventFunc();
            if(gpuTimes!=null) timingEvent=GetEyeTimingEventFunc();
            if (renderEvent==IntPtr.Zero) throw new InvalidOperationException("Native render callback is unavailable.");
            targets=new EyeTargetRecovery<TargetSet>(size,AllocateTargets(size));
            nextSizeCheck=Time.realtimeSinceStartup+1;
            session.EyeTarget=size;
            runtimeReady=true;
            AttachOpenVrHapticsRouter(system);
            AttachOpenVrSixDofProvider(system);
            ResolveControllerProfile("openvr", system);
            AttachWeaponMountController("openvr");
            AttachHeightCalibrator("openvr");
            AttachPointerRayRouter("openvr");
            AcquireBackground();
            Logger.LogInfo("VR_READY resolution="+size.Width+"x"+size.Height+" recommended="+width+"x"+height+" renderScale="+renderScale+" unitsPerMeter="+unitsPerMeter+" captureImages="+capturesEnabled);
            Publish(true);
        }
        catch (Exception ex) { Fail(ex,true); }
    }

    IEnumerator EndFrames(long epoch)
    {
        var end=new WaitForEndOfFrame();
        while (callbacks.Running)
        {
            yield return end;
            if(!callbacks.EndFrame(epoch)) yield break;
            try { Tick(); } catch (Exception ex) { Fail(ex); }
        }
    }

    void Update()
    {
#if UGEVR_V5_MONO
        if(v5Selected)
        {
            RestoreV5Desktop();
            return;
        }
#endif
        if(openXRRequested)
        {
            if(!stopXR && openXR!=null)
            {
                try { desktopSuppression?.BeforeUpdate(); }
                catch(Exception error) { Logger.LogError(error); StopOpenXR(); }
            }
            return;
        }
        if(!callbacks.Update()) return;
        try
        {
            desktopSuppression?.BeforeUpdate();
            if(runtimePacing!=null && runtimePacing.Observe())
                Logger.LogWarning("Runtime pacing yielded to a game edit until VR is re-enabled.");
        }
        catch(Exception error) { Fail(error); return; }
        ++updateCount;
        if (!quitting && inputProbe!=null) inputProbe.Tick(capturesEnabled,Application.isFocused,DateTime.UtcNow,Stopwatch.GetTimestamp());
        if(!quitting && engineInputExperiment!=null) engineInputExperiment.Tick(allowEngineInputExperiment && capturesEnabled,Application.isFocused,DateTime.UtcNow,Stopwatch.GetTimestamp());
        if (session!=null)
        {
            SessionCommand command=session.Poll(DateTime.UtcNow);
            if (command!=null && (pending==null || command.Revision>pending.Revision))
            {
                pending=command; poseCommands.CancelShortcut(); ResetPanel();
                // A command can restart a paused session, but it cannot supply
                // a valid pose or extend a running reacquisition deadline.
                if (tracking.BeginCommand(command.Enabled)) ClearTrackingDiagnostic();
                else if (command.NeedsPose)
                    Logger.LogInfo("TRACKING_WAIT revision="+command.Revision+" recenter="+command.Recenter);
            }
            ApplyCommand();
        }
        CheckDrain();
        if (KeyPressed(KeyCode.F8,"f8"))
        {
            if (active && session!=null && session.CancelPendingEnable(ref pending))
                session.LastError="command: F8 cancelled the pending enable. Send a new revision to retry.";
            SetEnabled(!active);
        }
        if (KeyPressed(KeyCode.F9,"f9")) poseCommands.RequestShortcut(InputClock(),true,ShortcutEligible());
        ReadDisplayTransitionInput();
        TryEarlyPose();
        if(viewport!=null && cameras!=null) viewport.Revalidate(cameras);
        bool cameraLost=cameras!=null && cameras.TakeLoss();
        if(panelReader!=null && (cameraLost || !PanelRegistrationEligible() || !PanelFresh(InputClock()))) ResetPanel();
        if(cameraLost)
        {
            poseCommands.CancelShortcut();
            if(active && !draining && pending==null && Application.isFocused && gameplayGamepad &&
               session.AppliedGamePreset.Length!=0 && gamepadBinding.PauseForScene(generation,InputClock()))
                gamepadPauseUpdate=updateCount;
        }
        TickGamepadDiagnostic();
        TickRewiredDiagnostic(cameraLost);
        TickRewiredSourceObservation();
        TickRewiredPairSourceObservation();
        TickNativeInputHost();
        TickOpenVrVrsHost();
        Publish(cameraLost);
    }

    bool ShortcutContextEligible() { return pending==null && InputContextEnabled() && Application.isFocused; }
    bool ShortcutEligible() { return ShortcutContextEligible() && renderActivity.AllowsInput(true,InputClock()); }
    void RequestShortcutRecenter() { poseCommands.RequestShortcut(InputClock(),false,ShortcutEligible()); }

    void AdjustCamera(int slot,int dx,int dy)
    {
        if(pending!=null || !InputEnabled(true) || !Application.isFocused) return;
        var next=slot<0 ? origin.Offset.Adjust(dx,dy) : cameraSlots[slot];
        if(slot<0 && next==origin.Offset) return;
        session.AppliedCamera=origin.Offset=next;
        session.CameraShortcutCount++;
        Logger.LogInfo("CAMERA_SHORTCUT count="+session.CameraShortcutCount+" offset="+next);
        Publish(true);
    }

    bool InputEnabled(bool started)
    {
        return InputContextEnabled() && renderActivity.AllowsInput(started,InputClock());
    }

    bool InputContextEnabled()
    {
        return !quitting && active && runtimeReady && !draining && !tracking.Paused && cameras.Current!=null;
    }
    double InputClock() {return Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;}
    void TickGamepadDiagnostic()
    {
        if(gamepadBinding==null) return;
        double now=InputClock();bool enabled=InputEnabled(gamepadBinding.Started);
        // Do not register a device while the game is still loading its input
        // actions. After admission keep normal release and camera-change rules.
        if (gameplayGamepad && (!gamepadBinding.Started || gamepadBinding.Complete))
        {
            Camera lastCamera=cameras.Current;
            enabled=enabled && lastCamera!=null && renderActivity.CameraReady(lastCamera.GetInstanceID(),now);
        }
        // A pause can run inside Update before this tick. Reading the device
        // again in that same Update cannot confirm a queued neutral event.
        if(gamepadPauseUpdate!=updateCount)
        {
            gamepadPauseUpdate=null;
            bool releasing=gamepadBinding.Releasing;
            gamepadBinding.Tick(enabled,Application.isFocused,generation,now);
            if(releasing && gamepadBinding.Complete) nextInputReport=0;
        }
        if(gamepadBinding.CancelDual!=null)
        {
            if(now<nextInputReport)return;nextInputReport=now+1;var cancel=gamepadBinding.CancelDual;
            Logger.LogInfo("INPUT_DIAGNOSTIC profile="+gamepadDiagnosticProfile+" sourceAxes="+(gamepadBinding.LastCancelPair.Pair.Available?"pinned_dual_joysticks":"unavailable")+" status="+cancel.Status+" reason="+cancel.Reason+" pairReason="+(gamepadBinding.LastCancelPair.Pair.UnavailableReason ?? "not_read")+" neutralReads="+cancel.NeutralReads+" requiredNeutralReads="+OpenVrDualCancelGamepadDiagnostic.RequiredNeutralReads+" addAttempts="+cancel.AddAttempts+" queues="+cancel.Queues+" appliedStateSamples="+cancel.AppliedSamples+" releaseAttempts="+cancel.ReleaseAttempts+" neutralObserved="+cancel.ReleaseObserved+" removeAttempts="+cancel.RemoveAttempts+" cleanup="+cancel.CleanupStatus+" bindingError="+gamepadBinding.LastError+" identityCapture=unsupported gameConsumption=unknown");
            return;
        }
        if(gamepadBinding.Dual!=null)
        {
            if(now<nextInputReport) return;nextInputReport=now+1;var dual=gamepadBinding.Dual;
            Logger.LogInfo("INPUT_DIAGNOSTIC profile="+gamepadDiagnosticProfile+" sourceAxes="+(gamepadBinding.LastPair.Available?"declared_dual_joysticks":"unavailable")+" status="+dual.Status+" resumed="+dual.Resumed+" resumeCount="+dual.ResumeCount+" reason="+dual.Reason+" pairReason="+(gamepadBinding.LastPair.UnavailableReason ?? "not_read")+" neutralReads="+dual.NeutralReads+" requiredNeutralReads="+OpenVrDualGamepadDiagnostic.RequiredNeutralReads+" addAttempts="+dual.AddAttempts+" queues="+dual.Queues+" appliedStateSamples="+dual.AppliedSamples+" releaseAttempts="+dual.ReleaseAttempts+" neutralObserved="+dual.ReleaseObserved+" removeAttempts="+dual.RemoveAttempts+" cleanup="+dual.CleanupStatus+" bindingError="+gamepadBinding.LastError+" identityCapture=unsupported gameConsumption=unknown");
            return;
        }
        var gamepadDiagnostic=gamepadBinding.Single;var input=gamepadBinding.LastSingle;
        if(gamepadDiagnostic==null) return;
        if(inputIdentityCapture!=null)
        {
            if(input.Available && !inputIdentityCapture.FirstSuccessAttempted) inputIdentityCapture.Capture(input.IdentityDiagnostics,true,false,system);
            if(gamepadDiagnostic.Complete && !inputIdentityCapture.TerminalAttempted) inputIdentityCapture.Capture(gamepadDiagnostic.LastIdentitySnapshot,false,true,system);
        }
        if(now>=nextInputReport)
        {
            nextInputReport=now+1;
            if(inputIdentityCapture!=null && !gamepadDiagnostic.Complete) inputIdentityCapture.Capture(gamepadDiagnostic.LastIdentitySnapshot,false,false,system);
            var identitySnapshot=gamepadDiagnostic.LastIdentitySnapshot;
            Logger.LogInfo("INPUT_DIAGNOSTIC profile="+gamepadDiagnosticProfile+" sourceAxes="+(input.AxesSource ?? "unavailable")+" axis0Metadata="+(input.Axis0Metadata ?? "not_queried")+" axis0Type="+(input.Axis0Type.HasValue?input.Axis0Type.Value.ToString():"unavailable")+" status="+gamepadDiagnostic.Status+" reason="+gamepadDiagnostic.Reason+" identityStage="+(identitySnapshot==null?"not_read":identitySnapshot.Stage)+" identityVerdict="+(identitySnapshot==null?"not_read":identitySnapshot.Verdict)+" identityCaptureAttempts="+(inputIdentityCapture==null?0:inputIdentityCapture.Attempts)+" identityCaptureError="+(inputIdentityCapture==null?"":inputIdentityCapture.LastError)+" nativeUnavailableReason="+gamepadDiagnostic.NativeUnavailableReason+" neutralReads="+gamepadDiagnostic.NeutralReads+" requiredNeutralReads="+gamepadDiagnostic.RequiredNeutralReads+" addAttempts="+gamepadDiagnostic.AddAttempts+
                " queues="+gamepadDiagnostic.Queues+" appliedStateSamples="+gamepadDiagnostic.AppliedSamples+" releaseAttempts="+gamepadDiagnostic.ReleaseAttempts+
                " neutralObserved="+gamepadDiagnostic.ReleaseObserved+" removeAttempts="+gamepadDiagnostic.RemoveAttempts+" cleanup="+gamepadDiagnostic.CleanupStatus+" gameConsumption=unknown");
        }
    }
    void CancelGamepadDiagnostic(string reason,bool reversiblePause=false)
    {
        if(gamepadBinding!=null)
        {
            if(reversiblePause)
            {
                gamepadBinding.Pause(reason,InputClock());
                gamepadPauseUpdate=updateCount;
            }
            else gamepadBinding.Cancel(reason,InputClock());
            nextInputReport=0;TickGamepadDiagnostic();
        }
    }
    void TickRewiredDiagnostic(bool cameraLost=false)
    {
        Camera lastCamera=cameras==null?null:cameras.Current;
        bool loading=rewiredLoadingCamera!=null && (cameraLost || (lastCamera!=null && lastCamera.name==rewiredLoadingCamera));
        bool menuConfirm=rewiredConfirmCamera!=null && lastCamera!=null && lastCamera.name==rewiredConfirmCamera &&
            rewiredFiveDiagnostic.ConfirmDelivered;
        if((loading || menuConfirm) && rewiredFiveDiagnostic.Started && pending==null && active && Application.isFocused)
        {
            var next=rewiredFiveDiagnostic.PauseForLoading(InputClock(),generation,menuConfirm);
            nextRewiredReport=0;
            TickRewiredFiveDiagnostic();
            if(next==null) return;
            rewiredFiveDiagnostic=next;
            rewiredStartCamera=rewiredResumeCamera;
            waitForRewiredCamera=true;
            poseCommands.CancelShortcut();
            nextRewiredReport=0;
            rewiredResumeAfter=InputClock()+2;
            Logger.LogInfo("REWIRED_DIAGNOSTIC recovery=scene_waiting_for_fresh_admission");
        }
        if((waitForRewiredCamera || !String.IsNullOrEmpty(rewiredStartCamera)) &&
            ((rewiredDiagnostic!=null && !rewiredDiagnostic.Complete) || (rewiredFiveDiagnostic!=null && !rewiredFiveDiagnostic.Complete)))
        {
            double observedAt=InputClock();
            if(loading || observedAt<rewiredResumeAfter || lastCamera==null || (!String.IsNullOrEmpty(rewiredStartCamera) && lastCamera.name!=rewiredStartCamera) ||
                !renderActivity.CameraReady(lastCamera.GetInstanceID(),observedAt))
            {
                // A gap during the three neutral reads must restart admission.
                if(rewiredFiveDiagnostic!=null && (rewiredFiveDiagnostic.NeutralReads!=0 || rewiredFiveDiagnostic.ExpiryRecovery))
                    rewiredFiveDiagnostic.Tick(false,Application.isFocused,generation,new RewiredPairSample(),observedAt);
                if(observedAt>=nextRewiredReport)
                {
                    nextRewiredReport=observedAt+1;
                    Logger.LogInfo("REWIRED_DIAGNOSTIC status=waiting_start_camera");
                }
                return;
            }
        }
        if(rewiredFiveDiagnostic!=null)
        {
            bool wasActive=rewiredFiveDiagnostic.Started;
            TickRewiredFiveDiagnostic();
            if(wasActive && rewiredFiveDiagnostic.Complete && recoverRewiredExpiry &&
               pending==null && Application.isFocused && InputEnabled(true))
            {
                var replacement=rewiredFiveDiagnostic.TakeExpiryRecovery(InputClock());
                if(replacement!=null)
                {
                    rewiredFiveDiagnostic=replacement;
                    rewiredStartCamera=rewiredResumeCamera;
                    waitForRewiredCamera=true;
                    poseCommands.CancelShortcut();
                    nextRewiredReport=0;
                    Logger.LogInfo("REWIRED_DIAGNOSTIC recovery=expiry_waiting_for_fresh_admission");
                }
            }
            RecordRewiredStart(rewiredFiveDiagnostic.Started);
            return;
        }
        if(rewiredDiagnostic==null) return;
        double now=InputClock();bool enabled=InputEnabled(rewiredDiagnostic.Started);
        var source=new RewiredRightSample();if(enabled && Application.isFocused && !rewiredDiagnostic.Complete) try {source=OpenVrRewiredRightReader.Read(system,rewiredDiagnosticProfile);} catch { }
        rewiredDiagnostic.Tick(enabled,Application.isFocused,generation,source,now);
        RecordRewiredStart(rewiredDiagnostic.Started);
        if(now>=nextRewiredReport)
        {
            nextRewiredReport=now+1;
            Logger.LogInfo("REWIRED_DIAGNOSTIC status="+rewiredDiagnostic.Status+" reason="+rewiredDiagnostic.Reason+" addAttempts="+rewiredDiagnostic.AddAttempts+" publicUpdateFeedsReturned="+rewiredDiagnostic.AppliedUpdates+" removeAttempts="+rewiredDiagnostic.RemoveAttempts+" cleanup="+rewiredDiagnostic.CleanupStatus+" "+(rewiredDiagnostic.Failure==null?"failureStage=none":rewiredDiagnostic.Failure.ToLog())+(rewiredDiagnostic.CleanupFailure==null?"":" "+rewiredDiagnostic.CleanupFailure.ToCleanupLog())+" gameConsumption=unknown");
            if(rewiredDiagnostic.Readback!=null) Logger.LogInfo("REWIRED_READBACK samples="+rewiredDiagnostic.ReadbackSamples+" sampleAgeSeconds="+(now-rewiredDiagnostic.ReadbackAtSeconds).ToString("R",System.Globalization.CultureInfo.InvariantCulture)+" "+rewiredDiagnostic.Readback.ToLog()+" gameConsumption=unknown");
        }
    }
    void RecordRewiredStart(bool started)
    {
        if(!started || (!waitForRewiredCamera && String.IsNullOrEmpty(rewiredStartCamera))) return;
        waitForRewiredCamera=false;
        rewiredStartCamera=null;
        Logger.LogInfo("REWIRED_DIAGNOSTIC start camera matched after stable submissions");
    }
    bool HasCompetingFirewatchInput() => nativeInputHost != null && nativeInputHost.Active;

    void TickRewiredFiveDiagnostic()
    {
        bool enabled=InputEnabled(rewiredFiveDiagnostic.Started);
        var source=new RewiredPairSample();ulong sourceGeneration=generation;
        if(enabled && Application.isFocused && !rewiredFiveDiagnostic.Complete)
        {
            source=OpenVrRewiredPairReader.ReadSafely(system,InputClock,rewiredDiagnosticProfile,firewatchPanelReservation!=null);
            if(sourceGeneration!=generation) {source.Available=false;source.UnavailableReason="runtime_generation_changed_during_pair_read";}
        }
        bool wasActive=rewiredFiveDiagnostic.Started;
        double now=InputClock();
        rewiredFiveDiagnostic.Tick(enabled,Application.isFocused,generation,source,now,firewatchPanelReservation);
        if(firewatchPanelBinding!=null && !rewiredFiveDiagnostic.Started) ReleaseFirewatchPanelInput();
        if(wasActive && rewiredFiveDiagnostic.Complete) nextRewiredReport=0;
        if(now<nextRewiredReport) return;nextRewiredReport=now+1;
        Logger.LogInfo("REWIRED_DIAGNOSTIC profile="+rewiredDiagnosticProfile+" channelCount="+rewiredFiveDiagnostic.ChannelCount+" status="+rewiredFiveDiagnostic.Status+" resumeCount="+rewiredFiveDiagnostic.ResumeCount+" reason="+rewiredFiveDiagnostic.Reason+" neutralReads="+rewiredFiveDiagnostic.NeutralReads+" requiredNeutralReads=3 addAttempts="+rewiredFiveDiagnostic.AddAttempts+" publicUpdateFeedsReturned="+rewiredFiveDiagnostic.AppliedUpdates+" removeAttempts="+rewiredFiveDiagnostic.RemoveAttempts+" cleanup="+rewiredFiveDiagnostic.CleanupStatus+" "+(rewiredFiveDiagnostic.Failure==null?"failureStage=none":rewiredFiveDiagnostic.Failure.ToLog())+(rewiredFiveDiagnostic.CleanupFailure==null?"":" "+rewiredFiveDiagnostic.CleanupFailure.ToCleanupLog())+" expiryRecovery="+rewiredFiveDiagnostic.ExpiryRecovery+rewiredFiveDiagnostic.CallbackTiming()+" gameConsumption=unknown");
        if(rewiredFiveDiagnostic.Readback!=null) Logger.LogInfo("REWIRED_READBACK samples="+rewiredFiveDiagnostic.ReadbackSamples+" sampleAgeSeconds="+(now-rewiredFiveDiagnostic.ReadbackAtSeconds).ToString("R",System.Globalization.CultureInfo.InvariantCulture)+" "+rewiredFiveDiagnostic.Readback.ToLog()+" gameConsumption=unknown");
    }
    void CancelRewiredDiagnostic(string reason)
    {
        if(rewiredFiveDiagnostic!=null)
        {
            if(allowRewiredResume && reason=="session_disabled") rewiredFiveDiagnostic.DisableForResume(InputClock());
            else rewiredFiveDiagnostic.Cancel(reason,InputClock());
            nextRewiredReport=0;TickRewiredDiagnostic();
        }
        else if(rewiredDiagnostic!=null) {rewiredDiagnostic.Cancel(reason,InputClock());nextRewiredReport=0;TickRewiredDiagnostic();}
    }

    void TickRewiredSourceObservation()
    {
        if(rewiredSourceObservation==null) return;
        bool enabled=!quitting && active && runtimeReady && !draining && renderActivity.Active && !tracking.Paused;
        rewiredSourceObservation.Tick(captureRewiredSourceDetails,enabled,Application.isFocused,generation,DateTime.UtcNow,Stopwatch.GetTimestamp());
        double now=InputClock();if(now<nextRewiredSourceReport) return;nextRewiredSourceReport=now+1;
        Logger.LogInfo("REWIRED_SOURCE_OBSERVATION status="+rewiredSourceObservation.Status+" reason="+rewiredSourceObservation.Reason+" windows="+rewiredSourceObservation.Windows+" samples="+rewiredSourceObservation.Samples+" error="+rewiredSourceObservation.LastError+" authorizesInput=false");
    }
    void TickRewiredPairSourceObservation()
    {
        if(rewiredPairSourceObservation==null && rewiredPairSourceReadiness==null) return;
        bool enabled=!quitting && active && runtimeReady && !draining && renderActivity.Active && !tracking.Paused;
        if(rewiredPairSourceReadiness!=null)
        {
            bool strictActive=rewiredPairSourceObservation!=null && rewiredPairSourceObservation.Active;
            bool hold=rewiredPairSourceReadiness.Tick(captureRewiredPairSourceReadiness,enabled,Application.isFocused,generation,DateTime.UtcNow,Stopwatch.GetTimestamp(),strictActive);
            if(InputClock()>=nextPairReadinessReport)
            {nextPairReadinessReport=InputClock()+1;Logger.LogInfo("REWIRED_PAIR_SOURCE_READINESS status="+rewiredPairSourceReadiness.Status+" attempted="+rewiredPairSourceReadiness.Attempted+" disposed="+rewiredPairSourceReadiness.Disposed+" ownerThread="+rewiredPairSourceReadiness.OnOwnerThread+" requestPresent="+File.Exists(Path.Combine(rewiredPairSourceReadiness.EvidenceDirectory,RewiredPairSourceReadiness.RequestName))+" directory="+rewiredPairSourceReadiness.EvidenceDirectory+" reads="+rewiredPairSourceReadiness.Reads+" reason="+rewiredPairSourceReadiness.Reason+" error="+rewiredPairSourceReadiness.LastError+" qualifiesStrictWindow=false authorizesInput=false");}
            if(hold){if(strictActive)rewiredPairSourceObservation.Cancel("readiness_overlap",DateTime.UtcNow,Stopwatch.GetTimestamp());return;}
        }
        if(rewiredPairSourceObservation==null)return;
        rewiredPairSourceObservation.Tick(captureRewiredPairSourceDetails,enabled,Application.isFocused,generation,DateTime.UtcNow,Stopwatch.GetTimestamp());
        double now=InputClock();if(now<nextRewiredPairSourceReport)return;nextRewiredPairSourceReport=now+1;
        Logger.LogInfo("REWIRED_PAIR_SOURCE_OBSERVATION status="+rewiredPairSourceObservation.Status+" windows="+rewiredPairSourceObservation.Windows+" samples="+rewiredPairSourceObservation.Samples+" reason="+rewiredPairSourceObservation.Reason+" error="+rewiredPairSourceObservation.LastError);
    }

    void ApplyCommand()
    {
        if (pending==null) return;
        if (pending.Enabled && tracking.Paused) return;
        if (!pending.Enabled && pending.Recenter!=null)
        {
            session.LastError="command: recenter requires enabled VR and a valid tracked head sample.";
            return;
        }
        if (pending.Enabled && !runtimeReady)
        {
            session.LastError="command: runtime is unavailable; restart the game after resolving initialization failure.";
            return;
        }
        SetEnabled(pending.Enabled);
        if (draining) return;
        if (pending.NeedsPose) return;
        session.Acknowledge(pending); pending=null;
        Publish(true);
    }

    void SetEnabled(bool value)
    {
        if (value)
        {
            if (draining || !runtimeReady) return;
            if (!active)
            {
                ++generation; frameId=0; phase=0; skippedSkewedPairs=0; active=true; tracking.Reset(); ClearTrackingDiagnostic(); AcquireBackground();
                frameTimeTracker.ResetVrPairClock();
                InitializeSrpCoordinator();
                InitializeOpenVrVrsHost();
                InitializeOpenVrVrsPolicyWiring();
                if (highDefinition != null) highDefinition.CoordinatorHost = srpCoordinator;
                if(allowDualResume && gamepadBinding!=null) gamepadBinding.RequestDualResume();
                if(allowRewiredResume && rewiredFiveDiagnostic!=null)
                {
                    var next=rewiredFiveDiagnostic.ResumeOnce(InputClock());
                    if(next!=null)
                    {
                        rewiredFiveDiagnostic=next;
                        rewiredStartCamera=rewiredResumeCamera;
                        waitForRewiredCamera=waitOnRewiredResume;
                        nextRewiredReport=0;
                        Logger.LogInfo("REWIRED_DIAGNOSTIC recovery=waiting_for_fresh_admission");
                    }
                }
            }
        }
        else if (active)
        {
            RestoreDesktopSuppressionSafely();
            frameTimeTracker.ResetVrPairClock();
            ReleasePacing();
            CancelRewiredDiagnostic("session_disabled");
            active=false; renderActivity.Interrupt(); poseCommands.CancelShortcut();
            CancelGamepadDiagnostic("session_disabled",true);
            RestoreBackground();
            BeginDrain();
        }
    }

    static bool Intact(RenderTexture texture,EyeTargetSize size)
    {
        return texture!=null && texture.IsCreated() && texture.width==size.Width && texture.height==size.Height;
    }

    bool CheckTargets(bool pollRuntime)
    {
        var size=targets.Size;
        bool intact=Intact(eyes[0],size) && Intact(eyes[1],size);
        if(captureBeforeUi)
        {
            intact=intact && Intact(beforeUiEyes[0],size) && Intact(beforeUiEyes[1],size);
            if(captureUncroppedUi)
                intact=intact && Intact(uncroppedUiEyes[0],size) && Intact(uncroppedUiEyes[1],size);
        }
        if(captureOpaqueLeft) intact=intact && Intact(opaqueLeft,size);
        if(intact && (!pollRuntime || Time.realtimeSinceStartup<nextSizeCheck)) return true;
        return RefreshTargets(intact);
    }

    bool RefreshTargets(bool intact)
    {
        var size=targets.Size;
        nextSizeCheck=Time.realtimeSinceStartup+1;
        uint width=0,height=0;
        system.GetRecommendedRenderTargetSize(ref width,ref height);
        if(intact && width==size.RecommendedWidth && height==size.RecommendedHeight) return true;
        var next=new EyeTargetSize(width,height,renderScale,SystemInfo.maxTextureSize);
        if(!targets.Request(next,intact,generation+1))
        {
            session.EyeTarget=next;
            return true;
        }
        renderActivity.Interrupt();
        if(runtimePacing!=null) runtimePacing.Suspend();
        BeginDrain();
        Logger.LogInfo("VR_TARGET_DRAIN generation="+generation+" intact="+intact+" next="+next.Width+"x"+next.Height);
        Publish(true);
        return false;
    }

    void BeginDrain()
    {
        if(hiddenArea!=null) hiddenArea.Dispose();
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        ResetPanel();
        ResetDisplayTransitions();
        if (!active || quitting) ClosePoseHost();
        if(highDefinition!=null) { highDefinition.CoordinatorHost=null; highDefinition.Dispose(); }
        if(!active || quitting)
        {
            DisposeSrpCoordinator();
            ShutdownOpenVrVrsHost(quitting ? "quitting" : "vr_disabled");
        }
        if(outerTaa!=null)
        {
            try { outerTaa.Dispose(); }
            catch(Exception error) { Logger.LogError("Outer Wilds TAA cleanup failed: "+error); }
        }
        if(!active && targets!=null) targets.Cancel();
        if (renderEvent==IntPtr.Zero || draining) return;
        ++generation; ++frameId;
        SetFrameState(generation,frameId);
        GL.IssuePluginEvent(renderEvent,3);
        draining=true; phaseStarted=Time.realtimeSinceStartup;
        // Posting this event does not acknowledge render-thread completion or GPU idle.
    }

    void CheckDrain()
    {
        if (!draining) return;
        try
        {
            ulong acknowledged=GetCompletedDrainGeneration();
            if (acknowledged==generation)
            {
                draining=false; phase=0;
                if(active && targets!=null && targets.Pending)
                {
                    try
                    {
                        if(!targets.Complete(acknowledged,AllocateTargets))
                            throw new InvalidOperationException("Eye target drain generation mismatch.");
                        if (highDefinition != null) highDefinition.CoordinatorHost = srpCoordinator;
                        session.EyeTarget=targets.Size;
                        ++generation; frameId=0; skippedSkewedPairs=0; mirrorQueued=false;
                        Logger.LogInfo("VR_TARGET_REPLACED generation="+generation+" resolution="+targets.Size.Width+"x"+targets.Size.Height);
                        Publish(true);
                    }
                    catch(Exception error) { Fail(error); }
                    return;
                }
                // Keep engine targets alive until process teardown. The bridge releases
                // its COM references here, but no GPU-idle fence is claimed by this API.
                Logger.LogInfo("VR_DISABLED camera restored; native references drained; textures retained until process exit.");
            }
            else if (Time.realtimeSinceStartup-phaseStarted>5 && session!=null)
            {
                if(targets!=null && targets.Pending)
                    Fail(new TimeoutException("Eye target drain timed out. Restart the game if the render thread does not recover."));
                else session.LastError="disable: render callback drain has not completed; keep resources alive and restart the game if it does not recover.";
            }
        }
        catch (Exception ex)
        {
            if(targets!=null && targets.Pending) Fail(ex);
            else if (session!=null) session.LastError="disable: "+ex.Message;
        }
    }

    void ObserveVrPair(long displayTime = 0)
    {
        float elapsedMs = frameTimeTracker.RecordCompletedPairMs(Stopwatch.GetTimestamp());
        if (performancePresets != null) RecordPerformancePair(elapsedMs, displayTime);
    }

    // Unity can complete the render-thread wait during the desktop render.
    // Never touch the cameras here. Only the end-of-frame coroutine consumes
    // poses, retries tracking, renders eyes or applies a pending recenter.
    void ObserveFrameTime()
    {
        long now = Stopwatch.GetTimestamp();
        if (frameTimeTracker.RecordTimestamp(now))
            FlushFrameTimeBaseline(now, false);
    }

    void FlushFrameTimeBaseline(long nowTicks, bool finalReport)
    {
        if (finalReport)
        {
            if (frameTimeFinalFlushed) return;
            frameTimeFinalFlushed = true;
        }
        FrameTimeSummary summary;
        if (!frameTimeTracker.TryComputeSummary(out summary, nowTicks)) return;
        Logger.LogInfo(FrameTimeTracker.FormatLogLine(summary));
        if (!String.IsNullOrEmpty(frameTimeMetricsPath))
        {
            if (finalReport) FrameTimeTracker.TryWriteJson(frameTimeMetricsPath, summary);
            else FrameTimeTracker.QueueWriteJson(frameTimeMetricsPath, summary);
        }
    }

    void OnApplicationPause(bool paused)
    {
        try { desktopSuppression?.SetPaused(paused); }
        catch(Exception error) { Logger.LogError(error); }
    }

    void LateUpdate()
    {
        D3D11VrsCamera.PumpPendingCleanup();
        if(openXRRequested)
        {
            if(!stopXR) ObserveFrameTime();
            PumpOpenXR();
        }
        else if(callbacks.Running)
        {
            ObserveFrameTime();
            TryEarlyPose();
            if(desktopSuppression!=null && desktopSuppression.Pending)
            {
                try
                {
                    // Early pose may already have acknowledged the pair. Otherwise
                    // check once without waiting or advancing the pose scheduler.
                    if(!active || !runtimeReady || tracking.Paused || draining || quitting ||
                        (phase!=1 && (phase!=2 || !TryReadCompletedSubmit(out _)))) desktopSuppression.Restore();
                    else desktopSuppression.BeforeDesktop(SelectCamera(),displayTransitions!=null && displayTransitions.Flat);
                }
                catch(Exception error) { Fail(error); }
            }
        }
    }
    void TryEarlyPose()
    {
        if(!earlyPose || quitting || draining || !active || !runtimeReady || phase!=2 || mirrorQueued) return;
        try { AdvanceToPoseRequest(); }
        catch(Exception error) { Fail(error); }
    }

    void QueueStereoSubmit(bool capturePending)
    {
        handoffQueued=steadyStatePose && !capturePending;
        handoffUnityFrame=Time.frameCount;
        if(handoffQueued && timingEvent!=IntPtr.Zero) handoffQueuedAt=Stopwatch.GetTimestamp();
        GL.IssuePluginEvent(renderEvent,handoffQueued ? SubmitAndWaitForNextPose : 1);
        phase=2; mirrorQueued=false; phaseStarted=Time.realtimeSinceStartup; ++rendered;
    }

    bool TryReadCompletedSubmit(out NativeFrameDiagnostics diag)
    {
        if (GetNativeFrameDiagnostics(out diag, NativeFrameDiagnosticsSize)==0 ||
            diag.CompletedSubmitGeneration!=generation || diag.CompletedSubmitFrame!=frameId) return false;
        if (diag.Generation!=generation || diag.Frame!=frameId) throw new InvalidOperationException("Stale OpenVR submission.");
        if (diag.Status!=0) throw new InvalidOperationException("Native bridge rejected submit: "+diag.Status);
        if (diag.LeftSubmitError!=0 || diag.RightSubmitError!=0)
            throw new InvalidOperationException("OpenVR submit failed: "+diag.LeftSubmitError+","+diag.RightSubmitError);
        return true;
    }

    void AdvanceToPoseRequest()
    {
        bool useHandoff=phase==2 && handoffQueued;
        if (phase==2)
        {
            NativeFrameDiagnostics diag;
            if (!TryReadCompletedSubmit(out diag)) { CheckPhaseTimeout(); return; }
            submittedPairs=diag.SubmittedPairs;
            // Both eyes succeeded even if the camera token expired in flight.
            ObserveVrPair();
            if(cameras.Submitted(pendingCamera,InputClock()))
            {
                lastSubmittedAt=Time.realtimeSinceStartup;
                AcknowledgePanelSubmit();
            }
            phase=0;
            if(pairTiming.Submitted!=0) Logger.LogInfo(pairTiming.Report(generation,frameId));
        }
        if (phase==0)
        {
            if(!CheckTargets(true)) return;
            if (tracking.Observe(false,0,NativePoseCallbackStatus.Success,Time.realtimeSinceStartup)==PoseCallbackDisposition.PauseTracking)
            {
                HandleTrackingInterruption(PoseCallbackDisposition.PauseTracking); return;
            }
            ++frameId;
            claimHandoff=useHandoff;
            poseWaitSpent=false;
            pairTiming=default(PairTiming);
            if(timingEvent!=IntPtr.Zero && frameId%15==0)
                pairTiming.Start=useHandoff ? handoffQueuedAt : Stopwatch.GetTimestamp();
            if(useHandoff)
            {
                poseRequestFrame=handoffUnityFrame;
                pairTiming.PoseQueued=pairTiming.Start;
                phase=1;
                return;
            }
            SetFrameState(generation,frameId);
            waitedLeft=eyes[0].GetNativeTexturePtr();
            waitedRight=eyes[1].GetNativeTexturePtr();
            if(waitedLeft==IntPtr.Zero || waitedRight==IntPtr.Zero || waitedLeft==waitedRight)
            {
                RefreshTargets(false);
                return;
            }
            SetEyeTextures(waitedLeft,waitedRight);
            if(pairTiming.Start!=0) pairTiming.PoseQueued=Stopwatch.GetTimestamp();
            poseRequestFrame=Time.frameCount;
            GL.IssuePluginEvent(renderEvent,0);
            if(pairTiming.Start!=0) GL.IssuePluginEvent(timingEvent,8);
            phase=1; phaseStarted=Time.realtimeSinceStartup;
        }
    }

    bool PoseCompleted(int timeoutMs)
    {
        if(!claimHandoff) return WaitForPoseCompletion(generation,frameId,timeoutMs)!=0;
        int result=ClaimNextPose(generation,frameId,timeoutMs);
        if(result<0) throw new InvalidOperationException("Stale OpenVR pose handoff.");
        return result!=0;
    }

    void Tick()
    {
        desktopSuppression?.Restore();
        if (draining || !active || !runtimeReady) return;
        if(phase!=1)
        {
            AdvanceToPoseRequest();
            if(phase!=1 || (!claimHandoff && poseCompletionWaitMs==0)) return;
        }
        bool poseAcknowledged=PoseCompleted(0);
        if(!poseAcknowledged && !poseWaitSpent && poseCompletionWaitMs>0 &&
           (claimHandoff || poseRequestFrame==Time.frameCount))
        {
            poseWaitSpent=true;
            var started=Stopwatch.GetTimestamp();
            if(!claimHandoff) GL.Flush();
            poseAcknowledged=PoseCompleted(poseCompletionWaitMs);
            poseWaitTotalMs+=(Stopwatch.GetTimestamp()-started)*1000.0/Stopwatch.Frequency;
            ++poseWaitAttempts;
            if(poseAcknowledged) ++poseWaitHits;
        }
        NativeFrameDiagnostics poseDiag = default(NativeFrameDiagnostics);
        if(poseAcknowledged)
        {
            if(GetNativeFrameDiagnostics(out poseDiag,NativeFrameDiagnosticsSize)==0 ||
               poseDiag.Generation!=generation || poseDiag.Frame!=frameId ||
               poseDiag.CompletedPoseGeneration!=generation || poseDiag.CompletedPoseFrame!=frameId)
                throw new InvalidOperationException("Stale OpenVR pose completion.");
        }
        int waitError=poseAcknowledged ? poseDiag.PoseWaitError : 0;
        int poseBridgeStatus=poseAcknowledged ? poseDiag.Status : 0;
        var disposition=tracking.Observe(poseAcknowledged,waitError,(NativePoseCallbackStatus)poseBridgeStatus,Time.realtimeSinceStartup);
        if (disposition==PoseCallbackDisposition.AwaitCallback) { CheckPhaseTimeout(); return; }
        if (disposition==PoseCallbackDisposition.RetryPose || disposition==PoseCallbackDisposition.PauseTracking)
        {
            HandleTrackingInterruption(disposition); return;
        }
        if (disposition==PoseCallbackDisposition.Fail)
            throw new InvalidOperationException("Native pose callback failed: bridgeStatus="+poseBridgeStatus+", poseWaitError="+waitError+
                ". A rejected callback may not have called OpenVR WaitGetPoses.");
        if(!CheckTargets(false)) return;
        if(claimHandoff)
        {
            if(eyes[0].GetNativeTexturePtr()!=waitedLeft || eyes[1].GetNativeTexturePtr()!=waitedRight)
            {
                RefreshTargets(false);
                return;
            }
            if(pairTiming.Start!=0) GL.IssuePluginEvent(timingEvent,8);
        }
        if(pairTiming.Start!=0)
        {
            pairTiming.PoseObserved=Stopwatch.GetTimestamp();
            pairTiming.PoseUnityFrame=poseRequestFrame;
            pairTiming.RenderUnityFrame=Time.frameCount;
        }
        var poseResult=compositor.GetLastPoses(poses,gamePoses);
        if (poseResult!=EVRCompositorError.None) throw new InvalidOperationException("OpenVR GetLastPoses failed: "+poseResult);
        var hmd=poses[OpenVR.k_unTrackedDeviceIndex_Hmd];
        if (!hmd.bPoseIsValid || !hmd.bDeviceIsConnected)
        {
            HandleTrackingInterruption(tracking.Observe(true,0,NativePoseCallbackStatus.InvalidPose,Time.realtimeSinceStartup)); return;
        }
        RigidPose head=StereoOptics.Pose(hmd.mDeviceToAbsoluteTracking);
        tracking.ConfirmValidPose(); ClearTrackingDiagnostic();
        if (enablePoseHost)
        {
            if (PoseHost == null) PoseHost = new OpenVrPoseHost();
            int code;
            int status = PoseHost.Publish(generation, frameId, head, out code);
            if (status != 0)
                Logger.LogWarning("POSE_CLIENT_STOPPED generation="+generation+" frame="+frameId+" status="+status+" client="+code);
            // A callback may synchronously disable or destroy this component.
            if (quitting || draining || !active) return;
        }
        if(panelReader!=null)
        {
            SamplePanel(head,hmd.eTrackingResult);
            if(quitting || draining || !active) return;
        }
        poseCommands.InitializeCalibration(session,head);
        ApplyPoseShortcut(head);
        if (poseCommands.ApplySession(session,pending,active && !draining,head,ref unitsPerMeter,ref retainGameTilt))
        {
            pending=null; Publish(true);
        }
        Camera camera;
        DesktopLayoutFlush desktopFlush=null;
        bool captureHud=displayTransitions==null?captureOverlayCanvases:displayTransitions.CapturesHud(captureOverlayCanvases);
        if(captureHud && flushDesktopLayoutBeforeBorrow)
            desktopFlush=DesktopLayoutFlush.BeforeCameraSelection(true,captureLayoutInputs,layoutInputRootRectIds,SelectCamera,out camera);
        else camera=SelectCamera();
        long selection=cameras.Select(camera);
        if(panelSample.HasValue) CommitPanelSample(selection,head);
        if (selection==0)
        {
            ResetPanel();
            if(runtimePacing!=null) runtimePacing.Suspend();
            if(highDefinition!=null) highDefinition.Dispose();
            if(outerTaa!=null) outerTaa.Dispose();
            phase=0;
            if (session!=null) session.LastError="camera: "+(viewport!=null?viewport.Failure:
                "No enabled perspective camera targeting the desktop was found; a camera adapter/profile may be required.");
            Report("CAMERA_UNAVAILABLE"); return;
        }
        if(runtimePacing!=null) runtimePacing.OnValidPose();
        if (cameraSnapshot != null) SnapshotCamera(camera);
        if (session!=null && session.LastError.Length>0 && session.LastError.StartsWith("camera: ", StringComparison.Ordinal)) session.LastError="";
        if (selection!=pendingCamera)
        {
            if(highDefinition!=null) highDefinition.Dispose();
            if(session!=null) session.CameraSelected(camera.GetInstanceID(),generation,frameId,submittedPairs);
            Logger.LogInfo("CAMERA selected="+camera.name+" depth="+camera.depth);
        }
        if (TryRenderFlatDisplay(camera,selection,head,captureHud)) return;
        if(hierarchyProbe!=null) hierarchyProbe.Tick(capturesEnabled && compareHierarchyInventory,gameObject,Time.frameCount,DateTime.UtcNow,Stopwatch.GetTimestamp());
        var taa=outerTaa==null?null:outerTaa.Select(camera,generation,frameId,eyes[0].width,eyes[0].height);
        Vector3 basePosition=camera.transform.position;
        Quaternion baseRotation=camera.transform.rotation;
        RigidPose rawAnchor=new RigidPose(Position(basePosition),Rotation(baseRotation));
        RigidPose anchor=baseMotion==null?rawAnchor:baseMotion.Sample(rawAnchor,selection,generation,InputClock());
        Array.Clear(pairActualEyes,0,2);
        Array.Clear(pairBeforeRenderProjection,0,2);
        var actualEyes=pairActualEyes;
        var beforeRenderProjection=pairBeforeRenderProjection;
        long pairStartTicks=Stopwatch.GetTimestamp();
        string request=captureRequestPath;
        var poseRequests=cameraPoseCaptureRequests;
        var poseDiagnostics=cameraPoseDiagnostics;
        CameraPoseCaptureRequest poseRequest=null;
        CameraRestorationPoseRecord cameraPoseDetails=null;
        GuardedCameraFailureRecord guardedFailure=guardedFailureDiagnostics!=null && cameraTransformRestoration==CameraTransformRestoration.GuardedLocal?guardedFailureDiagnostics.Begin(frameId,generation,rendered+1):null;
        object pairPipeline=null;
        bool desktopReady;
        using(var rectBuffer=captureHud?overlayRects.Begin():null)
        try
        {
        string captureError;
        bool captureReady=captureWriter.Ready(out captureError) && capturesEnabled;
        if (!captureHud && captureOverlayCanvases && (captureNativeUiState || captureBeforeUi))
            captureReady=false;
        if(captureError!=null) Logger.LogWarning("CAPTURE_WRITE_FAILED "+captureError);
        poseRequest=poseRequests==null?null:poseRequests.BeforePair(captureReady,poseDiagnostics.Attempts<CameraRestorationPoseDiagnostics.MaximumCaptures);
        ulong pairGeneration = generation, pairFrame = frameId;
        string admittedRequest=poseRequest==null?request:poseRequest.RequestPath;
        bool pairCaptureEnabled=captureReady && (poseRequests==null || poseRequest!=null);
        // Freeze capture admission before choosing the submit event. Late files
        // stay on disk until a pair that retains its textures for event 2.
        if((steadyStatePose || refineEyeView || captureEyeHierarchy) && pairCaptureEnabled) pairCaptureEnabled=File.Exists(admittedRequest);
        string[] hierarchy=captureEyeHierarchy && pairCaptureEnabled?new string[2]:null;
        CaptureRequestAdmission captureAdmission=CaptureRequestAdmission.BeforePair(captureNativeUiState,pairCaptureEnabled,captureHud,admittedRequest,captureBeforeUi);
        bool measurePair=pairTiming.Start!=0 && !captureAdmission.CaptureBeforeUi;
        if(measurePair)
        {
            ulong measured=ReadEyeGpuTiming(generation,gpuTimes,(uint)gpuTimes.Length);
            if(measured!=0) Logger.LogInfo("EYE_GPU generation="+generation+" frame="+measured+
                " leftSceneMs="+Number(gpuTimes[0])+" leftUiMs="+Number(gpuTimes[1])+
                " rightSceneMs="+Number(gpuTimes[2])+" rightUiMs="+Number(gpuTimes[3])+
                " beforeEyesMs="+Number(gpuTimes[4])+" betweenEyesMs="+Number(gpuTimes[5])+
                " afterEyesMs="+Number(gpuTimes[6]));
        }
        int copiedEyes=0;
        cameraPoseDetails=poseRequest==null?null:poseDiagnostics.Begin(true,admittedRequest,camera,frameId,basePosition,baseRotation,generation,rendered+1);
        if(poseRequests!=null && poseRequests.LastError!=cameraPoseAdmissionError)
        {
            cameraPoseAdmissionError=poseRequests.LastError;
            if(!String.IsNullOrEmpty(cameraPoseAdmissionError)) Logger.LogWarning("CAMERA_POSE_CAPTURE_ADMISSION "+cameraPoseAdmissionError+"; request retained, image capture deferred.");
        }
        long inventoryStart=measurePair?Stopwatch.GetTimestamp():0;
        OverlayCanvasScope overlays=captureHud?new OverlayCanvasScope(camera,unitsPerMeter,overlayPlaneMeters,includeOverlayLayers,overlayWidthMeters,captureLayoutInputs,layoutInputRootRectIds,captureAdmission.CaptureNativeUiState,nativeUiRendererLimit,panelClipping,null,captureUiGraphicDetails,rectBuffer,depthSliceOnly:depthSlice):null;
        if(measurePair) pairTiming.InventoryTicks=Stopwatch.GetTimestamp()-inventoryStart;
        if(guardedFailure!=null)guardedFailure.Bind(null,overlays);
        if(overlays!=null && (capturesEnabled || measurePair)) overlays.EnableWallTiming();
        if(measurePair && overlays!=null) pairTiming.Overlay=overlays.WallTiming;
        if(overlays!=null) overlays.SetDesktopLayoutFlush(desktopFlush);
        SetOverlayPresentation(overlays,anchor,head,selection);
        if (overlays!=null && overlays.SelectedCount>0 && overlayAfterImageEffects)
        {
            if(overlayCamera==null)
            {
                var owner=new GameObject("UGEVR overlay camera");owner.hideFlags=HideFlags.HideAndDontSave;
                overlayCamera=owner.AddComponent<Camera>();overlayCamera.enabled=false;
            }
            try
            {
                if(depthSlice) overlays.UseDepthSlice(overlayCamera);
                else overlays.UseAfterEffectsCamera(overlayCamera,overlayIsolationLayer,overlaySceneScanLimit);
            }
            catch(OverlayLayerSelectionException selectionError) {WriteLayerFailureDiagnostic(selectionError);overlays.Dispose();throw;}
        }
        var currentContext=restoreBorrowedCameraCurrent?new CameraCurrentScope(camera,true):CameraCurrentScope.Disabled;
        EyeView eyeView=null;
        PanelSkewException skew=null;
        StereoOptics optics=default(StereoOptics);
        try
        {
        if(overlays!=null && overlays.UiMask!=0) currentContext.AllowUiCamera(overlayCamera);
        if(currentContext.Conflict) throw new InvalidOperationException("Camera current experiment failed before borrow: "+currentContext.Outcome);
        using (var jitter=useDesktopJitter?(eyeJitter ?? (eyeJitter=new EyeJitterScope())).Begin(camera,eyes[0].width,eyes[0].height):null)
        using (var restore=pairCameraState.Begin(camera,cameraPoseDetails,cameraTransformRestoration,guardedFailure,useEyeCullingMatrix))
        using (overlays)
        using (eyeView=refineEyeView && pairCaptureEnabled?new EyeView(camera,overlays!=null && overlays.DepthSlice && overlays.UiMask!=0 ? overlayCamera : null,universal==null && highDefinition==null):null)
        using (var eyeFov=matchEyeFov ? pairEyeFov.Begin(camera) : null)
        using (var body=eyeBodyFilter==null?default(EyeBodyFilter.Borrow):eyeBodyFilter.Begin(camera,unitsPerMeter))
        using (var eyeClip=eyeNearClipLimitMeters>0 ? new EyeNearClipScope(camera,eyeNearClipLimitMeters,unitsPerMeter) : default(EyeNearClipScope))
        using (var farClip=eyeFarClip==null ? default(EyeFarClipLimit.Pair) : eyeFarClip.Begin(camera,unitsPerMeter))
        {
            if(guardedFailure!=null)guardedFailure.Bind(restore.CachedLocalRestoration,overlays);
            if(openVrVrsPolicyWiring!=null) openVrVrsPolicyWiring.BeginStereoFrameWork();
            optics=new StereoOptics(system);
            for(int side=0;side<2;++side)
                actualEyes[side]=TrackingMath.ComposeEye(anchor,head,optics[side].EyeToHead,origin,unitsPerMeter,retainGameTilt);
            pairPipeline=highDefinition!=null?highDefinition.SelectPair(eyes[0],eyes[1]):universal==null?null:universal.Select();
            if(srpStereoReuse!=null && !srpStereoReuse.ValidateOrDisposeOnPipelineSwap())
                srpStereoReuse=null;
            var srpPair=default(SrpCoordinatorRuntimeHost.PairLease);
            if(srpCoordinator!=null && srpCoordinator.Active)
            {
                bool shadowsReady=srpCoordinator.ShadowBridgeReady;
                bool geometry=shadowsReady || srpCoordinator.CullBridgeReady;
                float near=geometry?(eyeNearClipLimitMeters>0?eyeClip.EffectiveNear:camera.nearClipPlane):0;
                float far=geometry?(eyeFarClip!=null?farClip.Effective:camera.farClipPlane):0;
                srpPair=srpCoordinator.BeginPair(
                    Time.frameCount,camera,
                    actualEyes[0],geometry?optics[0].Frustum(near,far):default(EyeFrustum),
                    actualEyes[1],geometry?optics[1].Frustum(near,far):default(EyeFrustum),
                    shadowsReady?QualitySettings.shadowDistance:0,shadowsReady?QualitySettings.shadowCascades:0,disableOcclusionCulling);
            }
            using(srpPair)
            {
            if(overlays!=null && overlays.DepthSlice && !String.IsNullOrEmpty(fullViewCanvas))
            {
                for(int i=0;i<2;i++)
                {
                    var eye=optics[i];
                    var eyePose=eye.EyeToHead;
                    var offset=eyePose.Position;
                    overlays.CoverEye(fullViewCanvas,eye.Frustum(1,2),
                        new Position(offset.X*unitsPerMeter,offset.Y*unitsPerMeter,offset.Z*unitsPerMeter),eyePose.Rotation);
                }
            }
            long panelStart=measurePair?Stopwatch.GetTimestamp():0;
            if(overlays!=null) overlays.PrepareForPair();
            if(measurePair)
            {
                pairTiming.Prepared=Stopwatch.GetTimestamp();
                pairTiming.PanelTicks=pairTiming.Prepared-panelStart;
            }
            for (int i=0;i<2;++i)
            {
                if(!cameras.Valid(selection)) break;
                var eye=optics[i];
                var eyeToHead=eye.EyeToHead;
                bool canted=Math.Abs(eyeToHead.Rotation.W)<0.99999999;
                var eyeTransform=camera.transform;
                Vector3 targetPosition=Vector(actualEyes[i].Position);
                eyeTransform.position=targetPosition;
                var requestedRotation=QuaternionValue(actualEyes[i].Rotation);
                eyeTransform.rotation=requestedRotation;
                bool atTranslationLimit=false;
                Vector3? beforeAxis=null,beforeFinish=null;
                if(refineEyePosition) EyePositionRefinement.Apply(eyeTransform,actualEyes[i].Position,
                    (float)unitsPerMeter,out atTranslationLimit,out beforeAxis,out beforeFinish);
                restore.RecordOwnedEyePose();
                if(rootEye!=null && i==0 && pairCaptureEnabled)
                {
                    string mismatch=rootEye.UnmatchedParent(eyeTransform);
                    if(mismatch!=null) Logger.LogInfo("ROOT_EYE_SKIPPED parent="+CameraDiagnostics.Text(mismatch));
                }
                var rootScope=rootEye==null?null:rootEye.Begin(eyeTransform,targetPosition,requestedRotation,unitsPerMeter);
                using(rootScope)
                {
                if(rootScope!=null) atTranslationLimit=false;
                camera.ResetWorldToCameraMatrix();
                eyeClip.Apply();
                if(eyeFarClip!=null) farClip.Project(eye);
                else camera.projectionMatrix=EyeCameraProjection.Projection(eye,camera.nearClipPlane,camera.farClipPlane,eyeFov);
                if (disableOcclusionCulling) camera.useOcclusionCulling=false;
                camera.rect=new Rect(0,0,1,1);
                camera.targetTexture=eyes[i];
                beforeRenderProjection[i]=camera.projectionMatrix;
                var stableProjection=beforeRenderProjection[i];
                if(refineEyeView) EyeView.Refine(camera,actualEyes[i].Position,unitsPerMeter);
                bool stacked=viewport!=null && viewport.Stacked;
                Matrix4x4 stackView=stacked?camera.worldToCameraMatrix:default(Matrix4x4);
                // Evidence must describe the applied engine transform, including
                // Unity float precision, rather than only the requested math result.
                actualEyes[i]=new RigidPose(Position(eyeTransform.position),Rotation(eyeTransform.rotation));
                if(hierarchy!=null) hierarchy[i]=CameraDiagnostics.EyeHierarchy(eyeTransform,atTranslationLimit,beforeAxis,beforeFinish);
                if (overlays!=null) overlays.ApplyEye(i);
                bool separateUi=overlays!=null && overlays.UiMask!=0;
                if(separateUi)
                {
                    overlays.ValidateLayerExclusive(i==0?"before game left":"before game right");
                    OverlayCameraPass.Prepare(camera,overlayCamera,overlays.UiMask,lightweightUi);
                    if(!loggedUiSettings && capturesEnabled)
                    {
                        Logger.LogInfo("OVERLAY_CAMERA lightweight="+lightweightUi+
                            " sceneDepth="+(int)camera.depthTextureMode+" sceneHdr="+camera.allowHDR+" sceneMsaa="+camera.allowMSAA+
                            " uiDepth="+(int)overlayCamera.depthTextureMode+" uiHdr="+overlayCamera.allowHDR+" uiMsaa="+overlayCamera.allowMSAA);
                        loggedUiSettings=true;
                    }
                    if(overlays.DepthSlice)
                    {
                        double depth;
                        Position normal;
                        var slicePosition=overlays.SliceEye(actualEyes[i],!copyPanelOnly || canted,out depth,out normal);
                        overlayCamera.transform.position=Vector(slicePosition);
                        overlayCamera.ResetWorldToCameraMatrix();
                        if(refineEyeView)
                        {
                            if(eyeView!=null) eyeView.RecordSliceBefore(i);
                            var measured=actualEyes[i].Position;
                            var center=EyeView.Center(camera.worldToCameraMatrix,measured,unitsPerMeter);
                            EyeView.Refine(overlayCamera,slicePosition+(center-measured)*OverlayPanelGeometry.SliceScale,
                                unitsPerMeter*OverlayPanelGeometry.SliceScale);
                        }
                        // Center the oblique clip plane on the tracked rig. In
                        // large hierarchies the rounded Transform can be tens
                        // of micrometers away from the refined scene origin.
                        if(canted && refineEyeView)
                            depth=OverlayPanelGeometry.TrackedDepth(overlays.PlaneDistance,eyeToHead.Position.Z*unitsPerMeter);
                        float near=(float)(depth*.99),far=(float)(depth*1.01);
                        overlayCamera.nearClipPlane=near;
                        overlayCamera.farClipPlane=far;
                        overlayCamera.projectionMatrix=EyeCameraProjection.Projection(eye,near,far,null,normal,depth);
                        overlayCamera.ResetCullingMatrix();
                    }
                }
                // Copy the stable asymmetric frustum to the effect-free UI
                // camera before applying the shared sample to the scene.
                if(jitter!=null)
                {
                    jitter.Apply(beforeRenderProjection[i],separateUi?overlayCamera:null);
                    beforeRenderProjection[i]=camera.projectionMatrix;
                }
                if(useEyeCullingMatrix) restore.PrepareEyeCulling();
                if(eyeView!=null) eyeView.Eye=i;
                currentContext.MarkRender(camera);
                if(measurePair) GL.IssuePluginEvent(timingEvent,9+3*i);
                bool readShadows=srpPair.Active && srpCoordinator.ShadowBridgeReady;
                // SpectatorOutput blits this very texture, including lens-hidden pixels.
                var mask=DesktopSource==(i==0?SpectatorEye.Left:SpectatorEye.Right)?null:hiddenArea;
                var shadows=eyeShadows==null?null:eyeShadows.Begin(unitsPerMeter,i);
                using(shadows)
                using(taa==null?default(StereoTaaHistory.Pass):taa.BeginEye(i,beforeRenderProjection[i]))
                using(eyeHdr==null?default(EyeHdrOverride.Draw):eyeHdr.Begin(camera))
                using(var script=singleViewScript==null?default(SingleViewScript.Draw):singleViewScript.Begin(camera))
                using(highDefinition!=null || mask==null?default(HiddenAreaMeshPass.Scope):mask.Begin(camera,eyes[i],i,
                    universal!=null?HiddenAreaMeshPass.Pipeline.Universal:HiddenAreaMeshPass.Pipeline.BuiltIn))
                using(var srpEye=(srpPair.Active && highDefinition==null)?srpCoordinator.BeginEye(i,camera,Time.frameCount,
                    readShadows?QualitySettings.shadowDistance:0,readShadows?QualitySettings.shadowCascades:0,0UL,readShadows && QualitySettings.shadows!=ShadowQuality.Disable,disableOcclusionCulling):default(SrpCoordinatorRuntimeHost.EyeLease))
                {
                    using (highDefinition != null || openVrVrsHost == null ? default(D3D11VrsCamera.Lease) : openVrVrsHost.Begin(camera, i, stableProjection))
                    {
                        if(highDefinition!=null) highDefinition.Render(camera,eyeView,pairPipeline,i,mask,openVrVrsHost,stableProjection);
                        else if(universal!=null && stacked)
                        {
                            var child=viewport.Viewmodel;
                            if(child==null) throw new InvalidOperationException("Selected URP overlay disappeared.");
                            universal.RenderStack(camera,eyeView,pairPipeline,child,
                                EyeCameraProjection.Projection(eye,child.nearClipPlane,child.farClipPlane));
                        }
                        else if(universal!=null) universal.Render(camera,eyeView,pairPipeline);
                        else if(i==0 && separateUi && captureAdmission.CaptureBeforeUi && captureOpaqueLeft)
                            RenderWithOpaqueCapture(camera,overlays);
                        else if(overlays!=null) overlays.RenderGameEye(i);else camera.Render();
                    }
                    if(srpEye.Active) srpEye.CommitLeftEyeIfAuthorized();
                    if(singleViewScript!=null) script.Verify();
                    if(eyeFarClip!=null)
                    {
                        farClip.Verify();
                        if(i==1 && !farClipReported)
                        {
                            farClipReported=true;
                            Logger.LogInfo("EYE_FAR_CLIP generation="+pairGeneration+" frame="+pairFrame+
                                " beforeUnits="+Number(farClip.Original)+" eyeUnits="+Number(farClip.Effective)+
                                " unitsPerMeter="+Number(unitsPerMeter));
                        }
                    }
                    if(taa!=null) taa.VerifyEye();
                    if(outerTaa!=null && captureAdmission.CaptureBeforeUi) outerTaa.Observe(i);
                }
                if(measurePair) GL.IssuePluginEvent(timingEvent,10+3*i);
                if(shadows!=null && shadows.Overridden)
                    Logger.LogWarning("Game changed shadow distance during eye rendering. Leaving game settings in control.");
                if(captureAdmission.CaptureBeforeUi)
                    Logger.LogInfo("EYE_SHADOW eye="+i+" applied="+(shadows==null?"unchanged":shadows.Applied.ToString(CultureInfo.InvariantCulture))+
                        " after="+QualitySettings.shadowDistance.ToString(CultureInfo.InvariantCulture));
                if(eyeView!=null) eyeView.Eye=-1;
                if(!cameras.Valid(selection)) break;
                if(jitter!=null) jitter.Verify();
                if(useEyeCullingMatrix) restore.VerifyEyeCulling();
                if(stacked && universal==null)
                {
                    var child=viewport.Viewmodel;
                    if(child==null) throw new InvalidOperationException("Selected viewmodel camera disappeared.");
                    ViewmodelPass.Render(camera,child,eyes[i],stackView,
                        EyeCameraProjection.Projection(eye,child.nearClipPlane,child.farClipPlane),separateUi?overlays.UiMask:0);
                    if(!cameras.Valid(selection)) break;
                }
                if(overlays!=null) overlays.ValidateInactiveCanvases("after game render");
                if(separateUi)
                {
                    overlays.ValidateLayerExclusive(i==0?"after game left":"after game right");
                    if(captureAdmission.CaptureBeforeUi)
                    {
                        Graphics.CopyTexture(eyes[i],beforeUiEyes[i]);
                        ++copiedEyes;
                    }
                    currentContext.MarkRender(overlayCamera);
                    if(eyeView!=null) eyeView.SliceEye=i;
                    if(copyPanelOnly)RenderPanelRegion(overlays,i,canted,captureAdmission.CaptureBeforeUi && captureUncroppedUi);
                    else overlays.RenderUiEye(i);
                    if(eyeView!=null) eyeView.SliceEye=-1;
                    overlays.ValidateLayerExclusive(i==0?"after UI left":"after UI right");
                }
                if(measurePair) GL.IssuePluginEvent(timingEvent,11+3*i);
                if(overlays!=null) overlays.ValidateInactiveCanvases("after UI render");
                if (overlays!=null) overlays.RecordAfterRender(i);
                }
                if(rootScope!=null && pairCaptureEnabled) Logger.LogInfo("ROOT_EYE_RESTORED eye="+i);
                if(cameraPoseDetails!=null)cameraPoseDetails.Observe(i==0?"after_left_render":"after_right_render");
            }
            }
            if(measurePair) pairTiming.Rendered=Stopwatch.GetTimestamp();
        }
        }
        catch(PanelSkewException error) {skew=error;}
        finally
        {
            try
            {
                if(overlays!=null) overlays.Dispose();
                if(overlayCamera!=null) overlayCamera.targetTexture=null;
                if(overlays!=null) overlays.RebuildRestoredGeometry();
                if(cameraPoseDetails!=null)cameraPoseDetails.Observe("after_canvas_flush");
            }
            finally
            {
                currentContext.Dispose();
                if(cameraPoseDetails!=null)cameraPoseDetails.Observe("after_current_context");
                if(overlays!=null) overlays.SetCurrentCameraRestoration(currentContext);
                if(currentContext.Conflict) Logger.LogError("CAMERA_CURRENT_OWNERSHIP_CONFLICT "+currentContext.Outcome+"; foreign state preserved or restoration unverified.");
            }
            if(overlays!=null) overlays.CaptureNativeUiAfterRestoration();
            if(currentContext.Conflict && overlays!=null) WriteUiFailureDiagnostic(overlays);
            if(overlays!=null)
                try {overlays.ValidateInactiveCanvases("after desktop restoration");}
                catch(InvalidOperationException inactiveError) {Logger.LogError(inactiveError.Message);}
            if (overlays!=null && overlays.RestorationConflicts>0)
            {
                Logger.LogError("UI_RESTORATION_CONFLICT "+overlays.RestorationError);
                if (session!=null) session.LastError="UI restoration conflict: "+overlays.RestorationError;
                WriteUiFailureDiagnostic(overlays);
            }
        }
        if(currentContext.Conflict) throw new InvalidOperationException("Camera current ownership experiment failed: "+currentContext.Outcome);
        if (overlays!=null && overlays.RestorationConflicts>0) throw new InvalidOperationException("UI state could not be fully restored: "+overlays.RestorationError);
        // Scene callbacks can run inside Camera.Render. Always unwind the
        // borrowed state first, then discard both eyes before native handoff.
        if(viewport!=null) viewport.Revalidate(cameras);
        if(!cameras.Valid(selection))
        {
            ResetPanel();
            skippedSkewedPairs=0;
            phase=0;
            Report("CAMERA_CHANGED_DURING_PAIR");
            Publish(true);
            return;
        }
        // Camera transitions can briefly skew the projected panel. Discard both
        // eyes after restoration and wait for a fresh pose before trying again.
        if(skew!=null)
        {
            ResetPanel();
            if(++skippedSkewedPairs>3) throw new InvalidOperationException("Persistent panel skew after three retries.",skew);
            Logger.LogWarning("UI_PANEL_SKEW skipped frame="+frameId+" generation="+generation+" consecutive="+skippedSkewedPairs);
            renderActivity.SkipPanelPair(); phase=0;
            return;
        }
        if(!callbacks.Running || !active || draining || !CheckTargets(false)) return;
        if(taa!=null)
        {
            outerTaa.CommitPair();
            if(!loggedTaa) { Logger.LogInfo("OUTER_TAA verified separate histories for both eye renders."); loggedTaa=true; }
        }
        skippedSkewedPairs=0;
        pendingCamera=selection;
        if (overlays!=null && overlays.UnexpectedGeometryChanges>0 && ReportDue()) Report("UI_RENDER_STATE_CHANGED count="+overlays.UnexpectedGeometryChanges+"; inspect appliedEyes/afterRenderEyes before claiming UI stereo correctness.");
        if(measurePair) pairTiming.Restored=Stopwatch.GetTimestamp();
        // Unity may recreate a texture in place during Camera.Render. A new
        // native resource must never inherit the pose of the previous pair.
        if(eyes[0].GetNativeTexturePtr()!=waitedLeft || eyes[1].GetNativeTexturePtr()!=waitedRight)
        {
            RefreshTargets(false);
            return;
        }
        DrawPanel(optics,head);
        SetEyeTextures(waitedLeft,waitedRight);
        if(measurePair) pairTiming.Submitted=Stopwatch.GetTimestamp();
        if(measurePair) GL.IssuePluginEvent(timingEvent,15);
        QueueStereoSubmit(pairCaptureEnabled);
        if(openVrVrsPolicyWiring!=null) openVrVrsPolicyWiring.CompleteStereoFrameWork();
        desktopReady=PresentDesktop(pairGeneration, pairFrame);
        // A producer may still hold capture-request open. A diagnostic file
        // conflict must not tear down an already submitted stereo session.
        bool consumeCapture=false;
        try
        {
            consumeCapture=poseRequests==null?captureAdmission.TryConsume(request):
                poseRequest!=null && poseRequest.TryConsume(captureAdmission,cameraPoseDetails!=null);
        }
        catch(Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            if(!captureDeleteWarning) Logger.LogWarning("CAPTURE_REQUEST_DEFERRED "+error.GetType().Name);
            captureDeleteWarning=true;
        }
        if (consumeCapture)
        {
            long readStartTicks=Stopwatch.GetTimestamp();
            var snapshots=new System.Collections.Generic.List<EyeSnapshot>(7);
            Texture2D staging=null;
            captureDeleteWarning=false;
            if(cameraPoseDetails!=null)cameraPoseDetails.CaptureRequestConsumed=true;
            try
            {
                if(cameraPoseDetails!=null)cameraPoseDetails.EyeCaptureAttempts=1;
                snapshots.Add(CaptureEye(ref staging,eyes[0],"eye-0"));
                if(cameraPoseDetails!=null)cameraPoseDetails.EyeCaptureAttempts=2;
                snapshots.Add(CaptureEye(ref staging,eyes[1],"eye-1"));
                if(cameraPoseDetails!=null)cameraPoseDetails.EyeCapturesReturned=true;
                if(copiedEyes==2)
                {
                    snapshots.Add(CaptureEye(ref staging,beforeUiEyes[0],"before-ui-0"));
                    snapshots.Add(CaptureEye(ref staging,beforeUiEyes[1],"before-ui-1"));
                    if(captureUncroppedUi)
                    {
                        snapshots.Add(CaptureEye(ref staging,uncroppedUiEyes[0],"uncropped-ui-0"));
                        snapshots.Add(CaptureEye(ref staging,uncroppedUiEyes[1],"uncropped-ui-1"));
                    }
                    if(captureOpaqueLeft) snapshots.Add(CaptureEye(ref staging,opaqueLeft,"opaque-0"));
                }
                else if(captureAdmission.CaptureBeforeUi)
                    Logger.LogWarning("CAPTURE_BEFORE_UI no separate UI pair at frame="+rendered);
            }
            finally
            {
                if(staging!=null) Destroy(staging);
                if(cameraPoseDetails!=null)cameraPoseDetails.Observe("after_eye_captures");
            }
            long readEndTicks=Stopwatch.GetTimestamp();
            bool gameCameraRestored=cameraPoseDetails==null?
                camera.transform.position==basePosition && camera.transform.rotation==baseRotation:
                CameraRestorationComparison.Evaluate(camera,basePosition,baseRotation,cameraPoseDetails);
            if(cameraPoseDetails!=null)cameraPoseDetails.ExistingGameCameraRestored=gameCameraRestored;
            if(eyeBodyFilter!=null) Logger.LogInfo("EYE_BODY_FILTER frame="+rendered+" status="+eyeBodyFilter.Status);
            string receipt=CaptureJson(head,rawAnchor,anchor,actualEyes,gameCameraRestored,eyeView,hierarchy,copiedEyes==2 && captureUncroppedUi);
            try { CameraDiagnostics.Write(evidenceDir,rendered,system,camera,beforeRenderProjection,overlays==null?null:overlays.DiagnosticJson(),captureNearbyRenderers?(float)unitsPerMeter:0); }
            catch (Exception diagnosticError) { Logger.LogWarning("Capture diagnostics unavailable: "+diagnosticError.Message); }
            long diagnosticEndTicks=Stopwatch.GetTimestamp();
            ulong ticket=bitmapDir==null ? 0 : BeginDeferredMirrorCapture(Path.Combine(bitmapDir,"compositor-left-"+rendered+".bmp"),
                Path.Combine(bitmapDir,"compositor-right-"+rendered+".bmp"),generation,frameId);
            if(bitmapDir==null)
                captureWriter.Start(evidenceDir,rendered.ToString(CultureInfo.InvariantCulture),snapshots.ToArray(),receipt);
            else if(ticket==0) Logger.LogWarning("CAPTURE_WRITE_FAILED mirror capture already pending");
            else
            {
                mirrorQueued=true;
                GL.IssuePluginEvent(renderEvent,2);
                captureWriter.Start(evidenceDir,rendered.ToString(CultureInfo.InvariantCulture),snapshots.ToArray(),receipt,ticket);
            }
            double ms=1000.0/Stopwatch.Frequency;
            Logger.LogInfo("CAPTURE_TIMING frame="+rendered+" images="+snapshots.Count+
                " pairToReadMs="+Number((readStartTicks-pairStartTicks)*ms)+
                " readbackMs="+Number((readEndTicks-readStartTicks)*ms)+
                " diagnosticsMs="+Number((diagnosticEndTicks-readEndTicks)*ms)+
                " enqueueMs="+Number((Stopwatch.GetTimestamp()-diagnosticEndTicks)*ms));
        }
        if (ReportDue())
            Report("VR_FRAME rendered="+rendered+" submitted="+submittedPairs+" frame="+frameId+" generation="+generation+
                (overlays==null?"":" uiOverlayRoots="+overlays.SelectedCount+" uiPlane="+overlays.PlaneDistance+" excludedUILayers="+(overlays.OverlayLayerMask & ~overlays.AppliedMask)));
        }
        finally
        {
            if(guardedFailure!=null)
            {
                guardedFailure.PublishAfterPairUnwind();
                if(!String.IsNullOrEmpty(guardedFailureDiagnostics.LastError))Logger.LogWarning("GUARDED_CAMERA_FAILURE_EVIDENCE "+guardedFailureDiagnostics.LastError+" stage="+guardedFailureDiagnostics.LastFailureStage+" exception_kind="+guardedFailureDiagnostics.LastExceptionKind);
            }
            try
            {
                if(cameraPoseDetails!=null)
                {
                    cameraPoseDetails.Publish();
                    Logger.LogInfo("CAMERA_RESTORATION_POSE_DIAGNOSTIC attempts="+poseDiagnostics.Attempts+" error="+poseDiagnostics.LastError);
                }
            }
            finally {if(poseRequest!=null)poseRequest.Dispose();}
        }
        if(desktopSuppression!=null && active && !quitting && !draining && desktopReady &&
            cameras.Valid(selection))
            desktopSuppression.AfterPair(camera,selection,generation,
                (ISrpDesktopPass)universal ?? highDefinition,pairPipeline,universal!=null?viewport.Viewmodel:null);
    }

    void HandleTrackingInterruption(PoseCallbackDisposition disposition)
    {
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        if(runtimePacing!=null) runtimePacing.Suspend();
        if (disposition==PoseCallbackDisposition.RetryPose) SuspendPanelTracking();
        else ResetPanel();
        if(baseMotion!=null) baseMotion.Reset();
        poseCommands.CancelShortcut();
        bool firstReport=trackingDiagnostic==null;
        renderActivity.Interrupt(); phase=0;
        // Release paired gameplay controls before the next Update can mistake
        // a transient tracking gap for a permanent session stop.
        if(gameplayGamepad && gamepadBinding.Dual!=null) gamepadBinding.Dual.TrackingLost(generation,InputClock());
        if(rewiredFiveDiagnostic!=null) rewiredFiveDiagnostic.TrackingLost(generation,InputClock());
        if (disposition==PoseCallbackDisposition.PauseTracking)
        {
            SetEnabled(false);
            trackingDiagnostic="tracking: VR paused after five seconds without a valid HMD pose. Wake/reconnect the headset, then explicitly enable VR with F8 or the session controller. Pending recenter was not applied; native drain may still be pending.";
            Logger.LogWarning("TRACKING_PAUSED "+trackingDiagnostic);
        }
        else
        {
            trackingDiagnostic="tracking: HMD pose is invalid or disconnected; reacquiring for up to five seconds. Eye rendering, submission and recenter are suspended.";
            if (ReportDue()) Report("TRACKING_REACQUIRING generation="+generation+" frame="+frameId);
        }
        if (session!=null) session.LastError=trackingDiagnostic;
        Publish(firstReport || disposition==PoseCallbackDisposition.PauseTracking);
    }
    void ProjectPanel(OverlayCanvasScope overlays,RenderTexture target,PanelCoverage region,bool canted,bool verify)
    {
        if(overlays.SelectedCount==0) throw new InvalidOperationException("No panel to copy.");
        for(int root=0;root<overlays.SelectedCount;root++)
        {
            overlays.GetPanelCorners(root,panelCorners);
            for(int i=0;i<4;i++)
            {
                Vector3 point=overlayCamera.WorldToViewportPoint(panelCorners[i]);
                panelPixels[i]=new Position(point.x*target.width,point.y*target.height,point.z);
            }
            var next=root==0 && !verify?region:panelCheck;
            next.Set(panelPixels,target.width,target.height,canted);
            if(next!=region && !region.SameRegion(next))
                throw new InvalidOperationException("UI roots disagree or moved during the isolated render.");
        }
    }

    void RenderWithOpaqueCapture(Camera camera,OverlayCanvasScope overlays)
    {
        // Clear old pixels so an unsupported camera event leaves a visible sentinel.
        var previous=RenderTexture.active;
        try {RenderTexture.active=opaqueLeft;GL.Clear(false,true,Color.magenta);}
        finally {RenderTexture.active=previous;}
        const UnityEngine.Rendering.CameraEvent stage=UnityEngine.Rendering.CameraEvent.BeforeImageEffectsOpaque;
        using(var copy=new UnityEngine.Rendering.CommandBuffer())
        {
            copy.name="UGEVR opaque capture";
            copy.Blit(UnityEngine.Rendering.BuiltinRenderTextureType.CurrentActive,opaqueLeft);
            try
            {
                camera.AddCommandBuffer(stage,copy);
                overlays.RenderGameEye(0);
            }
            finally {if(camera!=null) camera.RemoveCommandBuffer(stage,copy);}
        }
    }
    void RenderPanelRegion(OverlayCanvasScope overlays,int eye,bool canted,bool captureFull)
    {
        var target=eyes[eye];
        RenderTexture scratch=null;
        try
        {
            var region=copiedPanels[eye];
            ProjectPanel(overlays,target,region,canted,false);
            scratch=RenderTexture.GetTemporary(target.width,target.height,24,target.format,
                target.sRGB?RenderTextureReadWrite.sRGB:RenderTextureReadWrite.Linear,1);
            // Unity 2017 can defer allocating a pooled texture until first render.
            // CopyTexture requires its native surface before that render.
            if(scratch==null || (!scratch.IsCreated() && !scratch.Create()) ||
                scratch.width!=target.width || scratch.height!=target.height || scratch.sRGB!=target.sRGB)
                throw new InvalidOperationException("UI scratch target does not match the scene eye.");
            // Preserve blending against the scene, including UI shaders that read destination color.
            Graphics.CopyTexture(target,scratch);
            overlayCamera.targetTexture=scratch;
            overlays.RenderUiEye(eye);
            overlayCamera.targetTexture=scratch;
            ProjectPanel(overlays,target,region,canted,true);
            if(captureFull) Graphics.CopyTexture(scratch,uncroppedUiEyes[eye]);
            foreach(var run in region.Runs)
                Graphics.CopyTexture(scratch,0,0,run.Left,run.Bottom,run.Width,run.Height,
                    target,0,0,run.Left,run.Bottom);
        }
        finally
        {
            if(overlayCamera!=null)overlayCamera.targetTexture=null;
            if(scratch!=null)RenderTexture.ReleaseTemporary(scratch);
        }
    }
    void WriteUiFailureDiagnostic(OverlayCanvasScope overlays)
    {
        if (!capturesEnabled || uiFailureCaptures>=8) return;
        ++uiFailureCaptures;
        try
        {
            File.WriteAllText(Path.Combine(evidenceDir,"ui-restoration-failure-"+generation+"-"+frameId+".json"),
                "{\"diagnosticVersion\":1,\"outcome\":\"restoration-failed\",\"pairSubmitted\":false,\"gameFrame\":"+Time.frameCount+
                ",\"generation\":"+generation+",\"vrFrameId\":"+frameId+",\"previousRenderedPairs\":"+rendered+
                ",\"failureCaptureLimit\":8,\"overlayCapture\":"+overlays.DiagnosticJson()+"}");
        }
        catch (Exception error) { Logger.LogWarning("UI failure diagnostics unavailable: "+error.Message); }
    }
    void WriteLayerFailureDiagnostic(OverlayLayerSelectionException error)
    {
        if(!capturesEnabled || session==null || !session.Available || error.Inventory==null || layerFailureCaptures>=4) return;
        while(layerFailureCaptures<4 && File.Exists(Path.Combine(evidenceDir,"ui-layer-selection-failure-"+(layerFailureCaptures+1)+".yaml"))) ++layerFailureCaptures;
        if(layerFailureCaptures>=4) return;
        ++layerFailureCaptures;
        string destination=Path.Combine(evidenceDir,"ui-layer-selection-failure-"+layerFailureCaptures+".yaml");
        string temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            string body=error.Inventory.DiagnosticYaml(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),Process.GetCurrentProcess().Id,error.RequestedLayer,error.Message);
            File.WriteAllText(temporary,body,new System.Text.UTF8Encoding(false));
            File.Move(temporary,destination);
        }
        catch(Exception failure) {Logger.LogWarning("UI layer selection diagnostic unavailable: "+failure.Message);}
        finally {try {if(File.Exists(temporary)) File.Delete(temporary);} catch {}}
    }
    void ClearTrackingDiagnostic()
    {
        // Clear only this owned diagnostic, not a newer command/status failure.
        if (session!=null && trackingDiagnostic!=null && session.LastError==trackingDiagnostic) session.LastError="";
        trackingDiagnostic=null;
    }
    void CheckPhaseTimeout()
    {
        if (Time.realtimeSinceStartup-phaseStarted>5) throw new TimeoutException("Native render callback did not acknowledge frame "+frameId+"; restart the game if drain cannot complete.");
    }
    bool ReportDue()
    {
        return Time.realtimeSinceStartup>=nextReport;
    }
    void Report(string text)
    {
        if (Time.realtimeSinceStartup<nextReport) return;
        Logger.LogInfo(text); nextReport=Time.realtimeSinceStartup+3;
    }
    Camera SelectCamera()
    {
        if(viewport!=null) return viewport.Find();
        Camera camera=Camera.main;
        bool allowOffscreenMain=!openXRRequested;
        if (cameras!=null && cameras.MatchesSelectedMain(camera,allowOffscreenMain)) return camera;
        if (CameraLifetime.PreferredMain(camera) || (allowOffscreenMain && CameraLifetime.OffscreenSceneMain(camera))) return camera;
        int count=Camera.allCamerasCount;
        if (count<=0) return null;
        if (count>fallbackCameras.Length) fallbackCameras=new Camera[count];
        try
        {
            count=Camera.GetAllCameras(fallbackCameras);
            return CameraLifetime.Fallback(fallbackCameras,count);
        }
        finally { Array.Clear(fallbackCameras,0,fallbackCameras.Length); }
    }
    static Position Position(Vector3 v) { return new Position(v.x,v.y,v.z); }
    static Orientation Rotation(Quaternion q) { return new Orientation(q.x,q.y,q.z,q.w); }
    static Vector3 Vector(Position p) { return new Vector3((float)p.X,(float)p.Y,(float)p.Z); }
    static Quaternion QuaternionValue(Orientation q) { return new Quaternion((float)q.X,(float)q.Y,(float)q.Z,(float)q.W); }
    EyeSnapshot CaptureEye(ref Texture2D image,RenderTexture source,string prefix)
    {
        var old=RenderTexture.active;
        try
        {
            RenderTexture.active=source;
            // All targets in a pair use the eye size. The byte[] overload of
            // GetRawTextureData copies the pixels before the next ReadPixels.
            if(image==null) image=new Texture2D(source.width,source.height,TextureFormat.RGB24,false);
            else if(image.width!=source.width || image.height!=source.height)
                throw new InvalidOperationException("Capture targets must match the eye size.");
            image.ReadPixels(new Rect(0,0,image.width,image.height),0,0,false);
            return new EyeSnapshot(prefix,image.width,image.height,image.GetRawTextureData());
        }
        finally { RenderTexture.active=old; }
    }
    static string Number(double value) { return value.ToString("R",CultureInfo.InvariantCulture); }
    static string VectorJson(Position p) { return "["+Number(p.X)+","+Number(p.Y)+","+Number(p.Z)+"]"; }
    static string QuaternionJson(Orientation q) { return "["+Number(q.X)+","+Number(q.Y)+","+Number(q.Z)+","+Number(q.W)+"]"; }
    static string PanelJson(PanelCoverage coverage)
    {
        if(coverage.Oblique)
        {
            var c=coverage.Corners;
            return "{\"runs\":"+coverage.Runs.Count+",\"corners\":["+VectorJson(c[0])+","+VectorJson(c[1])+","+
                VectorJson(c[2])+","+VectorJson(c[3])+"]}";
        }
        var p=coverage.Runs[0];
        return "["+p.Left+","+p.Bottom+","+p.Width+","+p.Height+"]";
    }
    string CaptureJson(RigidPose head,RigidPose rawAnchor,RigidPose anchor,RigidPose[] eye,bool restored,EyeView eyeView,string[] hierarchy,bool hasUncroppedUi)
    {
        return "{\"evidenceVersion\":2,\"frame\":"+rendered+",\"vrFrameId\":"+frameId+",\"generation\":"+generation+
            ",\"correlation\":"+session.CaptureCorrelationJson()+
            (outerTaa==null?"":outerTaa.CaptureJson())+
            ",\"gameFrame\":"+Time.frameCount+",\"unitsPerMeter\":"+Number(unitsPerMeter)+
            ",\"poseCompletionWaitMs\":"+poseCompletionWaitMs+",\"poseWaitAttempts\":"+poseWaitAttempts+
            ",\"poseWaitHits\":"+poseWaitHits+",\"poseWaitTotalMs\":"+Number(poseWaitTotalMs)+
            ",\"earlyPose\":"+earlyPose.ToString().ToLowerInvariant()+",\"poseRequestFrame\":"+poseRequestFrame+
            ",\"renderScale\":\""+session.EyeTarget.Scale+"\",\"eyeWidth\":"+eyes[0].width+",\"eyeHeight\":"+eyes[0].height+
            (hasUncroppedUi?((copiedPanels[0].Oblique || copiedPanels[1].Oblique)?
                ",\"panelCopyRegionsBottomLeft\":[":",\"panelCopyXYWHBottomLeft\":[")+PanelJson(copiedPanels[0])+","+PanelJson(copiedPanels[1])+"]":"")+
            ",\"copyPanelOnly\":"+copyPanelOnly.ToString().ToLowerInvariant()+
            ",\"matchEyeFov\":"+matchEyeFov.ToString().ToLowerInvariant()+
            ",\"retainGameTilt\":"+retainGameTilt.ToString().ToLowerInvariant()+
            ",\"originPosition\":"+VectorJson(origin.Center)+",\"originRotation\":"+QuaternionJson(origin.Rotation)+
            ",\"originYaw\":"+QuaternionJson(origin.Yaw)+",\"originHorizon\":"+QuaternionJson(origin.Horizon)+
            ",\"cameraOffsetMm\":["+origin.Offset.Millimeters+"],\"cameraSlot\":\""+origin.Offset.Slot+"\""+
            ",\"headPosition\":"+VectorJson(head.Position)+",\"headRotation\":"+QuaternionJson(head.Rotation)+
            (baseMotion==null?"":",\"rawBasePosition\":"+VectorJson(rawAnchor.Position)+",\"rawBaseRotation\":"+QuaternionJson(rawAnchor.Rotation))+
            ",\"basePosition\":"+VectorJson(anchor.Position)+",\"baseRotation\":"+QuaternionJson(anchor.Rotation)+
            ",\"eye0Position\":"+VectorJson(eye[0].Position)+",\"eye1Position\":"+VectorJson(eye[1].Position)+
            ",\"eye0Rotation\":"+QuaternionJson(eye[0].Rotation)+",\"eye1Rotation\":"+QuaternionJson(eye[1].Rotation)+
            (eyeView==null?"":eyeView.Json())+
            (hierarchy==null?"":",\"eyeHierarchy\":["+hierarchy[0]+","+hierarchy[1]+"]")+
            ",\"gameCameraRestored\":"+restored.ToString().ToLowerInvariant()+"}";
    }
    bool KeyPressed(KeyCode code,string key)
    {
        if (getKeyDownCode!=null)
        {
            try { return getKeyDownCode(code); }
            catch { getKeyDownCode=null; getKeyDown=null; Logger.LogWarning("Legacy keyboard toggle is unavailable; use the session interface."); return false; }
        }
        if (getKeyDown==null) return false;
        try { return getKeyDown(key); }
        catch { getKeyDown=null; Logger.LogWarning("Legacy keyboard toggle is unavailable; use the session interface."); return false; }
    }
    void AcquireBackground() { if (!ownsBackground) { oldBackground=Application.runInBackground; Application.runInBackground=true; ownsBackground=true; } }
    void RestoreDesktopSuppressionSafely()
    {
        try { if(desktopSuppression!=null) desktopSuppression.Restore(); }
        catch(Exception error) { Logger.LogError("Desktop render suppression restoration failed: "+error); }
    }
    void SyncNativePresentPacing(bool enabled)
    {
        if (openXRRequested) return;
        try { SetPresentHookPacingEnabled(enabled ? 1 : 0); }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        catch (Exception error) { Logger.LogWarning("Native present pacing update failed: " + error.Message); }
    }
    void ReleasePacing()
    {
        try { if(runtimePacing!=null) runtimePacing.Disable(); }
        catch(Exception error) { Logger.LogError("Runtime pacing restoration failed: "+error); }
        finally { SyncNativePresentPacing(false); }
    }
    void RestoreBackground() { if (ownsBackground) { if (Application.runInBackground) Application.runInBackground=oldBackground; ownsBackground=false; } }
    void Fail(Exception error)
    {
        Fail(error,false);
    }
    void Fail(Exception error,bool initialization)
    {
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        ReleasePacing();
        Logger.LogError(error);
        if (session!=null)
        {
            session.CancelPendingEnable(ref pending);
            session.LastError=error.Message;
            if (initialization) session.InitializationError=error.Message;
        }
        active=false; renderActivity.Interrupt(); poseCommands.CancelShortcut(); RestoreBackground();
        CancelGamepadDiagnostic("vr_failure",true);
        CancelRewiredDiagnostic("vr_failure");
        ShutdownNativeInputHost("vr_failure");
        ShutdownOpenVrVrsHost("vr_failure");
        DisposeSrpCoordinator();
        try { BeginDrain(); } catch (Exception drainError) { Logger.LogError("Drain failed: "+drainError.Message); }
        Publish(true);
    }
    void Publish(bool force)
    {
        if (session==null) return;
        if(waitOnRewiredResume && rewiredFiveDiagnostic!=null)
            session.GameplayInputState=rewiredFiveDiagnostic.FeedState;
        else if(gameplayGamepad && gamepadBinding!=null)
            session.GameplayInputState=gamepadBinding.DualFeedState;
        if(!active && session.GameplayInputState!=null && session.GameplayInputState!="cleanup_unconfirmed" &&
            session.GameplayInputState!="releasing") session.GameplayInputState="disabled";
        long cameraSelection=active && cameras!=null ? cameras.CurrentSelection : 0;
        session.Publish(DateTime.UtcNow,Application.unityVersion,callbacks.Ready,runtimeReady,
            active && renderActivity.Active && Time.realtimeSinceStartup-lastSubmittedAt<3,submittedPairs,force,generation,frameId,cameraSelection);
        if(force && session.Files!=null) Logger.LogInfo(session.Files.Timing());
    }
    void OnUnityLog(string condition,string stackTrace,UnityEngine.LogType type)
    {
        if(callbacks.Running && type==UnityEngine.LogType.Exception && session!=null)
            session.UnityException(condition,generation,frameId,submittedPairs);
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
        if(openXRRequested) return;
        // Awake already started the initial epoch. Never initialize OpenVR twice.
        if(!callbacks.Resume()) return;
        InitializeNativeInputHost();
        InitializeOpenVrVrsHost();
        InitializeSrpCoordinator();
        InitializeOpenVrVrsPolicyWiring();
        if(highDefinition!=null) highDefinition.CoordinatorHost=srpCoordinator;
        if(runtimeReady) StartCoroutine(EndFrames(callbacks.Epoch));
        Publish(true);
    }

    void OnDisable()
    {
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        if(openXRRequested) { StopOpenXR(); return; }
        DisposeSrpCoordinator();
        ShutdownOpenVrVrsHost("component_disabled");
        if(!callbacks.Suspend()) return;
        ReleasePacing();
        if(cameras!=null) cameras.Clear();
        active=false;
        renderActivity.Interrupt();
        poseCommands.CancelShortcut();
        if(session!=null) session.CancelPendingEnable(ref pending);
        RestoreBackground();
        try { BeginDrain(); }
        catch(Exception error) { Fail(error); }
        CancelGamepadDiagnostic("component_disabled");
        CancelRewiredDiagnostic("component_disabled");
        ShutdownNativeInputHost("component_disabled");
        if(rewiredSourceObservation!=null)
            rewiredSourceObservation.Cancel("component_disabled",DateTime.UtcNow,Stopwatch.GetTimestamp());
        if(rewiredPairSourceObservation!=null)
            rewiredPairSourceObservation.Cancel("component_disabled",DateTime.UtcNow,Stopwatch.GetTimestamp());
        if(rewiredPairSourceReadiness!=null)
        {
            rewiredPairSourceReadiness.Cancel("component_disabled",DateTime.UtcNow,Stopwatch.GetTimestamp());
            Logger.LogInfo("REWIRED_PAIR_SOURCE_READINESS component_disabled attempted="+rewiredPairSourceReadiness.Attempted+" disposed="+rewiredPairSourceReadiness.Disposed);
        }
        Publish(true);
    }

    void StopOwnedWork()
    {
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        if(openXRRequested) { StopOpenXR(); return; }
        DisposeSrpCoordinator();
        ShutdownOpenVrVrsHost("game_lifecycle_end");
        FlushFrameTimeBaseline(Stopwatch.GetTimestamp(), true);
        if(!callbacks.Stop()) return;
        ReleasePacing();
        quitting=true;
        ClosePoseHost();
        if(cameras!=null) cameras.Dispose();
        if(cloudGuard!=null)
        {
            try {cloudGuard.Dispose();cloudGuard=null;}
            catch(Exception error) {Logger.LogError("Cloud guard cleanup failed: "+error);}
        }
        if(session!=null && session.Available) Application.logMessageReceived-=OnUnityLog;
        CancelGamepadDiagnostic("game_lifecycle_end");
        CancelRewiredDiagnostic("game_lifecycle_end");
        ShutdownNativeInputHost("game_lifecycle_end");
        if(cameraPoseCaptureRequests!=null) {cameraPoseCaptureRequests.Dispose();cameraPoseCaptureRequests=null;}
        if(rewiredSourceObservation!=null) {rewiredSourceObservation.Cancel("game_lifecycle_end",DateTime.UtcNow,Stopwatch.GetTimestamp());rewiredSourceObservation=null;}
        if(rewiredPairSourceObservation!=null) {rewiredPairSourceObservation.Cancel("game_lifecycle_end",DateTime.UtcNow,Stopwatch.GetTimestamp());rewiredPairSourceObservation=null;}
        if(rewiredPairSourceReadiness!=null){rewiredPairSourceReadiness.Cancel("game_lifecycle_end",DateTime.UtcNow,Stopwatch.GetTimestamp());rewiredPairSourceReadiness=null;}
        if (inputProbe!=null) { inputProbe.Cancel(DateTime.UtcNow,Stopwatch.GetTimestamp()); inputProbe=null; }
        if(hierarchyProbe!=null)
        {
            hierarchyProbe.Dispose();
            if(hierarchyProbe.LastDiagnosticError!=null) Logger.LogWarning("Hierarchy diagnostic cleanup: "+hierarchyProbe.LastDiagnosticError);
            hierarchyProbe=null;
        }
        if(engineInputExperiment!=null) {engineInputExperiment.Cancel(DateTime.UtcNow,Stopwatch.GetTimestamp(),"game_lifecycle_end");engineInputExperiment=null;}
        active=false; renderActivity.Interrupt(); RestoreBackground();
        if(overlayCamera!=null) {overlayCamera.enabled=false;overlayCamera.targetTexture=null;}
        try { BeginDrain(); } catch (Exception error) { Logger.LogError("Final drain pending: "+error.Message); }
        if (session!=null) session.LastError="Process teardown: queued native work and GPU completion cannot be acknowledged after the final engine callback.";
        Publish(true);
        if(session!=null && session.Files!=null && !session.Files.Flush(2000))
            Logger.LogWarning("Final session status write unconfirmed.");
        string captureError;
        if(!captureWriter.Ready(out captureError,2000)) Logger.LogWarning("CAPTURE_WRITE_PENDING at shutdown");
        else if(captureError!=null) Logger.LogWarning("CAPTURE_WRITE_FAILED "+captureError);
        // Do not call OpenVR.Shutdown or destroy eye textures while queued callbacks
        // may still use them. Process teardown reclaims them; disable is not DLL unload.
    }
}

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
    int waitedTargetsVerified;
    float nextSizeCheck;
    RenderTexture[] eyes { get { return targets.Current.Eyes; } }
    RenderTexture[] beforeUiEyes { get { return targets.Current.BeforeUi; } }
    RenderTexture[] uncroppedUiEyes { get { return targets.Current.Uncropped; } }
    RenderTexture opaqueLeft { get { return targets.Current.Opaque; } }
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
    TrackingReacquisition tracking=new TrackingReacquisition(5);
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
        public long Start,PoseQueued,UpdateAt,LateUpdateAt,PoseObserved,Prepared,Rendered,Restored,Submitted;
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
                (UpdateAt!=0 && LateUpdateAt>=UpdateAt?" u2lMs="+Number((LateUpdateAt-UpdateAt)*ms)+
                    " l2eMs="+Number((PoseObserved-LateUpdateAt)*ms):"")+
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
    bool capturesEnabled, retainGameTilt, disableOcclusionCulling, useEyeCullingMatrix;
    bool useDesktopJitter;
    OuterTaaAdapter outerTaa;
    bool loggedTaa;
    CameraTransformRestoration cameraTransformRestoration;
    bool allowEngineInputExperiment;
    readonly OverlayStartup overlaySettings = new OverlayStartup();
    bool lightweightUi;
    bool loggedUiSettings;
    readonly Vector3[] panelCorners=new Vector3[4];
    readonly Position[] panelPixels=new Position[4];
    int skippedSkewedPairs;
    int layerFailureCaptures;
    bool captureLayoutInputs;
    bool captureNativeUiState;
    bool captureUiGraphicDetails;
    int nativeUiRendererLimit=NativeUiStateDiagnostics.DefaultRendererLimit;
    bool compareHierarchyInventory;
    bool restoreBorrowedCameraCurrent;
    string layoutInputRootRectIds;
    Camera overlayCamera;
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
                Logger.LogWarning, Logger.LogInfo, isStacked);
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
        try { ShutdownVrsPolicy(ref openVrVrsPolicyWiring); }
        catch (Exception error) { Logger.LogError("OpenVR VRS policy shutdown failed: " + error); }
        try { ShutdownVrsPolicy(ref openXrVrsPolicyWiring); }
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

    NativeInputRoutingConfig ReadNativeInputRouting()
    {
        string configured = Config.Bind("Input", "NativeInputRouting", "disabled",
            "Opt-in universal native VR input fallback routing (disabled|gamepad|kbm|hybrid). Overridden by UGEVR_NATIVE_INPUT_ROUTING. Off by default.").Value;
        return NativeInputRoutingConfig.Resolve(configured);
    }

    void InitializeNativeInputHost()
    {
        if (nativeInputHost != null && !nativeInputHost.Active)
            ShutdownNativeInputHost("resume_retry");
        if (nativeInputHost != null || !NativeInputRouteGuard.AllowsOpenVrInput(openXRRequested)) return;
        // A routing change on resume must not claim grips already in use.
        if (gamepadBinding?.Dual?.Motion != null || rewiredFiveDiagnostic?.Motion != null) return;
        var routing = ReadNativeInputRouting();
        if (!routing.Enabled) return;
        var bridge = new NativeInputCoordinatorBridge(true, null);
        NativeInputHapticsRouter hapticsRouter = null;
        if (system != null && NativeInputHapticsRouter.IsEnvOptInEnabled())
        {
            hapticsRouter = NativeInputHapticsWiring.TryCreateOpenVrRouter(
                true,
                system,
                Logger.LogInfo, Logger.LogWarning);
        }
        NativeInputSixDofPoseProvider sixDofProvider = null;
        openVrSixDofAdapter = null;
        if (system != null && NativeInputSixDofPoseProvider.IsEnvOptInEnabled())
        {
            sixDofProvider = NativeInputSixDofWiring.TryCreateOpenVrProvider(
                true,
                system,
                Logger.LogInfo, Logger.LogWarning,
                out openVrSixDofAdapter);
        }
        nativeInputHost = new NativeInputRuntimeHost(
            routing,
            bridge,
            new OpenVrNativeInputControllerSource(),
            hapticsRouter,
            sixDofProvider,
            Logger.LogInfo, Logger.LogWarning);
        nativeInputHost.Start();
        AttachInputControllers("openvr", system, system != null);
    }

    void AttachInputControllers(string route, CVRSystem vrSystem, bool posesReady)
    {
        terminalPointerRayState = default(NativeInputPointerRayState);
        ResolveControllerProfile(route, vrSystem);
        AttachComfortController(route);
        if (posesReady) AttachPoseControllers(route);
    }

    void AttachPoseControllers(string route)
    {
        AttachWeaponMountController(route);
        AttachHeightCalibrator(route);
        AttachPointerRayRouter(route);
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
                Logger.LogInfo, Logger.LogWarning) &&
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
                Logger.LogInfo, Logger.LogWarning))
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
            Logger.LogInfo, Logger.LogWarning);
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
            Logger.LogInfo, Logger.LogWarning);
    }

    void AttachHeightCalibrator(string route)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.HeightCalibrator != null) return;
        if (!NativeInputSeatedStandingHeightCalibrator.IsEnvOptInEnabled()) return;
        NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(
            nativeInputHost,
            true,
            route,
            Logger.LogInfo, Logger.LogWarning);
    }

    void AttachOpenVrHapticsRouter(CVRSystem vrSystem)
    {
        if (nativeInputHost == null || !nativeInputHost.Active || nativeInputHost.HapticsRouter != null) return;
        if (!NativeInputHapticsRouter.IsEnvOptInEnabled()) return;
        NativeInputHapticsWiring.TryAttachOpenVrRouter(
            nativeInputHost,
            true,
            vrSystem,
            Logger.LogInfo, Logger.LogWarning);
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
                Logger.LogInfo, Logger.LogWarning,
                out adapter))
        {
            openVrSixDofAdapter = adapter;
        }
    }

    void TickNativeInputHost()
    {
        if (nativeInputHost == null || !nativeInputHost.Active) return;
        bool vrActiveAndFocused = !quitting && active && runtimeReady && !draining &&
            !tracking.Recovering && !tracking.Paused && Application.isFocused;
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
                Logger.LogWarning);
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

    static void ShutdownVrsPolicy(ref SrpVrsPolicyWiring policy)
    {
        if (policy == null) return;
        policy.Dispose();
        policy = null;
    }

    void TickOpenVrVrsHost()
    {
        if (openVrVrsPolicyWiring != null) openVrVrsPolicyWiring.Tick();
    }

    void ShutdownOpenVrVrsHost(string reason)
    {
        ShutdownVrsPolicy(ref openVrVrsPolicyWiring);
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
            ConfigureOpenVr(requestPacing, disableEyeHdr);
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
                if(overlaySettings.CaptureBeforeUi)
                {
                    var copy=set.BeforeUi[i]=new RenderTexture(size.Width,size.Height,0,set.Eyes[i].format,
                        set.Eyes[i].sRGB?RenderTextureReadWrite.sRGB:RenderTextureReadWrite.Linear);
                    copy.antiAliasing=1;
                    if(!copy.Create() || copy.width!=size.Width || copy.height!=size.Height || copy.sRGB!=set.Eyes[i].sRGB)
                        throw new InvalidOperationException("Before-UI texture allocation did not match the eye.");
                    if(overlaySettings.CaptureUncroppedUi)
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
            if(IsFrameStandaloneSession() &&
                Config.Bind("UI","FrameCompositorHud",FrameHud.IsSupported(),"Unity 6 HDRP on Steam Frame. Draw the screen UI once at desktop resolution in a head-relative OpenVR overlay. Restart required.").Value)
            {
                frameHud=new FrameHud(this, frameHudInterval);
                if(desktopSuppression!=null) desktopSuppression.Override=frameHud;
            }
            InitializeFrameStereoRoutes();
            runtimeReady=true;
            AttachOpenVrHapticsRouter(system);
            AttachOpenVrSixDofProvider(system);
            ResolveControllerProfile("openvr", system);
            AttachPoseControllers("openvr");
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
    bool HasCompetingPanelInput() => nativeInputHost != null && nativeInputHost.Active;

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
        if(overlaySettings.CaptureBeforeUi)
        {
            intact=intact && Intact(beforeUiEyes[0],size) && Intact(beforeUiEyes[1],size);
            if(overlaySettings.CaptureUncroppedUi)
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
        waitedTargetsVerified=0;
        if(eyeTextureTopDownState) { SetEyeTextureTopDown(0); eyeTextureTopDownState=false; }
        frameHud?.Hide();
        hdrpVrProfile?.RestoreSessionQuality();
        if(hiddenArea!=null) hiddenArea.Dispose();
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        ResetPanel();
        ResetDisplayTransitions();
        if (!active || quitting) ClosePoseHost();
        if(highDefinition!=null) { highDefinition.CoordinatorHost=null; highDefinition.Dispose(); }
        if(!active || quitting)
        {
            DisposeFrameStereoRoutes();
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
            if(pairTiming.Start!=0 && pairTiming.LateUpdateAt==0)
                pairTiming.LateUpdateAt=Stopwatch.GetTimestamp();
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
                if(pairTiming.Start!=0) pairTiming.UpdateAt=Stopwatch.GetTimestamp();
                phase=1;
                return;
            }
            SetFrameState(generation,frameId);
            waitedLeft=eyes[0].GetNativeTexturePtr();
            waitedRight=eyes[1].GetNativeTexturePtr();
            waitedTargetsVerified=0;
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
        RigidPose head;
        if (!TryReadPose(out head)) return;
        Camera camera;
        DesktopLayoutFlush desktopFlush=null;
        bool captureHud=frameHud==null && (displayTransitions==null?overlaySettings.CaptureOverlayCanvases:displayTransitions.CapturesHud(overlaySettings.CaptureOverlayCanvases));
        if(captureHud && overlaySettings.FlushDesktopLayoutBeforeBorrow)
            desktopFlush=DesktopLayoutFlush.BeforeCameraSelection(true,captureLayoutInputs,layoutInputRootRectIds,SelectCamera,out camera);
        else camera=SelectCamera();
        long selection=cameras.Select(camera);
        if(panelSample.HasValue) CommitPanelSample(selection,head);
        if (selection==0)
        {
            frameHud?.Hide();
            hdrpVrProfile?.RestoreSessionQuality();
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
        RenderStereoPair(camera, selection, head, captureHud, desktopFlush);
    }

    bool TryReadPose(out RigidPose head)
    {
        head = default(RigidPose);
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
        if (disposition==PoseCallbackDisposition.AwaitCallback) { CheckPhaseTimeout(); return false; }
        if (disposition==PoseCallbackDisposition.RetryPose || disposition==PoseCallbackDisposition.PauseTracking)
        {
            HandleTrackingInterruption(disposition); return false;
        }
        if (disposition==PoseCallbackDisposition.Fail)
            throw new InvalidOperationException("Native pose callback failed: bridgeStatus="+poseBridgeStatus+", poseWaitError="+waitError+
                ". A rejected callback may not have called OpenVR WaitGetPoses.");
        if(!CheckTargets(false)) return false;
        if(claimHandoff)
        {
            if (!WaitedTargetsCurrent()) return false;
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
            HandleTrackingInterruption(tracking.Observe(true,0,NativePoseCallbackStatus.InvalidPose,Time.realtimeSinceStartup)); return false;
        }
        head=StereoOptics.Pose(hmd.mDeviceToAbsoluteTracking);
        tracking.ConfirmValidPose(); ClearTrackingDiagnostic();
        if (enablePoseHost)
        {
            if (PoseHost == null) PoseHost = new OpenVrPoseHost();
            int code;
            int status = PoseHost.Publish(generation, frameId, head, out code);
            if (status != 0)
                Logger.LogWarning("POSE_CLIENT_STOPPED generation="+generation+" frame="+frameId+" status="+status+" client="+code);
            // A callback may synchronously disable or destroy this component.
            if (quitting || draining || !active) return false;
        }
        if(panelReader!=null)
        {
            SamplePanel(head,hmd.eTrackingResult);
            if(quitting || draining || !active) return false;
        }
        poseCommands.InitializeCalibration(session,head);
        ApplyPoseShortcut(head);
        if (poseCommands.ApplySession(session,pending,active && !draining,head,ref unitsPerMeter,ref retainGameTilt))
        {
            pending=null; Publish(true);
        }
        return true;
    }

    // Unity can recreate the native textures during Camera.Render. A new resource
    // must never inherit a pose requested for the previous pair. After steady-state
    // verification on active targets, checking IsCreated() avoids forcing main-thread
    // GetNativeTexturePtr() render-thread sync barriers on every eye pair.
    bool WaitedTargetsCurrent()
    {
        if (eyes[0] == null || eyes[1] == null || !eyes[0].IsCreated() || !eyes[1].IsCreated())
        {
            waitedTargetsVerified = 0;
            RefreshTargets(false);
            return false;
        }
        if (waitedTargetsVerified >= 6 && waitedLeft != IntPtr.Zero && waitedRight != IntPtr.Zero)
            return true;
        if (eyes[0].GetNativeTexturePtr() == waitedLeft && eyes[1].GetNativeTexturePtr() == waitedRight)
        {
            ++waitedTargetsVerified;
            return true;
        }
        waitedTargetsVerified = 0;
        RefreshTargets(false);
        return false;
    }

    void RenderStereoPair(Camera camera, long selection, RigidPose head, bool captureHud, DesktopLayoutFlush desktopFlush)
    {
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
        if (!captureHud && overlaySettings.CaptureOverlayCanvases && (captureNativeUiState || overlaySettings.CaptureBeforeUi))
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
        CaptureRequestAdmission captureAdmission=CaptureRequestAdmission.BeforePair(captureNativeUiState,pairCaptureEnabled,captureHud,admittedRequest,overlaySettings.CaptureBeforeUi);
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
        OverlayCanvasScope overlays=captureHud?new OverlayCanvasScope(camera,unitsPerMeter,overlaySettings.OverlayPlaneMeters,overlaySettings.IncludeOverlayLayers,overlaySettings.OverlayWidthMeters,captureLayoutInputs,layoutInputRootRectIds,captureAdmission.CaptureNativeUiState,nativeUiRendererLimit,overlaySettings.PanelClipping,null,captureUiGraphicDetails,rectBuffer,depthSliceOnly:overlaySettings.DepthSlice):null;
        if(measurePair) pairTiming.InventoryTicks=Stopwatch.GetTimestamp()-inventoryStart;
        if(guardedFailure!=null)guardedFailure.Bind(null,overlays);
        if(overlays!=null && (capturesEnabled || measurePair)) overlays.EnableWallTiming();
        if(measurePair && overlays!=null) pairTiming.Overlay=overlays.WallTiming;
        if(overlays!=null) overlays.SetDesktopLayoutFlush(desktopFlush);
        SetOverlayPresentation(overlays,anchor,head,selection);
        if (overlays!=null && overlays.SelectedCount>0 && overlaySettings.OverlayAfterImageEffects)
        {
            if(overlayCamera==null)
            {
                var owner=new GameObject("UGEVR overlay camera");owner.hideFlags=HideFlags.HideAndDontSave;
                overlayCamera=owner.AddComponent<Camera>();overlayCamera.enabled=false;
            }
            try
            {
                if(overlaySettings.DepthSlice) overlays.UseDepthSlice(overlayCamera);
                else overlays.UseAfterEffectsCamera(overlayCamera,overlaySettings.OverlayIsolationLayer,overlaySettings.OverlaySceneScanLimit);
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
        using (var eyeFov=overlaySettings.MatchEyeFov ? pairEyeFov.Begin(camera) : null)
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
            if(overlays!=null && overlays.DepthSlice && !String.IsNullOrEmpty(overlaySettings.FullViewCanvas))
            {
                for(int i=0;i<2;i++)
                {
                    var eye=optics[i];
                    var eyePose=eye.EyeToHead;
                    var offset=eyePose.Position;
                    overlays.CoverEye(overlaySettings.FullViewCanvas,eye.Frustum(1,2),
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
            bool spiDone=false;
            if(hdrpVrProfile!=null) hdrpVrProfile.EnsureSessionQuality();
            using(hdrpVrProfile==null?default(HdrpVrFrameProfile.Scope):hdrpVrProfile.Begin(camera))
            {
            if(hdrpSinglePass!=null && hdrpSinglePass.Ready && highDefinition==null && universal==null &&
                overlays==null && (viewport==null || !viewport.Stacked) && !captureAdmission.CaptureBeforeUi &&
                taa==null && rootEye==null && singleViewScript==null && eyeShadows==null && eyeHdr==null &&
                jitter==null && !refineEyeView && !refineEyePosition && !srpPair.Active &&
                cameras.Valid(selection))
            {
                currentContext.MarkRender(camera);
                spiDone=TryRenderHdrpSinglePass(camera,optics,actualEyes,beforeRenderProjection,eyeClip,farClip,eyeFov,measurePair,restore.RecordOwnedEyePose);
            }
            if(!spiDone && hdrpSharedCull!=null && hdrpSharedCull.Ready && highDefinition==null && universal==null &&
                overlays==null && (viewport==null || !viewport.Stacked) && !captureAdmission.CaptureBeforeUi &&
                taa==null && rootEye==null && singleViewScript==null && eyeShadows==null && eyeHdr==null &&
                jitter==null && !refineEyeView && !refineEyePosition && !srpPair.Active &&
                cameras.Valid(selection))
            {
                currentContext.MarkRender(camera);
                spiDone=TryRenderHdrpSharedCull(camera,optics,actualEyes,beforeRenderProjection,eyeClip,farClip,eyeFov,measurePair,restore.RecordOwnedEyePose);
            }
            if(spiDone != eyeTextureTopDownState)
            {
                SetEyeTextureTopDown(spiDone ? 1 : 0);
                eyeTextureTopDownState = spiDone;
            }
            for (int i=spiDone?2:0;i<2;++i)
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
                        var slicePosition=overlays.SliceEye(actualEyes[i],!overlaySettings.CopyPanelOnly || canted,out depth,out normal);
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
                    if(overlaySettings.CopyPanelOnly)RenderPanelRegion(overlays,i,canted,captureAdmission.CaptureBeforeUi && overlaySettings.CaptureUncroppedUi);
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
        if (!WaitedTargetsCurrent()) return;
        // Fetch the HUD texture after synchronizing both eyes to avoid an extra render-thread wait.
        frameHud?.Present();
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
                    if(overlaySettings.CaptureUncroppedUi)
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
            string receipt=CaptureJson(head,rawAnchor,anchor,actualEyes,gameCameraRestored,eyeView,hierarchy,copiedEyes==2 && overlaySettings.CaptureUncroppedUi);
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
        frameHud?.Hide();
        hdrpVrProfile?.RestoreSessionQuality();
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
            trackingDiagnostic="tracking: VR paused after "+(tracking.WaitingForFirstPose?"60":"five")+" seconds without a valid HMD pose. Wake/reconnect the headset, then explicitly enable VR with F8 or the session controller. Pending recenter was not applied; native drain may still be pending.";
            Logger.LogWarning("TRACKING_PAUSED "+trackingDiagnostic);
        }
        else
        {
            trackingDiagnostic=tracking.WaitingForFirstPose
                ? "tracking: Waiting up to 60 seconds for the first valid Steam Frame pose. Put on the headset to start VR."
                : "tracking: HMD pose is invalid or disconnected; reacquiring for up to five seconds. Eye rendering, submission and recenter are suspended.";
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
            ",\"copyPanelOnly\":"+overlaySettings.CopyPanelOnly.ToString().ToLowerInvariant()+
            ",\"matchEyeFov\":"+overlaySettings.MatchEyeFov.ToString().ToLowerInvariant()+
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
        StopOpenVrInput("vr_failure",true);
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

    void StopOpenVrInput(string reason, bool reversiblePause = false)
    {
        CancelGamepadDiagnostic(reason, reversiblePause);
        CancelRewiredDiagnostic(reason);
        ShutdownNativeInputHost(reason);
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
        StopOpenVrInput("component_disabled");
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
        if (frameHud!=null)
        {
            if(desktopSuppression!=null) desktopSuppression.Override=null;
            try { frameHud.Dispose(); }
            catch(Exception error) { Logger.LogError("Frame HUD cleanup failed: "+error); }
            frameHud=null;
        }
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        if(openXRRequested) { StopOpenXR(); return; }
        DisposeFrameStereoRoutes();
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
        StopOpenVrInput("game_lifecycle_end");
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

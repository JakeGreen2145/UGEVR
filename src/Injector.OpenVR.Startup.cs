using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using BepInEx;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    // OpenVR only. Bind in launch order: presets can override runtime values,
    // but must never write those overrides back into the game's configuration.
    void StartOpenVr(string[] args, bool requestPacing)
    {
        Logger.LogInfo("BOOT Unity=" + Application.unityVersion + " game=" + Application.productName +
            " graphics=" + SystemInfo.graphicsDeviceType);
        int processId;
        using (var process = Process.GetCurrentProcess()) processId = process.Id;
        session = new InjectorSession(launchId, launchDirectory, processId);
        BindMotionSettings();
        string launchScale = BindOpenVrSession();
        BindCaptureSettings();
        var compatibility = BindGameplayInput();
        bool hasPreset = BindRenderSettings(compatibility, launchScale);
        InitializeCaptureServices(processId, compatibility);
        BindKeyboard();
        BindGameCompatibility(compatibility?.Preset);
        BindOpenVrPresentation(requestPacing);
        BindCameraPasses();
        BindEyeOverrides(hasPreset, EyeHdrOverride.Requested(args));
        BindPortalMode();
        Publish(true);
        if (!callbacks.Running) return;
        InitializeOpenVr();
        if (!isActiveAndEnabled) OnDisable();
        else if (callbacks.Running && runtimeReady) StartCoroutine(EndFrames(callbacks.Epoch));
    }

    void StartOpenVrServices()
    {
        InitializeSrpCoordinator();
        InitializeNativeInputHost();
        StartD3D11Vrs();
    }

    void InitializeOpenVr()
    {
        EVRInitError error=EVRInitError.None;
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
        targets=new EyeTargetRecovery<EyeTargetSet>(size,AllocateTargets(size));
        nextSizeCheck=Time.realtimeSinceStartup+1;
        session.EyeTarget=size;
        session.StartupRenderScale=renderScale;
        session.ReadLiveComponents=ReportLiveComponents;
        runtimeReady=true;
        // Install input once with the live system. Resume uses the same path.
        StartOpenVrServices();
        AcquireBackground();
        Logger.LogInfo("VR_READY resolution="+size.Width+"x"+size.Height+" recommended="+width+"x"+height+" renderScale="+renderScale+" unitsPerMeter="+unitsPerMeter+" captureImages="+capturesEnabled);
        Publish(true);
    }

    string BindOpenVrSession()
    {
        session.Callbacks=callbacks;
        if(session.StartupValue("UGEVR_FRAME_STANDALONE")=="1")
            tracking=new TrackingReacquisition(5,true);
        session.EnableCalibrationReporting();
        cameras=new CameraLifetime(renderActivity);
        if (motion.Enabled) cameras.Releasing += SuspendMotion;
        viewport=BindViewport();
        session.UseBackgroundFiles();
        if(session.Available) Application.logMessageReceived+=OnUnityLog;
        origin.Offset=session.AppliedCamera;
        string launchScale=session.StartupValue(EyeTargetSize.EnvironmentKey);
        renderScale=EyeTargetSize.ValidateScale(launchScale ?? Config.Bind("Rendering","RenderScale","auto",
            "Per-axis multiplier of the runtime recommendation (0.25 to 2). 1 uses native recommendation. auto retains the 1400-pixel cap. Use profile preview and apply to resize live.").Value);
        if (IntPtr.Size!=8 || SystemInfo.graphicsDeviceType.ToString()!="Direct3D11")
            throw new InvalidOperationException("This adapter requires Windows x64 D3D11. No native texture pointers were passed to the bridge. Select -force-d3d11 or use a supported adapter.");
        ExistingXr.RequireInactive();
        if(Config.Bind("Extensions","EnableControlledRecenterPanel",false,
            "Built-in OpenVR only. Allow a trusted in-process host to open the panel with its own exclusive pointer. No automatic activation or device binding.").Value)
            panelThread=System.Threading.Thread.CurrentThread;
        authoringSessionThread=System.Threading.Thread.CurrentThread;
        BindPoseHost();
        return launchScale;
    }

    void BindCaptureSettings()
    {
        capturesEnabled=Config.Bind("Diagnostics","CaptureImages",false,"Allow explicitly requested eye and compositor images.").Value;
        if(Config.Bind("Diagnostics","MeasureEyeGpuTime",false,
            "Sample D3D11 eye intervals and main-thread frame stages every 15th pose. May affect timing.").Value)
            gpuTimes=new double[7];
        overlaySettings.CaptureBeforeUi=Config.Bind("Diagnostics","CaptureBeforeUi",false,"Capture the same eyes before the isolated UI pass. Requires CaptureImages, controller session and isolated after-effects UI.").Value && capturesEnabled && session.Available;
        captureNearbyRenderers=Config.Bind("Diagnostics","CaptureNearbyRenderers",false,"Scan active renderer bounds on image capture and record up to 64 candidates within one meter of the restored camera. May stall the frame.").Value && capturesEnabled;
        captureEyeHierarchy=Config.Bind("Diagnostics","CaptureEyeHierarchy",false,"Record up to 32 camera-to-root local transforms per eye on requested captures. Requires CaptureImages and a controller session.").Value && capturesEnabled && session.Available;
        overlaySettings.CaptureUncroppedUi=Config.Bind("Diagnostics","CaptureUncroppedUi",false,"Save both full UI scratch targets and panel coverage for comparison. Requires CaptureBeforeUi and CopyPanelOnly.").Value && overlaySettings.CaptureBeforeUi;
        captureOpaqueLeft=Config.Bind("Diagnostics","CaptureOpaqueLeft",false,"Also sample the left camera at BeforeImageEffectsOpaque. Requires CaptureBeforeUi. The camera event can change rendering behavior.").Value && overlaySettings.CaptureBeforeUi;
        captureNativeUiState=Config.Bind("Diagnostics","CaptureNativeUiState",false,"Opt-in cached CanvasRenderer cull/clipping/alpha and render-context observations only for capture requests admitted before the eye pair. No native UI state is restored; requires CaptureImages.").Value && capturesEnabled;
        nativeUiRendererLimit=Config.Bind("Diagnostics","NativeUiRendererLimit",NativeUiStateDiagnostics.DefaultRendererLimit,"Explicit native UI diagnostic renderer bound 1024..8192; default 1024. Identity-query occurrences are bounded to eight times this limit. Validated only when CaptureNativeUiState and CaptureImages are enabled.").Value;
        nativeUiRendererLimit=NativeUiStateDiagnostics.ResolveRendererLimit(captureNativeUiState,capturesEnabled,nativeUiRendererLimit);
        captureUiGraphicDetails=Config.Bind("Diagnostics","CaptureUiGraphicDetails",false,"Additional bounded geometry/asset identity observations on already admitted borrowed UI renderers. Requires CaptureImages, CaptureNativeUiState and a pre-pair request; no draw attribution or rendering writes.").Value && captureNativeUiState;
        compareHierarchyInventory=Config.Bind("Diagnostics","CompareHierarchyInventory",false,"Diagnostic only: permit at most two explicitly requested sequential Resources-versus-scene hierarchy comparisons before an eye pair. Requires CaptureImages and controller session identity; does not replace layer guards.").Value && capturesEnabled;
        allowEngineInputExperiment=Config.Bind("Diagnostics","AllowEngineInputExperiment",false,"Explicitly allow at most two fixed E 500ms synthetic engine keyboard experiments per session. Requires CaptureImages; this is not physical forwarding or gameplay gate evidence.").Value && capturesEnabled;
    }

    GameCompatibility BindGameplayInput()
    {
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
        string gameName=session.StartupValue(GamePreset.EnvironmentKey);
        var game=String.IsNullOrEmpty(gameName)?null:GamePreset.Parse(gameName);
        var compatibility=game==null?null:new GameCompatibility(game);
        if(GamePreset.AllowsFirewatchQuickSettings(game,session.QuickProfiles!=null) &&
            (session.StartupValue(GamePreset.FirewatchQuickSettingsEnvironmentKey)=="1" ||
             Config.Bind("Input","EnableFirewatchQuickSettings",false,
                "Allow the owned Firewatch VR input route to open Quick Settings with right stick click and select with right trigger.").Value))
        {
            ProductionPanelThread=System.Threading.Thread.CurrentThread;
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
        if(GamePreset.AllowsOuterQuickSettings(game,session.QuickProfiles!=null) && gameplayGamepad &&
            (session.StartupValue(GamePreset.OuterQuickSettingsEnvironmentKey)=="1" ||
             Config.Bind("Input","EnableOuterWildsQuickSettings",false,
                "Use the owned Outer Wilds pair for Quick Settings. Click the right stick to open, move it to navigate and pull the right trigger to select.").Value))
        {
            ProductionPanelThread=System.Threading.Thread.CurrentThread;
            gamepadBinding.Dual.ReservePanelInput=ReserveOuterPanelInput;
            gamepadBinding.Dual.ReleasePanelInput=ReleaseProductionPanelInput=ReleaseOuterPanelInput;
        }
        BindMotionSticks(game,route);
        BindInputResume(route, compatibility);
        genericQuickSettings = game == null && (RuntimeSettings.OptIn(GamePreset.QuickSettingsEnvironmentKey) ||
            Config.Bind("Input", "EnableQuickSettings", false, "Open Quick Settings with F10 or left stick click + right menu.").Value);
        return compatibility;
    }

    void BindInputResume(GameplayRoute route, GameCompatibility compatibility)
    {
        bool dual = route==GameplayRoute.Gamepad && gamepadBinding!=null && gamepadBinding.Dual!=null;
        bool five = route==GameplayRoute.Rewired && rewiredFiveDiagnostic!=null;
        if(Config.Bind("Input","ResumeGameplayInput",false,"Allow fresh neutral admission after each explicit disable and enable of a paired gameplay session. Requires confirmed cleanup.").Value || compatibility!=null)
        {
            if(dual)
                allowDualResume=gamepadBinding.Dual.RepeatResume=true;
            else if(five)
                allowRewiredResume=rewiredFiveDiagnostic.RepeatResume=true;
            else Logger.LogWarning("ResumeGameplayInput unavailable. Select a paired gameplay profile.");
        }
        string loadingCamera=Config.Bind("Input","RewiredLoadingCamera","","Optional exact loading camera name. Release paired gameplay input before scene teardown, then wait for a stable non-loading camera and fresh neutral input. Requires ResumeGameplayInput.").Value;
        if(compatibility!=null) loadingCamera=compatibility.LoadingCamera;
        if(!String.IsNullOrEmpty(loadingCamera))
        {
            if(rewiredFiveDiagnostic!=null && rewiredFiveDiagnostic.RepeatResume && loadingCamera!=rewiredResumeCamera)
                rewiredLoadingCamera=loadingCamera;
            else Logger.LogWarning("RewiredLoadingCamera requires repeated gameplay admission and a distinct start camera.");
        }
        string confirmCamera=Config.Bind("Input","RewiredReleaseOnConfirmCamera","","Exact menu camera name. Release the owned controller after a Confirm update before scene teardown. Requires the Confirm profile, ResumeGameplayInput and a loading camera.").Value;
        if(compatibility!=null) confirmCamera=compatibility.ConfirmCamera;
        if(!String.IsNullOrEmpty(confirmCamera))
        {
            if(rewiredLoadingCamera!=null && confirmCamera!=rewiredLoadingCamera && PublicOwnedRewiredInput.HasConfirm(rewiredDiagnosticProfile))
                rewiredConfirmCamera=confirmCamera;
            else Logger.LogWarning("RewiredReleaseOnConfirmCamera requires a distinct loading camera and paired Confirm gameplay.");
        }
        if(Config.Bind("Input","RecoverRewiredExpiryOnce",false,"After a paired gameplay source timeout, allow one clean replacement per VR activation after stable rendering and fresh neutral reads. Requires ResumeGameplayInput.").Value || (compatibility!=null && compatibility.UsesRewired))
        {
            recoverRewiredExpiry=rewiredFiveDiagnostic!=null && rewiredFiveDiagnostic.RepeatResume;
            if(!recoverRewiredExpiry) Logger.LogWarning("RecoverRewiredExpiryOnce requires paired Rewired gameplay and ResumeGameplayInput.");
        }
        bool cameraShortcuts=Config.Bind("Input","CameraShortcuts",false,"Reserve right ApplicationMenu and sticks for viewpoint selection and adjustment on session gameplay profiles. Requires saved profile launch.").Value || compatibility!=null;
        bool rightTriggerShortcuts=Config.Bind("Input","CameraShortcutsUseRightTrigger",false,"Replace ApplicationMenu with right trigger pressure on the paired analog gamepad profile. Reserves right trigger from gameplay.").Value;
        if (rightTriggerShortcuts && !cameraShortcuts)
            throw new InvalidOperationException("CameraShortcutsUseRightTrigger requires CameraShortcuts.");
        if(cameraShortcuts)
        {
            string slots=session.StartupValue(CameraOffset.SlotsKey);
            if (rightTriggerShortcuts && (slots==null || !dual ||
                !gamepadBinding.Dual.SupportsRightTriggerShortcuts))
                throw new InvalidOperationException("RT CameraShortcuts requires saved viewpoints and generic paired analog gameplay without menu-trigger Confirm.");
            if(slots!=null && (dual || five))
            {
                cameraSlots=CameraOffset.ReadSlots(slots);
                var shortcuts=new CameraShortcuts(AdjustCamera,RequestShortcutRecenter,rightTriggerShortcuts);
                if(dual) gamepadBinding.Dual.Shortcuts=shortcuts;
                else rewiredFiveDiagnostic.Shortcuts=shortcuts;
                session.CameraShortcutCount=0;
            }
            else Logger.LogWarning("CameraShortcuts unavailable. Select a saved profile and paired gameplay input.");
        }
    }

    bool BindRenderSettings(GameCompatibility compatibility, string launchScale)
    {
        captureLayoutInputs=Config.Bind("Diagnostics","CaptureLayoutInputs",false,"Opt-in bounded cached text/layout input snapshots for UI restoration mismatches. Requires CaptureImages; no preferred-size, generator or game getters are queried.").Value && capturesEnabled;
        layoutInputRootRectIds=Config.Bind("Diagnostics","LayoutInputRootRectIds","","Optional comma-separated runtime RectTransform IDs selecting diagnostic subtrees plus up to eight ancestors. Empty retains full coverage. Runtime IDs require observed name/parent validation each launch.").Value;
        refineEyeView=Config.Bind("Rendering","RefineEyeView",false,"Reduce rounding errors up to two millimeters in eye view translation. Record pre-render view matrices in captures.").Value;
        refineEyePosition=Config.Bind("Rendering","RefineEyePosition",false,"Correct small measured eye position errors through the parent linear transform. Only accepts improvements up to two millimeters.").Value;
        string bodySelector=Config.Bind("Rendering","EyeBodyFilter","","Optional exact camera/parent/mesh names with optional /accessoryParent/accessory under that parent for a nearby skinned body rendered as shadows only during the stereo pair. Empty disables filtering.").Value;
        if(compatibility!=null)
        {
            refineEyeView=refineEyePosition=true;
            bodySelector=compatibility.BodySelector;
        }
        if(!String.IsNullOrEmpty(bodySelector)) eyeBodyFilter=new EyeBodyFilter(bodySelector);
        float shadowMeters=Config.Bind("Rendering","EyeShadowDistanceMeters",0f,
            "Experimental shadow range cap in meters (1 to 10000). Zero preserves game settings. Affects nested cameras during each scene eye render.").Value;
        float rightShadowMeters=Config.Bind("Rendering","BuiltInRightEyeShadowDistanceMeters",0f,
            "Experimental Built-in right-eye shadow cap (1 to 10000 meters, 0 off). May cause stereo mismatch. Includes nested cameras.").Value;
        if(compatibility!=null) shadowMeters=rightShadowMeters=0;
        if(shadowMeters!=0 || rightShadowMeters!=0) eyeShadows=new EyeShadowDistance(shadowMeters,rightShadowMeters);
        eyeNearClipLimitMeters=Config.Bind("Rendering","EyeNearClipLimitMeters",0f,"Optional upper limit for the eye near clip in meters. Zero keeps the game's plane. Smaller distances can reduce depth precision.").Value;
        eyeNearClipLimitMeters=EyeClipLimit.Select(session.StartupValue(EyeClipLimit.EnvironmentKey),
            compatibility!=null,eyeNearClipLimitMeters,
            out session.EyeNearClipLimitMeters);
        string preset=session.StartupValue(RenderPreset.EnvironmentKey);
        lightweightUi=Config.Bind("UI","LightweightOverlayCamera",false,"Experimental: omit scene depth textures, HDR and MSAA on the private after-effects UI camera. Custom shaders may depend on these settings.").Value;
        bool profileTracking=session.ApplyStartupTracking(ref unitsPerMeter,ref retainGameTilt);
        if(profileTracking && session.BaseMotion!=null)
        {
            var ms=session.BaseMotion;
            baseMotion=new BaseCameraMotion(ms[0],ms[1],ms[2],ms[3]);
        }
        if(compatibility!=null)
        {
            // A preset requires a controller-supplied, validated eye scale.
            // The controller checks the applied value and dimensions at startup.
            if(!profileTracking || preset!=compatibility.Preset.Render || launchScale==null || session.CameraShortcutCount!=0)
                throw new InvalidOperationException("Incomplete game preset launch settings.");
            lightweightUi=false;
        }
        if (preset == null) BindManualRenderSettings(profileTracking);
        else ApplyRenderPreset(preset, profileTracking);
        BindDisplayTransitions();
        overlaySettings.FullViewCanvas=Config.Bind("UI","FullViewCanvasName","","Optional exact root overlay canvas name for a dedicated fullscreen fade. Requires DepthSlice without CopyPanelOnly.").Value;
        if (compatibility != null) overlaySettings.FullViewCanvas = compatibility.FullViewCanvas;
        overlaySettings.Validate((overlaySettings.CaptureBeforeUi || overlaySettings.CopyPanelOnly || overlaySettings.CaptureScreenCameraCanvases) &&
            (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) != 0);
        if (Double.IsNaN(unitsPerMeter) || Double.IsInfinity(unitsPerMeter) || unitsPerMeter <= 0)
            throw new ArgumentException("UnitsPerMeter must be finite and greater than zero.");
        ReportRenderSettings(preset);
        return preset != null;
    }

    void BindManualRenderSettings(bool profileTracking)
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
        overlaySettings.CaptureScreenCameraCanvases=Config.Bind("UI","CaptureScreenCameraCanvases",false,
            "Project screen-camera and overlay Canvas roots in an isolated Built-in stereo HUD pass.").Value;
        overlaySettings.CaptureOverlayCanvases=Config.Bind("UI","CaptureOverlayCanvases",false,"Borrow active screen overlay canvases during eye rendering and restore desktop state.").Value || overlaySettings.CaptureScreenCameraCanvases;
        overlaySettings.FlushDesktopLayoutBeforeBorrow=Config.Bind("UI","FlushDesktopLayoutBeforeBorrow",false,"Explicit experimental fallback: flush pending desktop canvas layout once before current camera selection and all state snapshots. Runs game canvas callbacks; requires CaptureOverlayCanvases.").Value;
        cameraTransformRestoration=CameraLocalRestoration.Parse(Config.Bind("Rendering","CameraTransformRestoration","world","World retains legacy restoration. Explicit guarded-local restores canonical local pose only under unchanged finite sampled context and exact raw eye ownership; conflicts preserve foreign pose, attempt other camera field cleanup and prevent pair submission. local-with-world-fallback retains the earlier explicit experiment and its ownership limits. Default unchanged; guarded-local requires runtime validation.").Value);
        restoreBorrowedCameraCurrent=Config.Bind("Rendering","RestoreBorrowedCameraCurrent",false,"Explicit experiment: restore a live selected Camera.current after manual eye renders only from null or an owned rendered-camera context. Foreign current is preserved and reported; desktop fidelity remains unvalidated.").Value;
        overlaySettings.IncludeOverlayLayers=Config.Bind("UI","IncludeOverlayLayers",false,"Explicitly include selected overlay canvas renderer layers in the borrowed camera mask; may also reveal other geometry on those layers.").Value;
        overlaySettings.OverlayPlaneMeters=Config.Bind("UI","OverlayPlaneDistanceMeters",2f,"Experimental overlay camera plane distance in physical meters; bounded by game camera clipping.").Value;
        overlaySettings.OverlayWidthMeters=Config.Bind("UI","OverlayPanelWidthMeters",1.8f,"Experimental common physical panel width; desktop aspect/layout retained independently of game FOV.").Value;
        overlaySettings.OverlayAfterImageEffects=Config.Bind("UI","OverlayAfterImageEffects",false,"Render selected overlay UI in an isolated no-effect pass after the game eye's effects. Requires explicit overlay capture activation.").Value || overlaySettings.CaptureScreenCameraCanvases;
        overlaySettings.PanelClipping=UiPanelClipScope.Parse(Config.Bind("UI","PanelClipping","none","Explicit experimental canonical-ugui-default-root-v1 crop, or none. Requires CaptureOverlayCanvases and OverlayAfterImageEffects. Only inspected canonical default-material Image/Text roots without masks, nested/inactive descendants or existing clips are admitted. Cleanup verifies the original false clip flag; foreign rectangle replacement is unobservable.").Value);
        overlaySettings.CopyPanelOnly=Config.Bind("UI","CopyPanelOnly",false,"Experimental: composite only the visible common panel rectangle. Requires isolated after-effects UI, matching projected panel coverage and texture copy support.").Value;
        overlaySettings.DepthSlice=Config.Bind("UI","DepthSlice",false,"Experimental after-effects UI without layer borrowing. Geometry intersecting the thin UI camera volume may show through. Parallel eyes only.").Value;
        overlaySettings.OverlayIsolationLayer=Config.Bind("UI","OverlayIsolationLayer",-1,"-1 selects an unused unnamed layer. Explicit 8..31 may borrow a named layer only while no loaded scene object, including inactive objects, occupies it.").Value;
        overlaySettings.OverlaySceneScanLimit=Config.Bind("UI","OverlaySceneScanLimit",OverlayLayerInventory.DefaultScanLimit,"Per-query object inspection bound for UI layer inventory and exclusivity. Explicit range 100000..1000000; incomplete inventories reject borrowing. Unity still allocates each complete query result.").Value;
    }

    void ApplyRenderPreset(string preset, bool profileTracking)
    {
        overlaySettings.ApplyPreset(preset);
        // Set runtime fields only. Do not persist a preset to the game's config.
        earlyPose=true;
        if(!profileTracking) { unitsPerMeter=1; retainGameTilt=true; }
        disableOcclusionCulling=false;
        cameraTransformRestoration=CameraTransformRestoration.GuardedLocal;
        restoreBorrowedCameraCurrent=false;
    }

    void ReportRenderSettings(string preset)
    {
        if(preset!=null)
        {
            session.AppliedRenderPreset=preset;
            Logger.LogInfo("RENDER_PRESET "+preset+" earlyPose="+earlyPose+" retainGameTilt="+retainGameTilt+
                " depthSlice="+overlaySettings.DepthSlice+" copyPanelOnly="+overlaySettings.CopyPanelOnly+" flushDesktopLayout="+overlaySettings.FlushDesktopLayoutBeforeBorrow);
        }
        if (disableOcclusionCulling) Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY DisableOcclusionCulling=true; game culling is restored after the eye pair.");
        if (useEyeCullingMatrix) Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY UseEyeCullingMatrix=true; scene culling follows the eye view and projection for this pair.");
        if (useDesktopJitter) Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY UseDesktopJitter=true; both eyes share a desktop pixel offset. Effect histories remain game-owned.");
        if (overlaySettings.CaptureOverlayCanvases) Logger.LogWarning("EXPERIMENTAL_UI_ADAPTER CaptureOverlayCanvases=true; active screen-space roots are borrowed; IncludeOverlayLayers="+overlaySettings.IncludeOverlayLayers+". Layout, canvas callbacks and headset readability require validation.");
        if(overlaySettings.CaptureOverlayCanvases && overlaySettings.FlushDesktopLayoutBeforeBorrow) Logger.LogInfo("EXPLICIT_UI_FALLBACK FlushDesktopLayoutBeforeBorrow=true; pending desktop layout is flushed before fresh camera selection and state snapshots.");
        if(restoreBorrowedCameraCurrent) Logger.LogWarning("EXPLICIT_CAMERA_CONTEXT_EXPERIMENT RestoreBorrowedCameraCurrent=true; conditional current-camera restoration, desktop fidelity unknown.");
    }

    void InitializeCaptureServices(int processId, GameCompatibility compatibility)
    {
        bool captureGuardedFailures=Config.Bind("Diagnostics","CaptureGuardedCameraFailures",false,"Save up to eight private cached transform failure records with guarded-local restoration, CaptureImages and a controller session. Does not limit ordinary image requests.").Value;
        bool captureCameraRestorationPose=Config.Bind("Diagnostics","CaptureCameraRestorationPoseDetails",false,"Private passive transform evidence for at most eight capture requests admitted before an eye pair. Requires CaptureImages and a controller session; late requests defer to the next pair and exhausted capacity preserves requests without image capture. Also emits at most eight cached guarded-failure records without a capture request. Records world/local pose and parent instance identity; does not change restoration or its aggregate comparison.").Value && capturesEnabled;
        if (session.Available)
        {
            cameraSnapshot = session.StartupValue("UGEVR_SNAPSHOT_CAMERA");
            cameraSnapshotOwner = System.Threading.Thread.CurrentThread;
            cameraSnapshotDirectory = launchDirectory;
        }
        evidenceDir=Path.Combine(session.Available?launchDirectory:Paths.GameRootPath,"UnityVR-evidence");
        if (String.IsNullOrEmpty(frameTimeMetricsPath) && (session.Available || capturesEnabled))
            frameTimeMetricsPath = Path.Combine(evidenceDir, FrameTimeTracker.DefaultMetricsFileName);
        captureRequestPath=Path.Combine(evidenceDir,"capture-request");
        if (capturesEnabled)
        {
            Directory.CreateDirectory(evidenceDir);
            try
            {
                string local=RuntimeSettings.Read("LOCALAPPDATA");
                if(String.IsNullOrEmpty(local)) local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(String.IsNullOrEmpty(local)) throw new IOException("Cannot locate local bitmap settings.");
                bitmapDir=RawBitmapStorage.Configure(evidenceDir,launchId,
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
        if(compatibility!=null) rootSelector=compatibility.RootSelector;
        if(!String.IsNullOrEmpty(rootSelector))
        {
            if(cameraTransformRestoration!=CameraTransformRestoration.GuardedLocal)
                throw new ArgumentException("RootEyeCamera requires guarded-local camera restoration");
            rootEye=new RootEyeCamera(rootSelector);
        }
        if(cameraTransformRestoration==CameraTransformRestoration.GuardedLocal)
            guardedFailureDiagnostics=GuardedCameraFailureDiagnostics.Create(capturesEnabled,captureCameraRestorationPose,
                session.Available,evidenceDir,launchId,captureGuardedFailures);
        if(captureRewiredSourceDetails && session.Available)
        {
            try {rewiredSourceObservation=new RewiredSourceObservation(launchDirectory,launchId,processId,Stopwatch.Frequency,delegate {return RewiredSourceReader.Read(system);});}
            catch(Exception error) {Logger.LogWarning("REWIRED_SOURCE_OBSERVATION unavailable: "+error.GetType().FullName);}
        }
        if(compatibility!=null) session.AppliedGamePreset=compatibility.Preset.Name;
        if(captureRewiredPairSourceDetails && session.Available)
        {
            try {rewiredPairSourceObservation=new RewiredPairSourceObservation(launchDirectory,launchId,processId,Stopwatch.Frequency,delegate {return RewiredPairSourceReader.Read(system);});}
            catch(Exception error) {Logger.LogWarning("REWIRED_PAIR_SOURCE_OBSERVATION unavailable: "+error.GetType().FullName);}
        }
        if(captureRewiredPairSourceReadiness && session.Available)
        {
            try
            {
                rewiredPairSourceReadiness=new RewiredPairSourceReadiness(launchDirectory,launchId,processId,Stopwatch.Frequency,delegate {return RewiredPairSourceReader.Read(system);},Stopwatch.GetTimestamp,delegate {return generation;});
            }
            catch(Exception error){Logger.LogWarning("REWIRED_PAIR_SOURCE_READINESS unavailable: "+error.GetType().FullName);}
        }
        Logger.LogInfo("REWIRED_PAIR_SOURCE_READINESS initialization optIn="+captureRewiredPairSourceReadiness+" sessionAvailable="+session.Available+" created="+(rewiredPairSourceReadiness!=null));
        if (capturesEnabled && session.Available)
            inputProbe=new KeyboardEProbe(launchDirectory,launchId,processId,Stopwatch.Frequency,PublicKeyboardEReader.Create);
        if(compareHierarchyInventory && session.Available)
            hierarchyProbe=new HierarchyInventoryProbe(launchDirectory,launchId,processId);
        if(allowEngineInputExperiment && session.Available)
            engineInputExperiment=new EngineEInputExperiment(launchDirectory,launchId,processId,Stopwatch.Frequency,PublicEngineEKeyboard.Create,Stopwatch.GetTimestamp);
    }

    void BindKeyboard()
    {
        var inputType=Type.GetType("UnityEngine.Input, UnityEngine.InputLegacyModule",false) ??
            Type.GetType("UnityEngine.Input, UnityEngine.InputModule",false) ?? Type.GetType("UnityEngine.Input, UnityEngine",false);
        getKeyDownCode=KeyReader<KeyCode>(inputType);
        if(getKeyDownCode==null) getKeyDown=KeyReader<string>(inputType);
    }

    static Func<TKey,bool> KeyReader<TKey>(Type inputType)
    {
        var method=inputType?.GetMethod("GetKeyDown",new[] { typeof(TKey) });
        return method==null ? null : Delegate.CreateDelegate(typeof(Func<TKey,bool>),method,false) as Func<TKey,bool>;
    }

    void BindGameCompatibility(GamePreset game)
    {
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
        if(viewport!=null && viewport.Stacked && overlaySettings.CaptureOverlayCanvases && !overlaySettings.OverlayAfterImageEffects)
            throw new InvalidOperationException("CameraStack requires OverlayAfterImageEffects when borrowing overlay canvases.");
    }

    void BindOpenVrPresentation(bool requestPacing)
    {
        hiddenArea=BindHiddenArea(false);
        BindDesktopSuppression(session.ApplyStartupDesktopSuppression());
        if(desktopSuppression!=null)
            cameras.Releasing+=desktopSuppression.Restore;
        desktopEye = Config.Bind("Spectator", "Eye", SpectatorEye.Off,
            "Primary desktop eye. Off skips the copy. Disable SuppressRedundantDesktopRender for normal desktop draws.");
        desktopOrientation = Config.Bind("Spectator", "SourceOrientation", SpectatorSource.Unspecified,
            "Specify Upright or UpsideDown for the eye texture. Unspecified skips the desktop copy.");
        if (session.SpectatorMode != null)
            SpectatorSettings.Decode(session.SpectatorMode, out profileEye, out profileOrientation);
        poseCompletionWaitMs=session.ApplyStartupPoseWait(poseCompletionWaitMs);
        steadyStatePose=Config.Bind("Rendering","SteadyStatePose",true,
            "On successful OpenVR submission, wait for the next pose on the render thread. Disable to use separate pose callbacks.").Value;
        BindRuntimePacing(requestPacing,steadyStatePose,poseCompletionWaitMs,SyncNativePresentPacing);
        if(runtimePacing!=null)
            Logger.LogWarning("Runtime pacing enabled. A valid OpenVR pose releases the desktop frame cap and VSync. GPU load and tearing may increase.");
        else SyncNativePresentPacing(false);
    }

    CameraViewport BindViewport()
    {
        return CameraViewport.Parse(Config.Bind("Rendering","CameraViewport","",
            "Optional exact display,x,y,width,height in normalized desktop coordinates. Empty uses automatic selection. Restart required.").Value,
            Config.Bind("Rendering","CameraStack","",
            "Optional scene,viewmodel camera names. Requires CameraViewport and a depth-only child. Restart required.").Value);
    }

    void BindCameraPasses()
    {
        bool compatible = viewport != null && !overlaySettings.CaptureOverlayCanvases && !useEyeCullingMatrix &&
            !restoreBorrowedCameraCurrent && !useDesktopJitter && outerTaa == null;
        if(Config.Bind("Rendering","UseUniversalCameraPass",false,
            "Experimental Unity 2019.4.31f1 URP 7 base camera. Requires CameraViewport, no post-processing.").Value)
        {
            if (!compatible)
                throw new InvalidOperationException("UseUniversalCameraPass requires CameraViewport without UI, culling, current-camera or jitter adapters.");
            universal=new UniversalCameraPass();
            viewport.UniversalStack=true;
        }
        if(Config.Bind("Rendering","UseHighDefinitionCameraPass",false,
            "Experimental Unity 2019.4.31f1 HDRP 7. Requires one CameraViewport and separate history cameras.").Value)
        {
            if (!compatible || universal != null || viewport.Stacked)
                throw new InvalidOperationException("UseHighDefinitionCameraPass requires one CameraViewport without URP, stack, UI, culling, current-camera or jitter adapters.");
            highDefinition=new HighDefinitionCameraPass();
            highDefinition.ResetHistoryOnFrameGap=Config.Bind("Rendering","ResetHdrpHistoryOnFrameGap",false,
                "Restart HDRP post-processing histories on private TAA cameras after missed Unity frames. Can reduce temporal smoothing and reset exposure.").Value;
        }
    }

    void BindEyeOverrides(bool hasPreset, bool disableEyeHdr)
    {
        bool stacked = viewport != null && viewport.Stacked;
        bool scriptable = universal != null || highDefinition != null;
        bool jitter = useDesktopJitter || outerTaa != null;
        if(singleViewScript!=null)
        {
            singleViewScript.RequireRoute(hasPreset, stacked, overlaySettings.CaptureOverlayCanvases,scriptable, jitter);
            Logger.LogWarning("Single-view remedy requested. Selected camera scripts will be disabled only during scene eye draws.");
        }
        if(eyeFarClip!=null)
        {
            eyeFarClip.RequireRoute(hasPreset, stacked, overlaySettings.CaptureOverlayCanvases,scriptable, jitter);
            Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY EyeFarClipMeters="+eyeFarClip.Meters.ToString("R",CultureInfo.InvariantCulture)+
                " Built-in OpenVR scene eyes only. Distant geometry and effects may disappear.");
        }
        BindOverlayPresentation();
        BindProfileOverlay();
        if(disableEyeHdr)
        {
            eyeHdr=new EyeHdrOverride(hasPreset, stacked, scriptable, jitter);
            Logger.LogWarning("EXPLICIT_FIDELITY_REMEDY DisableEyeHDR: Built-in OpenVR scene draws only. Temporarily clear Camera.allowHDR per eye. Highlights and HDR-dependent effects may change.");
        }
    }
}

using System;
using System.IO;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;
using Xr = Ugevr.OpenXRD3D11Handoff;

// Only the command line and existence checks are real. No DLL is loaded.
namespace Mono { class Runtime {} }
namespace BepInEx.Configuration { class ConfigEntry<T> { public T Value; } }
namespace Valve.VR
{
    enum ETrackedPropertyError { TrackedProp_Success }
    enum ETrackedDeviceProperty { Prop_DisplayFrequency_Float }
    class OpenVR
    {
        public const int k_unTrackedDeviceIndex_Hmd = 0;
        public float GetFloatTrackedDeviceProperty(int index, ETrackedDeviceProperty property,
            ref ETrackedPropertyError error) { throw new Exception("OpenVR refresh query on OpenXR"); }
    }
}

namespace Ugevr
{
    internal sealed partial class ResolvedSession
    {
        internal VrPerformanceConfig Performance(string dynamicSetting)
        {
            return AdmitPerformance(VrPerformanceConfig.Resolve(dynamicSetting == "true", .7f, 1f, VrQualityPreset.Off, 0, read));
        }

        internal static ResolvedSession BuiltIn(SessionRoute route, Action<string> log)
        {
            return new ResolvedSession(route, log) { Pipeline = new PipelineCapabilities(null, RenderPipelineKind.BuiltIn, true) };
        }
#if UGEVR_OPENXR_DEPTH
        internal OpenXrSpaceWarpMode SpaceWarpConfiguredMode { get; private set; }
        internal string SpaceWarpUnavailableReason { get; private set; }
        internal OpenXrSpaceWarpMode ResolveSpaceWarp(string configured, bool supportedPipeline, bool motionVectors)
        {
            SpaceWarpConfiguredMode = OpenXRSpaceWarp.ResolveMode(configured, null);
            SpaceWarpUnavailableReason = !supportedPipeline ? "unsupported_pipeline" :
                !motionVectors ? "motion_vectors_unsupported" : null;
            return SpaceWarpUnavailableReason == null ? SpaceWarpConfiguredMode : OpenXrSpaceWarpMode.Off;
        }
#endif
    }
    static class UnifiedPerformancePreset { internal const string AutoSettingToken = "Auto"; }
    enum VrQualityPreset { Off }
    struct VrPerformanceConfig
    {
        internal SrpStereoDynamicResolutionConfig Dynamic;
        internal bool Enabled { get { return Dynamic.Enabled; } }
        internal float TargetHz;
        internal VrQualityPreset Preset;
        internal static VrPerformanceConfig Resolve(bool enabled, float min, float max, VrQualityPreset preset, float hz, Func<string, string> read)
        {
            return new VrPerformanceConfig { Preset = preset, TargetHz = hz, Dynamic = new SrpStereoDynamicResolutionConfig {
                Enabled = enabled, MinScale = min, MaxScale = max } };
        }
    }
    // ManagedBoundary tests the real timing controller. Drive an immediate
    // scale step here so each session transition exercises a live private pair.
    sealed class VrPerformancePresetHost
    {
        internal bool Stopped { get; private set; }
        internal bool Dirty { get { return false; } }
        internal long DisplayTime;
        internal VrPerformancePresetHost(VrPerformanceConfig options, Func<object> pipeline, Action<string> log,
            bool explicitEyeTargets, ISrpRenderScaleSink eyeScale)
        {
            if (!explicitEyeTargets || !eyeScale.TryWriteScale(.8f)) throw new Exception("no eye sink");
        }
        internal void CompletedPair(float ms, float hz, long displayTime) { DisplayTime = displayTime; }
        internal void Dispose() { Stopped = true; }
    }
}
namespace UnityEngine
{
    enum RuntimePlatform { WindowsPlayer }
    static partial class Application
    {
        internal static int targetFrameRate = 60;
        internal static RuntimePlatform platform = RuntimePlatform.WindowsPlayer;
        internal static bool isEditor = false;
        internal static string dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
#if !UGEVR_SRP_WARP_CONTRACT
        internal static bool isFocused = true;
#endif
    }
    enum TextureFormat { RGBA32 }
    public partial class RenderTexture
    {
        public static RenderTexture GetTemporary(int w, int h, int d, RenderTextureFormat format)
        { return new RenderTexture(); }
        public static void ReleaseTemporary(RenderTexture t) { Destroy(t); }
    }
    class Texture2D : Texture
    {
        internal static Action flush;
        internal Texture2D(int w, int h, TextureFormat f, bool mip) {}
        internal void ReadPixels(Rect rect, int x, int y, bool mip) { flush(); }
    }
}

public partial class Injector : UnityEngine.Object
{
    readonly EngineCallbacks callbacks = new EngineCallbacks();

    ResolvedSession ResolveSession(SessionRoute route)
    {
        BindDynamicControls();
        return ResolvedSession.BuiltIn(route, Logger.LogInfo);
    }
    int openVrStarts, openVrStops;
    void SelectD3D12() { throw new Exception("unexpected graphics API"); }
    void StartOpenVr() { ++openVrStarts; }
    void RetireOpenVr(bool final) { ++openVrStops; }
    void Fail(Exception error, bool startup) { throw error; }

    bool TryOpenXR(bool requestPacing = false)
    {
        var args = Environment.GetCommandLineArgs();
        if (requestPacing) { Array.Resize(ref args, args.Length + 1); args[args.Length - 1] = "-ugevrRuntimePacing"; }
        StartRuntime(args);
        return openXRRequested;
    }

    // The recovery fixture runs without optional input, depth, VRS or metrics services.
    sealed class Service : IStereoWorkTiming
    {
        public void Clear() {}
        public int Ticks, Begins, Completes, Cancels;
        public void Tick() { ++Ticks; }
        public void BeginStereoFrameWork() { ++Begins; }
        public bool CompleteStereoFrameWork() { ++Completes; return true; }
        public void CancelStereoFrameWork() { ++Cancels; }
        public void ResetVrPairClock() {}
    }
    Service vrsPolicy = null;
    readonly Service frameTimeTracker = new Service();
    SrpCoordinatorRuntimeHost srpCoordinator = null;
    IOpenXrBuiltInShadowReuse builtInShadowReuse = null;
    bool servicesStarted;
    void InitializeSrpCoordinator() { servicesStarted = true; }
    bool coordinatorReleased;
    bool reservedAtCleanup;
    void DisposeSrpCoordinator()
    {
        reservedAtCleanup = AppDomain.CurrentDomain.GetData("UGEVR.Mono.Injector.Started") != null;
        coordinatorReleased = true;
    }
    void InitializeOpenXrNativeInputHost() {}
    void StartD3D11Vrs() {}
    int inputTicks;
    void TickOpenXrNativeInputHost() { ++inputTicks; }
    void StopD3D11Vrs() {}
    int serviceStops;
    void StopOpenXrNativeInputHost(bool replacing) { if (!replacing) ++serviceStops; }
    void FlushFrameTimeBaseline(long now, bool force) {}
    DesktopRenderSuppression desktopSuppression;
    RuntimePacing runtimePacing;
    void RestoreDesktopSuppressionSafely() { if (desktopSuppression != null) desktopSuppression.Restore(); }
    void ReleasePacing() { if (runtimePacing != null) runtimePacing.Disable(); }

    bool isActiveAndEnabled = true, runtimeReady = false;
    Valve.VR.OpenVR system = null;
    sealed class Options
    {
        internal bool CaptureBeforeUi, CaptureUncroppedUi;
        internal EyeTargetSize Size { get { throw new Exception("OpenVR targets"); } }
    }
    readonly Options overlaySettings = new Options { CaptureBeforeUi = false, CaptureUncroppedUi = false };
    readonly Options targets = null;
    bool captureOpaqueLeft = false;
    EyeTargetSet AllocateTargets(EyeTargetSize size) { throw new Exception("OpenVR allocation"); }
    static void DestroyPrivateTargets(EyeTargetSet set)
    {
        foreach (var eye in set.Eyes) if (eye) Destroy(eye);
    }
    Camera source = new GameObject("desktop").AddComponent<Camera>();
    bool cameraError;
    static class Config
    {
        internal static string runtime = "openvr";
        internal static bool optIn = false, desktop = true;
        internal static bool adaptive;
        internal static BepInEx.Configuration.ConfigEntry<T> Bind<T>(string section, string key, T fallback, string description)
        {
            if (section == "Rendering" && key == "Runtime") fallback = (T)(object)runtime;
            return new BepInEx.Configuration.ConfigEntry<T> { Value = fallback };
        }
        internal static BepInEx.Configuration.ConfigEntry<string> Bind(string section, string key, string fallback, string description)
        {
            var entry = new BepInEx.Configuration.ConfigEntry<string> { Value = fallback };
            if (section == "Rendering" && key == "Runtime")
            {
                entry.Value = runtime;
                return entry;
            }
            if (key == "DynamicResolution")
            {
                Check(fallback == "Auto", "dynamic resolution must inherit Auto (default off)");
                entry.Value = adaptive ? "true" : "Auto";
                return entry;
            }
            if (key == "OpenXrSpaceWarp")
            {
                Check(fallback == "Auto", "OpenXrSpaceWarp must default to Auto");
                return entry;
            }
            return entry;
        }
        internal static BepInEx.Configuration.ConfigEntry<bool> Bind(string section, string key, bool fallback, string description)
        {
            var entry = new BepInEx.Configuration.ConfigEntry<bool>();
            if (key == "DynamicResolution")
            {
                Check(!fallback, "dynamic resolution must default off");
                entry.Value = adaptive;
                return entry;
            }
            if (section == "Rendering")
            {
                Check((key == "HiddenAreaMesh" || key == "RuntimePacing" || key == "SuppressRedundantDesktopRender") && fallback,
                    "rendering defaults");
                entry.Value = desktop && fallback;
                return entry;
            }
            Check(section == "Extensions" && key == "EnablePoseHost" && !fallback, "pose opt-in");
            entry.Value = optIn;
            return entry;
        }
    }
    int observedPairs;
    void ObserveVrPair(long displayTime)
    {
        ++observedPairs;
        if (performancePresets != null) RecordPerformancePair(16, displayTime);
    }
    Camera SelectCamera()
    {
        if (cameraError) { Host.failed = true; throw new InvalidOperationException("camera"); }
        return source;
    }
    static class ExistingXr
    {
        internal static bool active;
        internal static void RequireInactive() { if (active) throw new InvalidOperationException(); }
    }
    static class Logger
    {
        internal static string log;
        internal static void LogInfo(string message) { log += message + "\n"; }
        internal static void LogError(string message) { log += message + "\n"; }
        internal static void LogWarning(string message) { log += message + "\n"; }
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason + "\n" + Logger.log);
    }

    static void Main(string[] args)
    {
        Environment.SetEnvironmentVariable("UGEVR_SESSION_ID", null);
        new Injector().Run(args[0]);
    }

    void RunLateFrame()
    {
        PumpOpenXR();
        Check(source.enabled, "LateUpdate leaves the game camera enabled");
        if (desktopSuppression != null && desktopSuppression.Pending)
            desktopSuppression.BeforeDesktop(SelectCamera(), false);
    }

    void Run(string scenario)
    {
        if (scenario == "submission")
        {
            // OpenVR polls before the desktop pass, OpenXR observes native
            // completion asynchronously and V5 can reuse a retired binding.
            // None may publish a pair twice, after a discard or across owners.
            var pair = new StereoSubmission();
            long time;
            Check(!pair.TryCommit(0, 0, out time), "no submission before scheduling");
            pair.Schedule(1, 2, 30);
            Check(!pair.TryCommit(2, 2, out time) && !pair.TryCommit(1, 1, out time) &&
                pair.Matches(1, 2) && pair.Pending, "foreign acknowledgement consumed pending pair");
            Check(pair.TryCommit(1, 2, out time) && time == 30 && !pair.Pending &&
                !pair.TryCommit(1, 2, out time), "commit once with scheduled prediction time");
            pair.Schedule(1, 3, 40);
            pair.Discard();
            Check(!pair.TryCommit(1, 3, out time) && pair.ConfirmedGeneration == 1 && pair.ConfirmedFrame == 2,
                "discard preserves prior successful identity");
            pair.Schedule(1, 4);
            pair.Schedule(2, 4);
            Check(!pair.TryCommit(1, 4, out time) && pair.TryCommit(2, 4, out time) && time == 0,
                "replacement rejects late completion and supports untimed pairs");

            pair.Schedule(2, 4);
            Check(!pair.TryCommit(2, 4, out time), "replayed identity counted twice");
            pair.Schedule(2, 3);
            Check(!pair.TryCommit(2, 3, out time), "older completion moved publication backwards");
            submission.Schedule(3, 5, 60);
            Check(!CommitStereoPair(2, 5) && observedPairs == 0, "obsolete owner advanced frame clock");
            Check(CommitStereoPair(3, 5) && !CommitStereoPair(3, 5) && observedPairs == 1,
                "matching native success advances clock exactly once");
            return;
        }
        if (scenario == "discover" || scenario == "config" || scenario == "flag")
        {
            Config.runtime = scenario == "config" ? "openxr" : scenario == "discover" ? "auto" : "openvr";
            StartRuntime(scenario == "flag" ? new[] { "player", "-ugevrOpenXR" } : new[] { "player" });
            Check(openXRRequested && !stopXR && openVrStarts == 0 && Host.created == 1 &&
                resolved.Route.PathToLoader == Environment.GetCommandLineArgs()[3], "standalone runtime selection");
            return;
        }
        if (scenario == "select")
        {
            var invalid = new Injector();
            invalid.StartRuntime(new[] { "player", "-ugevrOpenXR", "relative.dll" });
            Check(invalid.openVrStarts == 0 && invalid.stopXR && !invalid.callbacks.Running, "invalid loader fell back");
            var loader = Environment.GetCommandLineArgs()[3];
            foreach (var rejected in new[] {
                new[] { "player", "-ugevrOpenXR", loader, "-ugevrDisableEyeHDR" },
                new[] { "player", "-ugevrDepth" },
                new[] { "player", "-ugevrPairedActions" },
                new[] { "player", "-ugevrOpenXR", loader, "-ugevrDepth", "-ugevrDepthCheck=0.1,2,auto" },
                new[] { "player", "-ugevrV5EyeScale=1" },
                new[] { "player", "-ugevrDisableEyeHDR=true" } })
            {
                var refused = new Injector();
                refused.StartRuntime(rejected);
                Check(refused.openVrStarts == 0 && Host.created == 0 && !refused.callbacks.Running &&
                    refused.callbacks.ThreadId == 0, "unsupported options claimed a session: " + rejected[1]);
            }
            var failed = new Injector { isActiveAndEnabled = false };
            failed.TryOpenXR();
            Check(!failed.callbacks.Running && Host.created == 0 && failed.coordinatorReleased &&
                AppDomain.CurrentDomain.GetData("UGEVR.Mono.Injector.Started") == null, "failed setup leaked the route");
            StartRuntime(new[] { "player" });
            StartRuntime(Environment.GetCommandLineArgs());
            Check(!openXRRequested && openVrStarts == 1 && Host.created == 0 && callbacks.Running, "route selected twice");
            Check(callbacks.Suspend() && callbacks.Resume() && callbacks.Stop() && openVrStops == 2, "OpenVR callback lifetime");
            return;
        }
        var textures = RenderTexture.allocated;
        var rival = new EngineCallbacks();
        Host.creating = delegate {
            Check(Host.live == 0 && !rival.StartInjector(), "overlap or lost domain");
            if (Host.created == 1)
                Check(textures.GetRange(0, textures.Count - 1).TrueForAll(t => !t), "old lease");
            Host.drained = Host.failed = false;
        };
        Config.desktop = scenario != "opt-out" && scenario != "explicit";
        Config.adaptive = scenario == "dynamic";
        Check(TryOpenXR(scenario == "explicit") && openXRRequested && !stopXR && PoseHost == null, "startup");
        var first = openXR;
        const string key = "UGEVR.Mono.Injector.Started";
        var reservation = AppDomain.CurrentDomain.GetData(key);
        Host.available = true;
        Host.sample = new Xr.Prediction {
            Id = new Xr.Frame { Number=7, Generation=4, DisplayTime=32 }, Width=100, Height=80,
            Left = new Xr.Eye { X=.97f, Qw=1, AngleLeft=-.7f, AngleRight=.4f, AngleDown=-.6f, AngleUp=.5f },
            Right = new Xr.Eye { X=1.03f, Qw=1, AngleLeft=-.3f, AngleRight=.8f, AngleDown=-.5f, AngleUp=.9f }
        };
        Camera scratch = null;
#if UGEVR_OPENXR_DEPTH && UGEVR_SRP_WARP_CONTRACT
        if (scenario == "async-spacewarp")
        {
            Texture2D.flush = () => Host.drained = true;
            Host.mockWarpEnabled = true;
            Host.deferSubmitComplete = true;
            Host.mockBusyPostRead = true;
            Host.submitOutcome = Host.Outcome.Submitted;
            Host.snapshot.SessionState = 5;
            Application.isFocused = true;
            Time.timeScale = 1;
            OpenXRD3D11Scheduler.simulatedFrameMs = 6.0;

            Action<double> pumpAsync = delegate(double frameMs) {
                OpenXRD3D11Scheduler.simulatedFrameMs = frameMs;
                ++Time.frameCount;
                ++Host.sample.Id.Number;
                Host.sample.Id.DisplayTime += 11111111L;
                RunLateFrame();
            };

            // Warmup + healthy 90 FPS under normal async busy submission -> stays Dormant.
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames + 10; ++i)
            {
                pumpAsync(6.0);
                Check(!openXR.SpaceWarpEngaged, "P1 #8: healthy async frames stay Dormant");
            }

            // P1 #8: Sustained over-budget frames under normal async busy submission
            // (openXR.Read(out postStatus, false) returns false EVERY frame!) MUST accumulate
            // hysteresis cleanly and engage on the 20th over-budget frame!
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames - 1; ++i)
            {
                pumpAsync(11.0);
                Check(!openXR.SpaceWarpEngaged, "P1 #8: below 20 async pressure frames stays Dormant");
            }
            pumpAsync(11.0);
            Check(openXR.SpaceWarpEngaged &&
                openXR.ReadSpaceWarpDiagnostics().State == OpenXrSpaceWarpState.Active,
                "P1 #8 regression: normal async busy submission must NOT reset Auto hysteresis");

            // Next two async busy frames MUST stay Active and submit Continuity=1 (seed) then Continuity=2!
            pumpAsync(11.0);
            Check(openXR.SpaceWarpEngaged && Host.lastSubmittedWarp.Continuity == 1,
                "P1 #8: first engaged async frame seeds cleanly");
            pumpAsync(11.0);
            Check(openXR.SpaceWarpEngaged && Host.lastSubmittedWarp.Continuity == 2,
                "P1 #8: second engaged async frame sustains continuous motion under async busy reads");

            // P1 #9 end-to-end through Injector.OpenXR.cs: native completes color submission
            // (LastOutcome == Submitted) while rejecting motion (WarpFrameOutcome.Rejected)!
            long fallbacksBeforeReject = openXR.ReadSpaceWarpDiagnostics().FallbackFrames;
            Host.mockWarpOutcomeAvailable = true;
            Host.mockWarpOutcome = Host.WarpFrameOutcome.Rejected;
            Host.mockWarpGeneration = Host.sample.Id.Generation;
            Host.mockWarpFrame = Host.sample.Id.Number;
            pumpAsync(11.0);
            var afterReject = openXR.ReadSpaceWarpDiagnostics();
            Check(!openXR.SpaceWarpEngaged &&
                afterReject.State == OpenXrSpaceWarpState.Dormant &&
                afterReject.Reason == "native_motion_rejected" &&
                afterReject.FallbackFrames == fallbacksBeforeReject + 1 &&
                Host.lastSubmittedWarp.Continuity == 0,
                "P1 #9 regression: native motion rejection via Injector immediately disengages Auto and sends Continuity=0");
            Host.mockWarpOutcomeAvailable = false;

            // Re-engage under async busy load -> verify confirmed runtime unfocus (SessionState=4) DOES disengage!
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                pumpAsync(11.0);
            Check(openXR.SpaceWarpEngaged, "Re-engaged under async load before unfocus check");
            Host.snapshot.SessionState = 4; // XR_SESSION_STATE_VISIBLE (unfocused)
            pumpAsync(11.0);
            Check(!openXR.SpaceWarpEngaged &&
                openXR.ReadSpaceWarpDiagnostics().Reason == "session_unfocused",
                "Confirmed runtime unfocus (SessionState != FOCUSED) disengages Auto");
            Host.snapshot.SessionState = 5;

            // Re-engage -> verify confirmed !Application.isFocused DOES disengage!
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                pumpAsync(11.0);
            Check(openXR.SpaceWarpEngaged, "Re-engaged before Application.isFocused=false check");
            Application.isFocused = false;
            pumpAsync(11.0);
            Application.isFocused = true;
            Check(!openXR.SpaceWarpEngaged, "Confirmed Application.isFocused=false disengages Auto");

            // Re-engage -> verify confirmed submission fault (EndFailed) DOES disengage!
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                pumpAsync(11.0);
            Check(openXR.SpaceWarpEngaged, "Re-engaged before EndFailed check");
            Host.mockBusyPostRead = false;
            Host.deferSubmitComplete = false;
            Host.submitOutcome = Host.Outcome.EndFailed;
            pumpAsync(11.0);
            Host.submitOutcome = Host.Outcome.Submitted;
            Check(!openXR.SpaceWarpEngaged &&
                openXR.ReadSpaceWarpDiagnostics().Reason == "submission_fault",
                "Confirmed EndFailed disengages Auto with submission_fault");

            // Also test ClassifyPostSubmitSpaceWarp directly for Host.Phase.Failed post-read.
            var preOk = new Host.Status { State = Host.Phase.Running, SessionState = 5 };
            var postFailed = new Host.Status { State = Host.Phase.Failed, SessionState = 5 };
            Check(ClassifyPostSubmitSpaceWarp(true, preOk, true, postFailed) == PostSubmitWarpAction.Fault,
                "Post-read Host.Phase.Failed classifies as Fault");
            Check(ClassifyPostSubmitSpaceWarp(true, preOk, false, default(Host.Status)) == PostSubmitWarpAction.None,
                "Normal async busy with focused preStatus classifies as None");
            Check(ClassifyPostSubmitSpaceWarp(true, new Host.Status { State = Host.Phase.Running, SessionState = 4 },
                false, default(Host.Status)) == PostSubmitWarpAction.Pause,
                "Async busy with unfocused preStatus classifies as Pause");

            OpenXRD3D11Scheduler.simulatedFrameMs = 0.0;
            Host.mockWarpEnabled = false;
            Host.mockBusyPostRead = false;
            Host.deferSubmitComplete = false;
            StopOpenXR();
            Console.WriteLine("OpenXR Injector async SpaceWarp contract passed");
            return;
        }
#endif
        if (scenario == "retry-stop")
        {
            var duplicate = new Injector();
            duplicate.TryOpenXR();
            Check(!duplicate.servicesStarted && duplicate.callbacks.ThreadId == 0 && duplicate.serviceStops == 0 &&
                !duplicate.coordinatorReleased && Host.created == 1 && callbacks.Running,
                "duplicate startup touched services before route admission");
            Texture2D.flush = delegate {};
            StopOpenXR();
            Check(retainedXR == first && !first.Drained && serviceStops == 1, "unconfirmed stop lost ownership");
            Texture2D.flush = () => Host.drained = true;
            StopOpenXR();
            Check(first.Drained && retainedXR == null && serviceStops == 1 && reservedAtCleanup &&
                rival.StartInjector(), "retry must release the route after native and managed cleanup");
            return;
        }
        if (scenario == "nested-stop")
        {
            Texture2D.flush = () => Host.drained = true;
            int eyes = 0;
            Camera.during = delegate {
                ++eyes;
                StopOpenXR();
                RunLateFrame();
                Check(!callbacks.Running && !first.Drained && !coordinatorReleased && serviceStops == 0,
                    "disabled eye retains services until camera restoration");
            };
            RunLateFrame();
            StopOpenXR();
            Check(eyes == 1 && first.Submitted == 0 && first.Drained && coordinatorReleased && serviceStops == 1,
                "nested stop drains once, never renders or submits the remaining eye");
            return;
        }
        Camera.during = c => scratch = c;
        RunLateFrame();
        Check(first.Submitted == 1 && observedPairs == 1 && scratch && Host.live == 1, "first pair");
        if (!Config.desktop)
        {
            bool force = scenario == "explicit";
            Check(Application.targetFrameRate == (force ? -1 : 60) &&
                QualitySettings.vSyncCount == (force ? 0 : 2) && source.enabled && source.cullingMask == 15, "opt-out or explicit");
            Texture2D.flush = () => Host.drained = true;
            StopOpenXR();
            Check(Application.targetFrameRate == 60 && QualitySettings.vSyncCount == 2, "disable pacing");
            return;
        }
        Check(Application.targetFrameRate == -1 && QualitySettings.vSyncCount == 0 &&
            !source.enabled && source.cullingMask == 15 && source.clearFlags == CameraClearFlags.SolidColor, "desktop overrides");
        if (scenario == "dynamic")
        {
            Texture2D.flush = () => Host.drained = true;
            var pool = dynamicEyes;
            var drawn = pool.Current;
            Check(Graphics.Blits == 2 && drawn.Eyes[0].width == 80 && performancePresets.DisplayTime == 32,
                "first completed pair uses scaled eyes and XR timestamp");
            int draws = 0;
            Camera.during = eye => {
                if (draws == 0) PausePerformance(true);
                Check(eye.targetTexture == drawn.Eyes[draws++] && eye.targetTexture && pool.IsAvailable,
                    "pause released or changed the pending eye pair");
            };
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(draws == 2 && Graphics.Blits == 4 && !pool.IsAvailable && !drawn.Eyes[1] &&
                textures[1] && textures[2] && performancePresets == null, "pause retires only intermediates");
            Camera.during = eye => Check(eye.targetTexture.width == 100, "paused base target");
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(Graphics.Blits == 4, "paused resolve");
            PausePerformance(false);
            Camera.during = delegate {};
            ++Host.sample.Id.Number;
            PumpOpenXR();
            pool = dynamicEyes;
            Check(pool != null && pool.Current != drawn && Graphics.Blits == 6, "resume with fresh pool");
            Host.sample.Width = 120;
            PumpOpenXR();
            Check(first.Drained && !pool.IsAvailable && openXR != first && !stopXR, "resize disposed prior pool");
            ++Host.sample.Id.Generation;
            PumpOpenXR();
            Check(dynamicEyes.Size.Width == 96 && Graphics.Blits == 8 && openXR.EyeWidth == 120,
                "replacement uses new base and preserves submission dimensions");
            dynamicEyes.Current.Eyes[1].Release();
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(!stopXR && dynamicEyes == null && openXR.Submitted == 2 && Graphics.Blits == 8,
                "lost intermediate falls back without replacing the submission lease");
            StopOpenXR();
            Check(dynamicEyes == null && textures.TrueForAll(t => !t), "shutdown released both sets");
            return;
        }
        if (scenario == "resize")
        {
            Texture2D.flush = () => Host.drained = true;
            ++Host.sample.Width;
            RunLateFrame();
            Check(!submission.Pending && submission.ConfirmedGeneration == 0 && submission.ConfirmedFrame == 0,
                "replacement dropped old presentation identity");
            Check(first.Drained && !stopXR && openXR != first && Host.created == 2 &&
                source.enabled && source.cullingMask == 15 && Application.targetFrameRate == 60, "resize drains before replacement");
            ++Host.sample.Id.Generation;
            RunLateFrame();
            Check(openXR.EyeWidth == 101 && observedPairs == 2, "resize submits new extent");
            StopOpenXR();
            return;
        }
        if (scenario == "desktop")
        {
            Texture2D.flush = () => Host.drained = true;
            Camera.during = eye => Check(eye.cullingMask == 15 && eye.clearFlags == CameraClearFlags.SolidColor,
                "suppressed desktop leaked into eye");
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 2 && !source.enabled && source.cullingMask == 15, "consecutive stereo pairs");
            Application.targetFrameRate = 75;
            source.enabled = true;
            source.clearFlags = CameraClearFlags.Skybox;
            ++Host.sample.Id.Number;
            Camera.during = eye => Check(eye.cullingMask == 15 && eye.clearFlags == CameraClearFlags.Skybox,
                "foreign clear mode lost");
            RunLateFrame();
            Check(first.Submitted == 3 && source.enabled && source.cullingMask == 15 && QualitySettings.vSyncCount == 2 &&
                Application.targetFrameRate == 75, "yield both overrides after game edits");
            var old = source;
            source = new GameObject("replacement").AddComponent<Camera>();
            Camera.during = delegate {};
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 4 && !source.enabled && source.cullingMask == 15 && old.enabled && old.cullingMask == 15 &&
                old.clearFlags == CameraClearFlags.Skybox, "new selection");
            Host.available = false;
            RunLateFrame();
            Check(first.Submitted == 4 && source.enabled && source.cullingMask == 15, "no desktop suppression without pair");
            // Regression: native xrEndFrame failure (EndFailed) after Pass.Submitted must NOT
            // suppress desktop rendering or increment observedPairs.
            int pairsBeforeFailedEnd = observedPairs;
            Host.available = true;
            Host.submitOutcome = Host.Outcome.EndFailed;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 5 && !submission.Pending && observedPairs == pairsBeforeFailedEnd && source.enabled && source.cullingMask == 15,
                "unconfirmed/failed xrEndFrame must not suppress desktop or record VR pair");
            Host.submitOutcome = Host.Outcome.Submitted;
            Host.deferSubmitComplete = true;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(submission.Pending && observedPairs == pairsBeforeFailedEnd,
                "prior EndFailed cannot discard an in-flight successor");
            Host.deferSubmitComplete = false;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 7 && observedPairs == pairsBeforeFailedEnd + 2 && !source.enabled && source.cullingMask == 15,
                "confirmed xrEndFrame restores desktop suppression and pair observation");
            // Regression: delayed/asynchronous native completion becomes visible only on the next
            // pump. Confirmation must NOT suppress source before openXR.Pump(source) runs (which
            // would cause alternating skipped frames), and must suppress only after Pump finishes.
            Host.deferSubmitComplete = true;
            int pairsBeforeAsync = observedPairs;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 8 && observedPairs == pairsBeforeAsync && source.enabled && source.cullingMask == 15,
                "async submission must not suppress desktop or record pair before native completion");
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 9 && observedPairs == pairsBeforeAsync + 1 && !source.enabled && source.cullingMask == 15,
                "delayed confirmation must not suppress next Pump and must suppress desktop afterward");
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 10 && observedPairs == pairsBeforeAsync + 2 && !source.enabled && source.cullingMask == 15,
                "consecutive async pumps sustain continuous stereo without alternating skips");
            // Regression (R3 #1a): switching cameras while a prior async frame completes must NOT
            // suppress the newly selected camera until a submission on the new camera is confirmed.
            var switchedSource = new GameObject("switched").AddComponent<Camera>();
            source = switchedSource;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 11 && observedPairs == pairsBeforeAsync + 3 && source.enabled && source.cullingMask == 15,
                "delayed confirmation for prior camera must not suppress newly selected camera");
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 12 && observedPairs == pairsBeforeAsync + 4 && !source.enabled && source.cullingMask == 15,
                "new camera suppresses only after its own submission is confirmed");
            // Regression (R3 #1b): an explicit EndFailed on the current pump following a delayed
            // prior success must NOT suppress desktop rendering.
            Host.deferSubmitComplete = false;
            Host.submitOutcome = Host.Outcome.EndFailed;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(first.Submitted == 13 && source.enabled && source.cullingMask == 15,
                "current EndFailed following delayed prior success must not suppress desktop");
            Host.submitOutcome = Host.Outcome.Submitted;
            Host.snapshot.SessionState = 4;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(source.enabled && source.cullingMask == 15 && Application.targetFrameRate == 75, "visible without focus restores desktop");
            Host.snapshot.SessionState = 5;
            ++Host.sample.Id.Number;
            RunLateFrame();
            Check(!source.enabled && source.cullingMask == 15, "focused submission reacquires desktop suppression");
            StopOpenXR();
            Check(source.enabled && Application.targetFrameRate == 75 && QualitySettings.vSyncCount == 2,
                "stop restores the camera and preserves the foreign cap");
            return;
        }
        Host.failed = true;
        Host.snapshot.RequiredRestart = Host.Restart.Session;
        Host.snapshot.Stage = 9;
        Host.snapshot.SessionState = 7;
        int reads = 0;
        switch (scenario)
        {
            case "owner":
            case "scheduler":
            case "late-stop":
            case "late-protocol":
                Host.failed = false;
                Host.reading = delegate {
                    if (++reads != (scenario == "owner" ? 2 : 3)) return;
                    Host.failed = true;
                    if (scenario == "late-stop") StopOpenXR();
                    if (scenario == "late-protocol") Host.snapshot.Failure = -37;
                };
                break;
            case "camera": Host.failed = false; cameraError = true; break;
            case "frame":
            case "pending":
                Host.snapshot.Stage = 14;
                Host.snapshot.SessionState = 5;
                Host.snapshot.Failure = scenario == "frame" ? -17 : 3;
                break;
            case "protocol": Host.snapshot.Failure = -37; break;
            case "events": Host.snapshot.Stage = 8; break;
            case "device": Host.snapshot.RequiredRestart = Host.Restart.Device; break;
            case "instance": Host.snapshot.RequiredRestart = Host.Restart.Instance; break;
            case "exit": Host.snapshot.RequiredRestart = Host.Restart.Exit; break;
            case "none": Host.snapshot.RequiredRestart = Host.Restart.None; break;
            case "allocation": RenderTexture.failAt = 4; break;
        }
        bool reserved = true;
        Texture2D.flush = delegate {
            reserved &= !rival.StartInjector() && Host.live == 1 && textures[0].IsCreated();
            Host.drained = scenario != "timeout";
            switch (scenario)
            {
                case "disable": isActiveAndEnabled = false; StopOpenXR(); break;
                case "stop": StopOpenXR(); break;
                case "conflict": ExistingXr.active = true; break;
                case "escalate": Host.snapshot.RequiredRestart = Host.Restart.Instance; break;
                case "changed": Host.snapshot.Stage = 14; Host.snapshot.Failure = -17; break;
                case "release": Host.refuseRelease = true; break;
                case "color": Host.snapshot.DestroyColor = -1; break;
                case "space": Host.snapshot.DestroySpace = int.MinValue; break;
                case "session": Host.snapshot.DestroySession = -1; break;
                case "destroy": Host.destroyInstance = -1; break;
                case "missing": Host.destroyInstance = int.MinValue; break;
            }
        };
        RunLateFrame();
        Check(reserved, "early release");
        Check(Application.targetFrameRate == 60 && QualitySettings.vSyncCount == 2 &&
            source.enabled && source.cullingMask == 15 && source.clearFlags == CameraClearFlags.SolidColor, "restore on loss or stop");
        if (scenario == "loss" || scenario == "frame" || scenario == "pending" ||
            scenario == "owner" || scenario == "scheduler")
        {
            Check(first.Drained && openXR != first && !openXR.Calibrated && !stopXR &&
                Host.created == 2 && Host.takes == 1 && !rival.StartInjector(), "handoff");
            Check(reservation != null && ReferenceEquals(reservation, AppDomain.CurrentDomain.GetData(key)),
                "domain reservation replaced");
            source = new GameObject("new desktop").AddComponent<Camera>();
            source.transform.position = new Vector3(10,0,0);
            Host.sample.Id.Generation++;
            Host.sample.Left.X += 5;
            Host.sample.Right.X += 5;
            Camera.during = c => Check(c != scratch && Math.Abs(c.transform.position.x - 10) < .04 &&
                (c.targetTexture == textures[4] || c.targetTexture == textures[5]), "stale stereo state");
            var policy = vrsPolicy = new Service();
            RunLateFrame();
            Check(openXR.Submitted == 1 && openXR.Calibrated && textures.Count == 6, "fresh pair");
            Check(policy.Begins == 1 && policy.Completes == 1 && policy.Cancels == 0 && policy.Ticks == 1,
                "replacement pair completes VRS work");
            int beforeLagInputTicks = inputTicks;
            Host.lagTick = true;
            RunLateFrame();
            Host.lagTick = false;
            Check(Application.targetFrameRate == 60 && QualitySettings.vSyncCount == 2 && source.enabled && source.cullingMask == 15,
                "tick timeout restores desktop and pacing");
            Check(inputTicks == beforeLagInputTicks + 1 && openXR.Submitted == 1, "wait timeout still ticks OpenXR native input host");
            Check(policy.Begins == 1 && policy.Completes == 1 && policy.Cancels == 0 && policy.Ticks == 2,
                "wait timeout ticks services without starting or ending a frame");
            Texture2D.flush = () => Host.drained = true;
            Host.failed = true;
            RunLateFrame();
            Check(Host.created == 2 && Host.live == 0 && textures.TrueForAll(t => !t) &&
                rival.StartInjector(), "repeated loss or leaked reservation");
        }
        else
        {
            Check(openXR == first && Host.created == 1 && Host.takes == 1, "unexpected replacement");
            if (scenario == "timeout" || scenario == "release" || scenario == "destroy" ||
                scenario == "missing" || scenario == "color" || scenario == "space" || scenario == "session")
                Check(retainedXR == first && !rival.StartInjector(), "uncertain cleanup released domain");
        }
        int takes = Host.takes;
        isActiveAndEnabled = true;
        RunLateFrame();
        Check(stopXR && openXRRequested && Host.takes == takes, "terminal stop");
        Check(coordinatorReleased, "managed coordinator leaked after terminal stop");
    }
}

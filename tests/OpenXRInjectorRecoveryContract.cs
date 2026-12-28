using System;
using System.IO;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;
using Xr = Ugevr.OpenXRD3D11Handoff;

// Only the command line and existence checks are real. No DLL is loaded.
namespace Mono { class Runtime {} }
namespace UnityEngine
{
    enum RuntimePlatform { WindowsPlayer }
    static class Application
    {
        internal static int targetFrameRate = 60;
        internal static RuntimePlatform platform = RuntimePlatform.WindowsPlayer;
        internal static bool isEditor = false;
        internal static string dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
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
    sealed class CameraPass { internal RenderPipelineKind Pipeline { get; set; } }
    readonly CameraPass srpCamera = null;
    readonly EngineCallbacks callbacks = new EngineCallbacks();
    string launchId = null, launchDirectory = null;

    int openVrStarts, openVrStops;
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
    Service vrsPolicy = null, openXrDepthHost = null;
    readonly Service frameTimeTracker = new Service();
    SrpCoordinatorRuntimeHost srpCoordinator = null;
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
    void InitializeOpenXrDepthMotionHost() {}
    void StartD3D11Vrs() {}
    int inputTicks;
    void TickOpenXrNativeInputHost() { ++inputTicks; }
    void ShutdownOpenXrDepthMotionHost(string reason) {}
    void StopD3D11Vrs() {}
    int serviceStops;
    void StopOpenXrNativeInputHost(bool replacing) { if (!replacing) ++serviceStops; }
    void FlushFrameTimeBaseline(long now, bool force) {}
    DesktopRenderSuppression desktopSuppression;
    RuntimePacing runtimePacing;
    void RestoreDesktopSuppressionSafely() { if (desktopSuppression != null) desktopSuppression.Restore(); }
    void ReleasePacing() { if (runtimePacing != null) runtimePacing.Disable(); }

    bool isActiveAndEnabled = true, runtimeReady = false;
    object system = null;
    Camera source = new GameObject("desktop").AddComponent<Camera>();
    bool cameraError;
    static class Config
    {
        internal sealed class Setting { public bool Value; }
        internal static bool optIn = false, desktop = true;
        internal static Setting Bind(string section, string key, bool fallback, string description)
        {
            if (section == "Rendering")
            {
                Check((key == "HiddenAreaMesh" || key == "RuntimePacing" || key == "SuppressRedundantDesktopRender") && fallback,
                    "rendering defaults");
                return new Setting { Value = desktop && fallback };
            }
            Check(section == "Extensions" && key == "EnablePoseHost" && !fallback, "pose opt-in");
            return new Setting { Value = optIn };
        }
    }
    int observedPairs;
    void ObserveVrPair(long displayTime) { ++observedPairs; }
    void InitializePerformancePresets() {}
    void DisposePerformancePresets() {}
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
        if (scenario == "select")
        {
            var invalid = new Injector();
            invalid.StartRuntime(new[] { "player", "-ugevrOpenXR" });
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
                Check(textures.Count == 4 && !textures[0] && !textures[1] && !textures[2], "old lease");
            Host.drained = Host.failed = false;
        };
        Config.desktop = scenario != "opt-out" && scenario != "explicit";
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
                PumpOpenXR();
                Check(!callbacks.Running && !first.Drained && !coordinatorReleased && serviceStops == 0,
                    "disabled eye retains services until camera restoration");
            };
            PumpOpenXR();
            StopOpenXR();
            Check(eyes == 1 && first.Submitted == 0 && first.Drained && coordinatorReleased && serviceStops == 1,
                "nested stop drains once, never renders or submits the remaining eye");
            return;
        }
        Camera.during = c => scratch = c;
        PumpOpenXR();
        Check(first.Submitted == 1 && observedPairs == 1 && scratch && Host.live == 1, "first pair");
        if (!Config.desktop)
        {
            bool force = scenario == "explicit";
            Check(Application.targetFrameRate == (force ? -1 : 60) &&
                QualitySettings.vSyncCount == (force ? 0 : 2) && source.cullingMask == 15, "opt-out or explicit");
            Texture2D.flush = () => Host.drained = true;
            StopOpenXR();
            Check(Application.targetFrameRate == 60 && QualitySettings.vSyncCount == 2, "disable pacing");
            return;
        }
        Check(Application.targetFrameRate == -1 && QualitySettings.vSyncCount == 0 &&
            source.cullingMask == 0 && source.clearFlags == CameraClearFlags.Nothing, "desktop overrides");
        if (scenario == "resize")
        {
            Texture2D.flush = () => Host.drained = true;
            ++Host.sample.Width;
            PumpOpenXR();
            Check(!submission.Pending && submission.ConfirmedGeneration == 0 && submission.ConfirmedFrame == 0,
                "replacement dropped old presentation identity");
            Check(first.Drained && !stopXR && openXR != first && Host.created == 2 &&
                source.cullingMask == 15 && Application.targetFrameRate == 60, "resize drains before replacement");
            ++Host.sample.Id.Generation;
            PumpOpenXR();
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
            PumpOpenXR();
            Check(first.Submitted == 2 && source.cullingMask == 0, "consecutive stereo pairs");
            Application.targetFrameRate = 75;
            source.clearFlags = CameraClearFlags.Skybox;
            ++Host.sample.Id.Number;
            Camera.during = eye => Check(eye.cullingMask == 15 && eye.clearFlags == CameraClearFlags.Skybox,
                "foreign clear mode lost");
            PumpOpenXR();
            Check(first.Submitted == 3 && source.cullingMask == 15 && QualitySettings.vSyncCount == 2 &&
                Application.targetFrameRate == 75, "yield both overrides after game edits");
            var old = source;
            source = new GameObject("replacement").AddComponent<Camera>();
            Camera.during = delegate {};
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 4 && source.cullingMask == 0 && old.cullingMask == 15 &&
                old.clearFlags == CameraClearFlags.Skybox, "new selection");
            Host.available = false;
            PumpOpenXR();
            Check(first.Submitted == 4 && source.cullingMask == 15, "no desktop suppression without pair");
            // Regression: native xrEndFrame failure (EndFailed) after Pass.Submitted must NOT
            // suppress desktop rendering or increment observedPairs.
            int pairsBeforeFailedEnd = observedPairs;
            Host.available = true;
            Host.submitOutcome = Host.Outcome.EndFailed;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 5 && !submission.Pending && observedPairs == pairsBeforeFailedEnd && source.cullingMask == 15,
                "unconfirmed/failed xrEndFrame must not suppress desktop or record VR pair");
            Host.submitOutcome = Host.Outcome.Submitted;
            Host.deferSubmitComplete = true;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(submission.Pending && observedPairs == pairsBeforeFailedEnd,
                "prior EndFailed cannot discard an in-flight successor");
            Host.deferSubmitComplete = false;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 7 && observedPairs == pairsBeforeFailedEnd + 2 && source.cullingMask == 0,
                "confirmed xrEndFrame restores desktop suppression and pair observation");
            // Regression: delayed/asynchronous native completion becomes visible only on the next
            // pump. Confirmation must NOT suppress source before openXR.Pump(source) runs (which
            // would cause alternating skipped frames), and must suppress only after Pump finishes.
            Host.deferSubmitComplete = true;
            int pairsBeforeAsync = observedPairs;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 8 && observedPairs == pairsBeforeAsync && source.cullingMask == 15,
                "async submission must not suppress desktop or record pair before native completion");
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 9 && observedPairs == pairsBeforeAsync + 1 && source.cullingMask == 0,
                "delayed confirmation must not suppress next Pump and must suppress desktop afterward");
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 10 && observedPairs == pairsBeforeAsync + 2 && source.cullingMask == 0,
                "consecutive async pumps sustain continuous stereo without alternating skips");
            // Regression (R3 #1a): switching cameras while a prior async frame completes must NOT
            // suppress the newly selected camera until a submission on the new camera is confirmed.
            var switchedSource = new GameObject("switched").AddComponent<Camera>();
            source = switchedSource;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 11 && observedPairs == pairsBeforeAsync + 3 && source.cullingMask == 15,
                "delayed confirmation for prior camera must not suppress newly selected camera");
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 12 && observedPairs == pairsBeforeAsync + 4 && source.cullingMask == 0,
                "new camera suppresses only after its own submission is confirmed");
            // Regression (R3 #1b): an explicit EndFailed on the current pump following a delayed
            // prior success must NOT suppress desktop rendering.
            Host.deferSubmitComplete = false;
            Host.submitOutcome = Host.Outcome.EndFailed;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(first.Submitted == 13 && source.cullingMask == 15,
                "current EndFailed following delayed prior success must not suppress desktop");
            Host.submitOutcome = Host.Outcome.Submitted;
            Host.snapshot.SessionState = 4;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(source.cullingMask == 15 && Application.targetFrameRate == 75, "visible without focus restores desktop");
            Host.snapshot.SessionState = 5;
            ++Host.sample.Id.Number;
            PumpOpenXR();
            Check(source.cullingMask == 0, "focused submission reacquires desktop suppression");
            StopOpenXR();
            Check(Application.targetFrameRate == 75 && QualitySettings.vSyncCount == 2, "foreign cap lost");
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
        PumpOpenXR();
        Check(reserved, "early release");
        Check(Application.targetFrameRate == 60 && QualitySettings.vSyncCount == 2 &&
            source.cullingMask == 15 && source.clearFlags == CameraClearFlags.SolidColor, "restore on loss or stop");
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
            PumpOpenXR();
            Check(openXR.Submitted == 1 && openXR.Calibrated && textures.Count == 6, "fresh pair");
            Check(policy.Begins == 1 && policy.Completes == 1 && policy.Cancels == 0 && policy.Ticks == 1,
                "replacement pair completes VRS work");
            int beforeLagInputTicks = inputTicks;
            Host.lagTick = true;
            PumpOpenXR();
            Host.lagTick = false;
            Check(Application.targetFrameRate == 60 && QualitySettings.vSyncCount == 2 && source.cullingMask == 15,
                "tick timeout restores desktop and pacing");
            Check(inputTicks == beforeLagInputTicks + 1 && openXR.Submitted == 1, "wait timeout still ticks OpenXR native input host");
            Check(policy.Begins == 1 && policy.Completes == 1 && policy.Cancels == 0 && policy.Ticks == 2,
                "wait timeout ticks services without starting or ending a frame");
            Texture2D.flush = () => Host.drained = true;
            Host.failed = true;
            PumpOpenXR();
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
        PumpOpenXR();
        Check(stopXR && openXRRequested && Host.takes == takes, "terminal stop");
        Check(coordinatorReleased, "managed coordinator leaked after terminal stop");
    }
}

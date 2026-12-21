using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class OpenVrScene : MonoBehaviour
{
    const string Bridge = "UnityVRRenderBridge";
    const string Prefix = "UGEVR_IL2CPP_OPENVR ";
    // Two periods at the pinned 90 Hz profile, with a bounded fallback if wait is needed to make progress.
    const int EarliestHandoffMs = 22, LatestHandoffMs = 66, ProbeWindowMs = 125, HandoffDeadlineMs = 250;
    [DllImport(Bridge)] static extern int OpenVrFixtureOpen();
    [DllImport(Bridge)] static extern int OpenVrFixtureEye(int eye, out Optics optics);
    [DllImport(Bridge)] static extern void OpenVrFixtureClose();
    [DllImport(Bridge)] static extern int OpenVrFixturePresentation([Out] uint[] values, [Out] float[] opacity);
    [DllImport(Bridge)] static extern int ReadFixtureHandoff(ulong generation, ulong frame);
    [DllImport(Bridge)] static extern int ReadFixturePoseOrigin(ulong generation, ulong frame);
    [DllImport(Bridge)] static extern uint ReadFixtureSubmitPresent(ulong generation, ulong frame);
    [DllImport(Bridge)] static extern int ReadFixtureMirrorObservation(ulong ticket, [Out] uint[] values, uint count);
    [DllImport(Bridge)] static extern int FixtureMirrorCopiesReleased(ulong ticket);
    [DllImport(Bridge)] static extern IntPtr GetRenderEventFunc();
    [DllImport(Bridge)] static extern void SetEyeTextures(IntPtr left, IntPtr right);
    [DllImport(Bridge)] static extern void SetFrameState(ulong generation, ulong frame);
    [DllImport(Bridge)] static extern int ReadFixturePose(ulong generation, ulong frame, [Out] float[] pose, uint count);
    [DllImport(Bridge)] static extern int GetNativeFrameDiagnostics(out Diagnostics value, uint size);
    [DllImport(Bridge, CharSet = CharSet.Ansi)]
    static extern ulong BeginDeferredMirrorCapture(string left, string right, ulong generation, ulong frame);
    [DllImport(Bridge)] static extern int WriteDeferredMirrorCapture(ulong ticket);

    [StructLayout(LayoutKind.Sequential)]
    struct Optics
    {
        public float A, B, C, X, D, E, F, Y, G, H, I, Z, Left, Right, Top, Bottom;
        public RigidPose Pose()
        {
            return TrackingMath.FromOpenVr(new double[] { A, B, C, X, D, E, F, Y, G, H, I, Z });
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Diagnostics
    {
        public uint Size, Version;
        public ulong Generation, Frame, Revision, PoseGeneration, PoseFrame, SubmitGeneration, SubmitFrame,
            Drained, Pairs, Rejected;
        public int Status, Wait, Left, Right;
    }

    enum Step { Idle, Pose, Submit, Present, Settle, Mirror, ReconcileCopies, Drain, Held, Closed }
    public Camera desktop;
    public string pipeline = "Built-in";
    public MonoBehaviour settings;
    IAuthoredEyeSettings eyeSettings;
    SrpEyePass srp;
    readonly RenderTexture[] targets = new RenderTexture[2];
    readonly List<RenderTexture> retired = new List<RenderTexture>(16);
    readonly HashSet<IntPtr> ownedTextures = new HashSet<IntPtr>();
    readonly IntPtr[] textureIdentity = new IntPtr[2];
    readonly uint[] mirrorObservation = new uint[7];
    readonly Optics[] optics = new Optics[2];
    readonly float[] sample = new float[12];
    readonly double[] pose = new double[12];
    readonly uint[] presentation = new uint[6];
    readonly float[] opacity = new float[2];
    readonly float[] initialPose = new float[12];
    readonly TrackingOrigin origin = new TrackingOrigin();
    Step step;
    Camera eye, secondEye;
    Vector3 anchor;
    Quaternion rotation;
    RenderTexture desktopTarget;
    bool desktopEnabled, opened, armed;
    int desktopId, scene;
    ulong generation = 1, frame, nativeFrame, revision, ticket;
    bool warming;
    int warmupFirstMs, warmupPairs, consecutiveReady;
    int candidate, poseOrigin, submittedMs, requestedMs, reconcileStartMs;
    uint previousPresentation, lastCapturedPresent;
    bool mirrorRefused;
    IntPtr callback;
    Thread writer;
    int writeResult;
    float deadline;
    string capture;

    static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    static string Full(string path)
    {
        Require(!String.IsNullOrEmpty(path) && Path.IsPathRooted(path), "missing pinned private path");
        var full = Path.GetFullPath(path);
        Require(full.StartsWith(@"X:\", StringComparison.OrdinalIgnoreCase), "nonprivate drive");
        return full;
    }

    static void Same(string left, string right)
    {
        Require(String.Equals(Full(left), Full(right), StringComparison.OrdinalIgnoreCase), "private path mismatch");
    }

    static void Record(string format, params object[] values)
    {
        Debug.Log(Prefix + String.Format(CultureInfo.InvariantCulture, format, values));
    }

    static bool IsIl2CppPlayer()
    {
#if ENABLE_IL2CPP && !UNITY_EDITOR
        return true;
#else
        return false;
#endif
    }

    void Start()
    {
        try {
            Require(IsIl2CppPlayer(), "IL2CPP player required");
            string[] argv = Environment.GetCommandLineArgs();
            Require(argv.Length == 13 && argv[1] == "-force-d3d11" && argv[2] == "-screen-fullscreen" &&
                argv[3] == "0" && argv[4] == "-screen-width" && argv[5] == "640" && argv[6] == "-screen-height" &&
                argv[7] == "480" && argv[8] == "-logFile" && argv[10] == "-ugevr-il2cpp-openvr" &&
                argv[11] == "-ugevr-openvr-nonce" && Regex.IsMatch(argv[12], "\\A[0-9a-f]{32}\\z"),
                "exact fixture opt-in required");
            Require(Application.unityVersion == "2019.4.31f1" &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 &&
                SrpEyePass.Identify() == pipeline && IntPtr.Size == 8, "unsupported engine route");
            if (pipeline != "Built-in") {
                eyeSettings = settings as IAuthoredEyeSettings;
                Require(eyeSettings != null && eyeSettings.Pipeline == pipeline, "missing exact authored SRP settings");
                srp = new SrpEyePass(pipeline);
            }
            string scope = Full(Environment.GetEnvironmentVariable("UGEVR_OPENVR_FIXTURE_SCOPE"));
            string runtime = Full(Environment.GetEnvironmentVariable("UGEVR_OPENVR_FIXTURE_RUNTIME"));
            Require(Regex.IsMatch(Path.GetFileName(scope), "\\Aopenvr-[0-9a-f]{32}\\z") &&
                argv[12] == Environment.GetEnvironmentVariable("UGEVR_OPENVR_FIXTURE_NONCE"), "wrong admission scope");
            Same(Environment.GetEnvironmentVariable("VR_PATHREG_OVERRIDE"), Path.Combine(scope, "openvrpaths.vrpath"));
            Same(Environment.GetEnvironmentVariable("VR_CONFIG_PATH"), Path.Combine(scope, "config"));
            Same(Environment.GetEnvironmentVariable("VR_LOG_PATH"), Path.Combine(scope, "logs"));
            Same(Environment.GetEnvironmentVariable("VR_OVERRIDE"), runtime);
            string log = Full(argv[9]);
            Require(Path.GetFileName(log) == "player.log", "unexpected log");
            capture = Path.Combine(Path.GetDirectoryName(log), "mirrors");
            Require(Directory.Exists(capture) && Directory.GetFileSystemEntries(capture).Length == 0,
                "missing fresh mirror directory");
            Require(desktop && ReferenceEquals(Camera.main, desktop), "no exact desktop");
            desktopId = desktop.GetInstanceID();
            anchor = desktop.transform.position;
            rotation = desktop.transform.rotation;
            desktopTarget = desktop.targetTexture;
            desktopEnabled = desktop.enabled;
            scene = desktop.gameObject.scene.handle;
            eye = new GameObject("Private eye", typeof(Camera)).GetComponent<Camera>();
            eye.enabled = false;
            if (srp != null) {
                secondEye = new GameObject("Private right eye", typeof(Camera)).GetComponent<Camera>();
                secondEye.enabled = false;
            }
            callback = GetRenderEventFunc();
            Require(callback != IntPtr.Zero && OpenVrFixtureOpen() == 1, "private OpenVR scene admission refused");
            opened = true;
            for (int i = 0; i < 2; ++i) {
                Require(OpenVrFixtureEye(i, out optics[i]) == 1, "missing eye calibration");
                CheckOptics(optics[i], i);
            }
            deadline = Time.realtimeSinceStartup + 40;
            Record("host unity=2019.4.31f1 backend=IL2CPP pipeline={0} api=D3D11 runtime=OpenVR nonce={1}", pipeline, argv[12]);
            Arm();
        } catch (Exception error) { Fail(error); }
    }

    static bool Near(float actual, float expected, float tolerance)
    {
        return Mathf.Abs(actual - expected) <= tolerance;
    }

    static void CheckOptics(Optics eye, int side)
    {
        const float epsilon = .0001f;
        Require(Near(eye.A, 1, epsilon) && Near(eye.E, 1, epsilon) && Near(eye.I, 1, epsilon) &&
            Near(eye.B, 0, epsilon) && Near(eye.C, 0, epsilon) && Near(eye.D, 0, epsilon) &&
            Near(eye.F, 0, epsilon) && Near(eye.G, 0, epsilon) && Near(eye.H, 0, epsilon) &&
            Near(eye.X, side == 0 ? -.032f : .032f, epsilon) &&
            Near(eye.Y, 0, epsilon) && Near(eye.Z, 0, epsilon) &&
            Near(eye.Left, -1, epsilon) && Near(eye.Right, 1, epsilon) &&
            Near(eye.Top, -1, epsilon) && Near(eye.Bottom, 1, epsilon), "unexpected simulator optics");
    }

    void AssertDesktop()
    {
        Require(desktop && ReferenceEquals(Camera.main, desktop) && desktop.GetInstanceID() == desktopId &&
            desktop.gameObject.scene.handle == scene && desktop.enabled == desktopEnabled &&
            ReferenceEquals(desktopTarget, desktop.targetTexture) && desktop.transform.position.Equals(anchor) &&
            desktop.transform.rotation.Equals(rotation), "desktop camera changed");
    }

    void BindFreshTargets()
    {
        for (int i = 0; i < 2; ++i) {
            var target = new RenderTexture(256, 256, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            retired.Add(target);
            target.antiAliasing = 1;
            Require(target.Create(), "eye allocation failed");
            var identity = target.GetNativeTexturePtr();
            Require(identity != IntPtr.Zero && ownedTextures.Add(identity), "reused native eye texture");
            targets[i] = target;
            textureIdentity[i] = identity;
        }
        armed = true;
        SetEyeTextures(textureIdentity[0], textureIdentity[1]);
    }

    void AssertEyeStorage()
    {
        for (int i = 0; i < 2; ++i)
            Require(targets[i] && targets[i].IsCreated() && targets[i].GetNativeTexturePtr() == textureIdentity[i],
                "eye storage was recreated or reused");
    }

    void Arm()
    {
        BindFreshTargets();
        warming = true;
        warmupFirstMs = NowMs();
        warmupPairs = consecutiveReady = candidate = 0;
        BeginPair();
    }

    void BeginPair()
    {
        nativeFrame++;
        if (!warming) {
            frame++;
            candidate++;
            BindFreshTargets();
        }
        SetFrameState(generation, nativeFrame);
        GL.IssuePluginEvent(callback, 0);
        step = Step.Pose;
    }

    void Render()
    {
        Require(ReadFixturePose(generation, nativeFrame, sample, 12) == 1, "invalid original render pose");
        if (nativeFrame == 1) Array.Copy(sample, initialPose, sample.Length);
        for (int i = 0; i < pose.Length; ++i) {
            Require(Near(sample[i], initialPose[i], .001f), "nonstationary simulator pose");
            pose[i] = sample[i];
        }
        var head = TrackingMath.FromOpenVr(pose);
        if (!origin.Initialized) origin.Recenter("true", head);
        var game = new RigidPose(new Position(anchor.x, anchor.y, anchor.z),
            new Orientation(rotation.x, rotation.y, rotation.z, rotation.w));
        for (int i = 0; i < 2; ++i) {
            AssertDesktop();
            Camera eye = i == 1 && secondEye != null ? secondEye : this.eye;
            eye.CopyFrom(desktop);
            eye.enabled = false;
            try {
                eye.targetTexture = targets[i];
                eye.rect = new Rect(0, 0, 1, 1);
                eye.clearFlags = CameraClearFlags.SolidColor;
                int band = (candidate - 1) % 6;
                float code = .10f + .14f * band;
                float tag = generation == 1 ? .04f : .12f;
                float high = candidate <= 6 ? .78f : .96f;
                // Purple warmup traffic cannot satisfy either authored eye code.
                eye.backgroundColor = warming ? new Color(generation == 1 ? .74f : .9f, (warmupPairs + 1) / 256f,
                        generation == 1 ? .9f : .74f) :
                    i == 0 ? new Color(high, code, tag) : new Color(tag, code, high);
                if (eyeSettings != null) eyeSettings.Configure(eye, eye.backgroundColor);
                var view = TrackingMath.ComposeEye(game, head, optics[i].Pose(), origin, 1, true);
                var p = view.Position;
                var q = view.Rotation;
                eye.transform.SetPositionAndRotation(new Vector3((float)p.X, (float)p.Y, (float)p.Z),
                    new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
                var o = optics[i];
                var f = EyeProjection.FromOpenVrRaw(o.Left, o.Right, o.Top, o.Bottom,
                    desktop.nearClipPlane, desktop.farClipPlane);
                eye.projectionMatrix = Matrix4x4.Frustum((float)f.Left, (float)f.Right,
                    (float)f.Bottom, (float)f.Top, (float)f.Near, (float)f.Far);
                if (srp == null) eye.Render();
                else {
                    srp.Render(eye);
                    if (!warming)
                        Record("srp generation={0} frame={1} nativeFrame={2} eye={3} engineFrame={4} order=begin,end",
                            generation, frame, nativeFrame, i, Time.frameCount);
                }
            } finally {
                eye.targetTexture = null;
                eye.ResetProjectionMatrix();
            }
        }
        AssertDesktop();
        AssertEyeStorage();
        GL.IssuePluginEvent(callback, 1);
        step = Step.Submit;
    }

    void Capture()
    {
        AssertEyeStorage();
        string name = String.Format(CultureInfo.InvariantCulture, "{0}-{1}", generation, frame);
        ticket = BeginDeferredMirrorCapture(Path.Combine(capture, name + "-L.bmp"),
            Path.Combine(capture, name + "-R.bmp"), generation, nativeFrame);
        Require(ticket > 0, "mirror capture refused");
        GL.IssuePluginEvent(callback, 2);
        var owned = ticket;
        writer = new Thread(() => { writeResult = WriteDeferredMirrorCapture(owned); });
        writer.IsBackground = true;
        writer.Start();
        step = Step.Mirror;
    }

    static int NowMs() { return (int)(Time.realtimeSinceStartup * 1000); }

    bool SamplePresentation()
    {
        Array.Clear(presentation, 0, presentation.Length);
        Array.Clear(opacity, 0, opacity.Length);
        return OpenVrFixturePresentation(presentation, opacity) == 1;
    }

    bool OwnsFocus()
    {
        return presentation[0] != 0 && presentation[0] == presentation[1] &&
            presentation[0] == presentation[2] && presentation[5] == 1;
    }

    bool ClearView()
    {
        return opacity[0] >= 0 && opacity[0] <= .01f && opacity[1] >= 0 && opacity[1] <= .01f;
    }

    bool InFocus()
    {
        return SamplePresentation() && OwnsFocus() && ClearView() && presentation[3] != 0;
    }

    string PresentationGate(bool timing)
    {
        if (!OwnsFocus()) return "focus";
        if (!ClearView()) return "fade";
        if (!timing || presentation[3] == 0) return "timing";
        if (presentation[3] <= Math.Max(previousPresentation, lastCapturedPresent)) return "index";
        if (presentation[4] == 0) return "count";
        return "ready";
    }

    void RecordPresentation(string phase, int elapsed, bool timing, string gate)
    {
        Record("presentation generation={0} frame={1} nativeFrame={2} phase={3} elapsedMs={4} " +
            "timing={5} pid={6} focus={7} renderer={8} canRender={9} index={10} presents={11} " +
            "grid={12:R} fade={13:R} gate={14}",
            generation, frame, nativeFrame, phase, elapsed, timing ? 1 : 0, presentation[0], presentation[1],
            presentation[2], presentation[5], presentation[3], presentation[4], opacity[0], opacity[1], gate);
    }

    void AfterWarmupPair()
    {
        warmupPairs++;
        bool focused = InFocus();
        consecutiveReady = focused ? consecutiveReady + 1 : 0;
        int elapsed = NowMs() - warmupFirstMs;
        if (warmupPairs >= (generation == 1 ? 24 : 8) && elapsed >= (generation == 1 ? 1800 : 400) &&
            consecutiveReady >= 4) {
            warming = false;
            Record("warmup generation={0} pairs={1} nativeFrame={2} elapsedMs={3} focus={4} renderer={5} consecutive={6}",
                generation, warmupPairs, nativeFrame, elapsed, presentation[1], presentation[2], consecutiveReady);
        } else {
            Require(warmupPairs < 240 && elapsed < 10000, "compositor warmup could not acquire stable focus");
        }
        BeginPair();
    }

    void BeginPresentation()
    {
        uint submitPresent = ReadFixtureSubmitPresent(generation, nativeFrame);
        Require(submitPresent != 0, "missing focused native submit timing");
        previousPresentation = submitPresent;
        submittedMs = NowMs();
        Record("pair generation={0} frame={1} nativeFrame={2} revision={3} code={4} pose={5} submitPresent={6} left=0 right=0",
            generation, frame, nativeFrame, revision, candidate, poseOrigin == 2 ? "handoff" : "wait", submitPresent);
        bool timing = SamplePresentation();
        RecordPresentation("submit", 0, timing, PresentationGate(timing));
        step = Step.Present;
    }

    void YieldPresentation()
    {
        int now = NowMs();
        int elapsed = now - submittedMs;
        if (elapsed < EarliestHandoffMs) return;
        Require(elapsed < HandoffDeadlineMs, "compositor handoff request exceeded deadline");
        bool timing = SamplePresentation();
        string gate = PresentationGate(timing);
        if (gate != "ready" && elapsed < LatestHandoffMs) return;
        RecordPresentation("yield", elapsed, timing, gate);
        requestedMs = now;
        GL.IssuePluginEvent(callback, 4);
        step = Step.Settle;
    }

    void ContinueStream(string reason)
    {
        Record("continue generation={0} frame={1} code={2} reason={3}", generation, frame, candidate, reason);
        if (candidate < 12) BeginPair();
        else StopMirrors("stream-frame-not-observed");
    }

    void Settle()
    {
        int elapsed = NowMs() - requestedMs;
        int result = ReadFixtureHandoff(generation, nativeFrame);
        Require(result >= 0 && elapsed < HandoffDeadlineMs, "wait-only handoff did not acknowledge");
        if (result == 0) return;
        bool timing = SamplePresentation();
        string gate = PresentationGate(timing);
        if (candidate > 2 && gate != "ready" && elapsed < ProbeWindowMs) return;
        RecordPresentation("ack", elapsed, timing, gate);
        if (candidate <= 2) { ContinueStream("decoy"); return; }
        if (gate != "ready") { ContinueStream(gate); return; }
        previousPresentation = presentation[3];
        Capture();
    }

    void StopMirrors(string reason)
    {
        mirrorRefused = true;
        Record("mirror-refused generation={0} frame={1} code={2} reason={3}", generation, frame, candidate, reason);
        GL.IssuePluginEvent(callback, 3);
        step = Step.Drain;
    }

    void FinishCapture(Diagnostics d)
    {
        writer = null;
        AssertEyeStorage();
        Require(d.Status == 0 && d.SubmitGeneration == generation && d.SubmitFrame == nativeFrame &&
            d.Pairs == nativeFrame && d.Revision == revision &&
            ReadFixtureMirrorObservation(ticket, mirrorObservation, (uint)mirrorObservation.Length) == 1,
            "mirror observation lost its source pair");
        uint before = mirrorObservation[0], after = mirrorObservation[1];
        if (before != 0) {
            Require(before >= previousPresentation && before > lastCapturedPresent, "repeated mirror presentation");
            lastCapturedPresent = before;
        }
        Record("observation generation={0} frame={1} nativeFrame={2} ticket={3} before={4} after={5} " +
            "gpuComplete={6} sourceGreen={7},{8} mirrorGreen={9},{10} result={11}",
            generation, frame, nativeFrame, ticket, before, after, mirrorObservation[6],
            mirrorObservation[2], mirrorObservation[3], mirrorObservation[4], mirrorObservation[5], writeResult);
        if (writeResult == -35) {
            reconcileStartMs = NowMs();
            step = Step.ReconcileCopies;
            return;
        }
        if (writeResult == -31 || writeResult == -32 || writeResult == -33 || writeResult == -36) {
            ContinueStream("mirror-refused");
            return;
        }
        if (writeResult != 0 || mirrorObservation[6] != 1 || before == 0 || before != after ||
            !InFocus() || presentation[3] < before) {
            StopMirrors("unqualified-readback");
            return;
        }
        Record("mirror generation={0} frame={1} nativeFrame={2} revision={3} ticket={4} present={5}",
            generation, frame, nativeFrame, revision, ticket, before);
        GL.IssuePluginEvent(callback, 3);
        step = Step.Drain;
    }

    void ReconcileCopies()
    {
        if (FixtureMirrorCopiesReleased(ticket) == 1) {
            Record("copies-reconciled generation={0} frame={1} ticket={2}", generation, frame, ticket);
            StopMirrors("gpu-copy-deadline");
            return;
        }
        Require(NowMs() - reconcileStartMs < 500, "mirror copy completion unproved");
        GL.IssuePluginEvent(callback, 5);
    }

    void LateUpdate()
    {
        if (step == Step.Idle || step == Step.Held || step == Step.Closed) return;
        try {
            Require(Time.realtimeSinceStartup < deadline, "fixture deadline");
            AssertDesktop();
            Diagnostics d;
            uint size = (uint)Marshal.SizeOf(typeof(Diagnostics));
            Require(GetNativeFrameDiagnostics(out d, size) == 1 && d.Size == size && d.Version == 1 &&
                d.Rejected == 0, "bridge diagnostic refusal");
            if (step == Step.Pose && d.PoseGeneration == generation && d.PoseFrame == nativeFrame) {
                Require(d.Wait == 0 && d.Status == 0 && d.Revision > 0 && (revision == 0 || d.Revision == revision + (warming ? 0UL : 1UL)),
                    "pose acknowledgement changed");
                revision = d.Revision;
                if (!warming) {
                    poseOrigin = ReadFixturePoseOrigin(generation, nativeFrame);
                    Require(poseOrigin == (candidate == 1 ? 1 : 2), "unexpected compositor pose handoff origin");
                }
                Render();
            } else if (step == Step.Submit && d.SubmitGeneration == generation && d.SubmitFrame == nativeFrame) {
                Require(d.Status == 0 && d.Left == 0 && d.Right == 0 && d.Pairs == nativeFrame && d.Revision == revision,
                    "two-eye submit acknowledgement failed");
                if (warming) {
                    AfterWarmupPair();
                } else BeginPresentation();
            } else if (step == Step.Present) {
                YieldPresentation();
            } else if (step == Step.Settle) {
                Settle();
            } else if (step == Step.Mirror && writer.Join(0)) {
                FinishCapture(d);
            } else if (step == Step.ReconcileCopies) {
                ReconcileCopies();
            } else if (step == Step.Drain && d.Drained == generation) {
                Require(d.Status == -16 && d.Revision > revision, "native drain failed");
                armed = false;
                for (int i = 0; i < 2; ++i) targets[i] = null;
                Record("drain generation={0} frame={1} nativeFrame={2} revision={3}", generation, frame, nativeFrame, d.Revision);
                if (generation == 1 && !mirrorRefused) {
                    generation++;
                    revision = 0;
                    Arm();
                } else {
                    OpenVrFixtureClose();
                    opened = false;
                    foreach (var target in retired) {
                        target.Release();
                        Destroy(target);
                    }
                    retired.Clear();
                    Destroy(eye.gameObject);
                    if (secondEye != null) Destroy(secondEye.gameObject);
                    step = Step.Closed;
                    Record(mirrorRefused ? "closed refused=yes" : "closed restored=yes");
                    Application.Quit(mirrorRefused ? 1 : 0);
                }
            }
        } catch (Exception error) { Fail(error); }
    }

    void Fail(Exception error)
    {
        Debug.LogError(Prefix + "failed " + error);
        if (armed || writer != null) {
            step = Step.Held;
            Debug.LogError(Prefix + "custody=held");
            return;
        }
        if (opened) OpenVrFixtureClose();
        step = Step.Closed;
        Application.Quit(1);
    }
}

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
    [DllImport(Bridge)] static extern int OpenVrFixtureOpen();
    [DllImport(Bridge)] static extern int OpenVrFixtureEye(int eye, out Optics optics);
    [DllImport(Bridge)] static extern void OpenVrFixtureClose();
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

    enum Step { Idle, Pose, Submit, Mirror, Drain, Held, Closed }
    public Camera desktop;
    readonly RenderTexture[] targets = new RenderTexture[2];
    readonly List<RenderTexture> retired = new List<RenderTexture>(4);
    readonly Optics[] optics = new Optics[2];
    readonly float[] sample = new float[12];
    readonly double[] pose = new double[12];
    readonly float[] initialPose = new float[12];
    readonly TrackingOrigin origin = new TrackingOrigin();
    Step step;
    Camera eye;
    Vector3 anchor;
    Quaternion rotation;
    RenderTexture desktopTarget;
    bool desktopEnabled, opened, armed;
    int desktopId, scene;
    ulong generation = 1, frame, revision, ticket;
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
                GraphicsSettings.currentRenderPipeline == null && IntPtr.Size == 8, "unsupported engine route");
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
            callback = GetRenderEventFunc();
            Require(callback != IntPtr.Zero && OpenVrFixtureOpen() == 1, "private OpenVR scene admission refused");
            opened = true;
            for (int i = 0; i < 2; ++i) {
                Require(OpenVrFixtureEye(i, out optics[i]) == 1, "missing eye calibration");
                CheckOptics(optics[i], i);
            }
            deadline = Time.realtimeSinceStartup + 25;
            Record("host unity=2019.4.31f1 backend=IL2CPP pipeline=Built-in api=D3D11 runtime=OpenVR nonce={0}", argv[12]);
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

    void Arm()
    {
        for (int i = 0; i < 2; ++i) {
            targets[i] = new RenderTexture(256, 256, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            targets[i].antiAliasing = 1;
            Require(targets[i].Create(), "eye allocation failed");
        }
        var left = targets[0].GetNativeTexturePtr();
        var right = targets[1].GetNativeTexturePtr();
        Require(left != IntPtr.Zero && right != IntPtr.Zero && left != right, "invalid eye identities");
        armed = true;
        SetEyeTextures(left, right);
        BeginPair();
    }

    void BeginPair()
    {
        frame++;
        SetFrameState(generation, frame);
        GL.IssuePluginEvent(callback, 0);
        step = Step.Pose;
    }

    void Render()
    {
        Require(ReadFixturePose(generation, frame, sample, 12) == 1, "invalid original render pose");
        if (frame == 1) Array.Copy(sample, initialPose, sample.Length);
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
            eye.CopyFrom(desktop);
            eye.enabled = false;
            try {
                eye.targetTexture = targets[i];
                eye.rect = new Rect(0, 0, 1, 1);
                eye.clearFlags = CameraClearFlags.SolidColor;
                float code = (.1f + .14f * ((int)frame - 1));
                eye.backgroundColor = i == 0 ? new Color(.9f, code, .04f) : new Color(.04f, code, .9f);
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
                eye.Render();
            } finally {
                eye.targetTexture = null;
                eye.ResetProjectionMatrix();
            }
        }
        AssertDesktop();
        GL.IssuePluginEvent(callback, 1);
        step = Step.Submit;
    }

    void Capture()
    {
        string name = frame.ToString(CultureInfo.InvariantCulture);
        ticket = BeginDeferredMirrorCapture(Path.Combine(capture, name + "-L.bmp"),
            Path.Combine(capture, name + "-R.bmp"), generation, frame);
        Require(ticket > 0, "mirror capture refused");
        GL.IssuePluginEvent(callback, 2);
        var owned = ticket;
        writer = new Thread(() => { writeResult = WriteDeferredMirrorCapture(owned); });
        writer.IsBackground = true;
        writer.Start();
        step = Step.Mirror;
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
            if (step == Step.Pose && d.PoseGeneration == generation && d.PoseFrame == frame) {
                Require(d.Wait == 0 && d.Status == 0 && d.Revision > 0 && (revision == 0 || revision == d.Revision),
                    "pose acknowledgement changed");
                revision = d.Revision;
                Render();
            } else if (step == Step.Submit && d.SubmitGeneration == generation && d.SubmitFrame == frame) {
                Require(d.Status == 0 && d.Left == 0 && d.Right == 0 && d.Pairs == frame && d.Revision == revision,
                    "two-eye submit acknowledgement failed");
                Record("pair generation={0} frame={1} revision={2} left=0 right=0", generation, frame, revision);
                if (frame % 3 == 0) Capture(); else BeginPair();
            } else if (step == Step.Mirror && writer.Join(0)) {
                writer = null;
                Require(writeResult == 0 && d.Status == 0 && d.SubmitGeneration == generation &&
                    d.SubmitFrame == frame && d.Pairs == frame && d.Revision == revision, "mirror association changed");
                Record("mirror generation={0} frame={1} revision={2} ticket={3}", generation, frame, revision, ticket);
                GL.IssuePluginEvent(callback, 3);
                step = Step.Drain;
            } else if (step == Step.Drain && d.Drained == generation) {
                Require(d.Status == -16 && d.Revision > revision, "native drain failed");
                armed = false;
                for (int i = 0; i < 2; ++i) {
                    retired.Add(targets[i]);
                    targets[i] = null;
                }
                Record("drain generation={0} frame={1} revision={2}", generation, frame, d.Revision);
                if (generation == 1) {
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
                    step = Step.Closed;
                    Record("closed restored=yes");
                    Application.Quit(0);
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

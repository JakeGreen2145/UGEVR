using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.IL2CPP;
using UnityEngine;
using UnityEngine.Rendering;
using Moon.Rendering;

namespace Ugevr.Ori
{
    [BepInPlugin("ugevr.ori.stereo", "UGEVR Ori Stereo", "1.0.1")]
    [BepInProcess(OriIdentity.Executable)]
    public sealed class OriStereo : BasePlugin
    {
        internal static StereoRun Run;

        public override void Load()
        {
            try
            {
                Log.LogInfo("UGEVR_ORI load version=1.0.1 argv=win32");
                var args = OriIdentity.ProcessArguments();
                var stereo = OriIdentity.Nonce(args);
                if (stereo == null)
                {
                    Log.LogInfo("UGEVR_ORI inactive reason=missing_opt_in");
                    return;
                }
                Log.LogInfo("UGEVR_ORI opt_in mode=stereo");
                using (var process = Process.GetCurrentProcess())
                {
                    var path = process.MainModule.FileName;
                    if (!Path.GetFullPath(path).StartsWith(@"X:\", StringComparison.OrdinalIgnoreCase) ||
                        !Environment.Is64BitProcess)
                        throw new InvalidOperationException("requires an X: Windows x64 player");
                    OriIdentity.RequireImage(path);
                    var bepInEx = Path.Combine(Path.GetDirectoryName(path), "BepInEx");
                    var core = Path.Combine(bepInEx, "unhollowed", "UnityEngine.CoreModule.dll");
                    if (OriIdentity.HashFile(core, 2527744) != "e4d36d7c59d1fa9428b438e66d0ccd9c88d1f0aea37df8f2b79c4e37aa224540")
                        throw new InvalidOperationException("Ori generated CoreModule changed");
                    var moon = Path.Combine(bepInEx, "unhollowed", "__mainWisp.dll");
                    var harmony = Path.Combine(bepInEx, "core", "0Harmony.dll");
                    if (OriIdentity.HashFile(moon, 35822080) != "e60e5bcb669819aa374bd2e608186c037e2bc2faa0b1dfdd57766cd6f04f7407" ||
                        OriIdentity.HashFile(harmony, 264192) != "613a9b01356cea6895b8a28f2bdfc17ebe1338a0877f0ba5c354766263d4f217")
                        throw new InvalidOperationException("Ori generated Moon or Harmony changed");
                }
                Run = new StereoRun(stereo, Log.LogInfo);
                if (!AddComponent<OriStereoTick>())
                    throw new InvalidOperationException("could not attach the IL2CPP observer");
                Log.LogInfo("UGEVR_ORI observer=attached");
            }
            catch (Exception error)
            {
                Run = null;
                Log.LogError("UGEVR_ORI REFUSED " + error);
            }
        }

        public override bool Unload() => Run == null;
    }

    public sealed class OriStereoTick : MonoBehaviour
    {
        public OriStereoTick(IntPtr pointer) : base(pointer) { }
        public void Awake() => OriStereo.Run?.ObserverAwake();
        public void LateUpdate() => OriStereo.Run?.Tick();
        public void OnApplicationQuit() => OriStereo.Run?.QuitObserved();
        public void OnDisable() => OriStereo.Run?.QuitObserved();
    }

    internal sealed class StereoRun
    {
        const int Size = 512, FrameLimit = 30;
        const ulong Generation = 1;
        enum Step { Discover, Pose, Submit, Drain, Done, Held }

        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly TrackingOrigin origin = new TrackingOrigin();
        readonly float[] head = new float[12];
        readonly double[] headMatrix = new double[12];
        readonly Optics[] optics = new Optics[2];
        readonly Camera[] eyes = new Camera[2];
        readonly RenderTexture[] pair = new RenderTexture[2];
        readonly IntPtr[] pointers = new IntPtr[2];
        readonly List<RenderTexture> storage = new List<RenderTexture>();
        readonly HashSet<IntPtr> identities = new HashSet<IntPtr>();
        readonly string nonce;
        readonly Action<object> log;
        Camera desktop;
        int desktopScene;
        MoonEyeScope moonEyes;
        bool opened, armed, failed;
        Step step;
        ulong frame;
        double deadline, firstSubmit, lastSubmit, nextCameraNotice;
        bool firstTick;
        IntPtr render;

        internal StereoRun(string nonce, Action<object> log)
        {
            this.nonce = nonce;
            this.log = log;
            deadline = Now + 60;
        }

        double Now => clock.Elapsed.TotalSeconds;
        void Report(string message) => log("UGEVR_ORI nonce=" + nonce + " " + message);
        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        internal void Tick()
        {
            if (step == Step.Done || step == Step.Held) return;
            try
            {
                if (!firstTick)
                {
                    firstTick = true;
                    Report("observer=late_update");
                }
                Require(Now < deadline, "deadline for " + step);
                switch (step)
                {
                    case Step.Discover: Discover(); break;
                    case Step.Pose: RenderPair(); break;
                    case Step.Submit: CheckSubmit(); break;
                    case Step.Drain: Finish(); break;
                }
            }
            catch (Exception error)
            {
                failed = true;
                Report("REFUSED " + error.Message);
                if (opened && armed)
                {
                    if (step == Step.Drain) step = Step.Held;
                    else Drain();
                }
                else Complete();
            }
        }

        internal void ObserverAwake() => Report("observer=awake");

        void Discover()
        {
            Require(Application.unityVersion == "2018.4.24f1" &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, "unexpected Unity version or graphics API");
            var asset = GraphicsSettings.renderPipelineAsset;
            var moon = asset ? asset.TryCast<MoonRenderPipelineAsset>() : null;
            string pipeline = moon ? "MoonSRP" : asset ? "SRP" : "Built-in";
            var main = Camera.main;
            var cameras = Camera.allCameras;
            var source = SelectDesktop(main, cameras);
            if (source || Now >= nextCameraNotice)
            {
                nextCameraNotice = Now + 5;
                Report("camera_inventory count=" + cameras.Count + " pipeline=" + pipeline + " api=D3D11");
                foreach (var camera in cameras)
                    if (camera)
                        Report(FormattableString.Invariant(
                            $"camera_candidate id={camera.GetInstanceID()} name={LogValue(camera.name)} tag={LogValue(camera.tag)} depth={camera.depth:R} eligible={DesktopCandidate(camera)}"));
                if (!source)
                    Report("waiting=unique_desktop_camera scene=" + UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle);
            }
            if (!source) return;
            desktop = source;
            desktopScene = source.gameObject.scene.handle;
            Report("camera=" + desktop.GetInstanceID() + " scene=" + desktopScene + " pipeline=" + pipeline +
                " api=D3D11 selection=" + (main == desktop ? "tagged" : "inventory"));
            Require(moon && !source.stereoEnabled, "expected Moon SRP without game-owned XR");
            RequireScope();
            Require(source.nearClipPlane > 0 && source.farClipPlane > source.nearClipPlane, "invalid camera clipping");
            for (int i = 0; i < 2; i++)
            {
                var owner = new GameObject("UGEVR Ori Eye " + i);
                UnityEngine.Object.DontDestroyOnLoad(owner);
                eyes[i] = owner.AddComponent<Camera>();
                eyes[i].enabled = false;
            }
            moonEyes = new MoonEyeScope(moon);
            Native.Load();
            render = Native.GetRenderEventFunc();
            Require(render != IntPtr.Zero, "missing native render callback");
            opened = Native.OpenVrFixtureOpen() == 1;
            Native.OpenVrFixtureReadAdmission(out var admission);
            Report(FormattableString.Invariant(
                $"admission stage={admission.Stage} pid={admission.Pid} init={admission.Init} property={admission.Property} application={admission.Application}"));
            Require(opened && admission.Stage == AdmissionStage.Open, "private simulator Scene admission");
            for (int i = 0; i < 2; i++)
                Require(Native.OpenVrFixtureEye(i, out optics[i]) == 1, "missing runtime eye optics");
            Report("runtime=OpenVR simulated=verified output=private_base_camera hud=unverified");
            BeginPair();
        }

        static string LogValue(string value) => value == null ? "-" :
            value.Replace("\r", "\\r").Replace("\n", "\\n");

        static bool DesktopCandidate(Camera camera)
        {
            return camera && camera.isActiveAndEnabled && camera.cameraType == CameraType.Game &&
                !camera.targetTexture && !camera.stereoEnabled && camera.targetDisplay == 0 &&
                camera.pixelWidth > 0 && camera.pixelHeight > 0 &&
                !float.IsNaN(camera.depth) && !float.IsInfinity(camera.depth);
        }

        static Camera SelectDesktop(Camera main, IEnumerable<Camera> cameras)
        {
            if (DesktopCandidate(main)) return main;
            Camera best = null;
            long area = 0;
            bool tied = false;
            foreach (var camera in cameras)
            {
                if (!DesktopCandidate(camera)) continue;
                long pixels = (long)camera.pixelWidth * camera.pixelHeight;
                if (!best || pixels > area || (pixels == area && camera.depth > best.depth))
                {
                    best = camera;
                    area = pixels;
                    tied = false;
                }
                else if (pixels == area && camera.depth == best.depth && camera != best) tied = true;
            }
            return tied ? null : best;
        }

        static void RequireScope()
        {
            foreach (var key in new[] { "VR_PATHREG_OVERRIDE", "VR_CONFIG_PATH", "VR_LOG_PATH" })
            {
                var value = Environment.GetEnvironmentVariable(key);
                Require(!string.IsNullOrEmpty(value) && Path.GetFullPath(value).StartsWith(@"X:\",
                    StringComparison.OrdinalIgnoreCase) &&
                    (key == "VR_PATHREG_OVERRIDE" ? File.Exists(value) : Directory.Exists(value)),
                    "missing private SteamVR scope: " + key);
            }
            Require(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_RUNTIME_JSON")),
                "concurrent OpenXR binding");
        }

        void BeginPair()
        {
            frame++;
            for (int i = 0; i < 2; i++)
            {
                var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                storage.Add(target);
                target.antiAliasing = 1;
                Require(target.Create(), "private eye allocation");
                pair[i] = target;
                pointers[i] = target.GetNativeTexturePtr();
                Require(pointers[i] != IntPtr.Zero && identities.Add(pointers[i]), "reused eye texture");
            }
            armed = true;
            Native.SetEyeTextures(pointers[0], pointers[1]);
            Native.SetFrameState(Generation, frame);
            Issue(Step.Pose, 0);
        }

        void RenderPair()
        {
            if (Native.WaitForPoseCompletion(Generation, frame, 0) != 1) return;
            Require(Native.ReadFixturePose(Generation, frame, head, 12) == 1, "render-owner HMD pose");
            var source = desktop;
            Require(DesktopCandidate(source) && source.gameObject.scene.handle == desktopScene, "original desktop camera unavailable");
            Array.Copy(head, headMatrix, head.Length);
            var headPose = TrackingMath.FromOpenVr(headMatrix);
            if (!origin.Initialized) origin.Recenter("true", headPose);
            var p = source.transform.position;
            var q = source.transform.rotation;
            var game = new RigidPose(new Position(p.x, p.y, p.z), new Orientation(q.x, q.y, q.z, q.w));
            for (int i = 0; i < 2; i++)
            {
                var eye = eyes[i];
                var opticsForEye = optics[i];
                eye.CopyFrom(source);
                eye.enabled = false;
                eye.stereoTargetEye = StereoTargetEyeMask.None;
                eye.allowMSAA = false;
                eye.allowHDR = false;
                eye.rect = new Rect(0, 0, 1, 1);
                eye.ResetWorldToCameraMatrix();
                eye.ResetCullingMatrix();
                var view = TrackingMath.ComposeEye(game, headPose, opticsForEye.AsPose(), origin, 1, true);
                var eyePosition = view.Position;
                var eyeRotation = view.Rotation;
                eye.transform.SetPositionAndRotation(new Vector3((float)eyePosition.X, (float)eyePosition.Y, (float)eyePosition.Z),
                    new Quaternion((float)eyeRotation.X, (float)eyeRotation.Y, (float)eyeRotation.Z, (float)eyeRotation.W));
                var f = EyeProjection.FromOpenVrRaw(opticsForEye.Left, opticsForEye.Right, opticsForEye.Top,
                    opticsForEye.Bottom, source.nearClipPlane, source.farClipPlane);
                if (source.orthographic)
                {
                    Require(source.orthographicSize > 0, "invalid orthographic size");
                    float scale = (float)(2 * source.orthographicSize / (f.Top - f.Bottom));
                    eye.projectionMatrix = Matrix4x4.Ortho((float)f.Left * scale, (float)f.Right * scale,
                        (float)f.Bottom * scale, (float)f.Top * scale, (float)f.Near, (float)f.Far);
                }
                else
                {
                    eye.projectionMatrix = Matrix4x4.Frustum((float)f.Left, (float)f.Right, (float)f.Bottom,
                        (float)f.Top, (float)f.Near, (float)f.Far);
                }
                try
                {
                    eye.targetTexture = pair[i];
                    moonEyes.Render(eye, pair[i]);
                }
                finally
                {
                    eye.targetTexture = null;
                    eye.ResetProjectionMatrix();
                }
                Require(pair[i].GetNativeTexturePtr() == pointers[i], "eye storage changed");
                Report(FormattableString.Invariant(
                    $"eye frame={frame} eye={i} camera={eye.GetInstanceID()} callbacks=moon-view-pre,moon-view-post pixelWrite=sample detached=yes"));
            }
            Require(DesktopCandidate(source) && source.gameObject.scene.handle == desktopScene &&
                source.transform.position.Equals(p) && source.transform.rotation.Equals(q), "desktop ownership changed");
            Issue(Step.Submit, 1);
        }

        void CheckSubmit()
        {
            uint size = checked((uint)Marshal.SizeOf(typeof(FrameStatus)));
            Require(Native.GetNativeFrameDiagnostics(out var status, size) == 1 && status.Size == size &&
                status.Version == 1, "native frame diagnostic ABI");
            if (status.SubmitGeneration != Generation || status.SubmitFrame != frame) return;
            Require(status.Generation == Generation && status.Frame == frame && status.Status == 0 &&
                status.LeftError == 0 && status.RightError == 0 && status.Pairs == frame &&
                status.Rejected == 0, "original compositor rejected the stereo pair");
            lastSubmit = Now;
            if (frame == 1) firstSubmit = lastSubmit;
            Report(FormattableString.Invariant(
                $"submit frame={frame} textureRevision={status.TextureRevision} left=0 right=0 headX={head[3]:R} elapsed={Now:F6}"));
            if (frame == FrameLimit) Drain();
            else BeginPair();
        }

        void Issue(Step next, int id)
        {
            step = next;
            deadline = Now + 10;
            GL.IssuePluginEvent(render, id);
        }

        void Drain()
        {
            // Never recycle submitted textures. Unity retains them until process exit.
            try { Issue(Step.Drain, 3); }
            catch (Exception error) { Report("HELD drain dispatch " + error.Message); step = Step.Held; }
        }

        void Finish()
        {
            if (Native.GetCompletedDrainGeneration() != Generation) return;
            Complete();
        }

        void Complete()
        {
            try
            {
                if (opened)
                {
                    Native.OpenVrFixtureClose();
                    opened = false;
                }
                moonEyes?.Dispose();
            }
            catch (Exception error)
            {
                step = Step.Held;
                Report("HELD cleanup " + error.Message);
                return;
            }
            step = Step.Done;
            if (failed)
            {
                Report("REFUSED cleanup completed after failure");
                Application.Quit(2);
                return;
            }
            Report(FormattableString.Invariant(
                $"DRAINED pairs={frame} fps={(frame - 1) / (lastSubmit - firstSubmit):F2} retainedTextures={storage.Count} mirror=unverified"));
            Application.Quit(0);
        }

        internal void QuitObserved()
        {
            if (opened) Report("HELD application shutdown before bridge drain");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Optics
    {
        internal float A, B, C, X, D, E, F, Y, G, H, I, Z, Left, Right, Top, Bottom;
        internal RigidPose AsPose() => TrackingMath.FromOpenVr(A, B, C, X, D, E, F, Y, G, H, I, Z);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FrameStatus
    {
        internal uint Size, Version;
        internal ulong Generation, Frame, TextureRevision, PoseGeneration, PoseFrame, SubmitGeneration, SubmitFrame,
            DrainGeneration, Pairs, Rejected;
        internal int Status, PoseError, LeftError, RightError;
    }

    internal enum AdmissionStage
    {
        None, Open, Duplicate, Init, SerialQuery, SerialMismatch, Compositor, Applications, AppKeyQuery, AppKeyMismatch
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Admission
    {
        internal AdmissionStage Stage;
        internal int Init, Property, Application;
        internal uint Pid;
    }

    internal static class Native
    {
        const string Bridge = "UnityVRRenderBridge.dll";
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string module);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern uint GetModuleFileNameW(IntPtr module, StringBuilder name, uint capacity);

        internal static void Load()
        {
            var folder = Path.GetDirectoryName(typeof(Native).Assembly.Location);
            var bridge = Path.Combine(folder, Bridge);
            var api = Path.Combine(folder, "openvr_api.dll");
            using (File.Open(api, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (File.Open(bridge, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (OriIdentity.HashFile(api, NativePins.ApiBytes) != NativePins.ApiSha256 ||
                    OriIdentity.HashFile(bridge, NativePins.BridgeBytes) != NativePins.BridgeSha256)
                    throw new InvalidOperationException("private native module bytes changed");
                if (GetModuleHandleW(Bridge) != IntPtr.Zero || GetModuleHandleW("openvr_api.dll") != IntPtr.Zero ||
                    !Matches(LoadLibraryExW(bridge, IntPtr.Zero, 0x900), bridge) ||
                    !Matches(GetModuleHandleW("openvr_api.dll"), api))
                    throw new InvalidOperationException("private OpenVR native modules unavailable or already loaded");
            }
        }

        static bool Matches(IntPtr module, string path)
        {
            if (module == IntPtr.Zero) return false;
            var name = new StringBuilder(1024);
            var length = GetModuleFileNameW(module, name, (uint)name.Capacity);
            return length > 0 && length < name.Capacity && string.Equals(
                Path.GetFullPath(name.ToString()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        }

        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern int OpenVrFixtureOpen();
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern void OpenVrFixtureReadAdmission(out Admission result);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern void OpenVrFixtureClose();
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern int OpenVrFixtureEye(int eye, out Optics result);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr GetRenderEventFunc();
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern void SetEyeTextures(IntPtr left, IntPtr right);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern void SetFrameState(ulong generation, ulong frame);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern int WaitForPoseCompletion(ulong generation, ulong frame, int ms);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern int ReadFixturePose(ulong generation, ulong frame, [Out] float[] pose, uint length);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern int GetNativeFrameDiagnostics(out FrameStatus status, uint size);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] internal static extern ulong GetCompletedDrainGeneration();
    }
}

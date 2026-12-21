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
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Management;
using CameraCallback = Il2CppSystem.Action<UnityEngine.Rendering.ScriptableRenderContext, UnityEngine.Camera>;

namespace Ugevr.PowerWash
{
    [BepInPlugin("ugevr.powerwash.stereo", "UGEVR PowerWash Stereo", "1.0.3")]
    [BepInProcess(PowerWashIdentity.Executable)]
    public sealed class PowerWashStereo : BasePlugin
    {
        internal static StereoRun Run;

        public override void Load()
        {
            try
            {
                Log.LogInfo("UGEVR_POWERWASH load version=1.0.3 argv=win32");
                var args = PowerWashIdentity.ReadProcessArguments();
                var stereo = PowerWashIdentity.ReadNonce(args, "-ugevr-powerwash-stereo");
                var pipeline = PowerWashIdentity.ReadNonce(args, "-ugevr-powerwash-pipeline-probe");
                if (stereo == null && pipeline == null)
                {
                    Log.LogInfo("UGEVR_POWERWASH inactive reason=missing_opt_in");
                    return;
                }
                if (stereo != null && pipeline != null) throw new InvalidOperationException("multiple opt-in modes");
                Log.LogInfo("UGEVR_POWERWASH opt_in mode=" + (stereo != null ? "stereo" : "pipeline"));
                using (var process = Process.GetCurrentProcess())
                {
                    var path = process.MainModule.FileName;
                    if (!Path.GetFullPath(path).StartsWith(@"X:\", StringComparison.OrdinalIgnoreCase) ||
                        !Environment.Is64BitProcess)
                        throw new InvalidOperationException("requires an X: Windows x64 player");
                    PowerWashIdentity.RequireStagedImage(path);
                }
                Run = new StereoRun(stereo ?? pipeline, stereo != null, Log.LogInfo);
                if (!AddComponent<PowerWashStereoTick>())
                    throw new InvalidOperationException("could not attach the IL2CPP observer");
                Log.LogInfo("UGEVR_POWERWASH observer=attached");
            }
            catch (Exception error)
            {
                Run = null;
                Log.LogError("UGEVR_POWERWASH REFUSED " + error);
            }
        }

        public override bool Unload() => Run == null;
    }

    public sealed class PowerWashStereoTick : MonoBehaviour
    {
        public PowerWashStereoTick(IntPtr pointer) : base(pointer) { }
        public void Awake() => PowerWashStereo.Run?.ObserverAwake();
        public void LateUpdate() => PowerWashStereo.Run?.Tick();
        public void OnApplicationQuit() => PowerWashStereo.Run?.QuitObserved();
        public void OnDisable() => PowerWashStereo.Run?.QuitObserved();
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
        readonly bool stereo;
        readonly Action<object> log;
        RenderPipelineAsset asset;
        Camera desktop;
        int desktopScene;
        Camera watched;
        RenderTexture watchedTarget;
        CameraCallback begin, end;
        int observed, renderFrame;
        bool mismatch, opened, armed, failed;
        Step step;
        ulong frame;
        double deadline, firstSubmit, lastSubmit, nextCameraNotice;
        bool firstTick;
        IntPtr render;

        internal StereoRun(string nonce, bool stereo, Action<object> log)
        {
            this.nonce = nonce;
            this.stereo = stereo;
            this.log = log;
            deadline = Now + 60;
        }

        double Now => clock.Elapsed.TotalSeconds;
        void Report(string message) => log("UGEVR_POWERWASH nonce=" + nonce + " " + message);
        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        static bool SamePipeline(RenderPipelineAsset current, RenderPipelineAsset original) =>
            current && original && current.Pointer == original.Pointer;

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
                if (opened && !armed)
                {
                    Native.OpenVrFixtureClose();
                    opened = false;
                    step = Step.Done;
                }
                else if (opened && step != Step.Drain) Drain();
                else step = opened ? Step.Held : Step.Done;
            }
        }

        internal void ObserverAwake() => Report("observer=awake");

        void Discover()
        {
            Require(Application.unityVersion == "2020.3.48f1" &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, "unexpected Unity version or graphics API");
            asset = GraphicsSettings.currentRenderPipeline;
            bool universal = asset && asset.TryCast<UniversalRenderPipelineAsset>() != null;
            string pipeline = universal ? "URP" : asset ? "OtherSRP" : "Built-in";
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
            if (!stereo) { step = Step.Done; return; }
            Require(universal, "expected active UniversalRenderPipelineAsset for stereo");
            RequireNoGameXr();
            var sourceData = source.GetComponent<UniversalAdditionalCameraData>();
            Require(!sourceData || sourceData.renderType == CameraRenderType.Base, "primary camera is an overlay");
            RequireScope();
            Require(GraphicsSettings.currentRenderPipeline && source.nearClipPlane > 0 &&
                source.farClipPlane > source.nearClipPlane, "invalid camera or render pipeline");
            for (int i = 0; i < 2; i++)
            {
                var owner = new GameObject("UGEVR PowerWash Eye " + i);
                UnityEngine.Object.DontDestroyOnLoad(owner);
                eyes[i] = owner.AddComponent<Camera>();
                eyes[i].enabled = false;
                var data = owner.AddComponent<UniversalAdditionalCameraData>();
                data.renderType = CameraRenderType.Base;
                data.renderPostProcessing = false;
                data.allowXRRendering = false;
            }
            begin = (System.Action<ScriptableRenderContext, Camera>)((context, camera) => Observe(camera, 0));
            end = (System.Action<ScriptableRenderContext, Camera>)((context, camera) => Observe(camera, 1));
            Require(begin != null && end != null, "generated SRP delegate conversion");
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
            if (!camera || !camera.isActiveAndEnabled || camera.cameraType != CameraType.Game ||
                camera.targetTexture || camera.targetDisplay != 0 || camera.pixelWidth <= 0 || camera.pixelHeight <= 0 ||
                float.IsNaN(camera.depth) || float.IsInfinity(camera.depth)) return false;
            var data = camera.GetComponent<UniversalAdditionalCameraData>();
            return !data || data.renderType == CameraRenderType.Base;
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

        static void RequireNoGameXr()
        {
            var settings = XRGeneralSettings.Instance;
            Require(!settings || !settings.Manager || !settings.Manager.activeLoader, "game XR loader is active");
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
            RequireNoGameXr();
            Require(SamePipeline(GraphicsSettings.currentRenderPipeline, asset), "active pipeline changed");
            var source = desktop;
            Require(DesktopCandidate(source) && source.gameObject.scene.handle == desktopScene, "original desktop camera unavailable");
            var sourceData = source.GetComponent<UniversalAdditionalCameraData>();
            Require(!sourceData || sourceData.renderType == CameraRenderType.Base, "desktop camera changed to an overlay");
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
                eye.clearFlags = CameraClearFlags.Skybox;
                eye.ResetWorldToCameraMatrix();
                eye.ResetCullingMatrix();
                var view = TrackingMath.ComposeEye(game, headPose, opticsForEye.AsPose(), origin, 1, true);
                var eyePosition = view.Position;
                var eyeRotation = view.Rotation;
                eye.transform.SetPositionAndRotation(new Vector3((float)eyePosition.X, (float)eyePosition.Y, (float)eyePosition.Z),
                    new Quaternion((float)eyeRotation.X, (float)eyeRotation.Y, (float)eyeRotation.Z, (float)eyeRotation.W));
                var f = EyeProjection.FromOpenVrRaw(opticsForEye.Left, opticsForEye.Right, opticsForEye.Top,
                    opticsForEye.Bottom, source.nearClipPlane, source.farClipPlane);
                eye.projectionMatrix = Matrix4x4.Frustum((float)f.Left, (float)f.Right, (float)f.Bottom,
                    (float)f.Top, (float)f.Near, (float)f.Far);
                try
                {
                    eye.targetTexture = pair[i];
                    RenderEye(eye, pair[i]);
                }
                finally
                {
                    eye.targetTexture = null;
                    eye.ResetProjectionMatrix();
                }
                Require(pair[i].GetNativeTexturePtr() == pointers[i], "eye storage changed");
            }
            Require(DesktopCandidate(source) && source.gameObject.scene.handle == desktopScene &&
                source.transform.position.Equals(p) && source.transform.rotation.Equals(q), "desktop ownership changed");
            Issue(Step.Submit, 1);
        }

        void RenderEye(Camera eye, RenderTexture target)
        {
            watched = eye;
            watchedTarget = target;
            observed = 0;
            mismatch = false;
            renderFrame = Time.frameCount;
            try
            {
                RenderPipelineManager.beginCameraRendering += begin;
                try
                {
                    RenderPipelineManager.endCameraRendering += end;
                    try { eye.Render(); }
                    finally { RenderPipelineManager.endCameraRendering -= end; }
                }
                finally { RenderPipelineManager.beginCameraRendering -= begin; }
                Require(!mismatch && observed == 2, "original URP eye callback pair absent or changed");
            }
            finally
            {
                watched = null;
                watchedTarget = null;
            }
        }

        void Observe(Camera camera, int expected)
        {
            try
            {
                if (!camera || !watched || camera.Pointer != watched.Pointer || observed != expected ||
                    camera.enabled || camera.targetTexture != watchedTarget || Time.frameCount != renderFrame ||
                    !SamePipeline(GraphicsSettings.currentRenderPipeline, asset)) mismatch = true;
                else observed++;
            }
            catch { mismatch = true; }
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
            Native.OpenVrFixtureClose();
            opened = false;
            step = Step.Done;
            if (failed) { Report("REFUSED bridge drained after failure"); return; }
            Report(FormattableString.Invariant(
                $"DRAINED pairs={frame} fps={(frame - 1) / (lastSubmit - firstSubmit):F2} retainedTextures={storage.Count} mirror=unverified"));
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
                PowerWashIdentity.RequirePinnedFile(api, NativePins.ApiBytes, NativePins.ApiSha256);
                PowerWashIdentity.RequirePinnedFile(bridge, NativePins.BridgeBytes, NativePins.BridgeSha256);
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

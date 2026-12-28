using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Xr = Ugevr.OpenXRD3D11Handoff;
using Scheduler = Ugevr.OpenXRD3D11Scheduler;

namespace Ugevr
{
    internal enum RenderPipelineKind { BuiltIn, Universal, HighDefinition }
    internal interface ISrpRenderScaleSink
    {
        bool IsAvailable { get; }
        bool TryReadScale(out float scale);
        bool TryWriteScale(float scale);
    }
    internal struct SrpStereoDynamicResolutionConfig
    {
#pragma warning disable 0649
        internal float MinScale, MaxScale;
        internal bool Enabled;
#pragma warning restore 0649
        internal static bool IsFinite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
    }
    internal sealed class HiddenAreaMeshPass : IDisposable
    {
        internal Action<string> ReportAvailability { get; set; }
        internal HiddenAreaMeshPass(bool xr, bool enabled, Action<string> log = null, RenderPipelineKind pipeline = RenderPipelineKind.BuiltIn) {}
        internal struct Scope : IDisposable { public void Dispose() {} }
        internal Scope Begin(Camera camera, RenderTexture target, int index) { return new Scope(); }
        public void Dispose() {}
    }
}

namespace UnityEngine.SceneManagement
{
    public class Scene
    {
        public bool IsValid() { return true; }
        public bool isLoaded = true;
    }
    static class SceneManager
    {
        public static Action<Scene, Scene> activeSceneChanged;
        public static Action<Scene> sceneUnloaded;
    }
}

namespace UnityEngine.Rendering
{
    public static class GraphicsSettings
    {
        public static object currentRenderPipeline { get; set; }
        public static object renderPipelineAsset { get; set; }
    }
    public enum TextureDimension { Tex2D }
    public enum GraphicsDeviceType { Direct3D11, Direct3D12 }
    public class CommandBuffer : IDisposable
    {
#if UGEVR_SRP_WARP_CONTRACT
        public string name;
        internal int ticket;
        internal RenderTexture motion, target;
        public void IssuePluginEventAndData(IntPtr callback, int value, IntPtr data) { ticket = value; }
        public void SetRenderTarget(RenderTexture vectors, RenderTexture depth) { motion = vectors; target = depth; }
        public void Blit(BuiltinRenderTextureType type, RenderTexture dest) {}
        public void SetRenderTarget(BuiltinRenderTextureType type) {}
        public void Clear() { ticket = 0; motion = target = null; }
#elif UGEVR_OPENXR_DEPTH
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.StdCall)]
        delegate void Event(int ticket, IntPtr token);
        internal readonly System.Collections.Generic.List<Action> work = new System.Collections.Generic.List<Action>();
        public void IssuePluginEventAndData(IntPtr callback, int ticket, IntPtr data)
        {
            var render = (Event)System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer(callback, typeof(Event));
            work.Add(() => render(ticket, data));
        }
        public void Clear() { work.Clear(); }
#else
        internal string events = "";
        public void IssuePluginEventAndData(IntPtr callback, int ticket, IntPtr data) { events += ticket; }
        public void Clear() { events = ""; }
#endif
        public void Dispose() {}
    }
}

#if UGEVR_V5_MONO
namespace UnityEngine.Experimental.Rendering { public enum GraphicsFormat { R8G8B8A8_UNorm, B8G8R8A8_UNorm, R8G8B8A8_SRGB } }
#endif

namespace UnityEngine
{
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }
    static class GL
    {
        public static void Flush() {}
        public static bool sRGBWrite;
        public static bool invertCulling;
        public static void PushMatrix() {}
        public static void PopMatrix() {}
#if UGEVR_OPENXR_DEPTH
        internal static void Clear(bool depth, bool color, Color value, float z)
        {
#if UGEVR_SRP_WARP_CONTRACT
            Graphics.cleared = RenderTexture.active;
#else
            throw new InvalidOperationException("Built-in eyes must never execute the SRP depth clear.");
#endif
        }
#endif
    }
    enum ColorSpace { Gamma, Linear, Uninitialized }
    public struct Color { public float r,g,b,a; public static Color clear { get { return default(Color); } } }
    enum ShadowQuality { Disable }
    static class Time { internal static int frameCount = 1; internal static float timeScale = 1; }
    static class QualitySettings
    {
        internal static ColorSpace activeColorSpace = ColorSpace.Linear;
        internal static int vSyncCount = 2;
        internal static float shadowDistance = 0;
        internal static int shadowCascades = 0;
        internal static ShadowQuality shadows = ShadowQuality.Disable;
    }
    static class SystemInfo
    {
        public static int maxTextureSize = 8192;
        public static GraphicsDeviceType graphicsDeviceType { get { return GraphicsDeviceType.Direct3D11; } }
#if UGEVR_OPENXR_DEPTH
        public static bool usesReversedZBuffer = true;
        public static bool supportsMotionVectors = true;
#endif
    }
    static class Graphics
    {
        public static void Blit(RenderTexture src, RenderTexture dst) { ++Blits; }
        internal static int Blits;
        internal static Action<RenderTexture, RenderTexture> OnBlit = delegate {};
        public static void Blit(RenderTexture source, RenderTexture destination, Vector2 scale, Vector2 offset)
        {
            if (!source || !destination || !source.IsCreated() || !destination.IsCreated() ||
                GL.sRGBWrite != destination.sRGB || scale.x != 1 || scale.y != 1 || offset.x != 0 || offset.y != 0)
                throw new Exception("invalid resolve");
            RenderTexture.active = destination;
            OnBlit(source, destination);
            ++Blits;
        }
        public static bool interrupt = false;
        public static string trace = "";
        public static void ExecuteCommandBuffer(CommandBuffer buffer)
        {
#if UGEVR_SRP_WARP_CONTRACT
            if (buffer.name == "UGEVR OpenXR motion vectors")
            {
                if (buffer.ticket == 0 || buffer.target != cleared || !buffer.motion ||
                    buffer.ticket != (cleared.pointer.ToInt32() == 1 ? Time.frameCount : -Time.frameCount))
                    throw new Exception("Wrong motion/depth event");
                ++captures;
            }
#elif UGEVR_OPENXR_DEPTH
            foreach (var command in buffer.work) command();
#else
            trace += buffer.events;
#endif
            if (interrupt) throw new ApplicationException("execute interrupted");
        }
#if UGEVR_SRP_WARP_CONTRACT
        internal static int captures;
        internal static RenderTexture cleared;
#endif
    }
    public class Object
    {
        bool destroyed;
        public static implicit operator bool(Object o) { return o != null && !o.destroyed; }
        public static void Destroy(Object o) { o.destroyed = true; }
        public int GetInstanceID() { return GetHashCode(); }
    }
    public enum HideFlags { HideAndDontSave }
    public enum CameraClearFlags { SolidColor, Skybox, Depth, Nothing }
    public enum StereoTargetEyeMask { Both, None }
    public enum RenderTextureReadWrite { Linear }
    public enum RenderTextureFormat { ARGB32, BGRA32, RGHalf, RGFloat }
#if UGEVR_SRP_WARP_CONTRACT
    public enum DepthTextureMode { Depth = 1, MotionVectors = 4 }
    public enum CameraEvent { BeforeImageEffects, BeforeGBuffer, BeforeForwardOpaque }
    public enum BuiltinRenderTextureType { MotionVectors, CameraTarget }
    static partial class Application { public static bool isFocused = true; }
    static class Debug { public static void Log(string message) {} }
    static class Shader
    {
        static readonly Texture[] globals = new Texture[2];
        public static int PropertyToID(string name)
        {
            if (name == "_MotionVectorTexture") return 0;
            if (name == "_CameraMotionVectorsTexture") return 1;
            throw new Exception("Unexpected global");
        }
        public static Texture GetGlobalTexture(int id) { return globals[id]; }
        public static void SetGlobalTexture(int id, Texture value) { globals[id] = value; }
    }
#endif
    public class Texture : Object
    {
        public IntPtr pointer;
        public IntPtr GetNativeTexturePtr() { return pointer; }
    }
    public partial class RenderTexture : Texture
    {
#if UGEVR_V5_MONO
        public bool bindTextureMS;
        public Experimental.Rendering.GraphicsFormat graphicsFormat;
#endif
        public static readonly System.Collections.Generic.List<RenderTexture> allocated =
            new System.Collections.Generic.List<RenderTexture>();
        public static int failAt;
        public HideFlags hideFlags;
        public RenderTexture() {}
        public RenderTexture(int w, int h, int d, RenderTextureFormat f, RenderTextureReadWrite rw)
        {
            width = w; height = h; depth = d; format = f;
            created = false;
#if UGEVR_OPENXR_DEPTH && !UGEVR_SRP_WARP_CONTRACT
            pointer = DepthContract.TextureFor(allocated.Count, out depthPointer);
#else
            pointer = new IntPtr(allocated.Count == 0 ? 99 : allocated.Count);
#endif
            allocated.Add(this);
        }
        public bool Create() { return created = allocated.Count != failAt; }
        public void Release() { if (!created) throw new Exception("double release"); created = false; }
        public static RenderTexture active;
        public int width = 100, height = 80, antiAliasing = 1, depth = 24;
        public bool useMipMap, sRGB, created = true;
        public RenderTextureFormat format;
        public TextureDimension dimension;
        public bool IsCreated() { return created; }
#if UGEVR_SRP_WARP_CONTRACT
        public IntPtr GetNativeDepthBufferPtr() { return new IntPtr(pointer.ToInt32() + 10); }
#endif
    }
    public class GameObject : Object
    {
        public HideFlags hideFlags;
        public Scene scene = new Scene();
        public bool activeInHierarchy = true;
        public GameObject(string name) {}
        public T AddComponent<T>() where T : Camera, new() { return new T { gameObject = this }; }
    }
    public struct Vector3
    {
        public float x,y,z;
        public Vector3(float x,float y,float z) { this.x=x; this.y=y; this.z=z; }
    }
    public struct Quaternion
    {
        public float x,y,z,w;
        public Quaternion(float x,float y,float z,float w) { this.x=x; this.y=y; this.z=z; this.w=w; }
    }
    public struct Rect
    {
        public float x,y,width,height;
        public Rect(float x,float y,float w,float h) { this.x=x; this.y=y; width=w; height=h; }
    }
    public struct Vector4 { public float x,y,z,w; }
    public struct Matrix4x4
    {
        public float l,r,b,t,n,f;
        public float m00 { get { return l; } }
        public float m01,m02,m03,m10,m11,m12,m13,m20,m21,m22,m23,m30,m31,m32,m33;
        public float this[int i] { get { return l; } }
        public static Matrix4x4 Frustum(float l,float r,float b,float t,float n,float f)
        { return new Matrix4x4 { l=l,r=r,b=b,t=t,n=n,f=f,m22=-(f+n)/(f-n),m23=-2*f*n/(f-n) }; }
    }
    public class Transform
    {
        public Vector3 position;
        public Quaternion rotation = new Quaternion(0,0,0,1);
    }
#if UGEVR_V5_MONO || UGEVR_SRP_WARP_CONTRACT
    public enum RenderingPath { Forward, DeferredShading }
#endif
    public class Camera : Object
    {
#if UGEVR_SRP_WARP_CONTRACT
        public DepthTextureMode depthTextureMode;
        public Matrix4x4 nonJitteredProjectionMatrix;
        public RenderingPath actualRenderingPath;
        internal int addedCommandBuffers, removedCommandBuffers;
        internal CommandBuffer activeCommandBuffer;
        public void AddCommandBuffer(CameraEvent when, CommandBuffer commands)
        {
            ++addedCommandBuffers;
            activeCommandBuffer = commands;
        }
        public void RemoveCommandBuffer(CameraEvent when, CommandBuffer commands)
        {
            ++removedCommandBuffers;
            if (activeCommandBuffer == commands) activeCommandBuffer = null;
        }
#endif
#if UGEVR_V5_MONO
        public static Camera current;
        public static void SetupCurrent(Camera camera) { current = camera; }
        public bool allowMSAA;
#if !UGEVR_SRP_WARP_CONTRACT
        public RenderingPath actualRenderingPath;
#endif
#endif
        public delegate void CameraCallback(Camera c);
        public static CameraCallback onPreRender, during;
        public GameObject gameObject;
        public Transform transform = new Transform();
        public bool enabled = true, orthographic;
        public string name = "Player";
        public float depth, nearClipPlane = .2f, farClipPlane = 200;
        public int cullingMask = 15;
        public RenderTexture targetTexture;
        public Rect rect;
        public Matrix4x4 projectionMatrix, worldToCameraMatrix, cullingMatrix;
        public StereoTargetEyeMask stereoTargetEye;
        public CameraClearFlags clearFlags;
        public void CopyFrom(Camera source)
        {
            nearClipPlane = source.nearClipPlane;
            farClipPlane = source.farClipPlane;
            cullingMask = source.cullingMask;
            clearFlags = source.clearFlags;
            worldToCameraMatrix = source.worldToCameraMatrix;
            projectionMatrix = source.projectionMatrix;
#if UGEVR_SRP_WARP_CONTRACT
            depthTextureMode = source.depthTextureMode;
#endif
        }
        public void ResetWorldToCameraMatrix() { worldToCameraMatrix = new Matrix4x4(); }
        public void ResetCullingMatrix() { cullingMatrix = projectionMatrix; }
        public void Render()
        {
            RenderTexture.active = targetTexture;
#if !UGEVR_OPENXR_DEPTH
            Graphics.trace += targetTexture.pointer.ToInt32() == 1 ? "L" : "R";
#elif UGEVR_SRP_WARP_CONTRACT
            if (activeCommandBuffer != null && activeCommandBuffer.ticket != 0)
                ++Graphics.captures;
#endif
            if (during != null) during(this);
            if (onPreRender != null) onPreRender(this);
            if (afterPreRender != null) afterPreRender(this);
        }
        public static CameraCallback afterPreRender = null;
    }
}

namespace Ugevr
{
    sealed class D3D11VrsCamera
    {
        public struct Lease : IDisposable { public void Dispose() {} }
        public Lease Begin(UnityEngine.Camera camera, int eye, UnityEngine.Matrix4x4 projection, UnityEngine.Camera ignoredSibling = null, bool alreadyBegun = false) { throw new Exception(); }
    }

    sealed class UnityD3D12VrsCamera
    {
        public struct SrpEyeLease : IDisposable { public void Dispose() {} }
        public void PrepareOpenXrPair(OpenXRStereo pair) {}
        public SrpEyeLease BeginSrpEye(UnityEngine.Camera expectedCamera, UnityEngine.RenderTexture target, int index, UnityEngine.Matrix4x4 projection) { return default(SrpEyeLease); }
        public void Render(UnityEngine.Camera camera, int index) { camera.Render(); }
    }

    sealed class SrpCoordinatorRuntimeHost
    {
        public object PerformancePresets { get; set; }
        public bool ShadowBridgeReady { get { return false; } }
        public bool SingleContextStereoReady { get; set; }
        public bool Active { get { return true; } }
        public string Trace = "";
        public bool DisableOcclusion;
        public struct PairLease : IDisposable
        {
            internal SrpCoordinatorRuntimeHost Owner;
            public bool Active { get { return Owner != null; } }
            public void Dispose() { if (Active) Owner.Trace += "]"; }
        }
        public struct EyeLease : IDisposable
        {
            internal SrpCoordinatorRuntimeHost Owner;
            public bool Active { get { return Owner != null; } }
            public void CommitLeftEyeIfAuthorized() { Owner.Trace += "+"; }
            public void Dispose() { if (Active) Owner.Trace += ")"; }
        }
        public PairLease BeginPair(params object[] args)
        {
            Trace += "[";
            return new PairLease { Owner = this };
        }
        public EyeLease BeginEye(int index, params object[] args)
        {
            DisableOcclusion = (bool)args[args.Length - 1];
            Trace += "(" + index;
            return new EyeLease { Owner = this };
        }
    }

    static class ViewmodelPass { internal static bool BuiltIn = true; }

#if UGEVR_SRP_WARP_CONTRACT
    sealed partial class OpenXRD3D11Scheduler
    {
        internal static double simulatedFrameMs = 0.0;
        partial void OverrideWarpFrameTimingMs(ref double effectiveMs)
        {
            if (simulatedFrameMs > 0.0) effectiveMs = simulatedFrameMs;
        }
        internal void BeginWarpFixture(Xr.Frame id, bool runtimeAvailable = true)
        {
            WarpActive = depthActive = runtimeAvailable;
            depthBound = false;
            depthFrame = id;
            Graphics.captures = 0;
            if (warpController != null)
            {
                warpController.BeginFrame();
                warpController.SetRuntimeAvailability(runtimeAvailable, runtimeAvailable ? null : "runtime_extension_unavailable");
            }
        }
        internal uint Continuity { get { return sample.Continuity; } }
    }
#endif
#if !UGEVR_OPENXR_DEPTH || UGEVR_SRP_WARP_CONTRACT
    sealed partial class OpenXRD3D11Host
    {
#if UGEVR_SRP_WARP_CONTRACT
        const string Library = "unused";
        readonly IntPtr token = new IntPtr(1);
        internal static bool mockWarpEnabled = false;
        internal static bool mockWarpOutcomeAvailable = false;
        internal static WarpFrameOutcome mockWarpOutcome = WarpFrameOutcome.None;
        internal static ulong mockWarpGeneration = 0, mockWarpFrame = 0;
        internal static bool mockBusyPostRead = false;
        internal static WarpSample lastSubmittedWarp = default(WarpSample);
        bool Schedule(Issue issue, int ticket) { throw new NotSupportedException(); }
        partial void MockWarpEnabled(ref bool handled, ref bool enabled)
        {
            if (!mockWarpEnabled) return;
            handled = true;
            enabled = true;
        }
        partial void MockWarpFrameOutcome(ref bool handled, ref bool available,
            ref WarpFrameOutcome outcome, ref ulong generation, ref ulong frameNumber)
        {
            if (!mockWarpOutcomeAvailable) return;
            handled = true;
            available = true;
            outcome = mockWarpOutcome;
            generation = mockWarpGeneration;
            frameNumber = mockWarpFrame;
        }
        partial void MockSubmitDepth(ref bool handled, ref bool submitted, Issue issue, Xr.Frame id,
            IntPtr l, IntPtr r, WarpSample warpSample)
        {
            if (!mockWarpEnabled) return;
            handled = true;
            lastSubmittedWarp = warpSample;
            submitted = Submit(issue, id, l, r, true, 0, 0);
        }
#endif
        internal delegate void Issue(IntPtr callback, int ticket, IntPtr data);
        internal enum Phase { Running, Failed, Drained, CleanupFailed }
        internal enum Restart { None, Session, Device, Instance, Exit }
        internal enum Outcome { Inactive, Stale, WaitFailed, BeginFailed, Skipped, ViewsUnavailable,
            AcquireFailed, ImageWaitFailed, Timeout, WriteFailed, ReleaseFailed,
            EndFailed, LossPending, Submitted, Predicted }
        internal struct Status
        {
            internal Phase State;
            internal Restart RequiredRestart;
            internal Outcome LastOutcome;
            internal ulong Generation, Finished;
            internal uint LoaderError;
            internal int Tick, SessionState, Stage, Failure, DestroyColor, DestroySpace, DestroySession, DestroyInstance;
        }
        internal static Status snapshot = new Status {
            RequiredRestart = Restart.None, LastOutcome = Outcome.Inactive, Generation = 0, Finished = 0,
            LoaderError = 0, SessionState = 5,
            Stage = 0, Failure = int.MinValue, DestroyColor = 0, DestroySpace = 0, DestroySession = 0, DestroyInstance = 0
        };
        internal static Outcome submitOutcome = Outcome.Submitted;
        internal static bool deferSubmitComplete = false;
        static ulong pendingGeneration, pendingFinished;
        static Outcome pendingOutcome;
        static bool hasPendingSubmit;
        static bool suppressPendingPublishOnce;
        internal static Action creating = delegate {};
        internal static Action reading = delegate {};
        internal static int live, created;
        readonly int offset;
        internal static int destroyInstance = 0;
        int tick;
        internal static Xr.Prediction sample = default(Xr.Prediction);
        internal static int takes;
        internal static bool available = false, drained = false, failed = false, refuseRelease = false, lagTick = false;
        internal static string loaderPath;
        internal OpenXRD3D11Host(string loader, IntPtr device, int format, bool linearScene, bool gammaScene,
#if UGEVR_SRP_WARP_CONTRACT
            DepthSettings? settings,
#endif
            bool spaceWarp = false)
        {
#if UGEVR_SRP_WARP_CONTRACT
            DepthCheck = null;
            depthRequested = false;
            warpCallback = IntPtr.Zero;
#endif
            loaderPath = loader;
            if (loader != "test")
            {
                offset = RenderTexture.allocated.Count - 1;
                if (device.ToInt32() != (offset == 0 ? 99 : offset) || format != 28) throw new Exception("bootstrap");
                creating();
                ++live;
                ++created;
            }
        }
        internal bool Take(out Xr.Prediction p) { ++takes; p = sample; return available; }
        internal bool Tick(Issue issue) { ++tick; issue(IntPtr.Zero, 3, IntPtr.Zero); return true; }
        internal bool Skip(Issue issue, Xr.Frame id) { issue(IntPtr.Zero, 2, IntPtr.Zero); return true; }
        internal static int lastSubWidth, lastSubHeight;
        internal bool Submit(Issue issue, Xr.Frame id, IntPtr l, IntPtr r, bool linearRGBA8,
            int subWidth = 0, int subHeight = 0)
        {
            lastSubWidth = subWidth;
            lastSubHeight = subHeight;
            if (!linearRGBA8 || id.Number != sample.Id.Number || id.Generation != sample.Id.Generation ||
                id.DisplayTime != sample.Id.DisplayTime || l.ToInt32()!=offset+1 || r.ToInt32()!=offset+2)
                throw new Exception("wrong prediction or pointers");
            issue(IntPtr.Zero, 1, IntPtr.Zero);
            if (deferSubmitComplete)
            {
                pendingGeneration = id.Generation;
                pendingFinished = id.Number;
                pendingOutcome = submitOutcome;
                hasPendingSubmit = true;
                suppressPendingPublishOnce = true;
            }
            else
            {
                snapshot.Generation = id.Generation;
                snapshot.Finished = id.Number;
                snapshot.LastOutcome = submitOutcome;
            }
            return true;
        }
        internal void WaitTick(int expected) {}
        internal bool Read(out Status status)
        {
            reading();
            if (hasPendingSubmit)
            {
                if (suppressPendingPublishOnce)
                {
                    suppressPendingPublishOnce = false;
#if UGEVR_SRP_WARP_CONTRACT
                    if (mockBusyPostRead)
                    {
                        status = default(Status);
                        return false;
                    }
#endif
                }
                else
                {
                    snapshot.Generation = pendingGeneration;
                    snapshot.Finished = pendingFinished;
                    snapshot.LastOutcome = pendingOutcome;
                    hasPendingSubmit = false;
                }
            }
            status = snapshot;
            status.Tick = lagTick && tick > 0 ? tick - 1 : tick;
            status.DestroyInstance = destroyInstance;
            status.State = drained ? Phase.Drained : failed ? Phase.Failed : Phase.Running;
            if (drained || failed) status.Generation = 0;
            return true;
        }
        internal bool Stop(Issue issue) { issue(IntPtr.Zero, 0, IntPtr.Zero); return true; }
        internal bool Release() { if (!drained || refuseRelease) return false; --live; return true; }
    }
#endif
}

#if UGEVR_ADAPTIVE_WARP_CONTRACT
static class AdaptiveSpaceWarpContract
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    sealed class AdaptiveSrpEyes : Ugevr.IOpenXRSingleContextEyes
    {
        public bool Current { get { return true; } }
        public Ugevr.RenderPipelineKind Kind { get; set; }
        public int Draws, MotionRequests;
        internal readonly RenderTexture vectors = new RenderTexture { format = RenderTextureFormat.RGHalf };
        internal readonly Camera[] cameras = new Camera[2];
        internal bool dropMotion, swapCamera;

        public void BeginPair(RenderTexture l, RenderTexture r) { Draws = 0; }

        public Camera Draw(Camera source, Camera view, int index, Ugevr.StereoDrawFeatures features,
            Ugevr.StereoFrameExecutor frame, bool requestMotion)
        {
            ++Draws;
            if (requestMotion)
            {
                ++MotionRequests;
                if (!cameras[index]) cameras[index] = view;
                view.depthTextureMode = DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                view.nonJitteredProjectionMatrix = view.projectionMatrix;
                if (!dropMotion)
                    Shader.SetGlobalTexture(Kind == Ugevr.RenderPipelineKind.Universal ? 0 : 1, vectors);
                if (swapCamera) return cameras[1 - index];
            }
            return view;
        }

        public Ugevr.SrpSingleContextOutcome TryRenderSingleContextPair(Camera source, Camera first, Camera second,
            Ugevr.StereoDrawFeatures features, Ugevr.StereoFrameExecutor frame)
        {
            return Ugevr.SrpSingleContextOutcome.NotAttempted;
        }

        public void Dispose() {}
    }

    static Xr.Prediction MakePrediction()
    {
        return new Xr.Prediction {
            Id = new Xr.Frame { Number = 1, Generation = 1, DisplayTime = 1000000000L },
            Width = 100, Height = 80,
            Left = new Xr.Eye { X = .97f, Qy = 0, Qw = 1, AngleLeft = -.7f, AngleRight = .4f, AngleDown = -.6f, AngleUp = .5f },
            Right = new Xr.Eye { X = 1.03f, Qy = 0, Qw = 1, AngleLeft = -.3f, AngleRight = .8f, AngleDown = -.5f, AngleUp = .9f }
        };
    }

    static void RunBuiltInAuto()
    {
        double period90 = Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        var source = new GameObject("builtin").AddComponent<Camera>();
        source.transform.position = new Vector3(10, 0, 0);
        source.depthTextureMode = 0;
        var selection = new Ugevr.CameraLifetime(new Ugevr.RenderActivity());
        long token = selection.Select(source);
        var origin = new Ugevr.TrackingOrigin();
        origin.RecenterPosition(new Ugevr.Position(1, 0, 0));
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };
        var scheduler = new Scheduler("test", new Texture(), 28, false, null, Ugevr.OpenXrSpaceWarpMode.Auto, null);
        var producer = new Ugevr.OpenXRBuiltInEyes(scheduler, selection, origin, 1, true, left, right);
        var prediction = MakePrediction();

        bool stripMotion = false;
        Camera lastRenderedCamera = null;
        Camera.during = delegate(Camera c) {
            lastRenderedCamera = c;
            if (stripMotion) c.depthTextureMode = 0;
        };

        Action<double, bool> step = delegate(double frameMs, bool runtimeAvailable) {
            prediction.Id.Number = (ulong)++Time.frameCount;
            prediction.Id.DisplayTime += 11111111L;
            scheduler.BeginWarpFixture(prediction.Id, runtimeAvailable);
            Check(producer.Render(token, prediction, new Ugevr.OpenXRStereo(prediction)), "Built-in render failed");
            if (lastRenderedCamera != null)
                Check(lastRenderedCamera.addedCommandBuffers == lastRenderedCamera.removedCommandBuffers,
                    "CommandBuffer add/remove imbalanced");
            scheduler.ObserveWarpFrameTiming(frameMs, period90);
        };

        // Warmup + healthy 90 FPS: must stay Dormant with 0 motion captures and 0 CommandBuffer adds.
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames + 30; ++i)
        {
            step(6.0, true);
            Check(!scheduler.WarpEngaged && Graphics.captures == 0 &&
                lastRenderedCamera != null && lastRenderedCamera.addedCommandBuffers == 0,
                "Built-in Auto at 90 FPS must stay Dormant with 0 captures");
        }

        // Verify OpenXRD3D11Handoff.TryComputeDisplayPeriodMs directly.
        double inferredMs;
        Check(Xr.TryComputeDisplayPeriodMs(
            new Xr.Frame { Generation = 1, Number = 1, DisplayTime = 1000000000L },
            new Xr.Frame { Generation = 1, Number = 2, DisplayTime = 1008333333L },
            out inferredMs) && Math.Abs(inferredMs - 8.333333) < 1e-4,
            "OpenXRD3D11Handoff display period inference");
        Check(!Xr.TryComputeDisplayPeriodMs(
            new Xr.Frame { Generation = 1, Number = 2, DisplayTime = 1008333333L },
            new Xr.Frame { Generation = 2, Number = 3, DisplayTime = 1016666666L },
            out inferredMs),
            "Generation mismatch rejected by TryComputeDisplayPeriodMs");

        // 0 B allocations across 1,000 Dormant Built-in frames.
        long startDormant = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            step(6.0, true);
            if (Graphics.captures != 0) throw new Exception("Dormant capture");
        }
        long dormantBytes = GC.GetAllocatedBytesForCurrentThread() - startDormant;
        Check(dormantBytes == 0, "Built-in Auto Dormant 1000 frames allocated " + dormantBytes + " B");

        // Sustained over-budget pressure -> engages on 20th frame!
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(10.6, true);
        Check(scheduler.WarpEngaged, "Built-in Auto engaged under sustained pressure");

        // Next two frames seed (1) then sustain (2) motion captures.
        step(10.6, true);
        Check(Graphics.captures == 2 && scheduler.Continuity == 1, "Built-in engaged first frame seeds");
        step(10.6, true);
        Check(Graphics.captures == 2 && scheduler.Continuity == 2, "Built-in engaged second frame continuous");

        // 0 B allocations across 1,000 Active Built-in frames.
        long startActive = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            step(10.6, true);
            if (Graphics.captures != 2 || scheduler.Continuity != 2) throw new Exception("Active capture");
        }
        long activeBytes = GC.GetAllocatedBytesForCurrentThread() - startActive;
        Check(activeBytes == 0, "Built-in Auto Active 1000 frames allocated " + activeBytes + " B");

        // Brief dip (< 120 frames) stays engaged; 120 recovered frames disengages back to Dormant.
        for (int i = 0; i < 50; ++i) step(5.0, true);
        Check(scheduler.WarpEngaged, "Brief dip keeps Built-in SpaceWarp engaged");
        step(9.5, true); // break recovery streak
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultDisengageConsecutiveFrames; ++i)
            step(5.0, true);
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0, "Sustained headroom disengages Built-in SpaceWarp and clears continuity");

        // P2 #14 regression: 200 dormant frames -> pressure returns -> re-engagement MUST stay Active
        // (frame 1 establishes fresh baseline with Continuity == 1, frame 2+ sustains Continuity == 2, 0 B steady-state alloc).
        long startDormant200 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; ++i)
        {
            step(5.0, true);
            if (Graphics.captures != 0 || scheduler.WarpEngaged) throw new Exception("Dormant capture during 200-frame recovery");
        }
        long dormant200Bytes = GC.GetAllocatedBytesForCurrentThread() - startDormant200;
        Check(dormant200Bytes == 0, "P2 #14 200 dormant frames allocated " + dormant200Bytes + " B");

        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, "Built-in Auto failed to re-engage after 200 dormant frames");
        step(11.0, true);
        Check(scheduler.WarpEngaged && Graphics.captures == 2 && scheduler.Continuity == 1,
            "P2 #14 regression: first re-engaged frame failed to seed cleanly");
        step(11.0, true);
        Check(scheduler.WarpEngaged && Graphics.captures == 2 && scheduler.Continuity == 2,
            "P2 #14 regression: second re-engaged frame failed to sustain continuous motion");
        long startReengageSteady = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; ++i)
        {
            step(11.0, true);
            if (!scheduler.WarpEngaged || Graphics.captures != 2 || scheduler.Continuity != 2)
                throw new Exception("P2 #14 regression: re-engaged steady-state frame lost continuity");
        }
        long reengageBytes = GC.GetAllocatedBytesForCurrentThread() - startReengageSteady;
        Check(reengageBytes == 0, "P2 #14 re-engaged steady-state allocated " + reengageBytes + " B");

        // P1 #9 regression: native motion rejection during a successful color submission immediately
        // disengages Auto, increments fallbackFrames once, clears continuity, and resets hysteresis.
        long fallbacksBeforeNativeReject = scheduler.ReadSpaceWarpDiagnostics().FallbackFrames;
        ulong rejectedFrame = prediction.Id.Number;
        scheduler.ObserveNativeWarpOutcome(Ugevr.OpenXRD3D11Host.WarpFrameOutcome.Rejected, prediction.Id.Generation, rejectedFrame);
        scheduler.ObserveNativeWarpOutcome(Ugevr.OpenXRD3D11Host.WarpFrameOutcome.Rejected, prediction.Id.Generation, rejectedFrame);
        var afterNativeReject = scheduler.ReadSpaceWarpDiagnostics();
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0 &&
            afterNativeReject.State == Ugevr.OpenXrSpaceWarpState.Dormant &&
            afterNativeReject.Reason == "native_motion_rejected" &&
            afterNativeReject.FallbackFrames == fallbacksBeforeNativeReject + 1,
            "P1 #9 regression: native motion rejection must immediately disengage Auto and count one fallback");
        // Verify hysteresis reset: 19 pressure frames stay Dormant, 20th re-engages and seeds cleanly.
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames - 1; ++i)
        {
            step(11.0, true);
            Check(!scheduler.WarpEngaged && Graphics.captures == 0, "P1 #9 hysteresis reset keeps Auto Dormant");
        }
        step(11.0, true);
        Check(scheduler.WarpEngaged, "P1 #9 re-engages on 20th pressure frame");
        step(11.0, true);
        Check(scheduler.WarpEngaged && Graphics.captures == 2 && scheduler.Continuity == 1,
            "P1 #9 re-engagement after native rejection seeds cleanly without frame_gap");

        // Verify immediate fail-closed on stripped motion vectors, pause, teleport, and resize.
        stripMotion = true;
        step(11.0, true);
        stripMotion = false;
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0, "Invalid Built-in motion immediately disengages");

        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, "Re-engaged before teleport");
        step(11.0, true); // seed
        source.transform.position = new Vector3(100, 0, 0); // > 5m teleport!
        step(11.0, true);
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0 && Graphics.captures == 0,
            "Camera teleport immediately disengages Auto SpaceWarp");

        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, "Re-engaged before pause");
        Time.timeScale = 0;
        step(11.0, true);
        Time.timeScale = 1;
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0, "VR pause immediately disengages Auto SpaceWarp");

        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, "Re-engaged before resize");
        scheduler.NotifyWarpFault("target_resize");
        Check(!scheduler.WarpEngaged, "Resize immediately disengages Auto SpaceWarp");

        var diag = scheduler.ReadSpaceWarpDiagnostics();
        Check(diag.Mode == Ugevr.OpenXrSpaceWarpMode.Auto && diag.Engagements == 6 &&
            diag.Disengagements == 6 && diag.FallbackFrames == 5,
            "Built-in telemetry mismatch: " + diag.FormatSummary());

        Ugevr.OpenXRD3D11Host.drained = true;
        Check(producer.TryDrain(), "Built-in drain");
        selection.Dispose();
        Console.WriteLine("Built-in adaptive SpaceWarp passed (" + diag.FormatSummary() +
            ", dormant=" + dormantBytes + " B, active=" + activeBytes + " B)");
    }

    static void RunSrpAutoAndModes(Ugevr.RenderPipelineKind kind)
    {
        double period90 = Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        var source = new GameObject("srp").AddComponent<Camera>();
        source.transform.position = new Vector3(5, 0, 0);
        var selection = new Ugevr.CameraLifetime(new Ugevr.RenderActivity());
        long token = selection.Select(source);
        var origin = new Ugevr.TrackingOrigin();
        origin.RecenterPosition(new Ugevr.Position(1, 0, 0));
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };
        var pipeline = new AdaptiveSrpEyes { Kind = kind };
        var scheduler = new Scheduler("test", new Texture(), 28, false, null, Ugevr.OpenXrSpaceWarpMode.Auto, null);
        var producer = new Ugevr.OpenXRBuiltInEyes(scheduler, selection, origin, 1, true, left, right);
        producer.Pipeline = pipeline;
        var prediction = MakePrediction();
        var stale = new RenderTexture { format = RenderTextureFormat.RGFloat };
        Shader.SetGlobalTexture(0, stale);
        Shader.SetGlobalTexture(1, stale);

        Action<double, bool> step = delegate(double frameMs, bool runtimeAvailable) {
            prediction.Id.Number = (ulong)++Time.frameCount;
            scheduler.BeginWarpFixture(prediction.Id, runtimeAvailable);
            Check(producer.Render(token, prediction, new Ugevr.OpenXRStereo(prediction)) && pipeline.Draws == 2,
                "SRP render failed");
            Check(Shader.GetGlobalTexture(0) == stale && Shader.GetGlobalTexture(1) == stale, "SRP globals restored");
            scheduler.ObserveWarpFrameTiming(frameMs, period90);
        };

        // Dormant at 90 FPS -> 0 motion requests and 0 captures.
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames + 20; ++i)
        {
            step(6.0, true);
            Check(!scheduler.WarpEngaged && pipeline.MotionRequests == 0 && Graphics.captures == 0,
                kind + " Dormant must not request motion vectors");
        }

        // Engage under sustained pressure.
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, kind + " engaged under pressure");
        step(11.0, true);
        Check(Graphics.captures == 2 && scheduler.Continuity == 1, kind + " engaged seed");
        step(11.0, true);
        Check(Graphics.captures == 2 && scheduler.Continuity == 2, kind + " engaged continuous");

        // 0 B allocations across 1,000 Active SRP frames.
        long startActive = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            step(11.0, true);
            if (Graphics.captures != 2 || scheduler.Continuity != 2) throw new Exception("SRP active capture");
        }
        long activeBytes = GC.GetAllocatedBytesForCurrentThread() - startActive;
        Check(activeBytes == 0, kind + " Auto Active 1000 frames allocated " + activeBytes + " B");

        // P2 #14 regression on SRP: headroom recovery -> 200 dormant frames -> re-engage stays cleanly Active.
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultDisengageConsecutiveFrames; ++i)
            step(5.0, true);
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0, kind + " headroom recovery disengages");
        for (int i = 0; i < 200; ++i)
        {
            step(5.0, true);
            Check(!scheduler.WarpEngaged && Graphics.captures == 0, kind + " dormant during 200 recovery frames");
        }
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, kind + " re-engaged after 200 dormant frames");
        step(11.0, true);
        Check(scheduler.WarpEngaged && Graphics.captures == 2 && scheduler.Continuity == 1,
            kind + " P2 #14: first re-engaged frame seeds cleanly");
        step(11.0, true);
        Check(scheduler.WarpEngaged && Graphics.captures == 2 && scheduler.Continuity == 2,
            kind + " P2 #14: second re-engaged frame sustains continuous motion");

        // P1 #9 regression on SRP: native motion rejection disengages Auto and resets history.
        long srpFallbacksBefore = scheduler.ReadSpaceWarpDiagnostics().FallbackFrames;
        scheduler.ObserveNativeWarpOutcome(Ugevr.OpenXRD3D11Host.WarpFrameOutcome.Rejected,
            prediction.Id.Generation, prediction.Id.Number);
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0 &&
            scheduler.ReadSpaceWarpDiagnostics().FallbackFrames == srpFallbacksBefore + 1,
            kind + " P1 #9: native motion rejection immediately disengages Auto");
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, kind + " re-engaged after native rejection");

        // Invalid SRP motion texture immediately disengages.
        pipeline.dropMotion = true;
        step(11.0, true);
        pipeline.dropMotion = false;
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0, kind + " invalid motion disengages");

        // Re-engage -> swapped SRP camera (camera cut) immediately disengages!
        for (int i = 0; i < Ugevr.OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            step(11.0, true);
        Check(scheduler.WarpEngaged, kind + " re-engaged before camera cut");
        pipeline.swapCamera = true;
        step(11.0, true);
        pipeline.swapCamera = false;
        Check(!scheduler.WarpEngaged && scheduler.Continuity == 0, kind + " SRP camera cut immediately disengages");

        // Unavailable runtime stays permanently dormant with 0 captures.
        var noExt = new Scheduler("test", new Texture(), 28, false, null, Ugevr.OpenXrSpaceWarpMode.Auto, null);
        var noExtProducer = new Ugevr.OpenXRBuiltInEyes(noExt, selection, origin, 1, true, left, right);
        noExtProducer.Pipeline = pipeline;
        int requestsBefore = pipeline.MotionRequests;
        for (int i = 0; i < 60; ++i)
        {
            prediction.Id.Number = (ulong)++Time.frameCount;
            noExt.BeginWarpFixture(prediction.Id, false);
            Check(noExtProducer.Render(token, prediction, new Ugevr.OpenXRStereo(prediction)), "Unavailable render");
            noExt.ObserveWarpFrameTiming(20.0, period90);
        }
        Check(!noExt.WarpEngaged && pipeline.MotionRequests == requestsBefore &&
            noExt.ReadSpaceWarpDiagnostics().State == Ugevr.OpenXrSpaceWarpState.Unavailable,
            kind + " missing extension stays Unavailable with 0 motion requests");

        // Off mode stays permanently off with 0 captures.
        var offSched = new Scheduler("test", new Texture(), 28, false, null, Ugevr.OpenXrSpaceWarpMode.Off, null);
        var offProducer = new Ugevr.OpenXRBuiltInEyes(offSched, selection, origin, 1, true, left, right);
        offProducer.Pipeline = pipeline;
        for (int i = 0; i < 60; ++i)
        {
            prediction.Id.Number = (ulong)++Time.frameCount;
            offSched.BeginWarpFixture(prediction.Id, true);
            Check(offProducer.Render(token, prediction, new Ugevr.OpenXRStereo(prediction)), "Off render");
            offSched.ObserveWarpFrameTiming(20.0, period90);
        }
        Check(!offSched.WarpEngaged && pipeline.MotionRequests == requestsBefore,
            kind + " Off mode never requests motion");

        Ugevr.OpenXRD3D11Host.drained = true;
        Check(producer.TryDrain() && noExtProducer.TryDrain() && offProducer.TryDrain(), kind + " drain");
        selection.Dispose();
        Console.WriteLine(kind + " adaptive SpaceWarp passed (active 1000 frames allocated " + activeBytes + " B)");
    }

    static void Main()
    {
        RunBuiltInAuto();
        RunSrpAutoAndModes(Ugevr.RenderPipelineKind.Universal);
        RunSrpAutoAndModes(Ugevr.RenderPipelineKind.HighDefinition);
        Console.WriteLine("Adaptive OpenXR SpaceWarp managed eye/scheduler contract passed");
    }
}
#endif

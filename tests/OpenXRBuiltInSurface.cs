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
        internal float MinScale, MaxScale;
        internal bool Enabled;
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
            if (buffer.ticket == 0 || buffer.target != cleared || !buffer.motion ||
                buffer.ticket != (cleared.pointer.ToInt32() == 1 ? Time.frameCount : -Time.frameCount))
                throw new Exception("Wrong motion/depth event");
            ++captures;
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
    public enum CameraEvent { BeforeImageEffects }
    public enum BuiltinRenderTextureType { MotionVectors, CameraTarget }
    static class Application { public static bool isFocused = true; }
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
#if UGEVR_V5_MONO
    public enum RenderingPath { Forward, DeferredShading }
#endif
    public class Camera : Object
    {
#if UGEVR_SRP_WARP_CONTRACT
        public DepthTextureMode depthTextureMode;
        public Matrix4x4 nonJitteredProjectionMatrix;
        public void AddCommandBuffer(CameraEvent when, CommandBuffer commands) {}
        public void RemoveCommandBuffer(CameraEvent when, CommandBuffer commands) {}
#endif
#if UGEVR_V5_MONO
        public static Camera current;
        public static void SetupCurrent(Camera camera) { current = camera; }
        public bool allowMSAA;
        public RenderingPath actualRenderingPath;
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
        }
        public void ResetWorldToCameraMatrix() { worldToCameraMatrix = new Matrix4x4(); }
        public void ResetCullingMatrix() { cullingMatrix = projectionMatrix; }
        public void Render()
        {
            RenderTexture.active = targetTexture;
#if !UGEVR_OPENXR_DEPTH
            Graphics.trace += targetTexture.pointer.ToInt32() == 1 ? "L" : "R";
#endif
            during(this);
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
        internal void BeginWarpFixture(Xr.Frame id)
        {
            WarpActive = depthActive = true;
            depthBound = false;
            depthFrame = id;
            Graphics.captures = 0;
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
        bool Schedule(Issue issue, int ticket) { throw new NotSupportedException(); }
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
        internal static int destroyInstance;
        int tick;
        internal static Xr.Prediction sample;
        internal static int takes;
        internal static bool available, drained, failed, refuseRelease, lagTick = false;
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

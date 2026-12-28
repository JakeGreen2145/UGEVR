using System;
using System.Collections.Generic;
using Ugevr;

namespace Valve.VR
{
    enum ETrackingResult { Running_OK, Running_OutOfRange }
    enum ETrackedControllerRole { RightHand }
    readonly record struct Axis(float x, float y);
    readonly record struct HandState(ulong ulButtonPressed, Axis rAxis0, Axis rAxis1);
    readonly record struct HandPose(ETrackingResult eTrackingResult, HmdMatrix34_t mDeviceToAbsoluteTracking);
    enum ETrackingUniverseOrigin { TrackingUniverseStanding, TrackingUniverseSeated }
    enum EVREye { Eye_Left, Eye_Right }
    struct HmdMatrix34_t
    {
        public float m0,m1,m2,m3,m4,m5,m6,m7,m8,m9,m10,m11;
    }
    sealed class CVRSystem
    {
        public uint GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole role) => 1;
        public bool available = true;
        public bool IsInputAvailable() => available;
        public ETrackingUniverseOrigin GetTrackingSpace() => ETrackingUniverseOrigin.TrackingUniverseStanding;
        public void GetProjectionRaw(EVREye side, ref float l, ref float r, ref float t, ref float b)
        {
            l = side == EVREye.Eye_Left ? -1.2f : -.8f;
            r = 2 + l;
            t = -.9f;
            b = 1.1f;
        }
        public HmdMatrix34_t GetEyeToHeadTransform(EVREye side)
        {
            float sign = side == EVREye.Eye_Left ? -1 : 1;
            float s = sign * MathF.Sin(.1f), c = MathF.Cos(.1f);
            return new HmdMatrix34_t {
                m0=c, m1=0, m2=-s, m3=sign*.032f, m4=0, m5=1, m6=0, m7=0,
                m8=s, m9=0, m10=c, m11=-.01f
            };
        }
    }
}

namespace Ugevr
{
    static class OpenVrController
    {
        public static bool IsController(Valve.VR.CVRSystem system, uint index, Valve.VR.ETrackedControllerRole role) => true;
        public static bool RoleContext(Valve.VR.CVRSystem system, Valve.VR.ETrackedControllerRole role, uint index) => true;
        public static string ReadJoint(Valve.VR.CVRSystem system, uint index, out Valve.VR.HandState state, out Valve.VR.HandPose pose)
        {
            state = default;
            pose = new(Valve.VR.ETrackingResult.Running_OK, new Valve.VR.HmdMatrix34_t { m0 = 1, m5 = 1, m10 = 1 });
            return null;
        }
    }
    static class ViewmodelPass
    {
        public static bool BuiltIn = true;
        public static bool Compatible(UnityEngine.Camera scene, UnityEngine.Camera child) => false;
    }
    sealed class CameraFieldOfViewScope { public void Apply(EyeFrustum bounds) => throw new Exception(); }
    static class OverlayPanelGeometry
    {
        public static double ClipSlope(Position normal, EyeFrustum bounds) => throw new Exception();
    }
}

namespace UnityEngine
{
    enum RenderTextureFormat { Depth }
    struct Color { public static Color black => default; }
    sealed class Shader : Object
    {
        public bool isSupported => true;
        public static bool stripped;
        public static Shader Find(string name) => !stripped && name == "Unlit/Texture" ? new Shader() : null;
    }
    sealed class Material : Object
    {
        public static Material last;
        public static Object boundTexture;
        public Object mainTexture;
        public Texture2D Panel => (Texture2D)mainTexture;
        public Material(Shader shader) { last = this; }
        public bool SetPass(int pass)
        {
            if (pass != 0 || !mainTexture || destroyed) return false;
            boundTexture = mainTexture;
            return true;
        }
    }
    sealed class RenderTexture : Object
    {
        public readonly int width = 1400, height = 1200;
        public bool sRGB => true;
        public RenderTexture colorBuffer => this;
        public RenderTexture depthBuffer => this;
        public static RenderTexture active, scratch;
        public static RenderTexture GetTemporary(int w, int h, int depth, RenderTextureFormat format)
        {
            if (scratch || w != 1400 || h != 1200 || depth != 24) throw new Exception("depth allocation");
            return scratch = new RenderTexture();
        }
        public static void ReleaseTemporary(RenderTexture target)
        {
            if (target != scratch || active == target) throw new Exception("invalid release");
            Destroy(target);
        }
        public bool IsCreated() => true;
        public bool Create() => throw new Exception();
    }
    static class Graphics
    {
        public static void SetRenderTarget(RenderTexture color, RenderTexture depth)
        {
            if (depth != RenderTexture.scratch || depth == color) throw new Exception("scene depth");
            RenderTexture.active = color;
        }
    }
    readonly record struct Matrix4x4(float left, float right, float bottom, float top, float near, float far)
    {
        public static Matrix4x4 identity => default;
        public static Matrix4x4 Frustum(float l,float r,float b,float t,float n,float f) => new(l,r,b,t,n,f);
        public float this[int row,int col] { set => throw new Exception(); }
    }
    static class GL
    {
        public const int QUADS = 7;
        public static bool sRGBWrite, invertCulling = true, drawing;
        public static int stack, failAt = -1;
        public static Matrix4x4 modelview, projection;
        public static readonly List<(RenderTexture target,Matrix4x4 bounds,float x,float y,float z,float u,float v,Object source)> vertices = new();
        static float u,v;
        public static void PushMatrix() => stack++;
        public static void PopMatrix() => stack--;
        public static void Clear(bool depth, bool color, Color value)
        {
            if (!depth || color == (bool)RenderTexture.scratch) throw new Exception("wrong color clear");
        }
        public static void LoadProjectionMatrix(Matrix4x4 matrix) => projection = matrix;
        public static void Begin(int mode)
        {
            if (mode != QUADS || drawing || stack != 1 || !sRGBWrite || invertCulling) throw new Exception("draw state");
            drawing = true;
        }
        public static void TexCoord2(float x,float y) { u=x; v=y; }
        public static void Vertex3(float x,float y,float z)
        {
            if (vertices.Count == failAt) throw new InvalidOperationException("second eye");
            vertices.Add((RenderTexture.active,projection,x,y,z,u,v,Material.boundTexture));
        }
        public static void End() => drawing = false;
    }
}

namespace UnityEngine.SceneManagement
{
    readonly record struct Scene
    {
        public bool IsValid() => true;
        public bool isLoaded => true;
    }
    static class SceneManager
    {
        public static event Action<Scene,Scene> activeSceneChanged { add {} remove {} }
        public static event Action<Scene> sceneUnloaded { add {} remove {} }
    }
}

namespace UnityEngine
{
    readonly record struct Rect(float x, float y, float width, float height);
    sealed class GameObject
    {
        public bool activeInHierarchy => true;
        public SceneManagement.Scene scene => default;
    }
    enum CameraClearFlags { Skybox, SolidColor }
    sealed class Camera : Object
    {
        public static Camera[] allCameras = Array.Empty<Camera>();
        public static int allCamerasCount => allCameras.Length;
        public static int GetAllCameras(Camera[] array)
        {
            allCameras.CopyTo(array,0);
            return allCamerasCount;
        }
        public bool enabled => true;
        public bool orthographic;
        public RenderTexture targetTexture;
        public GameObject gameObject { get; } = new();
        public int GetInstanceID() => GetHashCode();
        public int targetDisplay => 0;
        public Rect rect { get; set; } = new(0,0,1,1);
        public int cullingMask => -1;
        public CameraClearFlags clearFlags => CameraClearFlags.Skybox;
        public float depth => 1;
    }
}

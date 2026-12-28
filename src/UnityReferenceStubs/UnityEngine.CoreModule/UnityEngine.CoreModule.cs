// SPDX-License-Identifier: MIT
// Compile-time Unity API declarations used by UnityVRInjector.
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace AOT
{
    public class MonoPInvokeCallbackAttribute : Attribute
    {
        public MonoPInvokeCallbackAttribute(Type type) { }
    }

}

namespace UnityEngine
{
    public enum AnisotropicFiltering
    {
        Disable = 0,
    }

    public class Application
    {
        public delegate void LogCallback(string condition, string stackTrace, LogType type);
        public static event LogCallback logMessageReceived { add => throw null; remove => throw null; }
        public static event UnityAction onBeforeRender { add => throw null; remove => throw null; }
        public static string dataPath { get => throw null; }
        public static bool isEditor { get => throw null; }
        public static bool isFocused { get => throw null; }
        public static RuntimePlatform platform { get => throw null; }
        public static string productName { get => throw null; }
        public static bool runInBackground { get => throw null; set => throw null; }
        public static int targetFrameRate { get => throw null; set => throw null; }
        public static string unityVersion { get => throw null; }
    }

    public class Behaviour : Component
    {
        public bool enabled { get => throw null; set => throw null; }
        public bool isActiveAndEnabled { get => throw null; }
    }

    public struct Bounds
    {
        public Vector3 ClosestPoint(Vector3 point) => throw null;
        public bool IntersectRay(Ray ray, out float distance) => throw null;
        public float SqrDistance(Vector3 point) => throw null;
        public Vector3 center { get => throw null; set => throw null; }
        public Vector3 max { get => throw null; set => throw null; }
        public Vector3 min { get => throw null; set => throw null; }
        public Vector3 size { get => throw null; set => throw null; }
    }

    public sealed class Camera : Behaviour
    {
        public delegate void CameraCallback(Camera cam);
        public static CameraCallback onPreRender;
        public float aspect { get => throw null; set => throw null; }
        public void AddCommandBuffer(CameraEvent evt, CommandBuffer buffer) => throw null;
        public void CopyFrom(Camera other) => throw null;
        public static int GetAllCameras(Camera[] cameras) => throw null;
        public void RemoveCommandBuffer(CameraEvent evt, CommandBuffer buffer) => throw null;
        public void Render() => throw null;
        public void ResetCullingMatrix() => throw null;
        public void ResetStereoProjectionMatrices() => throw null;
        public void ResetStereoViewMatrices() => throw null;
        public void ResetProjectionMatrix() => throw null;
        public void ResetWorldToCameraMatrix() => throw null;
        public Ray ScreenPointToRay(Vector3 pos) => throw null;
        public static void SetupCurrent(Camera cur) => throw null;
        public Vector3 WorldToScreenPoint(Vector3 position) => throw null;
        public Vector3 WorldToViewportPoint(Vector3 position) => throw null;
        public RenderingPath actualRenderingPath { get => throw null; }
        public static Camera[] allCameras { get => throw null; }
        public static int allCamerasCount { get => throw null; }
        public bool allowHDR { get => throw null; set => throw null; }
        public bool allowMSAA { get => throw null; set => throw null; }
        public Color backgroundColor { get => throw null; set => throw null; }
        public CameraType cameraType { get => throw null; set => throw null; }
        public CameraClearFlags clearFlags { get => throw null; set => throw null; }
        public int cullingMask { get => throw null; set => throw null; }
        public Matrix4x4 cullingMatrix { get => throw null; set => throw null; }
        public static Camera current { get => throw null; }
        public float depth { get => throw null; set => throw null; }
        public DepthTextureMode depthTextureMode { get => throw null; set => throw null; }
        public float farClipPlane { get => throw null; set => throw null; }
        public bool layerCullSpherical { get => throw null; set => throw null; }
        public float fieldOfView { get => throw null; set => throw null; }
        public static Camera main { get => throw null; }
        public float nearClipPlane { get => throw null; set => throw null; }
        public Matrix4x4 nonJitteredProjectionMatrix { get => throw null; set => throw null; }
        public bool orthographic { get => throw null; set => throw null; }
        public int pixelHeight { get => throw null; }
        public Rect pixelRect { get => throw null; set => throw null; }
        public int pixelWidth { get => throw null; }
        public Matrix4x4 projectionMatrix { get => throw null; set => throw null; }
        public Rect rect { get => throw null; set => throw null; }
        public RenderingPath renderingPath { get => throw null; set => throw null; }
        public StereoTargetEyeMask stereoTargetEye { get => throw null; set => throw null; }
        public int targetDisplay { get => throw null; set => throw null; }
        public RenderTexture targetTexture { get => throw null; set => throw null; }
        public bool useJitteredProjectionMatrixForTransparentRendering { get => throw null; set => throw null; }
        public bool useOcclusionCulling { get => throw null; set => throw null; }
        public Matrix4x4 worldToCameraMatrix { get => throw null; set => throw null; }
    }

    public enum CameraClearFlags
    {
        Color = 2,
        Depth = 3,
        Nothing = 4,
        Skybox = 1,
        SolidColor = 2,
    }

    public enum CameraType
    {
        Game = 1,
    }

    public struct Color
    {
        public float a;
        public float b;
        public float g;
        public float r;
        public Color(float r, float g, float b) { }
        public Color(float r, float g, float b, float a) { }
        public static Color black { get => throw null; }
        public static Color clear { get => throw null; }
        public static Color magenta { get => throw null; }
    }

    public struct Color32
    {
        public byte b;
        public byte g;
        public byte r;
        public Color32(byte r, byte g, byte b, byte a) { }
    }

    public enum ColorSpace
    {
        Gamma = 0,
        Linear = 1,
    }

    public class Component : Object
    {
        public Component GetComponent(Type type) => throw null;
        public T GetComponent<T>() => throw null;
        public T GetComponentInChildren<T>(bool includeInactive) => throw null;
        public T GetComponentInParent<T>() => throw null;
        public void GetComponents(Type type, List<Component> results) => throw null;
        public T[] GetComponents<T>() => throw null;
        public void GetComponents<T>(List<T> results) => throw null;
        public T[] GetComponentsInChildren<T>() => throw null;
        public T[] GetComponentsInChildren<T>(bool includeInactive) => throw null;
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> result) => throw null;
        public GameObject gameObject { get => throw null; }
        public Transform transform { get => throw null; }
    }

    public sealed class Coroutine : YieldInstruction { }

    public enum CubemapFace
    {
        Unknown = -1,
    }

    public class Debug
    {
        public static void Log(object message) => throw null;
    }

    public enum DepthTextureMode
    {
        Depth = 1,
        MotionVectors = 4,
        None = 0,
    }

    public sealed class DisallowMultipleComponent : Attribute
    {
        public DisallowMultipleComponent() { }
    }

    public enum FilterMode
    {
        Bilinear = 1,
    }

    public enum FullScreenMode
    {
        ExclusiveFullScreen = 0,
        FullScreenWindow = 1,
        Windowed = 3,
    }

    public sealed class GL
    {
        public const int QUADS = 7;
        public static void Begin(int mode) => throw null;
        public static void Clear(bool clearDepth, bool clearColor, Color backgroundColor) => throw null;
        public static void Clear(bool clearDepth, bool clearColor, Color backgroundColor, float depth) => throw null;
        public static void End() => throw null;
        public static void Flush() => throw null;
        public static void IssuePluginEvent(IntPtr callback, int eventID) => throw null;
        public static void LoadProjectionMatrix(Matrix4x4 mat) => throw null;
        public static void PopMatrix() => throw null;
        public static void PushMatrix() => throw null;
        public static void TexCoord2(float x, float y) => throw null;
        public static void Vertex3(float x, float y, float z) => throw null;
        public static bool invertCulling { get => throw null; set => throw null; }
        public static Matrix4x4 modelview { get => throw null; set => throw null; }
        public static bool sRGBWrite { get => throw null; set => throw null; }
    }

    public sealed class GameObject : Object
    {
        public GameObject(string name) { }
        public Component AddComponent(Type componentType) => throw null;
        public T AddComponent<T>() where T : Component => throw null;
        public T GetComponent<T>() => throw null;
        public T[] GetComponents<T>() => throw null;
        public void GetComponents<T>(List<T> results) => throw null;
        public T[] GetComponentsInChildren<T>(bool includeInactive) => throw null;
        public void SendMessage(string methodName, SendMessageOptions options) => throw null;
        public bool activeInHierarchy { get => throw null; }
        public bool activeSelf { get => throw null; }
        public string tag { get => throw null; set => throw null; }
        public int layer { get => throw null; set => throw null; }
        public Scene scene { get => throw null; }
        public Transform transform { get => throw null; }
    }

    public class Graphics
    {
        public static void Blit(Texture source, RenderTexture dest) => throw null;
        public static void Blit(Texture source, RenderTexture dest, Vector2 scale, Vector2 offset) => throw null;
        public static void CopyTexture(Texture src, Texture dst) => throw null;
        public static void CopyTexture(Texture src, int srcElement, int srcMip, Texture dst, int dstElement, int dstMip) => throw null;
        public static void CopyTexture(Texture src, int srcElement, int srcMip, int srcX, int srcY, int srcWidth, int srcHeight, Texture dst, int dstElement, int dstMip, int dstX, int dstY) => throw null;
        public static void ExecuteCommandBuffer(Rendering.CommandBuffer buffer) => throw null;
        public static void SetRenderTarget(RenderBuffer colorBuffer, RenderBuffer depthBuffer) => throw null;
    }

    public enum HideFlags
    {
        HideAndDontSave = 61,
        HideInHierarchy = 1,
        None = 0,
    }

    public enum KeyCode
    {
        DownArrow = 274,
        Escape = 27,
        F10 = 291,
        F6 = 287,
        F7 = 288,
        F8 = 289,
        F9 = 290,
        LeftArrow = 276,
        Return = 13,
        RightArrow = 275,
        UpArrow = 273,
    }

    public struct LayerMask
    {
        public static string LayerToName(int layer) => throw null;
    }

    public enum LightType
    {
        Spot = 0,
        Directional = 1,
        Point = 2,
        Area = 3,
        Rectangle = 3,
        Disc = 4,
    }

    public enum LightShadows
    {
        None = 0,
        Hard = 1,
        Soft = 2,
    }

    public sealed class Light : Behaviour
    {
        public void AddCommandBuffer(Rendering.LightEvent evt, Rendering.CommandBuffer buffer) => throw null;
        public void RemoveCommandBuffer(Rendering.LightEvent evt, Rendering.CommandBuffer buffer) => throw null;
        public Rendering.CommandBuffer[] GetCommandBuffers(Rendering.LightEvent evt) => throw null;
        public int commandBufferCount { get => throw null; }
        public int cullingMask { get => throw null; set => throw null; }
        public float intensity { get => throw null; set => throw null; }
        public float[] layerShadowCullDistances { get => throw null; set => throw null; }
        public float shadowBias { get => throw null; set => throw null; }
        public int shadowCustomResolution { get => throw null; set => throw null; }
        public float shadowNearPlane { get => throw null; set => throw null; }
        public float shadowNormalBias { get => throw null; set => throw null; }
        public Rendering.LightShadowResolution shadowResolution { get => throw null; set => throw null; }
        public LightShadows shadows { get => throw null; set => throw null; }
        public float shadowStrength { get => throw null; set => throw null; }
        public LightType type { get => throw null; set => throw null; }
    }

    public sealed class LineRenderer : Renderer
    {
        public void SetPosition(int index, Vector3 position) => throw null;
        public Color endColor { get => throw null; set => throw null; }
        public float endWidth { get => throw null; set => throw null; }
        public int positionCount { get => throw null; set => throw null; }
        public Color startColor { get => throw null; set => throw null; }
        public float startWidth { get => throw null; set => throw null; }
        public bool useWorldSpace { get => throw null; set => throw null; }
    }

    public enum LogType
    {
        Exception = 4,
    }

    public class Material : Object
    {
        public Material(Shader shader) { }
        public int FindPass(string passName) => throw null;
        public Color GetColor(int nameID) => throw null;
        public bool HasProperty(int nameID) => throw null;
        public bool SetPass(int pass) => throw null;
        public Texture mainTexture { get => throw null; set => throw null; }
        public Shader shader { get => throw null; set => throw null; }
    }

    public struct Mathf
    {
        public static float Abs(float f) => throw null;
        public static float Atan(float f) => throw null;
        public static float Max(float a, float b) => throw null;
        public static int Max(int a, int b) => throw null;
        public static float Min(float a, float b) => throw null;
    }

    public struct Matrix4x4
    {
        public float m00;
        public float m01;
        public float m02;
        public float m03;
        public float m10;
        public float m11;
        public float m12;
        public float m13;
        public float m20;
        public float m21;
        public float m22;
        public float m23;
        public float m30;
        public float m31;
        public float m32;
        public float m33;
        public static Matrix4x4 Frustum(float left, float right, float bottom, float top, float zNear, float zFar) => throw null;
        public static Matrix4x4 TRS(Vector3 pos, Quaternion q, Vector3 s) => throw null;
        public static Matrix4x4 operator *(Matrix4x4 lhs, Matrix4x4 rhs) => throw null;
        public static Matrix4x4 identity { get => throw null; }
        public Matrix4x4 inverse { get => throw null; }
        public float this[int row, int column] { get => throw null; set => throw null; }
        public float this[int index] { get => throw null; set => throw null; }
    }

    public sealed class Mesh : Object
    {
        public Mesh() { }
        public void SetIndices(int[] indices, MeshTopology topology, int submesh, bool calculateBounds) => throw null;
        public int[] triangles { get => throw null; set => throw null; }
        public Vector3[] vertices { get => throw null; set => throw null; }
    }

    public sealed class MeshFilter : Component
    {
        public Mesh sharedMesh { get => throw null; set => throw null; }
    }

    public class MeshRenderer : Renderer { }

    public enum MeshTopology
    {
        Triangles = 0,
    }

    public class MissingReferenceException : SystemException { }

    public class MonoBehaviour : Behaviour
    {
        public Coroutine StartCoroutine(IEnumerator routine) => throw null;
    }

    public class Object
    {
        public override bool Equals(object other) => throw null;
        public override int GetHashCode() => throw null;
        public static void Destroy(Object obj) => throw null;
        public static void DontDestroyOnLoad(Object target) => throw null;
        public static Object[] FindObjectsOfType(Type type) => throw null;
        public static T[] FindObjectsOfType<T>() where T : Object => throw null;
        public int GetInstanceID() => throw null;
        public static bool operator ==(Object x, Object y) => throw null;
        public static implicit operator bool(Object exists) => throw null;
        public static bool operator !=(Object x, Object y) => throw null;
        public HideFlags hideFlags { get => throw null; set => throw null; }
        public string name { get => throw null; set => throw null; }
    }

    public sealed class OcclusionArea : Component { }
    public sealed class OcclusionPortal : Component { }

    public sealed class QualitySettings : Object
    {
        public static ColorSpace activeColorSpace { get => throw null; }
        public static AnisotropicFiltering anisotropicFiltering { get => throw null; set => throw null; }
        public static int antiAliasing { get => throw null; set => throw null; }
        public static float lodBias { get => throw null; set => throw null; }
        public static int maximumLODLevel { get => throw null; set => throw null; }
        public static int particleRaycastBudget { get => throw null; set => throw null; }
        public static int pixelLightCount { get => throw null; set => throw null; }
        public static bool realtimeReflectionProbes { get => throw null; set => throw null; }
        public static float shadowCascade2Split { get => throw null; set => throw null; }
        public static Vector3 shadowCascade4Split { get => throw null; set => throw null; }
        public static int shadowCascades { get => throw null; set => throw null; }
        public static float shadowDistance { get => throw null; set => throw null; }
        public static ShadowProjection shadowProjection { get => throw null; set => throw null; }
        public static ShadowResolution shadowResolution { get => throw null; set => throw null; }
        public static ShadowQuality shadows { get => throw null; set => throw null; }
        public static bool softParticles { get => throw null; set => throw null; }
        public static int vSyncCount { get => throw null; set => throw null; }
    }

    public struct Quaternion
    {
        public override bool Equals(object other) => throw null;
        public override int GetHashCode() => throw null;
        public float w;
        public float x;
        public float y;
        public float z;
        public Quaternion(float x, float y, float z, float w) { }
        public static Quaternion identity { get => throw null; }
        public static float Dot(Quaternion a, Quaternion b) => throw null;
        public static Quaternion Inverse(Quaternion rotation) => throw null;
        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => throw null;
        public static Vector3 operator *(Quaternion rotation, Vector3 point) => throw null;
        public static bool operator ==(Quaternion lhs, Quaternion rhs) => throw null;
        public static bool operator !=(Quaternion lhs, Quaternion rhs) => throw null;
    }

    public struct Ray
    {
        public Ray(Vector3 origin, Vector3 direction) { }
        public Vector3 GetPoint(float distance) => throw null;
        public Vector3 direction { get => throw null; set => throw null; }
        public Vector3 origin { get => throw null; set => throw null; }
    }

    public struct Rect
    {
        public Rect(float x, float y, float width, float height) { }
        public bool Contains(Vector2 point) => throw null;
        public bool Contains(Vector3 point) => throw null;
        public float height { get => throw null; set => throw null; }
        public Vector2 size { get => throw null; set => throw null; }
        public float width { get => throw null; set => throw null; }
        public float x { get => throw null; set => throw null; }
        public float y { get => throw null; set => throw null; }
    }

    public class RectOffset
    {
        public int bottom { get => throw null; set => throw null; }
        public int left { get => throw null; set => throw null; }
        public int right { get => throw null; set => throw null; }
        public int top { get => throw null; set => throw null; }
    }

    public sealed class RectTransform : Transform
    {
        public enum Axis
        {
            Horizontal = 0,
            Vertical = 1,
        }
        public void GetWorldCorners(Vector3[] fourCornersArray) => throw null;
        public void SetSizeWithCurrentAnchors(Axis axis, float size) => throw null;
        public Vector2 anchorMax { get => throw null; set => throw null; }
        public Vector2 anchorMin { get => throw null; set => throw null; }
        public Vector2 anchoredPosition { get => throw null; set => throw null; }
        public Vector3 anchoredPosition3D { get => throw null; set => throw null; }
        public Vector2 pivot { get => throw null; set => throw null; }
        public Rect rect { get => throw null; }
        public Vector2 sizeDelta { get => throw null; set => throw null; }
    }

    public sealed class RenderSettings : Object
    {
        public static Light sun { get => throw null; set => throw null; }
    }

    public struct RenderBuffer { }

    public class RenderTexture : Texture
    {
        public RenderTexture(RenderTexture textureToCopy) { }
        public RenderTexture(int width, int height, int depth, RenderTextureFormat format) { }
        public RenderTexture(int width, int height, int depth, RenderTextureFormat format, RenderTextureReadWrite readWrite) { }
        public bool Create() => throw null;
        public IntPtr GetNativeDepthBufferPtr() => throw null;
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format) => throw null;
        public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format, RenderTextureReadWrite readWrite, int antiAliasing) => throw null;
        public bool IsCreated() => throw null;
        public void Release() => throw null;
        public static void ReleaseTemporary(RenderTexture temp) => throw null;
        public static RenderTexture active { get => throw null; set => throw null; }
        public int antiAliasing { get => throw null; set => throw null; }
        public bool autoGenerateMips { get => throw null; set => throw null; }
        public bool bindTextureMS { get => throw null; set => throw null; }
        public RenderBuffer colorBuffer { get => throw null; }
        public int depth { get => throw null; set => throw null; }
        public RenderBuffer depthBuffer { get => throw null; }
        public RenderTextureDescriptor descriptor { get => throw null; set => throw null; }
        public override TextureDimension dimension { get => throw null; set => throw null; }
        public RenderTextureFormat format { get => throw null; set => throw null; }
        public Experimental.Rendering.GraphicsFormat graphicsFormat { get => throw null; set => throw null; }
        public override int height { get => throw null; set => throw null; }
        public bool sRGB { get => throw null; }
        public bool useMipMap { get => throw null; set => throw null; }
        public int volumeDepth { get => throw null; set => throw null; }
        public override int width { get => throw null; set => throw null; }
    }

    public struct RenderTextureDescriptor { }

    public enum RenderTextureFormat
    {
        ARGB32 = 0,
        BGRA32 = 20,
        Depth = 1,
        RGFloat = 12,
        RGHalf = 13,
        Shadowmap = 3,
    }

    public enum RenderTextureReadWrite
    {
        Linear = 1,
        sRGB = 2,
    }

    public class Renderer : Component
    {
        public Bounds bounds { get => throw null; }
        public bool enabled { get => throw null; set => throw null; }
        public Transform probeAnchor { get => throw null; set => throw null; }
        public bool receiveShadows { get => throw null; set => throw null; }
        public ShadowCastingMode shadowCastingMode { get => throw null; set => throw null; }
        public Material sharedMaterial { get => throw null; set => throw null; }
        public Material[] sharedMaterials { get => throw null; set => throw null; }
    }

    public enum RenderingPath
    {
        DeferredShading = 3,
        Forward = 1,
    }

    public sealed class Resources
    {
        public static Object[] FindObjectsOfTypeAll(Type type) => throw null;
        public static T[] FindObjectsOfTypeAll<T>() where T : Object => throw null;
    }

    public enum RuntimePlatform
    {
        WindowsPlayer = 2,
    }

    public sealed class Screen
    {
        public static FullScreenMode fullScreenMode { get => throw null; set => throw null; }
        public static int height { get => throw null; }
        public static int width { get => throw null; }
    }

    public class ScriptableObject : Object { }

    public enum SendMessageOptions
    {
        RequireReceiver = 0,
        DontRequireReceiver = 1,
    }

    public sealed class Shader : Object
    {
        public static Shader Find(string name) => throw null;
        public static Matrix4x4[] GetGlobalMatrixArray(int nameID) => throw null;
        public static Matrix4x4[] GetGlobalMatrixArray(string name) => throw null;
        public static void GetGlobalMatrixArray(int nameID, List<Matrix4x4> values) => throw null;
        public static Texture GetGlobalTexture(int nameID) => throw null;
        public static Texture GetGlobalTexture(string name) => throw null;
        public static Vector4 GetGlobalVector(int nameID) => throw null;
        public static Vector4 GetGlobalVector(string name) => throw null;
        public static Vector4[] GetGlobalVectorArray(int nameID) => throw null;
        public static Vector4[] GetGlobalVectorArray(string name) => throw null;
        public static void GetGlobalVectorArray(int nameID, List<Vector4> values) => throw null;
        public static int PropertyToID(string name) => throw null;
        public static void SetGlobalMatrixArray(int nameID, Matrix4x4[] values) => throw null;
        public static void SetGlobalMatrixArray(string name, Matrix4x4[] values) => throw null;
        public static void SetGlobalTexture(int nameID, Texture value) => throw null;
        public static void SetGlobalTexture(string name, Texture value) => throw null;
        public static void SetGlobalVector(int nameID, Vector4 value) => throw null;
        public static void SetGlobalVector(string name, Vector4 value) => throw null;
        public static void SetGlobalVectorArray(int nameID, Vector4[] values) => throw null;
        public static void SetGlobalVectorArray(string name, Vector4[] values) => throw null;
        public bool isSupported { get => throw null; }
    }

    public enum ShadowProjection
    {
        CloseFit = 0,
        StableFit = 1,
    }

    public enum ShadowResolution
    {
        Low = 0,
        Medium = 1,
        High = 2,
        VeryHigh = 3,
    }

    public enum ShadowQuality
    {
        Disable = 0,
        HardOnly = 1,
        All = 2,
    }

    public class SkinnedMeshRenderer : Renderer
    {
        public Mesh sharedMesh { get => throw null; set => throw null; }
    }

    public sealed class Sprite : Object
    {
        public Texture2D texture { get => throw null; }
    }

    public enum StereoTargetEyeMask
    {
        None = 0,
    }

    public sealed class SystemInfo
    {
        public static CopyTextureSupport copyTextureSupport { get => throw null; }
        public static GraphicsDeviceType graphicsDeviceType { get => throw null; }
        public static int graphicsDeviceVendorID { get => throw null; }
        public static int maxTextureSize { get => throw null; }
        public static bool supports2DArrayTextures { get => throw null; }
        public static bool supportsInstancing { get => throw null; }
        public static bool supportsMotionVectors { get => throw null; }
        public static int supportsMultisampledTextures { get => throw null; }
        public static bool supportsShadows { get => throw null; }
        public static bool usesReversedZBuffer { get => throw null; }
    }

    public class Texture : Object
    {
        public virtual TextureDimension dimension { get => throw null; set => throw null; }
        public IntPtr GetNativeTexturePtr() => throw null;
        public FilterMode filterMode { get => throw null; set => throw null; }
        public virtual int height { get => throw null; set => throw null; }
        public virtual int width { get => throw null; set => throw null; }
        public TextureWrapMode wrapMode { get => throw null; set => throw null; }
    }

    public sealed class Texture2D : Texture
    {
        public Texture2D(int width, int height, TextureFormat textureFormat, bool mipChain) { }
        public void Apply(bool updateMipmaps, bool makeNoLongerReadable) => throw null;
        public Color32[] GetPixels32() => throw null;
        public byte[] GetRawTextureData() => throw null;
        public void ReadPixels(Rect source, int destX, int destY, bool recalculateMipMaps) => throw null;
        public void SetPixels32(Color32[] colors) => throw null;
    }

    public enum TextureFormat
    {
        RGB24 = 3,
        RGBA32 = 4,
    }

    public enum TextureWrapMode
    {
        Clamp = 1,
    }

    public class Time
    {
        public static float fixedDeltaTime { get => throw null; set => throw null; }
        public static int frameCount { get => throw null; }
        public static float realtimeSinceStartup { get => throw null; }
        public static float timeScale { get => throw null; set => throw null; }
        public static float unscaledDeltaTime { get => throw null; }
    }

    public class Transform : Component, IEnumerable
    {
        public IEnumerator GetEnumerator() => throw null;
        public Transform Find(string n) => throw null;
        public Transform GetChild(int index) => throw null;
        public int GetSiblingIndex() => throw null;
        public Vector3 InverseTransformPoint(Vector3 position) => throw null;
        public Vector3 InverseTransformVector(Vector3 vector) => throw null;
        public bool IsChildOf(Transform parent) => throw null;
        public void SetParent(Transform parent, bool worldPositionStays) => throw null;
        public void SetPositionAndRotation(Vector3 position, Quaternion rotation) => throw null;
        public void SetSiblingIndex(int index) => throw null;
        public int childCount { get => throw null; }
        public Vector3 forward { get => throw null; set => throw null; }
        public bool hasChanged { get => throw null; set => throw null; }
        public Vector3 localPosition { get => throw null; set => throw null; }
        public Quaternion localRotation { get => throw null; set => throw null; }
        public Vector3 localScale { get => throw null; set => throw null; }
        public Matrix4x4 localToWorldMatrix { get => throw null; }
        public Vector3 lossyScale { get => throw null; }
        public Transform parent { get => throw null; set => throw null; }
        public Vector3 position { get => throw null; set => throw null; }
        public Vector3 right { get => throw null; set => throw null; }
        public Transform root { get => throw null; }
        public Quaternion rotation { get => throw null; set => throw null; }
        public Vector3 up { get => throw null; set => throw null; }
        public Matrix4x4 worldToLocalMatrix { get => throw null; }
    }

    public struct Vector2
    {
        public float x;
        public float y;
        public Vector2(float x, float y) { }
        public static implicit operator Vector2(Vector3 v) => throw null;
        public override string ToString() => throw null;
    }

    public struct Vector3
    {
        public override bool Equals(object other) => throw null;
        public override int GetHashCode() => throw null;
        public float x;
        public float y;
        public float z;
        public Vector3(float x, float y, float z) { }
        public static Vector3 zero { get => throw null; }
        public static float Distance(Vector3 a, Vector3 b) => throw null;
        public static float Dot(Vector3 lhs, Vector3 rhs) => throw null;
        public static Vector3 operator +(Vector3 a, Vector3 b) => throw null;
        public static bool operator ==(Vector3 lhs, Vector3 rhs) => throw null;
        public static bool operator !=(Vector3 lhs, Vector3 rhs) => throw null;
        public static Vector3 operator *(Vector3 a, float d) => throw null;
        public static Vector3 operator -(Vector3 a, Vector3 b) => throw null;
        public float magnitude { get => throw null; }
        public static Vector3 one { get => throw null; }
        public float sqrMagnitude { get => throw null; }
    }

    public struct Vector4
    {
        public float w;
        public float x;
        public float y;
        public float z;
        public static Vector4 zero { get => throw null; }
    }

    public sealed class WaitForEndOfFrame : YieldInstruction
    {
        public WaitForEndOfFrame() { }
    }

    public class YieldInstruction { }

}

namespace UnityEngine.Events
{
    public delegate void UnityAction<T0, T1>(T0 arg0, T1 arg1);

    public delegate void UnityAction<T0>(T0 arg0);

    public delegate void UnityAction();

}

namespace UnityEngine.Experimental.Rendering
{
    public enum GraphicsFormat
    {
        R8G8B8A8_SRGB = 4,
        R8G8B8A8_UNorm = 8,
    }
}

namespace UnityEngine.LowLevel
{
    public class PlayerLoop
    {
        public static PlayerLoopSystem GetCurrentPlayerLoop() => throw null;
        public static void SetPlayerLoop(PlayerLoopSystem loop) => throw null;
    }

    public struct PlayerLoopSystem
    {
        public delegate void UpdateFunction();
        public PlayerLoopSystem[] subSystemList;
        public Type type;
        public UpdateFunction updateDelegate;
    }

}

namespace UnityEngine.PlayerLoop
{
    public struct EarlyUpdate { }

    public struct PreLateUpdate { }

}

namespace UnityEngine.Rendering
{
    public enum BuiltinRenderTextureType
    {
        None = 0,
        CameraTarget = 2,
        CurrentActive = 1,
        MotionVectors = 15,
    }

    public enum LightShadowResolution
    {
        FromQualitySettings = -1,
        Low = 0,
        Medium = 1,
        High = 2,
        VeryHigh = 3,
    }

    public enum LightEvent
    {
        BeforeShadowMap = 0,
        AfterShadowMap = 1,
        BeforeScreenspaceMask = 2,
        AfterScreenspaceMask = 3,
        BeforeShadowMapPass = 4,
        AfterShadowMapPass = 5,
    }

    public enum CameraEvent
    {
        AfterForwardAlpha = 17,
        AfterForwardOpaque = 11,
        AfterGBuffer = 5,
        AfterImageEffects = 19,
        AfterImageEffectsOpaque = 13,
        AfterLighting = 7,
        BeforeDepthTexture = 0,
        BeforeForwardAlpha = 16,
        BeforeForwardOpaque = 10,
        BeforeGBuffer = 4,
        BeforeImageEffects = 18,
        BeforeImageEffectsOpaque = 12,
        BeforeLighting = 6,
    }

    public class CommandBuffer : IDisposable
    {
        public CommandBuffer() { }
        public void Blit(RenderTargetIdentifier source, RenderTargetIdentifier dest) => throw null;
        public void Clear() => throw null;
        public void ClearRenderTarget(bool clearDepth, bool clearColor, Color backgroundColor) => throw null;
        public void CopyTexture(RenderTargetIdentifier src, RenderTargetIdentifier dst) => throw null;
        public void Dispose() => throw null;
        public void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int submeshIndex, int shaderPass) => throw null;
        public void IssuePluginEvent(IntPtr callback, int eventID) => throw null;
        public void IssuePluginEventAndData(IntPtr callback, int eventID, IntPtr data) => throw null;
        public void Release() => throw null;
        public void SetGlobalMatrixArray(int nameID, Matrix4x4[] values) => throw null;
        public void SetGlobalMatrixArray(string name, Matrix4x4[] values) => throw null;
        public void SetGlobalTexture(int nameID, RenderTargetIdentifier value) => throw null;
        public void SetGlobalTexture(string name, RenderTargetIdentifier value) => throw null;
        public void SetGlobalVector(int nameID, Vector4 value) => throw null;
        public void SetGlobalVector(string name, Vector4 value) => throw null;
        public void SetGlobalVectorArray(int nameID, Vector4[] values) => throw null;
        public void SetGlobalVectorArray(string name, Vector4[] values) => throw null;
        public void SetRenderTarget(RenderTargetIdentifier rt) => throw null;
        public void SetRenderTarget(RenderTargetIdentifier color, RenderTargetIdentifier depth) => throw null;
        public void SetViewport(Rect pixelRect) => throw null;
        public string name { get => throw null; set => throw null; }
    }

    public enum CopyTextureSupport
    {
        Basic = 1,
        DifferentTypes = 4,
    }

    [Flags]
    public enum CullingOptions
    {
        None = 0,
        ForceEvenIfCameraIsNotActive = 1,
        OcclusionCull = 2,
        NeedsLighting = 4,
        NeedsReflectionProbes = 8,
        Stereo = 16,
        DisablePerObjectCulling = 32,
        ShadowCasters = 64,
    }

    public struct CullingResults { }

    public struct DrawingSettings
    {
        public static readonly int maxShaderPasses;
        public ShaderTagId GetShaderPassName(int index) => throw null;
    }

    public struct FilteringSettings
    {
        public RenderQueueRange renderQueueRange { get => throw null; set => throw null; }
    }

    public enum GraphicsDeviceType
    {
        Direct3D11 = 2,
        Direct3D12 = 18,
    }

    public sealed class GraphicsSettings : Object
    {
        public static RenderPipelineAsset renderPipelineAsset { get => throw null; set => throw null; }
    }

    public abstract class RenderPipelineAsset : ScriptableObject { }

    public static class RenderPipelineManager
    {
        public static event Action<ScriptableRenderContext, Camera> beginCameraRendering { add => throw null; remove => throw null; }
        public static event Action<ScriptableRenderContext, Camera> endCameraRendering { add => throw null; remove => throw null; }
    }

    public struct RenderQueueRange
    {
        public int lowerBound { get => throw null; set => throw null; }
        public static RenderQueueRange opaque { get => throw null; }
        public static RenderQueueRange transparent { get => throw null; }
        public int upperBound { get => throw null; set => throw null; }
    }

    public struct RenderTargetIdentifier
    {
        public RenderTargetIdentifier(BuiltinRenderTextureType type) { }
        public RenderTargetIdentifier(Texture tex) { }
        public static implicit operator RenderTargetIdentifier(BuiltinRenderTextureType type) => throw null;
        public static implicit operator RenderTargetIdentifier(Texture tex) => throw null;
    }

    public struct ScriptableCullingParameters
    {
        public uint cullingMask { get => throw null; set => throw null; }
        public Matrix4x4 cullingMatrix { get => throw null; set => throw null; }
        public CullingOptions cullingOptions { get => throw null; set => throw null; }
        public int cullingPlaneCount { get => throw null; set => throw null; }
        public bool isOrthographic { get => throw null; set => throw null; }
    }

    public struct ScriptableRenderContext
    {
        public CullingResults Cull(ref ScriptableCullingParameters parameters) => throw null;
        public void ExecuteCommandBuffer(CommandBuffer commandBuffer) => throw null;
        public void Submit() => throw null;
    }

    public struct ShaderTagId
    {
        public ShaderTagId(string name) { }
        public bool Equals(ShaderTagId other) => throw null;
    }

    public enum ShadowCastingMode
    {
        Off = 0,
        ShadowsOnly = 3,
    }

    public enum TextureDimension
    {
        Tex2D = 2,
        Tex2DArray = 5,
    }

}

namespace UnityEngine.SceneManagement
{
    public struct Scene
    {
        public override bool Equals(object other) => throw null;
        public override int GetHashCode() => throw null;
        public GameObject[] GetRootGameObjects() => throw null;
        public bool IsValid() => throw null;
        public static bool operator ==(Scene lhs, Scene rhs) => throw null;
        public static bool operator !=(Scene lhs, Scene rhs) => throw null;
        public int handle { get => throw null; }
        public bool isLoaded { get => throw null; }
        public string name { get => throw null; set => throw null; }
        public int rootCount { get => throw null; }
    }

    public enum LoadSceneMode
    {
        Single = 0,
        Additive = 1,
    }

    public class SceneManager
    {
        public static event UnityAction<Scene, Scene> activeSceneChanged { add => throw null; remove => throw null; }
        public static event UnityAction<Scene, LoadSceneMode> sceneLoaded { add => throw null; remove => throw null; }
        public static event UnityAction<Scene> sceneUnloaded { add => throw null; remove => throw null; }
        public static Scene GetActiveScene() => throw null;
        public static Scene GetSceneAt(int index) => throw null;
        public static int sceneCount { get => throw null; }
    }

}

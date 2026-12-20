using System;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine
{
    public static class Application { public static string unityVersion { get; set; } = "2020.3.12f1"; }
    public static class SystemInfo
    {
        public static GraphicsDeviceType graphicsDeviceType { get; set; } = GraphicsDeviceType.Direct3D12;
        public static RenderingThreadingMode renderingThreadingMode { get; set; } = RenderingThreadingMode.MultiThreaded;
        public static bool graphicsMultiThreaded { get; set; } = true;
    }
    public static class Time { public static int frameCount { get; set; } }
    public class Behaviour { public bool enabled { get; set; } }
    public class Camera : Behaviour
    {
        RenderTexture target;
        public bool RejectAttachment { get; set; }
        public RenderTexture targetTexture
        {
            get => target;
            set
            {
                if (value != null && RejectAttachment) throw new InvalidOperationException("Attachment refused");
                target = value;
            }
        }
    }
    public class Texture
    {
        public int width { get; set; } = 800;
        public int height { get; set; } = 600;
        public TextureDimension dimension { get; set; } = TextureDimension.Tex2D;
        public int mipmapCount { get; set; } = 1;
    }
    public class RenderTexture : Texture
    {
        public bool created = true;
        public bool IsCreated() => created;
        public int antiAliasing { get; set; } = 1;
        public int volumeDepth { get; set; } = 1;
        public bool useDynamicScale { get; set; }
        public GraphicsFormat graphicsFormat { get; set; } = GraphicsFormat.R8G8B8A8_UNorm;
    }
    public enum KeyCode { Space }
    public static class Input
    {
        public static int codes, names;
        public static bool fault;
        public static bool GetKey(KeyCode key)
        {
            codes++;
            if (fault) throw new MissingMethodException();
            return key == KeyCode.Space;
        }
        public static bool GetKey(string name) { names++; return name == "space"; }
    }
}
namespace UnityEngine.Experimental.Rendering { public enum GraphicsFormat { Other, R8G8B8A8_UNorm } }
namespace UnityEngine.Rendering
{
    public enum GraphicsDeviceType { Unknown, Direct3D12 }
    public enum TextureDimension { Tex2D, Tex2DArray }
    public enum RenderingThreadingMode { Direct, MultiThreaded }
    public class RenderPipeline { }
    public class RenderPipelineAsset { }
    public struct ScriptableRenderContext { }
    public static class GraphicsSettings { public static RenderPipelineAsset currentRenderPipeline { get; set; } }
    public static class RenderPipelineManager
    {
        public static RenderPipeline currentPipeline { get; set; }
        public static event Action<ScriptableRenderContext, Camera> beginCameraRendering, endCameraRendering;
        public static int Hooks => (beginCameraRendering?.GetInvocationList().Length ?? 0) +
            (endCameraRendering?.GetInvocationList().Length ?? 0);
        public static void Begin(Camera camera) => beginCameraRendering?.Invoke(default, camera);
        public static void End(Camera camera) => endCameraRendering?.Invoke(default, camera);
    }
}
namespace UnityEngine.Rendering.Universal
{
    public class UniversalRenderPipeline : RenderPipeline { }
    public class UniversalRenderPipelineAsset : RenderPipelineAsset { }
}
namespace UnityEngine.Rendering.HighDefinition
{
    public class HDRenderPipeline : RenderPipeline { }
    public class HDRenderPipelineAsset : RenderPipelineAsset { }
}

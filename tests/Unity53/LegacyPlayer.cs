using System;
using UnityEngine.SceneManagement;

#if !UGEVR_UNITY52
namespace UnityEngine.SceneManagement
{
    record struct Scene(int Id)
    {
        public bool isLoaded => Id > 0;
        public bool IsValid() => Id != 0;
    }
    static class SceneManager
    {
        public static Scene active;
        public static Scene GetActiveScene() => active;
    }
}

#endif

namespace UnityEngine
{
    class Graphics { }
    struct Matrix4x4 { }
    enum CameraClearFlags { Skybox, SolidColor }
#if UGEVR_UNITY52
    static class Application
    {
        public static int loadedLevel;
        public static string loadedLevelName;
    }
    class GameObject { public bool activeInHierarchy { get; set; } = true; }
    class Component { }
    class Canvas : Component { }
    class Transform : Component
    {
        public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Component => Array.Empty<T>();
    }
#else
    class GameObject { public bool activeInHierarchy => true; public Scene scene = new Scene(99); }
#endif
    class Camera
    {
        public bool enabled => true;
        public bool stereoEnabled;
        public bool orthographic => false;
        public GameObject gameObject = new GameObject();
        public string name => "Scene";
        public int GetInstanceID() => 7;
        public RenderTexture targetTexture => null;
        public CameraClearFlags clearFlags => CameraClearFlags.Skybox;
        public int cullingMask => -1;
        public float depth => 0;
    }
    class RenderTexture
    {
        public bool isCubemap { get; set; }
        public bool isVolume { get; set; }
        public int volumeDepth = 1;
        public bool IsCreated() => true;
        public int width => 1024;
        public int height => 1024;
    }
}

namespace Ugevr
{
    enum UiPanelClipping { None }
    static class OverlayLayerInventory
    {
        internal const int DefaultScanLimit = 100000;
        internal static void ValidateScanLimit(int limit)
        {
            if (limit != DefaultScanLimit) throw new ArgumentOutOfRangeException();
        }
    }
}

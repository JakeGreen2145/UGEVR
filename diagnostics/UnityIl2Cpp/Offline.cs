using System;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using Ugevr.Il2Cpp;

// Compiled only into the desktop CLR test executable. No engine assemblies loaded.
namespace UnityEngine.Scripting { public class PreserveAttribute : Attribute {} }
namespace UnityEngine.SceneManagement
{
    public struct Scene { public int handle; public bool isLoaded; }
    public enum LoadSceneMode { Single }
    public static class SceneManager
    {
        public static Scene active = new Scene { handle = 10, isLoaded = true };
        public static Scene GetActiveScene() { return active; }
        public static void LoadScene(int index, LoadSceneMode mode) { Offline.next = true; }
    }
}
namespace UnityEngine
{
    public enum RuntimeInitializeLoadType { BeforeSceneLoad }
    public class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType type) {}
    }
    public enum RuntimePlatform { WindowsPlayer }
    public static class Application
    {
        public static string unityVersion = "2019.4.31f1";
        public static RuntimePlatform platform = RuntimePlatform.WindowsPlayer;
        public static int exit = -1;
        public static void Quit(int code) { exit = code; }
    }
    public static class Debug { public static void Log(string s) { Console.WriteLine("SIMULATED " + s); } }
    public struct Vector3
    {
        public float x,y,z;
        public Vector3(float a, float b, float c) { x=a; y=b; z=c; }
    }
    public struct Quaternion
    {
        public float x,y,z,w;
        public static Quaternion Euler(float x,float y,float z)
        {
            return new Quaternion { y=.7071068f,w=.7071068f };
        }
    }
    public class Transform { public Vector3 position; public Quaternion rotation; }
    public class GameObject
    {
        public string tag;
        public Scene scene = SceneManager.active;
        public Transform transform = new Transform();
        public Camera camera;
        public GameObject(string name) {}
        public T AddComponent<T>() where T : MonoBehaviour, new()
        {
            T value = new T { gameObject=this };
            if (value is StartupCamera) Offline.owner = value as StartupCamera;
            if (value is Camera) Camera.selected = camera = value as Camera;
            return value;
        }
    }
    public class MonoBehaviour
    {
        public GameObject gameObject;
        public Transform transform { get { return gameObject.transform; } }
        public static void DontDestroyOnLoad(GameObject obj) {}
        public static void Destroy(GameObject obj) { Offline.pending = obj.camera; }
        bool active = true;
        public bool enabled
        {
            get { return active; }
            set
            {
                active = value;
                if (!value && this is StartupCamera) ((StartupCamera)this).OnDisable();
                if (value && this is Camera) Camera.selected = (Camera)this;
            }
        }
    }
    public class Camera : MonoBehaviour
    {
        public static Camera selected;
        public bool dead;
        public static Camera main { get { return selected == null ? null : selected; } }
        public bool isActiveAndEnabled { get { return enabled; } }
        public int GetInstanceID() { return 42; } // Deliberate ID reuse.
        static bool Gone(Camera c) { return ReferenceEquals(c,null) || c.dead; }
        public static bool operator ==(Camera a,Camera b) { return ReferenceEquals(a,b) || (Gone(a) && Gone(b)); }
        public static bool operator !=(Camera a,Camera b) { return !(a==b); }
        public override bool Equals(object o) { return ReferenceEquals(this,o); }
        public override int GetHashCode() { return 42; }
    }
}

class Offline
{
    internal static StartupCamera owner;
    internal static Camera pending;
    internal static bool next;

    static Camera Make(float x)
    {
        Camera c = new GameObject("Camera").AddComponent<Camera>();
        c.transform.position = new Vector3(x,2,-3);
        c.transform.rotation = Quaternion.Euler(0,90,0);
        return c;
    }

    static void Check(StartupCamera.Operation op, StartupCamera.Status expected)
    {
        Snapshot s = new Snapshot { sequence=1, camera=1, generation=1, qw=1, x=float.NaN };
        if (StartupCamera.UgevrCameraV1(op, StartupCamera.Size, ref s) != expected)
            throw new Exception("unexpected native status for " + op);
    }

    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "missing")
        {
            StartupCamera.Boot();
            Snapshot sample;
            return StartupCamera.Read(out sample) ? 1 : 0;
        }
        if (args.Length > 0 && args[0] == "mismatch")
        {
            Application.unityVersion = "2019.4.30f1";
            StartupCamera.Boot();
            Check(StartupCamera.Operation.Read, StartupCamera.Status.Inactive);
            return owner == null ? 0 : 1;
        }
        Snapshot s = default(Snapshot);
        if (StartupCamera.UgevrCameraV1(StartupCamera.Operation.Start, 47, ref s)
            != StartupCamera.Status.AbiMismatch) return 1;
        StartupCamera.Boot();
        StartupCamera first = owner;
        StartupCamera.Boot();
        if (owner == null || owner != first) return 1;
        Check(StartupCamera.Operation.Start, StartupCamera.Status.Duplicate);
        Check(StartupCamera.Operation.Publish, StartupCamera.Status.InvalidSample);
        var worker = new Thread(() => {
            StartupCamera.Disable();
            Check(StartupCamera.Operation.Publish, StartupCamera.Status.WrongThread);
            Check(StartupCamera.Operation.Drain, StartupCamera.Status.WrongThread);
        });
        worker.Start();
        worker.Join();
        var scenario = new GameObject("Fixture").AddComponent<CameraScenario>();
        scenario.original = Make(11);
        scenario.Awake();
        for (int i=0; i<15 && Application.exit<0; ++i)
        {
            scenario.Update();
            if (args.Length == 0) owner.LateUpdate();
            if (pending != null) { pending.dead = true; pending = null; }
            if (next)
            {
                scenario.original.dead = true;
                SceneManager.active.handle++;
                Make(37);
                next = false;
            }
            if (args.Length != 0) owner.LateUpdate();
        }
        Check(StartupCamera.Operation.Publish, StartupCamera.Status.Drained);
        Check(StartupCamera.Operation.Start, StartupCamera.Status.Drained);
        return Application.exit;
    }
}

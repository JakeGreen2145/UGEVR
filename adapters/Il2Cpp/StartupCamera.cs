using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Scripting;

namespace Ugevr.Il2Cpp
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Snapshot
    {
        public int sequence, generation, camera, scene, destroyed;
        public float x, y, z, qx, qy, qz, qw;
    }

    [Preserve]
    public sealed class StartupCamera : MonoBehaviour
    {
        internal enum Operation { Start, Publish, Read, Drain }
        internal enum Status { Ok, AbiMismatch, Drained, Duplicate, Inactive, WrongThread, InvalidSample }

        [DllImport("UgevrCamera", CallingConvention = CallingConvention.Cdecl)]
        internal static extern Status UgevrCameraV1(Operation op, int size, ref Snapshot value);
        internal static readonly int Size = Marshal.SizeOf(typeof(Snapshot));

        static bool attempted;
        static StartupCamera instance;
        Camera retained;
        static int thread;
        int generation, sequence, activeScene, cameraScene;
        bool running, observed;

        static void Report(string message) { Debug.Log("UGEVR_IL2CPP " + message); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        internal static void Boot()
        {
            if (attempted) return;
            attempted = true;
#if UNITY_STANDALONE_WIN && ENABLE_IL2CPP && !UNITY_EDITOR
            if (Application.unityVersion != "2019.4.31f1" || IntPtr.Size != 8 ||
                Application.platform != RuntimePlatform.WindowsPlayer)
            {
                Report("refusal=version_or_platform");
                return;
            }
            StartOwner();
#else
            Report("refusal=requires_windows_il2cpp_player");
#endif
        }

        static void StartOwner()
        {
            GameObject root = null;
            try
            {
                root = new GameObject("UGEVR startup camera");
                DontDestroyOnLoad(root);
                instance = root.AddComponent<StartupCamera>();
                thread = Thread.CurrentThread.ManagedThreadId;
                Snapshot empty = default(Snapshot);
                Status result = UgevrCameraV1(Operation.Start, Size, ref empty);
                if (result != Status.Ok) { Report("refusal=" + result); return; }
                instance.running = true;
                Report("startup=windows_x64_2019.4.31f1 native=callable late_attach=no render=no unload=no");
            }
            catch (Exception e) { Refuse(e); }
            finally
            {
                if (root != null && (instance == null || !instance.running)) Destroy(root);
            }
        }

        static void Refuse(Exception e)
        {
            string reason = e is DllNotFoundException ? "native_library" :
                e is EntryPointNotFoundException ? "native_export" :
                e is MissingMemberException ? "managed_wrapper" :
                e.GetType().Name == "ExecutionEngineException" ? "aot_implementation" : e.GetType().Name;
            Report("refusal=" + reason);
        }

        public static bool Read(out Snapshot sample)
        {
            sample = default(Snapshot);
            return thread == Thread.CurrentThread.ManagedThreadId && instance != null && instance.running &&
                UgevrCameraV1(Operation.Read, Size, ref sample) == Status.Ok && sample.sequence > 0;
        }

        internal static bool ReadSource(out Snapshot sample, out Camera source)
        {
            source = null;
            if (!Read(out sample) || sample.sequence != instance.sequence || sample.camera == 0)
                return false;
            source = instance.retained;
            return source != null;
        }

        internal void LateUpdate()
        {
            if (!running) return;
            if (thread != Thread.CurrentThread.ManagedThreadId)
            {
                Report("refusal=WrongThread");
                return;
            }
            try
            {
                Snapshot s = Capture();
                Status result = UgevrCameraV1(Operation.Publish, Size, ref s);
                if (result == Status.Ok)
                {
                    if (s.camera != 0 && !observed)
                    {
                        observed = true;
                        Report("wrappers=camera_main,object_equality,world_pose aot=observed callback=LateUpdate");
                    }
                    return;
                }
                Report("refusal=" + result);
            }
            catch (Exception e) { Refuse(e); }
            Disable();
        }

        Snapshot Capture()
        {
            bool destroyed = !ReferenceEquals(retained, null) && retained == null;
            int active = SceneManager.GetActiveScene().handle;
            Camera current = Camera.main;
            var s = new Snapshot { sequence = ++sequence, destroyed = destroyed ? 1 : 0 };
            if (current != null && current.isActiveAndEnabled && current.gameObject.scene.isLoaded)
            {
                int scene = current.gameObject.scene.handle;
                if (destroyed || !ReferenceEquals(current, retained) || active != activeScene || scene != cameraScene)
                    generation++;
                retained = current;
                activeScene = active;
                cameraScene = scene;
                s.camera = current.GetInstanceID();
                s.scene = scene;
                Transform t = current.transform;
                Vector3 p = t.position;
                Quaternion q = t.rotation;
                s.x = p.x; s.y = p.y; s.z = p.z;
                s.qx = q.x; s.qy = q.y; s.qz = q.z; s.qw = q.w;
            }
            else retained = null;
            s.generation = generation;
            return s;
        }

        public static void Disable()
        {
            if (thread != Thread.CurrentThread.ManagedThreadId || instance == null || !instance.running) return;
            GameObject root = instance.gameObject;
            instance.enabled = false;
            Destroy(root);
        }

        internal void OnDisable()
        {
            if (!running) return;
            running = false;
            instance = null;
            retained = null;
            Snapshot empty = default(Snapshot);
            try { Report("cleanup=" + UgevrCameraV1(Operation.Drain, Size, ref empty)); }
            catch (Exception e) { Report("cleanup=" + e.GetType().Name); }
        }
    }
}

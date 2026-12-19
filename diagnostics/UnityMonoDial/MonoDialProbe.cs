using System;
using System.Collections;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UGEVR.Examples
{
    // Explicitly invoked on an active driver outside the two private scenes.
    // No startup registration, persistent object or process-global target.
    public sealed class MonoDialProbe : MonoBehaviour
    {
        readonly MonoDialFlow flow = new MonoDialFlow();
        Thread owner;
        PrivateScenes active;
        void Awake() { owner = Thread.CurrentThread; }

        static bool Supported()
        {
#if ENABLE_MONO && !ENABLE_IL2CPP && !UNITY_EDITOR
            return Application.platform == RuntimePlatform.WindowsPlayer && IntPtr.Size == 8 &&
                   Application.unityVersion == "2019.4.31f1" && Type.GetType("Mono.Runtime") != null;
#else
            return false;
#endif
        }

        public IEnumerator RunOnce(Action<string> report, bool explicitlyEnabled = false)
        {
            var steps = RunCore(report, explicitlyEnabled);
            if (!explicitlyEnabled) return steps;
            return new OwnerDialSteps(owner, steps);
        }

        IEnumerator RunCore(Action<string> report, bool explicitlyEnabled)
        {
            if (!explicitlyEnabled) yield break;
            if (Thread.CurrentThread != owner || !isActiveAndEnabled || active != null ||
                report == null || !Supported())
                throw new InvalidOperationException("Requires the active standalone x64 Mono owner");
            var scenes = active = new PrivateScenes();
            var steps = flow.Run(scenes, report, true);
            SceneManager.sceneUnloaded += scenes.Notify;
            try {
                while (active == scenes && steps.MoveNext()) yield return steps.Current;
            } finally {
                ((IDisposable)steps).Dispose();
                if (active == scenes) Close();
            }
        }

        void OnDisable() { Close(); }
        void OnDestroy() { Close(); }

        void Close()
        {
            var scenes = active;
            active = null;
            if (scenes == null) return;
            SceneManager.sceneUnloaded -= scenes.Notify;
            scenes.Close();
        }

        sealed class PrivateScenes : IDialScenes
        {
            readonly string name = "MonoDial-" + Guid.NewGuid().ToString("N");
            Scene current;
            bool unloading, closed;
            public event Action<Scene> Unloaded;

            public ProbeDial Create()
            {
                if (closed || current.IsValid()) throw new InvalidOperationException("Cannot create private scene");
                current = SceneManager.CreateScene(name);
                var root = new GameObject("Controlled dial");
                try { SceneManager.MoveGameObjectToScene(root, current); }
                catch { UnityEngine.Object.Destroy(root); throw; }
                return root.AddComponent<ProbeDial>();
            }

            public object Unload(Scene scene)
            {
                if (closed || unloading || scene != current || !scene.IsValid() || !scene.isLoaded) return null;
                unloading = true;
                var operation = SceneManager.UnloadSceneAsync(scene);
                if (operation == null) unloading = false;
                return operation;
            }

            public void Notify(Scene scene)
            {
                if (scene == current && unloading) {
                    current = default(Scene);
                    unloading = false;
                }
                var callback = Unloaded;
                if (callback != null) callback(scene);
            }

            public void Close()
            {
                closed = true;
                if (!unloading && current.IsValid() && current.isLoaded) SceneManager.UnloadSceneAsync(current);
            }
        }
    }
}

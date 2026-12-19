using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UGEVR.Examples
{
    public sealed class DialPlayer : MonoBehaviour
    {
        const string Prefix = "UGEVR_DIAL ";
        static void Report(string value) { Debug.Log(Prefix + value); }

        IEnumerator Start()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-ugevrDialProbe") < 0) yield break;
            var steps = Run();
            try {
                while (true) {
                    bool more;
                    try { more = steps.MoveNext(); }
                    catch (Exception error) {
                        Debug.LogException(error);
                        Report("failed");
                        Application.Quit(1);
                        yield break;
                    }
                    if (!more) break;
                    yield return steps.Current;
                }
            } finally {
                ((IDisposable)steps).Dispose();
            }
            Report("complete");
            Application.Quit(0);
        }

        static ProbeDial Create(Scene scene)
        {
            var root = new GameObject("Controlled dial");
            SceneManager.MoveGameObjectToScene(root, scene);
            return root.AddComponent<ProbeDial>();
        }

        IEnumerator Run()
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            DialScenario.Require(IntPtr.Size == 8 && Application.platform == RuntimePlatform.WindowsPlayer &&
                Application.unityVersion == "2019.4.31f1", "unexpected player");
            Report("backend=il2cpp windows=x64 unity=2019.4.31f1");
#else
            DialScenario.Require(false, "requires standalone IL2CPP");
#endif
            DialRetention.CheckMetadata(typeof(ProbeDial));
            Report("metadata=Level:Int32:get,set Capture:Void()");
            var probe = gameObject.AddComponent<ComponentProbe>().RunOnce(Report);
            try {
                while (probe.MoveNext()) yield return probe.Current;
            } finally { ((IDisposable)probe).Dispose(); }

            const string name = "OwnedDialScene";
            var first = SceneManager.CreateScene(name);
            var retained = new DialRetention(Create(first));
            SceneManager.sceneUnloaded += retained.Unloaded;
            try {
                var unload = SceneManager.UnloadSceneAsync(first);
                DialScenario.Require(unload != null, "first unload");
                yield return unload;
                retained.Retire();
            } finally { SceneManager.sceneUnloaded -= retained.Unloaded; }
            Report("scene=unloaded callback=1 unspent=destroyed");
            var second = SceneManager.CreateScene(name);
            var replacement = Create(second);
            retained.Replace(replacement);
            Report("sameSelector=true stale=refused level=37 captured=37 calls=1");
            var cleanup = SceneManager.UnloadSceneAsync(second);
            DialScenario.Require(cleanup != null, "replacement unload");
            yield return cleanup;
            DialScenario.Require(replacement == null && (!second.IsValid() || !second.isLoaded), "replacement cleanup");
            Report("replacement=unloaded");
        }
    }
}

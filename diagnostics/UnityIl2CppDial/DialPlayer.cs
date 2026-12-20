using System;
using System.Collections;
using System.Globalization;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UGEVR.Examples
{
    public sealed class DialPlayer : MonoBehaviour
    {
        const string Prefix = "UGEVR_DIAL ";
        static void Report(string value) { Debug.Log(Prefix + value); }
        event Action samples;
        LateDial current;
        ProbeDial observed;
        Thread owner;
        Exception failure;
        int ordinal, instance, startFrame, lastFrame, unloads;
        string phase;

        bool Sample(LateDial subscription)
        {
            if (!ReferenceEquals(current, subscription) || subscription.Closed) return false;
            int value;
            DialScenario.Require(subscription.TryRead(subscription.Generation, out value) &&
                current.Reads <= 2 && value == (current.Reads == 1 ? 0 : 37), "reflected Level");
            phase = value == 0 ? "read0" : "read37";
            return true;
        }

        void LateUpdate()
        {
            if (phase == null || failure != null) return;
            try {
                DialScenario.Require(owner == Thread.CurrentThread, "late owner");
                int frame = Time.frameCount;
                DialScenario.Require(frame > lastFrame && frame - startFrame <= 120 &&
                    (ordinal % 5 == 0 || frame == lastFrame + 1), "late frame");
                DialScenario.Require(observed != null && observed.GetInstanceID() == instance &&
                    observed.gameObject.scene == current.Scene, "late target changed");
                lastFrame = frame;
                var callback = samples;
                if (callback != null) callback();
                Report(String.Format(CultureInfo.InvariantCulture,
                    "late={0} frame={1} thread={2} generation={3} instance={4} phase={5} reads={6}",
                    ++ordinal, frame, owner.ManagedThreadId, current.Generation, instance, phase, current.Reads));
                phase = null;
            } catch (Exception error) { failure = error; }
        }

        void Unloaded(Scene scene)
        {
            try {
                DialScenario.Require(owner == Thread.CurrentThread && scene == current.Scene && ++unloads == 1,
                                     "late unload");
                current.Close();
            } catch (Exception error) { failure = error; }
        }

        IEnumerator Start()
        {
            string mode = LateDial.Mode(Environment.GetCommandLineArgs());
            if (mode == null) yield break;
            owner = Thread.CurrentThread;
            startFrame = Time.frameCount;
            lastFrame = startFrame - 1;
            var steps = Run(mode == "-ugevrDialLateProbe");
            try {
                while (true) {
                    bool more;
                    try {
                        if (failure != null) throw failure;
                        if (current != null && Time.frameCount - startFrame > 120)
                            throw new InvalidOperationException("late deadline");
                        more = steps.MoveNext();
                    }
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

        IEnumerator Run(bool late)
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
            if (late) {
                var lifetime = LateLifetime();
                try {
                    while (lifetime.MoveNext()) yield return lifetime.Current;
                } finally { ((IDisposable)lifetime).Dispose(); }
                yield break;
            }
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

        IEnumerator LateLifetime()
        {
            LateDial old = null;
            Func<bool> retired = null;
            for (int generation = 1; generation <= 2; ++generation) {
                var scene = SceneManager.CreateScene("OwnedDialScene");
                var dial = Create(scene);
                observed = dial;
                current = new LateDial(dial, generation, old);
                var subscription = current;
                Func<bool> read = () => Sample(subscription);
                Action deliver = () => DialScenario.Require(read(), "inactive subscription");
                int prior = instance;
                instance = dial.GetInstanceID();
                DialScenario.Require(instance != 0 && instance != prior, "late identity");
                unloads = 0;
                SceneManager.sceneUnloaded += Unloaded;
                try {
                    int ignored;
                    if (old != null)
                        DialScenario.Require(!retired() && !old.TryRead(1, out ignored) && !current.TryRead(1, out ignored)
                            && current.Reads == 0, "stale replacement read");
                    phase = old == null ? "waiting" : "stale-refused";
                    yield return null;
                    DialScenario.Require(phase == null && current.Reads == 0, "expected initial silent tick");
                    samples += deliver;
                    phase = "pending";
                    yield return null;
                    DialScenario.Require(phase == null && current.Reads == 1, "expected first read");
                    current.Edit();
                    phase = "pending";
                    yield return null;
                    DialScenario.Require(phase == null && current.Reads == 2 && dial.Calls == 1, "expected second read");
                    samples -= deliver;
                    for (int i = 0; i < 2; ++i) {
                        phase = "silent";
                        yield return null;
                        DialScenario.Require(phase == null && current.Reads == 2 && samples == null, "late subscription");
                    }
                    var unload = SceneManager.UnloadSceneAsync(scene);
                    DialScenario.Require(unload != null, "late unload request");
                    while (!unload.isDone) yield return null;
                    DialScenario.Require(unloads == 1 && dial == null && current.Closed &&
                        !read() && !current.TryRead(generation, out ignored) && current.Reads == 2, "late retirement");
                    Report("retired=" + generation + " unloads=1 destroyed=true stale=refused calls=1");
                    old = current;
                    retired = read;
                } finally {
                    samples = null;
                    observed = null;
                    phase = null;
                    SceneManager.sceneUnloaded -= Unloaded;
                    if (!current.Closed) current.Close();
                }
            }
        }
    }
}

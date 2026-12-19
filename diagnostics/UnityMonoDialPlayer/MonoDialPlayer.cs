using System;
using System.Collections;
using UnityEngine;

namespace UGEVR.Examples
{
    // Only the deliberately authored driver scene contains this component.
    public sealed class MonoDialPlayer : MonoBehaviour
    {
#if ENABLE_MONO && !ENABLE_IL2CPP && !UNITY_EDITOR
        const string Prefix = "UGEVR_MONO_DIAL ";
        bool complete;

        void Report(string message)
        {
            complete = message == "unloaded=replacement complete";
            Debug.Log(Prefix + message);
        }
#endif

        IEnumerator Start()
        {
#if ENABLE_MONO && !ENABLE_IL2CPP && !UNITY_EDITOR
            var args = Environment.GetCommandLineArgs();
            if (Array.FindAll(args, arg => arg == "-ugevrMonoDialProbe").Length != 1) yield break;
            var probe = GetComponent<MonoDialProbe>();
            if (probe == null) {
                Debug.LogError(Prefix + "missing probe");
                Application.Quit(1);
                yield break;
            }

            var steps = probe.RunOnce(Report, true);
            try {
                while (true) {
                    object wait;
                    try {
                        if (!steps.MoveNext()) break;
                        wait = steps.Current;
                    } catch (Exception error) {
                        Debug.LogException(error);
                        Application.Quit(1);
                        yield break;
                    }
                    yield return wait;
                }
            } finally { ((IDisposable)steps).Dispose(); }

            if (!complete) {
                Debug.LogError(Prefix + "interrupted");
                Application.Quit(1);
                yield break;
            }
            Debug.Log(Prefix + "complete");
            Application.Quit(0);
#else
            yield break;
#endif
        }
    }
}

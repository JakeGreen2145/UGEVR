using System;
using System.Collections;
using UnityEngine;

namespace UGEVR.Examples
{
    // Only attached to the persistent scene of the private player.
    public sealed class RigPlayer : MonoBehaviour
    {
        IEnumerator Start()
        {
#if ENABLE_MONO && !ENABLE_IL2CPP && !UNITY_EDITOR
            if (Array.FindAll(Environment.GetCommandLineArgs(), a => a == "-ugevrRigProbe").Length != 1)
                yield break;
            var probe = GetComponent<RigProbe>();
            if (probe == null || Application.platform != RuntimePlatform.WindowsPlayer ||
                IntPtr.Size != 8 || Application.unityVersion != "2019.4.31f1" || Type.GetType("Mono.Runtime") == null) {
                Application.Quit(1);
                yield break;
            }

            bool complete = false;
            var run = probe.RunOnce(message => {
                complete = message == "probe complete";
                Debug.Log("UGEVR_RIG " + message);
            });
            try {
                while (true) {
                    object wait;
                    try {
                        if (!run.MoveNext()) break;
                        wait = run.Current;
                    } catch (Exception error) {
                        Debug.LogException(error);
                        Application.Quit(1);
                        yield break;
                    }
                    yield return wait;
                }
            } finally { ((IDisposable)run).Dispose(); }
            Application.Quit(complete ? 0 : 1);
#else
            yield break;
#endif
        }
    }
}

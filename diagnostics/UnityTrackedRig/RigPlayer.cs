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
#if !UNITY_EDITOR && (ENABLE_MONO != ENABLE_IL2CPP)
            var args = Environment.GetCommandLineArgs();
#if ENABLE_IL2CPP
            const string selected = "-ugevrIl2CppRigProbe", other = "-ugevrRigProbe";
#else
            const string selected = "-ugevrRigProbe", other = "-ugevrIl2CppRigProbe";
#endif
            if (Array.FindAll(args, a => a == selected).Length != 1 || Array.IndexOf(args, other) >= 0)
                yield break;
            var probe = GetComponent<RigProbe>();
#if ENABLE_MONO
            if (Type.GetType("Mono.Runtime") == null) {
                Application.Quit(1);
                yield break;
            }
#endif
            if (probe == null || Application.platform != RuntimePlatform.WindowsPlayer ||
                IntPtr.Size != 8 || Application.unityVersion != "2019.4.31f1") {
                Application.Quit(1);
                yield break;
            }

#if ENABLE_IL2CPP
            Debug.Log("UGEVR_RIG backend=il2cpp windows=x64 unity=2019.4.31f1");
#endif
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

using System;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;
using Ugevr;
using Scheduler = Ugevr.UnityD3D12Scheduler;

public sealed class FixtureEntry : MonoBehaviour
{
    bool finished;
    Stopwatch deadline;

    void Awake()
    {
        var args = Environment.GetCommandLineArgs();
        if (Array.IndexOf(args, "-ugevr-d3d12-openvr") >= 0 ||
            Array.IndexOf(args, "-ugevr-d3d12-allocate") < 0)
        {
            End("REFUSED peer and consumer retirement are unverified", 2);
            return;
        }
        if (Application.unityVersion != "6000.0.64f1" || Application.isEditor || IntPtr.Size != 8 ||
            Type.GetType("Mono.Runtime") == null || Application.platform != RuntimePlatform.WindowsPlayer ||
            GraphicsSettings.currentRenderPipeline != null ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
        {
            End("REFUSED expected Unity 6000.0.64f1 Mono Built-in D3D12 Windows player", 2);
            return;
        }
        UnityD3D12OpenVRFixtureHost.EnrollIssuer();
        deadline = Stopwatch.StartNew();
    }

    void Update()
    {
        if (finished) return;
        try
        {
            if (deadline.Elapsed.TotalSeconds >= 10)
            {
                End("REFUSED v7 device activation deadline", 2);
                return;
            }
            var status = Scheduler.Read();
            if (status.Generation == 0 || status.Result != Scheduler.Result.Ready) return;
            using (var textures = UnityD3D12FixtureTextures.Allocate(status.Generation))
            {
                if (textures == null)
                {
                    End("REFUSED v7 allocation or state receipt unavailable", 2);
                    return;
                }
                if (!Scheduler.TryDrain(true))
                {
                    End("REFUSED renderer shutdown evidence unavailable", 2);
                    return;
                }
            }
            End("ALLOCATION_ONLY four 64x64 RGBA8 ALLOW_RENDER_TARGET inputs=RENDER_TARGET outputs=COPY_SOURCE; OpenVR uncalled", 0);
        }
        catch (Exception error) { End("REFUSED " + error.GetType().Name, 2); }
    }

    void End(string message, int code)
    {
        finished = true;
        UnityEngine.Debug.Log("UGEVR_D3D12_FIXTURE " + message);
        Application.Quit(code);
    }
}

// Desktop CLR only. Use the real StartupCamera and UgevrCamera.dll with
// UnityIl2Cpp/Offline.cs. Model the render owner's two route checks.
using System;
using System.Threading;
using Ugevr;
using Ugevr.Il2Cpp;
using UnityEngine;

namespace UnityEngine.Rendering
{
    static class GraphicsSettings { internal static object currentRenderPipeline { get { return null; } } }
    class CommandBuffer { public void IssuePluginEventAndData(IntPtr cb, int ticket, IntPtr data) {} }
}
namespace UnityEngine
{
    static class Graphics { public static void ExecuteCommandBuffer(Rendering.CommandBuffer buffer) {} }
}
namespace Ugevr
{
    static class CameraLifetime
    {
        internal static bool DesktopCandidate(Camera camera) { return camera.isActiveAndEnabled && camera.gameObject.scene.isLoaded; }
    }
    static class OpenXRD3D11Host { internal struct Status {} }
    static class OpenXRD3D11Scheduler { internal enum Pass { Submitted } }
    static class OpenXRD3D11Handoff { internal struct Frame {} }

    sealed class OpenXRBuiltInOwner
    {
        readonly Func<bool> exclusive;
        internal static Action duringEyes;
        internal static int submissions, drains;
        internal OpenXRD3D11Handoff.Frame LastScheduled { get { return new OpenXRD3D11Handoff.Frame(); } }

        internal OpenXRBuiltInOwner(string loader, Func<bool> check, double scale, bool tilt)
        {
            exclusive = check;
            if (!exclusive()) throw new Exception("Invalid route at construction");
        }
        internal OpenXRD3D11Scheduler.Pass Pump(Camera camera)
        {
            if (!exclusive()) throw new InvalidOperationException("No selection");
            if (duringEyes != null) duringEyes();
            if (!exclusive()) throw new InvalidOperationException("Lost selection");
            ++submissions;
            return OpenXRD3D11Scheduler.Pass.Submitted;
        }
        internal bool Read(out OpenXRD3D11Host.Status status)
        {
            status = new OpenXRD3D11Host.Status();
            return true;
        }
        internal bool TryDrain() { ++drains; return true; }
    }
}

static class StereoOffline
{
    static Camera Make()
    {
        Camera c = new GameObject("source").AddComponent<Camera>();
        c.transform.rotation = Quaternion.Euler(0, 90, 0);
        return c; // Same ID, scene and pose every time.
    }

    static void Refused(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Unexpected acceptance");
    }

    static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception e) { Console.Error.WriteLine(args[0] + ": " + e); return 1; }
    }

    static void Run(string[] args)
    {
        StartupCamera.Boot();
        Camera source = Make();
        Offline.owner.LateUpdate();
        if (args[0] == "initial")
        {
            Make();
            Refused(delegate { new CooperativeStereo("offline"); });
            StartupCamera.Disable();
            return;
        }
        var route = new CooperativeStereo("offline");
        Action pump = delegate { OpenXRD3D11Handoff.Frame f; route.Pump(out f); };
        Exception failure = null;
        var worker = new Thread(delegate()
        {
            try
            {
                Refused(pump);
                Refused(delegate { route.TryDrain(); });
                Refused(delegate { OpenXRD3D11Host.Status status; route.Read(out status); });
            }
            catch (Exception e) { failure = e; }
        });
        worker.Start();
        worker.Join();
        if (failure != null) throw failure;
        pump();
        Refused(pump);
        source.transform.position = new Vector3(1, 0, 0);
        Offline.owner.LateUpdate();
        pump();
        source.transform.position = new Vector3(0, 0, 0);
        Offline.owner.LateUpdate();
        switch (args[0])
        {
            case "before": Make(); break;
            case "scene":
                UnityEngine.SceneManagement.SceneManager.active.handle++;
                Offline.owner.LateUpdate();
                break;
            case "during": OpenXRBuiltInOwner.duringEyes = delegate { Make(); }; break;
            case "destroyed": OpenXRBuiltInOwner.duringEyes = delegate { source.dead = true; }; break;
            case "pose": OpenXRBuiltInOwner.duringEyes = delegate { source.transform.position = new Vector3(0, 1, 0); }; break;
            case "republish": OpenXRBuiltInOwner.duringEyes = Offline.owner.LateUpdate; break;
            case "disable": OpenXRBuiltInOwner.duringEyes = StartupCamera.Disable; break;
            case "stop":
                OpenXRBuiltInOwner.duringEyes = delegate
                {
                    if (route.TryDrain()) throw new Exception("Nested drain accepted");
                };
                break;
            default: throw new ArgumentException();
        }
        Refused(pump);
        if (OpenXRBuiltInOwner.submissions != 2 || OpenXRBuiltInOwner.drains != 0 ||
            !route.TryDrain() || OpenXRBuiltInOwner.drains != 1)
            throw new Exception("Unexpected submission or drain");
        StartupCamera.Disable();
        Refused(pump);
    }
}

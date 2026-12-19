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
        internal static int submissions, drains, owners;
        internal static Camera submitted;
        internal static bool delayDrain;
        internal bool Stopping { get; private set; }
        internal OpenXRD3D11Handoff.Frame LastScheduled { get { return new OpenXRD3D11Handoff.Frame(); } }

        internal OpenXRBuiltInOwner(string loader, Func<bool> check, double scale, bool tilt)
        {
            ++owners;
            exclusive = check;
            if (!exclusive()) throw new Exception("Invalid route at construction");
        }
        internal OpenXRD3D11Scheduler.Pass Pump(Camera camera)
        {
            if (!exclusive()) throw new InvalidOperationException("No selection");
            if (duringEyes != null) duringEyes();
            if (!exclusive())
            {
                Stopping = true;
                throw new InvalidOperationException("Lost selection");
            }
            submitted = camera;
            ++submissions;
            return OpenXRD3D11Scheduler.Pass.Submitted;
        }
        internal bool Read(out OpenXRD3D11Host.Status status)
        {
            status = new OpenXRD3D11Host.Status();
            return true;
        }
        internal bool TryDrain()
        {
            if (delayDrain) return false;
            ++drains;
            return true;
        }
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

    static void CheckDesktops(Camera retired, Camera replacement)
    {
        if (retired.enabled || !replacement.enabled || !ReferenceEquals(Camera.main, replacement) ||
            !retired.transform.position.Equals(new Vector3()) ||
            !replacement.transform.position.Equals(new Vector3()) ||
            !retired.transform.rotation.Equals(Quaternion.Euler(0, 90, 0)) ||
            !replacement.transform.rotation.Equals(Quaternion.Euler(0, 90, 0)))
            throw new Exception("Lost desktop state");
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
                Refused(delegate { route.TryReacquire(source); });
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
            case "replace":
            case "destroy-replace":
            case "gap":
                if (!ReferenceEquals(OpenXRBuiltInOwner.submitted, source)) throw new Exception("Wrong first source");
                source.enabled = false;
                if (args[0] == "gap")
                {
                    Offline.owner.LateUpdate();
                    Refused(pump);
                }
                if (args[0] == "destroy-replace") source.dead = true;
                var replacement = Make();
                if (route.TryReacquire(replacement)) throw new Exception("Unpublished replacement");
                Offline.owner.LateUpdate();
                if (source.dead)
                {
                    if (route.TryReacquire(replacement)) throw new Exception("Destruction sample");
                    Refused(pump);
                    Offline.owner.LateUpdate();
                }
                Refused(pump);
                replacement.transform.position = new Vector3(1, 0, 0);
                if (route.TryReacquire(replacement)) throw new Exception("Stale replacement pose");
                replacement.transform.position = new Vector3(0, 0, 0);
                if (route.TryReacquire(source) || !route.TryReacquire(replacement) ||
                    route.TryReacquire(replacement)) throw new Exception("Wrong selection");
                for (int i = 0; i < 4; ++i)
                {
                    pump();
                    Refused(pump);
                    if (!ReferenceEquals(OpenXRBuiltInOwner.submitted, replacement)) throw new Exception("Wrong replacement");
                    CheckDesktops(source, replacement);
                    Offline.owner.LateUpdate();
                }
                OpenXRBuiltInOwner.delayDrain = true;
                if (route.TryDrain()) throw new Exception("Premature drain acknowledgement");
                Refused(pump);
                Camera pending = Make();
                Offline.owner.LateUpdate();
                if (route.TryReacquire(pending)) throw new Exception("Transfer during drain");
                Camera.selected = replacement;
                OpenXRBuiltInOwner.delayDrain = false;
                if (OpenXRBuiltInOwner.submissions != 6 || OpenXRBuiltInOwner.owners != 1 ||
                    !route.TryDrain() || OpenXRBuiltInOwner.drains != 1) throw new Exception("Replacement drain");
                CheckDesktops(source, replacement);
                Camera after = Make();
                Offline.owner.LateUpdate();
                if (route.TryReacquire(after)) throw new Exception("Reopened drained route");
                Refused(pump);
                StartupCamera.Disable();
                return;
            case "nested":
                OpenXRBuiltInOwner.duringEyes = delegate
                {
                    Camera other = Make();
                    Offline.owner.LateUpdate();
                    if (route.TryReacquire(other)) throw new Exception("Mid-pair transfer");
                };
                break;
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
        if (args[0] == "nested" && route.TryReacquire(Camera.main)) throw new Exception("Reopened failed owner");
        if (OpenXRBuiltInOwner.submissions != 2 || OpenXRBuiltInOwner.drains != 0 ||
            !route.TryDrain() || OpenXRBuiltInOwner.drains != 1)
            throw new Exception("Unexpected submission or drain");
        StartupCamera.Disable();
        Refused(pump);
    }
}

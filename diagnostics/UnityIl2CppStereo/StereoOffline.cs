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
    sealed class OpenXRD3D11Host
    {
        internal enum Phase { Running, Drained }
        internal enum Outcome { Skipped }
        internal struct Status
        {
            internal Phase State;
            internal Outcome LastOutcome;
            internal ulong Generation, Finished;
            internal int Tick, DestroyColor, DestroySpace, DestroySession, DestroyInstance;
        }
        internal bool acceptStale;
        internal int attempts;
        internal Status boundary = new Status { State = Phase.Running, Generation = 2, Tick = 4,
            Finished = 3, LastOutcome = Outcome.Skipped };
        internal bool Read(out Status status) { status = boundary; return true; }
        internal bool Skip(Action issue, OpenXRD3D11Handoff.Frame frame)
        {
            if (frame.Generation != 1 || frame.Number != 4 || frame.DisplayTime != 33333333)
                throw new Exception("Stale control must change only generation");
            ++attempts;
            if (acceptStale) issue();
            return acceptStale;
        }
    }

    internal sealed partial class OpenXRD3D11Scheduler
    {
        internal enum Pass { Submitted, Refused }
        internal readonly OpenXRD3D11Host host = new OpenXRD3D11Host();
    }

    internal sealed partial class OpenXRBuiltInOwner
    {
        internal readonly OpenXRD3D11Scheduler scheduler = new OpenXRD3D11Scheduler();
        internal readonly TrackingOrigin origin = new TrackingOrigin();
        internal ulong calibratedGeneration;
        partial void CapturePose(OpenXRStereo pair);
        internal void Observe(OpenXRStereo pair) { CapturePose(pair); }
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

    static OpenXRStereo Pair(int period, ulong generation, float left, float right)
    {
        var eye = new OpenXRD3D11Handoff.Eye { Qw = 1, AngleLeft = -.7f, AngleRight = .7f,
            AngleDown = -.7f, AngleUp = .7f, X = left - .032f };
        var prediction = new OpenXRD3D11Handoff.Prediction { Left = eye, Width = 256, Height = 256 };
        eye.X = right + .032f;
        prediction.Right = eye;
        prediction.Id = new OpenXRD3D11Handoff.Frame { Number = (ulong)period + 1,
            DisplayTime = period * 11111111L, Generation = generation };
        return new OpenXRStereo(prediction);
    }

    static void LocalChange()
    {
        var owner = new OpenXRBuiltInOwner("offline", delegate { return true; }, 1, true);
        var host = owner.scheduler.host;
        var proof = OpenXRBuiltInOwner.Local = new LocalProof();
        var first = Pair(1, 1, 0, 0);
        owner.origin.Recenter("true", first.Head);
        owner.calibratedGeneration = 1;
        owner.Observe(first);
        var next = Pair(3, 2, .125f, .125f);
        Refused(delegate { owner.Observe(next); });
        owner.calibratedGeneration = 2;
        Refused(delegate { owner.Observe(next); });
        owner.origin.Recenter("true", next.Head);
        Refused(delegate { owner.Observe(Pair(2, 2, .125f, .125f)); });
        Refused(delegate { owner.Observe(Pair(3, 1, .125f, .125f)); });
        Refused(delegate { owner.Observe(Pair(3, 2, .125f, 0)); });
        Refused(delegate { owner.Observe(Pair(3, 2, .13f, .12f)); });
        host.boundary.Finished = 2;
        Refused(delegate { owner.Observe(next); });
        host.boundary.Finished = 3;
        host.acceptStale = true;
        Refused(delegate { owner.Observe(next); });
        if (proof.Observed != 1 || host.attempts != 1) throw new Exception("Bad LOCAL refusal");
        host.acceptStale = false;
        for (int period = 3; period <= 9; ++period) owner.Observe(Pair(period, 2, .125f, .125f));
        Refused(delegate { owner.Observe(Pair(10, 2, .125f, .125f)); });
        if (proof.Observed != 8 || host.attempts != 2 || !owner.TryDrain() || OpenXRBuiltInOwner.drains != 1)
            throw new Exception("Bad LOCAL sequence");
        var drained = new OpenXRD3D11Host.Status { State = OpenXRD3D11Host.Phase.Drained, Tick = 11,
            Finished = 11, LastOutcome = OpenXRD3D11Host.Outcome.Skipped,
            DestroyColor = 0, DestroySpace = 0, DestroySession = 0, DestroyInstance = 0 };
        proof.VerifyDrain(drained, 1, 1);
        Refused(delegate { proof.VerifyDrain(drained, 2, 1); });
        Refused(delegate { proof.VerifyDrain(drained, 1, 0); });
        drained.Tick = 10;
        Refused(delegate { proof.VerifyDrain(drained, 1, 1); });
        drained.Tick = 11;
        drained.DestroySpace = -1;
        Refused(delegate { proof.VerifyDrain(drained, 1, 1); });
    }

    static void PreRender()
    {
        var target = new Camera();
        var other = new Camera(); // Same simulated instance ID, distinct reference.
        var proof = new RenderWindow(target);
        foreach (var camera in new[] { other, target })
        {
            proof.Begin(camera, 42, 8, true);
            proof.Observe(camera, 42, 8, false);
            proof.Observe(camera, 42, 8, true);
            if (proof.End() != "witness=1 observed=1 accepted=" + (ReferenceEquals(camera, target) ? 1 : 0))
                throw new Exception("Wrong pre-render filter");
        }
        proof.Begin(target, 42, 9, false);
        proof.Observe(target, 42, 9, true);
        if (proof.End() != "witness=1 observed=0 accepted=0") throw new Exception("Unexpected delivery");
        proof.Observe(target, 42, 9, false);
        Refused(delegate { proof.Begin(target, 42, 10, false); });
        foreach (string fault in new[] { "alias", "id", "frame", "duplicate", "missing", "witness", "late" })
        {
            var bad = new RenderWindow(target);
            bad.Begin(target, 42, 8, fault != "late");
            if (fault != "witness") bad.Observe(target, 42, 8, true);
            if (fault != "missing") bad.Observe(fault == "alias" ? other : target,
                fault == "id" ? 43 : 42, fault == "frame" ? 7 : 8, false);
            if (fault == "duplicate") bad.Observe(target, 42, 8, false);
            Refused(delegate { bad.End(); });
        }
    }

    static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception e) { Console.Error.WriteLine(args[0] + ": " + e); return 1; }
    }

    static void Run(string[] args)
    {
        if (args[0] == "prerender") { PreRender(); return; }
        if (args[0] == "local") { LocalChange(); return; }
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
        int generation = 1;
        Action pump = delegate
        {
            OpenXRD3D11Handoff.Frame f;
            if (route.Pump(generation, out f) == OpenXRD3D11Scheduler.Pass.Refused)
                throw new InvalidOperationException("Stale camera callback");
        };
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
            case "unload":
                var handoff = new SceneHandoff(route, source, generation);
                int next = ++UnityEngine.SceneManagement.SceneManager.active.handle;
                Refused(delegate { handoff.VerifyGap(next); });
                source.dead = true;
                handoff.RequireRefused();
                Offline.owner.LateUpdate();
                Refused(delegate { handoff.VerifyGap(handoff.OldScene); });
                handoff.VerifyGap(next);
                var fresh = Make(); // Same instance ID as the destroyed camera.
                Refused(delegate { handoff.Resume(fresh, next); });
                Offline.owner.LateUpdate();
                Refused(delegate { handoff.Resume(fresh, next + 1); });
                handoff.Resume(fresh, next);
                generation = 2;
                for (int i = 0; i < 4; ++i)
                {
                    handoff.RequireRefused();
                    pump();
                    if (!ReferenceEquals(fresh, OpenXRBuiltInOwner.submitted))
                        throw new Exception("Wrong scene camera");
                    Offline.owner.LateUpdate();
                }
                if (OpenXRBuiltInOwner.submissions != 6 || OpenXRBuiltInOwner.owners != 1 ||
                    !route.TryDrain() || OpenXRBuiltInOwner.drains != 1) throw new Exception("Scene drain");
                handoff.RequireRefused();
                Refused(pump);
                StartupCamera.Disable();
                Offline.owner.LateUpdate();
                Snapshot drained;
                if (StartupCamera.Read(out drained)) throw new Exception("Late callback republished after disable");
                return;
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
                generation = 2;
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

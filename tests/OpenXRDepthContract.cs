using System;
using System.Runtime.InteropServices;
using UnityEngine;
using Ugevr;
using Host = Ugevr.OpenXRD3D11Host;
using Pass = Ugevr.OpenXRD3D11Scheduler.Pass;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace UnityEngine
{
    static class Debug
    {
        public static void Log(string message) { Console.WriteLine(message); }
    }

    public partial class RenderTexture
    {
        public IntPtr depthPointer;
        public IntPtr GetNativeDepthBufferPtr() { return depthPointer; }
    }
}

static class DepthContract
{
    const string Library = "UgevrTestFixture.dll";
    static readonly string Loader = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "openxr_loader.dll");
    [DllImport(Library)] static extern void SetupDepth(string mode);
    [DllImport(Library)] internal static extern IntPtr TextureFor(int index, out IntPtr depth);
    [DllImport(Library)] static extern void DrawEye(int index, uint[] color, uint[] depth);
    [DllImport(Library)] static extern void VerifyDepth(string expected, uint retained);
    [DllImport(Library)] static extern void FinishDepth();

    static void Check(bool result, string label)
    {
        if (!result) throw new Exception(label);
    }

    // Stand in for Unity rasterization only. Project an oblique plane in game units
    // using the actual camera positions and off-axis clip bounds supplied by the owner.
    static void Rasterize(Camera camera)
    {
        int index = RenderTexture.allocated.IndexOf(camera.targetTexture) - 1;
        var p = camera.projectionMatrix;
        var pixels = new uint[13 * 7];
        var depth = new uint[pixels.Length];
        for (int y = 0; y < 7; ++y)
        for (int x = 0; x < 13; ++x)
        {
            double left = p.l + (p.r - p.l) * (x + .5) / 13;
            double top = p.t + (p.b - p.t) * (y + .5) / 7;
            double distance = (8 - .5 * camera.transform.position.x) * p.n / (2 * p.n + left * .5 + top * .25);
            double z = p.f / (p.f - p.n) * (1 - p.n / distance);
            if (SystemInfo.usesReversedZBuffer) z = 1 - z;
            depth[13 * y + x] = (uint)Math.Round(z * 16777215);
            pixels[13 * y + x] = 0xff000000u | (uint)(index << 20 | y << 12 | x << 8) | (uint)Math.Round(distance * 16);
        }
        DrawEye(index, pixels, depth);
    }

    static void Run(string mode, string expected, Host.Outcome outcome, bool failed = false)
    {
        Console.WriteLine(mode);
        SetupDepth(mode);
        SystemInfo.usesReversedZBuffer = mode != "forward" && mode != "float-typed";
        RenderTexture.allocated.Clear();
        var source = new GameObject("desktop").AddComponent<Camera>();
        source.nearClipPlane = .5f;
        source.farClipPlane = 24;
        Camera.during = Rasterize;
        var owner = new OpenXRBuiltInOwner(Loader, () => true, 2, true);
        Check(owner.Pump(source) == Pass.Tick, "initial tick");
        if (mode != "create" && mode != "bad-table")
        {
            if (mode == "stale")
            {
                Camera.during = eye => eye.targetTexture.depthPointer = IntPtr.Zero;
                try { owner.Pump(source); throw new Exception("accepted replaced depth"); }
                catch (InvalidOperationException ex) { Check(ex.Message.Contains("attachments changed"), "stale refusal"); }
            }
            else Check(owner.Pump(source) == Pass.Submitted, "scheduled pair");
        }
        Host.Status status;
        Check(owner.Read(out status) && status.LastOutcome == outcome &&
            (status.State == Host.Phase.Failed) == failed, mode + " status " + status);
        Check(!owner.TryDrain(), "wait for drain");
        if (mode == "destroy" || mode.EndsWith("-fault") || mode == "cascade")
        {
            Check(owner.Read(out status) && status.State == Host.Phase.CleanupFailed, "terminal cleanup refusal");
            if (mode == "cascade")
                Check(status.LastOutcome == Host.Outcome.WriteFailed && status.Failure == -1 &&
                    Marshal.PtrToStringAnsi(status.FailedCall) == "xrEndFrame" &&
                    status.RequiredRestart == Host.Restart.Instance && status.DestroyColor == -1 &&
                    status.DestroySession == -1 && status.DestroySpace == 0 && status.DestroyInstance == 0,
                    "write, secondary end error and destruction failures");
            try { owner.TryDrain(); throw new Exception("accepted depth destroy failure"); }
            catch (InvalidOperationException ex) {
                Check(ex.Message.Contains("depth destruction") &&
                    (mode != "cascade" || ex.Message.Contains("Result=-1 color=-1")), "destroy failure");
            }
            Check(!owner.Drained && RenderTexture.allocated.TrueForAll(t => t.IsCreated()), "withhold owner release");
        }
        else Check(owner.TryDrain() && RenderTexture.allocated.TrueForAll(t => !t.IsCreated()), "verified drain");
        VerifyDepth(expected, 0);
        FinishDepth();
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void Event(int ticket, IntPtr token);

    static void QueueChecks()
    {
        SetupDepth("queue");
        IntPtr dl, dr;
        IntPtr l = TextureFor(1, out dl), r = TextureFor(2, out dr);
        var host = new Host(Loader, l, 28);
        Action pending = null;
        Host.Issue issue = (callback, ticket, token) => {
            var render = (Event)Marshal.GetDelegateForFunctionPointer(callback, typeof(Event));
            pending = () => render(ticket, token);
        };
        Check(host.Tick(issue), "queue tick");
        pending();
        Prediction p;
        Check(host.Take(out p), "queue prediction");
        var stale = p.Id;
        ++stale.Generation;
        Check(!host.SubmitDepth(issue, stale, l, r, dl, dr, .25f, 12, true), "stale generation");
        stale = p.Id;
        ++stale.DisplayTime;
        Check(!host.SubmitDepth(issue, stale, l, r, dl, dr, .25f, 12, true), "wrong display time");
        Check(!host.Submit(issue, p.Id, l, r, true), "missing depth");
        Check(!host.SubmitDepth(issue, p.Id, l, r, dl, dl, .25f, 12, true), "aliased depth");
        Check(!host.SubmitDepth(issue, p.Id, l, r, dl, dr, .25f, Single.NaN, true), "nonfinite clip");
        Check(host.SubmitDepth(issue, p.Id, l, r, dl, dr, .25f, 12, true), "valid pair");
        var late = pending;
        VerifyDepth("CDPPWL", 1);
        Check(host.Stop(issue), "stop request");
        late();
        VerifyDepth("", 1);
        pending();
        host.VerifyDepthDrain();
        Check(host.Release(), "released");
        late();
        VerifyDepth("sZABSI", 0);
        FinishDepth();
    }

    static void Main(string[] args)
    {
        // Each failed destruction retains the sole host slot until process exit.
        if (args.Length == 2)
        {
            if (args[1] == "cascade") Run("cascade", "CDPPWLAwadrRsZABSI", Host.Outcome.WriteFailed, true);
            else Run(args[1], "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
            return;
        }
        if (args.Length == 0)
        {
            Run("default", "CPPWLAwREPWLsABSI", Host.Outcome.Submitted);
            return;
        }
        QueueChecks();
        Run("unavailable", "CPPWLAwREPWLsABSI", Host.Outcome.Submitted);
        Run("format", "CPPWLAwREPWLsABSI", Host.Outcome.Submitted);
        Run("reverse", "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
        Run("forward", "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
        foreach (var mode in new[] { "float", "float-typed", "float-stencil", "float-stencil-typed" })
            Run(mode, "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
        Run("create", "CDABSI", Host.Outcome.Inactive, true);
        Run("bad-table", "CDPZABSI", Host.Outcome.Inactive, true);
        Run("acquire", "CDPPWLAwaRsZABSI", Host.Outcome.AcquireFailed, true);
        Run("timeout", "CDPPWLAwaddrRsPWLsZABSI", Host.Outcome.Timeout);
        Run("exhausted", "CDPPWLAwaddRsZABSI", Host.Outcome.Timeout, true);
        Run("pending", "CDPPWLAwadrRsZABSI", Host.Outcome.LossPending, true);
        Run("loss", "CDPPWLAwadZABSI", Host.Outcome.ImageWaitFailed, true);
        Run("release", "CDPPWLAwadrRsZABSI", Host.Outcome.ReleaseFailed, true);
        Run("invalid-index", "CDPPWLAwadrRsZABSI", Host.Outcome.WriteFailed, true);
        Run("wrong-size", "CDPPWLAwadrRsZABSI", Host.Outcome.WriteFailed, true);
        Run("stale", "CDPPWLsPWLsZABSI", Host.Outcome.Skipped);
        Run("destroy", "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
        Console.WriteLine("OpenXR matched D24 stereo passed through the packaged host on CPU WARP.");
    }
}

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
    [DllImport(Library)] static extern void DrawCutoff(int index, float eyeX, float left, float right,
        float bottom, float top, float near, float far, int reversed);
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
        Rasterize(camera, 4, 2);
    }

    static void Rasterize(Camera camera, double planeUnits, double unitsPerMeter)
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
            double distance = (planeUnits - .25 * camera.transform.position.x) * p.n / (p.n + left * .25 + top * .125);
            double z = p.f / (p.f - p.n) * (1 - p.n / distance);
            if (SystemInfo.usesReversedZBuffer) z = 1 - z;
            depth[13 * y + x] = (uint)Math.Round(z * 16777215);
            pixels[13 * y + x] = 0xff000000u | (uint)(index << 20 | y << 12 | x << 8) | (uint)Math.Round(distance * 32 / unitsPerMeter);
        }
        DrawEye(index, pixels, depth);
    }

    // Compose the existing near-limit scope with the depth owner in the
    // fixture only. Standalone OpenXR does not load OpenVR profile settings.
    static void Cutoff(bool reverse)
    {
        SetupDepth(reverse ? "cutoff-reversed" : "cutoff-forward");
        SystemInfo.usesReversedZBuffer = reverse;
        RenderTexture.allocated.Clear();
        var source = new GameObject("desktop").AddComponent<Camera>();
        source.nearClipPlane = 1;
        source.farClipPlane = 24;
        const double units = 2;
        var owner = new OpenXRBuiltInOwner(Loader, () => true, units, true);
        Check(owner.Pump(source) == Pass.Tick, "cutoff initial tick");
        var active = RenderTexture.active;
        int draws = 0;
        Camera.during = eye => {
            var p = eye.projectionMatrix;
            int index = RenderTexture.allocated.IndexOf(eye.targetTexture) - 1;
            Check(index == draws % 2 && eye.nearClipPlane == p.n && p.n == source.nearClipPlane &&
                eye.farClipPlane == p.f && p.f == 24, "cutoff projection and camera clips");
            ++draws;
            DrawCutoff(index, eye.transform.position.x, p.l, p.r, p.b, p.t, p.n, p.f, reverse ? 1 : 0);
            if (draws == 6) throw new InvalidOperationException("injected right eye failure");
        };
        string original = Environment.GetEnvironmentVariable(EyeClipLimit.EnvironmentKey);
        float limit;
        try
        {
            Environment.SetEnvironmentVariable(EyeClipLimit.EnvironmentKey, "0.25");
            string report;
            limit = EyeClipLimit.Select(true, false, .1f, out report);
            Check(limit == .25f && report == "0.25", "profile near limit takes precedence");
        }
        finally { Environment.SetEnvironmentVariable(EyeClipLimit.EnvironmentKey, original); }
        Check(owner.Pump(source) == Pass.Submitted && draws == 2, "original near plane");
        for (int attempt = 0; attempt < 2; ++attempt)
        {
            try
            {
                using (var scope = new EyeNearClipScope(source, limit, units))
                {
                    scope.Apply();
                    Check(source.nearClipPlane == .5f, "quarter metre in game units");
                    Check(owner.Pump(source) == Pass.Submitted && attempt == 0, "adjusted near plane");
                }
            }
            catch (InvalidOperationException ex)
            {
                if (attempt != 1 || ex.Message != "injected right eye failure") throw;
            }
            Check(source.nearClipPlane == 1 && source.farClipPlane == 24 && RenderTexture.active == active &&
                Camera.onPreRender == null && draws == 4 + 2 * attempt, "restore after cutoff pass");
        }
        Check(owner.Stopping && owner.Submitted == 2 && !owner.TryDrain() && owner.TryDrain() &&
            RenderTexture.allocated.TrueForAll(t => !t.IsCreated()), "discard failed cutoff pair and drain");
        VerifyDepth("CDPPWLAwadrREPWLAwadrREPWLsPWLsZABSI", 0);
        FinishDepth();
        Console.WriteLine("Near cutoff and failure restoration passed, reversed=" + reverse);
    }

    // Same owner, texture lease and prediction stream. Move the plane and
    // change both clip distances, with one rejected prediction in between.
    static void Reclip(bool reverse)
    {
        SetupDepth(reverse ? "reclip" : "reclip-forward");
        SystemInfo.usesReversedZBuffer = reverse;
        RenderTexture.allocated.Clear();
        var source = new GameObject("desktop").AddComponent<Camera>();
        const double scale = .5;
        source.nearClipPlane = .125f;
        source.farClipPlane = 6;
        var owner = new OpenXRBuiltInOwner(Loader, () => true, scale, true);
        Check(owner.Pump(source) == Pass.Tick, "initial calibration tick");
        Camera.during = eye => Rasterize(eye, 1, scale);
        Check(owner.Pump(source) == Pass.Submitted, "first calibrated pair");
        var first = owner.LastScheduled;
        source.nearClipPlane = .25f;
        source.farClipPlane = 4;
        int draws = 0;
        Camera.during = eye => {
            ++draws;
            // A third, deliberately distinct surface makes leaked writes from
            // this abandoned draw distinguishable from either accepted pair.
            Rasterize(eye, 1.25, scale);
            // Leave the explicit matrix and attachment pointers intact.
            if (reverse) eye.nearClipPlane = .125f;
        };
        Camera.afterPreRender = eye => {
            if (reverse) eye.nearClipPlane = .25f; // transient left-eye mismatch
            else if (draws == 2) eye.farClipPlane = 6; // late right-eye mismatch
        };
        try
        {
            Check(owner.Pump(source) == Pass.Skipped && draws == (reverse ? 1 : 2),
                "discard the whole prediction on private eye clip drift");
        }
        finally { Camera.afterPreRender = null; }
        Check(owner.LastScheduled.Equals(first) && owner.Skipped == 1 && owner.Submitted == 1 &&
            source.nearClipPlane == .25f && source.farClipPlane == 4 && Camera.onPreRender == null,
            "source and observer cleanup after clip refusal");
        Camera.during = eye => {
            Check(eye.nearClipPlane == .25f && eye.farClipPlane == 4, "fresh private clips");
            Rasterize(eye, .75, scale);
        };
        Check(owner.Pump(source) == Pass.Submitted && RenderTexture.allocated.Count == 3 &&
            owner.LastScheduled.Generation == first.Generation && owner.LastScheduled.Number > first.Number &&
            owner.LastScheduled.DisplayTime > first.DisplayTime && owner.Submitted == 2,
            "fresh pair reuses both targets");
        Check(!owner.TryDrain() && owner.TryDrain() && RenderTexture.allocated.TrueForAll(t => !t.IsCreated()),
            "recalibrated pair drained");
        VerifyDepth("CDPPWLAwadrREPWLsPWLAwadrREPWLsZABSI", 0);
        FinishDepth();
        Console.WriteLine("Recalibrated stereo after rejected private clips, reversed=" + reverse);
    }

    static void Run(string mode, string expected, Host.Outcome outcome, bool failed = false,
        string refusal = null, float near = .5f, float far = 24, double units = 2, bool replace = false,
        bool changeClips = false)
    {
        Console.WriteLine(mode);
        SetupDepth(mode);
        SystemInfo.usesReversedZBuffer = mode != "forward" && mode != "float-typed" && mode != "half-forward";
        RenderTexture.allocated.Clear();
        var source = new GameObject("desktop").AddComponent<Camera>();
        source.nearClipPlane = near;
        source.farClipPlane = far;
        Camera.during = Rasterize;
        if (mode == "half-forward" || mode == "double-reverse")
            Camera.during = eye => {
                int index = RenderTexture.allocated.IndexOf(eye.targetTexture) - 1;
                Check(Math.Abs(eye.transform.position.x - (index == 0 ? -.06 : .06)) < 1e-6 &&
                    eye.nearClipPlane == .5f && eye.farClipPlane == 24 &&
                    eye.projectionMatrix.n == .5f && eye.projectionMatrix.f == 24,
                    "60 mm IPD, two units per meter and original projection clips");
                Rasterize(eye);
            };
        var owner = new OpenXRBuiltInOwner(Loader, () => true, units, true);
        Check(owner.Pump(source) == Pass.Tick, "initial tick");
        if (refusal != null)
        {
            if (replace || changeClips)
                Check(owner.Pump(source) == Pass.Submitted, "first lease");
            if (changeClips)
            {
                source.nearClipPlane = near = 1;
                source.farClipPlane = far = 16;
            }
            if (replace)
            {
                var l = RenderTexture.allocated[1];
                var r = RenderTexture.allocated[2];
                IntPtr old = l.depthPointer;
                l.depthPointer = r.depthPointer;
                r.depthPointer = old;
            }
            Camera.during = eye => { throw new Exception("rendered a refused pair"); };
            try { owner.Pump(source); throw new Exception("accepted " + refusal); }
            catch (InvalidOperationException ex) { Check(ex.Message.Contains(refusal), ex.Message); }
            Check(owner.Stopping && source.nearClipPlane == near && source.farClipPlane == far,
                "refused pair must stop without editing camera clips");
        }
        else if (mode != "create" && mode != "bad-table")
        {
            if (mode == "stale" || mode == "flip")
            {
                int draws = 0;
                Camera.during = eye => {
                    ++draws;
                    if (mode == "flip") SystemInfo.usesReversedZBuffer = false;
                    else eye.targetTexture.depthPointer = IntPtr.Zero;
                };
                try { owner.Pump(source); throw new Exception("accepted changed depth"); }
                catch (InvalidOperationException ex) {
                    Check(draws == 1 && ex.Message.Contains("attachments changed"), "reject before second eye");
                }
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
        Check(!host.SubmitDepth(issue, p.Id, l, r, dl, dr, 12, .25f, true), "pre-swapped reversed clip");
        Check(!host.SubmitDepth(issue, p.Id, l, r, dl, dr, 0, 12, false), "zero near");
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

    // Keep the camera and startup check across retirement. Its new game-unit
    // clips describe the original metric range only with the new tracking units.
    static void RecoverScaledDepth(bool reverse)
    {
        var source = new GameObject("desktop").AddComponent<Camera>();
        source.nearClipPlane = .5f;
        source.farClipPlane = 24;
        SystemInfo.usesReversedZBuffer = reverse;
        ulong retiredGeneration = 0;
        for (int cycle = 0; cycle < 2; ++cycle)
        {
            bool fresh = cycle == 1;
            double units = fresh ? 4 : 2;
            SetupDepth((fresh ? "recovered-" : "original-") + (reverse ? "reversed" : "forward"));
            RenderTexture.allocated.Clear();
            var owner = new OpenXRBuiltInOwner(Loader, () => true, units, true);
            int draws = 0;
            Camera.during = eye => {
                Check(Math.Abs(eye.transform.position.x / units - (draws == 0 ? -.03 : .03)) < 1e-6 &&
                    eye.nearClipPlane == units * .25 && eye.farClipPlane == units * 12 &&
                    eye.projectionMatrix.n == eye.nearClipPlane && eye.projectionMatrix.f == eye.farClipPlane,
                    "unchanged physical IPD and camera projection");
                ++draws;
                Rasterize(eye, fresh ? 6 : 4, units);
            };
            Check(owner.Pump(source) == Pass.Tick && owner.Pump(source) == Pass.Submitted &&
                draws == 2 && owner.Submitted == 1, "one scaled pair per owner");
            var accepted = owner.LastScheduled;
            Check(accepted.Generation > retiredGeneration, "fresh host generation after retirement");
            retiredGeneration = accepted.Generation;
            if (!fresh)
            {
                source.nearClipPlane = 1;
                source.farClipPlane = 48;
                try { owner.Pump(source); throw new Exception("stale metric range accepted"); }
                catch (InvalidOperationException ex) {
                    Check(ex.Message.Contains("depth mismatch") && ex.Message.Contains("observed 0.5/24 m"),
                        ex.Message);
                }
                Check(owner.Stopping && owner.LastScheduled.Equals(accepted) && owner.Submitted == 1 &&
                    draws == 2 && Camera.onPreRender == null, "stale pair rejected before draw");
            }
            Check(!owner.TryDrain() && owner.TryDrain() && owner.Drained &&
                RenderTexture.allocated.TrueForAll(t => !t.IsCreated()) &&
                source.nearClipPlane == 1 && source.farClipPlane == 48,
                "retire targets without changing the game calibration");
            VerifyDepth(fresh ? "CDPPWLAwadrREPWLsZABSI" : "CDPPWLAwadrREPWLsPWLsZABSI", 0);
            FinishDepth();
        }
        Console.WriteLine("1.25 depth recovered after metric calibration change, " + (reverse ? "reversed" : "forward"));
    }

    static void MetricChecks(string[] args)
    {
        const string option = "-ugevrDepthCheck=0.25,12,reversed";
        if (args.Length == 3)
        {
            if (args[2] == "-ugevrDepthScale=1.25")
            {
                RecoverScaledDepth(args[1].EndsWith(",reversed"));
                return;
            }
            string mode = args[1].EndsWith(",forward") ? "half-forward" : "double-reverse";
            Run(mode, "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
            Run(mode, "CDPPWLAwadrREPWLsPWLsZABSI", Host.Outcome.Skipped,
                refusal:"generation changed", replace:true);
            Run(mode, "CDPPWLAwadrREPWLsPWLsZABSI", Host.Outcome.Skipped,
                refusal:"depth mismatch", changeClips:true);
            Run("format", "CPPWLsPWLsABSI", Host.Outcome.Skipped, refusal:"check unavailable");
            return;
        }
        if (args[1].EndsWith(",forward"))
        {
            Run("forward", "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
            return;
        }
        Check(OpenXRStartup.Loader(new[] {"player", "-ugevrOpenXR", Loader, "-ugevrDepth", option}) == Loader,
            "explicit metric option");
        const string factor = "-ugevrDepthScale=2";
        foreach (var invalid in new[] {
            new[] {"player", "-ugevrOpenXR", Loader, "-ugevrDepth", factor},
            new[] {"player", "-ugevrOpenXR", Loader, "-ugevrDepth", option, factor, factor},
            new[] {"player", "-ugevrDepth", option, factor},
            new[] {"player", "-ugevrOpenXR", Loader, "-ugevrDepth", factor,
                "-ugevrDepthCheck=1,200000000000000000000000000000000000000,reversed"},
            new[] {"player", "-ugevrDepth", option},
            new[] {"player", "-ugevrOpenXR", Loader, option},
            new[] {"player", "-ugevrOpenXR", Loader, "-ugevrDepth", option, option},
            new[] {"player", "-ugevrOpenXR", Loader, "-ugevrDepth", "-ugevrDepth", option} })
        {
            try { OpenXRStartup.Loader(invalid); throw new Exception("accepted unsupported depth options"); }
            catch (ArgumentException) {}
        }
        foreach (string bad in new[] { "", "0,12,reversed", "1,1,forward", "2,1,forward",
            "0.25,NaN,reversed", "0.25,Infinity,reversed", "0.25,12,auto", "0,25,12,reversed" })
        {
            try { DepthCorrespondence.Parse(new[] {"-ugevrDepth", "-ugevrDepthCheck=" + bad});
                throw new Exception("accepted invalid depth check " + bad); }
            catch (ArgumentException) {}
        }
        foreach (string bad in new[] {"", "-1", "0.4999", "2.001", "NaN", "Infinity", "1,1", "1e0"})
        {
            try { DepthCorrespondence.Parse(new[] {"-ugevrDepth", option, "-ugevrDepthScale=" + bad});
                throw new Exception("accepted invalid depth scale " + bad); }
            catch (ArgumentException) {}
        }
        var check = DepthCorrespondence.Parse(new[] {factor, "-ugevrDepth", option});
        Check(check.SubmittedNear == .5f && check.SubmittedFar == 24, "depth scale before check");
        IntPtr l = new IntPtr(1), r = new IntPtr(2), dl = new IntPtr(3), dr = new IntPtr(4);
        var id = new OpenXRD3D11Handoff.Frame { Generation = 1, Number = 4, DisplayTime = 100 };
        check.Bind(id, .25f, 12, true, l, r, dl, dr, 2);
        ++id.Number;
        ++id.DisplayTime;
        check.Bind(id, .25f, 12, true, l, r, dl, dr, 2);
        try { check.Bind(id, .25f, 12, true, l, r, dl, dr, 1); throw new Exception("accepted tracking scale drift"); }
        catch (InvalidOperationException ex) { Check(ex.Message.Contains("tracking scale changed"), ex.Message); }
        ++id.Generation;
        try { check.Bind(id, .25f, 12, true, l, r, dl, dr, 2); throw new Exception("accepted new generation"); }
        catch (InvalidOperationException ex) { Check(ex.Message.Contains("generation changed"), ex.Message); }
        var reset = DepthCorrespondence.Parse(args);
        reset.Bind(id, .25f, 12, true, l, r, dl, dr, 2);
        Check(reset.SubmittedNear == .25f && reset.SubmittedFar == 12, "new owner restores identity");

        Run("reverse", "CDPPWLAwadrREPWLsZABSI", Host.Outcome.Submitted);
        const string skipped = "CDPPWLsPWLsZABSI";
        Run("reverse", skipped, Host.Outcome.Skipped, refusal:"depth mismatch", near:.4f);
        Run("reverse", skipped, Host.Outcome.Skipped, refusal:"depth mismatch", far:25);
        Run("reverse", skipped, Host.Outcome.Skipped, refusal:"depth mismatch", units:1);
        Run("forward", skipped, Host.Outcome.Skipped, refusal:"depth mismatch");
        Run("flip", skipped, Host.Outcome.Skipped);
        Run("reverse", "CDPPWLAwadrREPWLsPWLsZABSI", Host.Outcome.Skipped,
            refusal:"generation changed", replace:true);
        Run("reverse", "CDPPWLAwadrREPWLsPWLsZABSI", Host.Outcome.Skipped,
            refusal:"depth mismatch", changeClips:true);
        foreach (var mode in new[] {"unavailable", "format"})
            Run(mode, "CPPWLsPWLsABSI", Host.Outcome.Skipped, refusal:"check unavailable");
        Console.WriteLine("Metric depth correspondence passed.");
    }

    static void Main(string[] args)
    {
        if (args.Length >= 2 && args[1].StartsWith("-ugevrDepthCheck="))
        {
            MetricChecks(args);
            return;
        }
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
        Cutoff(false);
        Cutoff(true);
        Reclip(true);
        Reclip(false);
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

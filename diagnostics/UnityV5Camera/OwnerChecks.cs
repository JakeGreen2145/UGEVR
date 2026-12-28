using System;
using Ugevr;
using UnityEngine;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace UnityEngine { static class Time { internal static int frameCount = 0; } }
namespace UnityEngine.Rendering
{
    static class GraphicsSettings { internal static object renderPipelineAsset { get { return null; } } }
}
namespace Ugevr
{
    // OpenXRBuiltInSurface imports this alias and has no Camera.current API.
    class OpenXRD3D11Scheduler {}
    sealed class SrpCoordinatorRuntimeHost
    {
        public bool Active { get { return false; } }
        public struct PairLease : IDisposable
        {
            public bool Active { get { return false; } }
            public void Dispose() {}
        }
        public struct EyeLease : IDisposable
        {
            public bool Active { get { return false; } }
            public void CommitLeftEyeIfAuthorized() {}
            public void Dispose() {}
        }
        public PairLease BeginPair(params object[] args) { throw new Exception("Unexpected SRP pair"); }
        public EyeLease BeginEye(params object[] args) { throw new Exception("Unexpected SRP eye"); }
    }
    class CameraCurrentScope : IDisposable
    {
        internal bool Conflict { get { return false; } }
        internal CameraCurrentScope(Camera camera, bool enabled) {}
        internal void Reset(Camera camera, bool enabled) {}
        internal void ReleaseReferences() {}
        internal void AllowUiCamera(Camera camera) {}
        internal void MarkRender(Camera camera) {}
        public void Dispose() {}
    }
}

class OwnerChecks : IV5StereoTransport, IV5StereoPacing
{
    int submitted, polls, draws, stops;
    bool fail, continuous, delayed;
    public bool AwaitingFrame { get; set; }
    static void Check(bool value) { if (!value) throw new Exception("Owner contract failed"); }

    public Xr.Prediction Predict(IntPtr l, IntPtr r, ulong revision)
    {
        Check(revision == 42 && (continuous ? polls == submitted : polls == 2 * submitted));
        var view = new Xr.Eye { Qw = 1, AngleLeft = -.75f, AngleRight = .75f, AngleUp = .5f, AngleDown = -.5f };
        var a = view;
        a.X = submitted * .125f - .03125f;
        var b = view;
        b.X = submitted * .125f + .03125f;
        return new Xr.Prediction { Width = 100, Height = 80, Left = a, Right = b,
            Id = new Xr.Frame { Generation = 1, Number = (ulong)submitted + 1, DisplayTime = 100 + submitted } };
    }
    public void Stage(IntPtr l, IntPtr r, ulong revision, Xr.Prediction p)
    {
        ++submitted;
        Check(!fail && draws == 2 * submitted && p.Id.Number == (ulong)submitted);
    }
    public bool Retired(ulong revision, Xr.Prediction p)
    {
        Check(draws == 2 * submitted && p.Id.Number == (ulong)submitted);
        if (delayed) return false;
        if (continuous) { ++polls; return true; }
        return ++polls % 2 == 0;
    }
    public bool Stop() { return ++stops == 2; }

    void Run(bool interrupt)
    {
        fail = interrupt;
        var desktop = new Camera();
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };
        var active = RenderTexture.active = new RenderTexture();
        var owner = new V5StereoCamera(desktop, left, right, 42, new TrackingOrigin(), 1, this);
        Camera eye = null;
        Camera.during = delegate(Camera c) {
            eye = c;
            bool first = draws++ % 2 == 0;
            Check(c != desktop && c.targetTexture == (first ? left : right));
            Check(c.transform.position.x == submitted * .125f + (first ? -.03125f : .03125f));
            Check(Math.Abs(c.projectionMatrix.l + Math.Tan(.75) * .2) < .00001);
            if (fail && !first) throw new ApplicationException();
        };
        try
        {
            for (int i = 0; i < 3; ++i) Check(!owner.Tick() && !owner.Tick() && owner.Tick());
            Check(!fail && draws == 6 && submitted == 3);
        }
        catch (ApplicationException) { Check(fail && submitted == 0); }
        Check(eye && eye.targetTexture == null && !eye.enabled && RenderTexture.active == active &&
            Camera.onPreRender == null && desktop.enabled && !desktop.targetTexture);
        Check(!owner.Stop() && eye.gameObject && owner.Stop() && !eye.gameObject && owner.Stop());
    }
    void Cadence()
    {
        continuous = true;
        var owner = new V5StereoCamera(new Camera(), new RenderTexture { pointer = new IntPtr(1) },
            new RenderTexture { pointer = new IntPtr(2) }, 42, new TrackingOrigin(), 1, this);
        Camera.during = delegate { ++draws; };
        for (int tick = 1; tick <= 180; ++tick)
        {
            Check(owner.Tick(true) == (tick > 1));
            Check(submitted == tick && draws == tick * 2 && owner.AwaitingRetirement);
        }
        delayed = true;
        Check(!owner.Tick(true) && submitted == 180 && draws == 360 && owner.AwaitingRetirement);
        delayed = false;
        AwaitingFrame = true;
        Check(owner.Tick(true) && submitted == 180 && !owner.AwaitingRetirement);
        AwaitingFrame = false;
        Check(!owner.Tick(true) && submitted == 181 && draws == 362);
        Check(owner.Tick(false) && !owner.AwaitingRetirement && submitted == 181);
        Check(!owner.Stop() && owner.Stop());
    }
    void FormatChange()
    {
        var desktop = new Camera();
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };
        var active = RenderTexture.active = new RenderTexture();
        var owner = new V5StereoCamera(desktop, left, right, 42, new TrackingOrigin(), 1, this);
        Camera eye = null;
        Camera.during = delegate(Camera c) {
            eye = c;
            ++draws;
            // The pointer and linear flag alone cannot establish channel order.
            right.format = RenderTextureFormat.BGRA32;
        };
        try
        {
            owner.Tick();
            throw new Exception("Format drift reached staging after " + draws + " draws");
        }
        catch (InvalidOperationException e) { Check(e.Message.Contains("Eye resource changed")); }
        Check(draws == 1 && submitted == 0 && !eye.targetTexture && !eye.enabled &&
            RenderTexture.active == active && Camera.onPreRender == null && desktop.enabled);
        Check(!owner.Stop() && eye.gameObject && owner.Stop() && !eye.gameObject);
    }
    static void Main()
    {
        new OwnerChecks().Cadence();
        new OwnerChecks().FormatChange();
        new OwnerChecks().Run(false);
        new OwnerChecks().Run(true);
        Console.WriteLine("PASS 180 continuous camera pairs, no-view recovery, format drift, delayed retirement, render exception and restoration");
    }
}

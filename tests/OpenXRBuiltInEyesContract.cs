using System;
using UnityEngine;
using Ugevr;
using Host = Ugevr.OpenXRD3D11Host;
using Xr = Ugevr.OpenXRD3D11Handoff;
using Pass = Ugevr.OpenXRD3D11Scheduler.Pass;

static class Contract
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static void Near(float actual, double expected)
    { Check(Math.Abs(actual - expected) < .00001, "expected " + expected + " got " + actual); }

    static void Main()
    {
        Host.sample = new Xr.Prediction {
            Id = new Xr.Frame { Number=7, Generation=4, DisplayTime=32 }, Width=100, Height=80,
            Left = new Xr.Eye { X=.97f, Qy=.6f, Qw=.8f, AngleLeft=-.7f, AngleRight=.4f, AngleDown=-.6f, AngleUp=.5f },
            Right = new Xr.Eye { X=1.03f, Qy=-.6f, Qw=.8f, AngleLeft=-.3f, AngleRight=.8f, AngleDown=-.5f, AngleUp=.9f }
        };
        var source = new GameObject("game").AddComponent<Camera>();
        source.transform.position = new Vector3(10,0,0);
        source.projectionMatrix.l = 9;
        source.cullingMask = 23;
        var selection = new CameraLifetime(new RenderActivity());
        long token = selection.Select(source);
        var active = RenderTexture.active = new RenderTexture();
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };
        var scheduler = new OpenXRD3D11Scheduler("test", new Texture(), 28);
        var origin = new TrackingOrigin();
        var producer = new OpenXRBuiltInEyes(scheduler, selection, origin, 2, true, left, right);
        Camera scratch = null;
        Action restored = delegate {
            Check(Camera.onPreRender == null && RenderTexture.active == active, "global state leaked");
            Check(source.enabled && source.targetTexture == null && source.transform.position.x == 10 &&
                source.projectionMatrix.l == 9, "desktop changed");
            if (scratch) Check(!scratch.enabled && scratch.targetTexture == null, "scratch still bound");
        };
        Action<Pass,string> pump = delegate(Pass expected, string trace) {
            Graphics.trace = "";
            int takes = Host.takes;
            Check(producer.Pump(token) == expected && Host.takes == takes+1 && Graphics.trace == trace,
                "expected " + trace + " got " + Graphics.trace);
            restored();
        };
        pump(Pass.Tick,"3");
        Host.available = true;
        pump(Pass.Skipped,"23");
        origin.RecenterPosition(new Position(1,0,0));
        right.width++;
        pump(Pass.Skipped,"23");
        right.width--;
        right.sRGB = true;
        pump(Pass.Skipped,"23");
        right.sRGB = false;
        right.pointer = left.pointer;
        pump(Pass.Skipped,"23");
        right.pointer = new IntPtr(2);
        source.orthographic = true;
        pump(Pass.Skipped,"23");
        source.orthographic = false;
        ViewmodelPass.BuiltIn = false;
        pump(Pass.Skipped,"23");
        ViewmodelPass.BuiltIn = true;
        Host.sample.Right.AngleUp = float.NaN;
        pump(Pass.Skipped,"23");
        Host.sample.Right.AngleUp = .9f;
        Camera.during = delegate(Camera c) {
            scratch = c;
            Check(c != source && !c.enabled && c.cullingMask == 23 &&
                c.stereoTargetEye == StereoTargetEyeMask.None, "wrong camera");
            bool first = c.targetTexture == left;
            Near(c.transform.position.x, first ? 9.94 : 10.06);
            Near(c.transform.rotation.y, first ? -.6 : .6);
            var m = c.projectionMatrix;
            Near(m.l,.2*Math.Tan(first ? -.7 : -.3));
            Near(m.r,.2*Math.Tan(first ? .4 : .8));
            Near(m.b,.2*Math.Tan(first ? -.6 : -.5));
            Near(m.t,.2*Math.Tan(first ? .5 : .9));
            Near(m.n,.2);
            Near(m.f,200);
            origin.Center = new Position(20,0,0);
        };
        pump(Pass.Submitted,"LR13");
        // A callback rebinds the right target to the just-written left resource.
        // Never issue the second draw into the aliased texture.
        Camera.during = c => right.pointer = left.pointer;
        pump(Pass.Skipped,"L23");
        right.pointer = new IntPtr(2);
        Camera.during = c => { if (c.targetTexture == right) left.pointer = new IntPtr(3); };
        pump(Pass.Skipped,"LR23");
        left.pointer = new IntPtr(1);
        Camera.during = c => c.projectionMatrix.l = 0;
        pump(Pass.Skipped,"L23");
        Camera.during = c => source.nearClipPlane++;
        pump(Pass.Skipped,"L23");
        Camera.during = c => selection.Select(new GameObject("replacement").AddComponent<Camera>());
        pump(Pass.Skipped,"L23");
        pump(Pass.Skipped,"23");
        token = selection.Select(source);
        Camera.during = c => { if (c.targetTexture == right) throw new ApplicationException("right"); };
        Graphics.trace = "";
        try { producer.Pump(token); throw new Exception("failure swallowed"); }
        catch (ApplicationException ex) { Check(ex.Message == "right" && Graphics.trace == "LR23", "failure order"); }
        restored();
        Check(!producer.TryDrain() && scratch.gameObject && Graphics.trace == "LR230", "premature cleanup");
        Host.drained = true;
        Check(producer.TryDrain() && !scratch.gameObject && left && right, "drain ownership");
        selection.Dispose();
        Console.WriteLine("OpenXR Built-in eye producer checks passed");
    }
}

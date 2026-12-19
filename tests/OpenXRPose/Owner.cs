using System;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;
using Xr = Ugevr.OpenXRD3D11Handoff;

// Extend the recovery harness only. The consumer has no access to internal publication.
public partial class Injector
{
    public void Begin(bool enabled)
    {
        Config.optIn = enabled;
        Host.creating = delegate { Host.drained = Host.failed = false; };
        Texture2D.flush = delegate { Host.drained = true; };
        Camera.during = delegate {};
        Check(TryOpenXR() && !stopXR && (PoseHost != null) == enabled, "admission");
        Host.sample = new Xr.Prediction {
            Width = 100, Height = 80,
            Left = new Xr.Eye { X = 2, Y = 1, Z = -2, Qw = 1, AngleLeft = -.7f, AngleRight = .4f,
                AngleDown = -.6f, AngleUp = .5f },
            Right = new Xr.Eye { X = 4, Y = 3, Z = -6, Qy = -.6f, Qw = -.8f,
                AngleLeft = -.3f, AngleRight = .8f, AngleDown = -.5f, AngleUp = .9f }
        };
    }

    public void Frame(ulong generation, ulong number)
    {
        Host.available = true;
        Host.sample.Id = new Xr.Frame { Generation = generation, Number = number, DisplayTime = 32 };
        PumpOpenXR();
    }

    public void Skips()
    {
        Host.available = false;
        PumpOpenXR();
        Host.sample.Left.X = float.NaN;
        Frame(1, 2);
        Host.sample.Left.X = 2;
        source.enabled = false;
        Frame(1, 3);
        source.enabled = true;
        Check(openXR.Submitted == 0 && openXR.Skipped == 2 && !stopXR, "skips");
    }

    public void Lose()
    {
        Host.failed = true;
        Host.snapshot.RequiredRestart = Host.Restart.Session;
        Host.snapshot.Stage = 9;
        Host.snapshot.SessionState = 7;
        PumpOpenXR();
    }

    public void Stop() { StopOpenXR(); }
    public void StopInEye() { Camera.during = delegate { StopOpenXR(); }; }
    public void InterruptExecution() { Graphics.interrupt = true; }
    public void HoldDrain() { Texture2D.flush = delegate {}; }
    public bool Retained { get { return retainedXR == openXR && Host.live == 1; } }
    public bool Drained { get { return openXR.Drained && Host.live == 0 && retainedXR == null; } }
    public int Takes { get { return Host.takes; } }
    public ulong Pairs { get { return openXR.Submitted; } }
    public string Messages { get { return Logger.log; } }
}

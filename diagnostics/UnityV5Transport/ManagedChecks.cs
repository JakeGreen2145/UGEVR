using System;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr;
using UnityEngine;

class ManagedChecks
{
    [DllImport("WarpHost")] static extern void WarpStart(out IntPtr a, out IntPtr b);
    [DllImport("WarpHost")] static extern void WarpIssue(IntPtr callback, int id);
    [DllImport("WarpHost")] static extern void WarpDraw(uint n, uint eye, int center);
    [DllImport("WarpHost")] static extern void WarpComplete();
    [DllImport("WarpHost")] static extern void WarpEnd();
    [DllImport("UgevrV5Transport")] static extern int FixtureBind(IntPtr a, IntPtr b, ulong revision);
    [DllImport("UgevrV5Transport")] static extern int FixtureRead(ref V5RenderTransport.Identity id);
    static void Check(bool ok) { if (!ok) throw new Exception("Transport contract failed"); }

    static void Main()
    {
        IntPtr a, b;
        WarpStart(out a, out b);
        IntPtr queued = IntPtr.Zero;
        int serial = 0;
        // Unity can construct a MonoBehaviour on a loader thread before Start.
        V5RenderTransport transport = null;
        var loader = new Thread(delegate() {
            transport = new V5RenderTransport(delegate(IntPtr callback, int id) {
                Check(queued == IntPtr.Zero);
                queued = callback;
                serial = id;
            });
        });
        loader.Start();
        loader.Join();
        Action deliver = delegate {
            Check(queued != IntPtr.Zero);
            WarpIssue(queued, serial);
            queued = IntPtr.Zero;
        };
        transport.Start();
        int denied = 0;
        var other = new Thread(delegate() {
            try { transport.Start(); } catch (InvalidOperationException) { ++denied; }
            try { transport.Initialized(); } catch (InvalidOperationException) { ++denied; }
            try { transport.Stop(); } catch (InvalidOperationException) { ++denied; }
        });
        other.Start();
        other.Join();
        Check(denied == 3);
        Check(!transport.Initialized());
        deliver();
        Check(transport.Initialized() && FixtureBind(a, b, 42) == 1);
        var left = new RenderTexture { pointer = a, width = 128, height = 64 };
        var right = new RenderTexture { pointer = b, width = 128, height = 64 };
        var source = new Camera();
        var owner = new V5StereoCamera(source, left, right, 42, new TrackingOrigin(), 1, transport);
        uint draws = 0;
        Camera.during = delegate(Camera eye) {
            uint index = draws % 2;
            Check(eye.targetTexture == (index == 0 ? left : right));
            int center = 64 - (int)(64 * eye.transform.position.x) + (index == 0 ? 4 : -4);
            WarpDraw(draws / 2 + 1, index, center);
            ++draws;
        };
        Check(!owner.Tick() && draws == 0 && transport.AwaitingFrame);
        for (int n = 1; n <= 48; ++n)
        {
            Check(!owner.Tick() && serial == n && draws == n * 2);
            var id = transport.Current;
            Check(id.Frame.Number == (ulong)n && id.Frame.DisplayTime == 123456789 + (n - 1) * 11111111);
            if (n > 1) WarpIssue(queued, n - 1);
            Check(!owner.Tick() && !owner.Tick() && draws == n * 2);
            deliver();
            Check(!owner.Tick());
            WarpComplete();
            while (!owner.Tick()) Thread.Sleep(1);
            int result;
            while ((result = FixtureRead(ref id)) == 0) Thread.Sleep(1);
            Check(result == 1 && source.enabled && !source.targetTexture && Camera.onPreRender == null);
        }
        Check(!owner.Tick() && serial == 49);
        Check(!owner.Stop() && !owner.Stop());
        deliver(); // canceled but still required before release
        Check(!owner.Stop() && serial == 0);
        deliver();
        Check(owner.Stop() && owner.Stop());
        WarpEnd();
        Console.WriteLine("PASS managed transport 48 pairs, late events, delayed fence and stop");
    }
}

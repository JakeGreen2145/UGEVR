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
#if UGEVR_V5_MONO
    [DllImport("UgevrV5Transport", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int V5Open(string path, out int width, out int height);
    [DllImport("UgevrV5Transport")] static extern int V5Connect(IntPtr a, IntPtr b, ulong revision);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
#else
    [DllImport("UgevrV5Transport")] static extern int FixtureBind(IntPtr a, IntPtr b, ulong revision);
    [DllImport("UgevrV5Transport")] static extern int FixtureRead(ref V5RenderTransport.Identity id);
#endif
    static void Check(bool ok) { if (!ok) throw new Exception("Transport contract failed"); }

    static void Main(string[] args)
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
#if UGEVR_V5_MONO
        string path = V5MonoOptions.Loader(new [] { "player", "-ugevrOpenXRV5", args[0] });
        Check(path == args[0] && V5MonoOptions.Loader(new [] { "player" }) == null);
        foreach (string flag in new [] { "-ugevrPairedActions", "-ugevrDepth", "-ugevrOpenXR", "-ugevrOpenXRV5" })
        {
            try { V5MonoOptions.Loader(new [] { "player", "-ugevrOpenXRV5", path, flag, path }); Check(false); }
            catch (ArgumentException) {}
        }
        bool unavailable = args[1] == "no-v5";
        try { Check(transport.Initialized() && !unavailable); }
        catch (InvalidOperationException) { Check(unavailable); }
        int w, h;
        int resultOpen = V5Open(path, out w, out h);
        if (unavailable || args[1] == "missing") Check(resultOpen == 0);
        else
        {
            Check(resultOpen == 1 && w == 128 && h == 64);
            Check(V5Open(path, out w, out h) == 0);
            Check(V5Connect(a, b, 42) == (args[1] == "bad-luid" ? 0 : 1));
        }
        if (unavailable || args[1] == "missing" || args[1] == "bad-luid")
        {
            Check(!transport.Stop());
            deliver();
            Check(transport.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            WarpEnd();
            return;
        }
#else
        Check(transport.Initialized() && FixtureBind(a, b, 42) == 1);
#endif
        var left = new RenderTexture { pointer = a, width = 128, height = 64 };
        var right = new RenderTexture { pointer = b, width = 128, height = 64 };
        var source = new Camera();
        Func<bool> ownership = null;
#if UGEVR_V5_MONO
        bool d3d12 = true;
        ownership = delegate {
            V5MonoOptions.RequireRuntime(true, d3d12, true);
            return true;
        };
#endif
        var owner = new V5StereoCamera(source, left, right, 42, new TrackingOrigin(), 1, transport, ownership);
        uint draws = 0;
        Camera.during = delegate(Camera eye) {
            uint index = draws % 2;
            Check(eye.targetTexture == (index == 0 ? left : right));
            int center = 64 - (int)(64 * eye.transform.position.x) + (index == 0 ? 4 : -4);
            WarpDraw(draws / 2 + 1, index, center);
            ++draws;
#if UGEVR_V5_MONO
            if (args[1] == "xr-loss" && draws == 1) UnityEngine.XR.XRSettings.isDeviceActive = true;
            if (args[1] == "graphics-loss" && draws == 2) d3d12 = false;
#endif
        };
        Check(!owner.Tick() && draws == 0 && transport.AwaitingFrame);
#if UGEVR_V5_MONO
        if (args[1] == "xr-loss" || args[1] == "graphics-loss")
        {
            bool xr = args[1] == "xr-loss";
            try { owner.Tick(); Check(false); }
            catch (InvalidOperationException error) {
                Check(error.Message.Contains(xr ? "XRSettings.isDeviceActive" : "Built-in linear D3D12"));
            }
            Check(draws == (xr ? 1u : 2u) && queued == IntPtr.Zero && serial == 0);
            Check(source.enabled && !source.targetTexture && Camera.onPreRender == null);
            Check(!owner.Stop() && serial == 0 && GetModuleHandle("openxr_loader.dll") != IntPtr.Zero);
            deliver();
            Check(owner.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            WarpEnd();
            return;
        }
#endif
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
#if !UGEVR_V5_MONO
            int result;
            while ((result = FixtureRead(ref id)) == 0) Thread.Sleep(1);
            Check(result == 1);
#endif
            Check(source.enabled && !source.targetTexture && Camera.onPreRender == null);
        }
        Check(!owner.Tick() && serial == 49);
        Check(!owner.Stop() && !owner.Stop());
#if UGEVR_V5_MONO
        Check(GetModuleHandle("openxr_loader.dll") != IntPtr.Zero);
#endif
        deliver(); // canceled but still required before release
        Check(!owner.Stop() && serial == 0);
#if UGEVR_V5_MONO
        Check(GetModuleHandle("openxr_loader.dll") != IntPtr.Zero);
#endif
        deliver();
        Check(owner.Stop() && owner.Stop());
#if UGEVR_V5_MONO
        Check(GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
#endif
        WarpEnd();
        Console.WriteLine("PASS managed transport 48 pairs, late events, delayed fence and stop");
    }
}

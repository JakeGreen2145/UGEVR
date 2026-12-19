using System;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr;
using UnityEngine;

#if UGEVR_V5_MONO
using UnityEngine.Experimental.Rendering;
namespace UnityEngine.Experimental.Rendering
{
    public enum GraphicsFormat { R8G8B8A8_UNorm, B8G8R8A8_UNorm, R8G8B8A8_SRGB }
}
namespace UnityEngine
{
    public partial class RenderTexture
    {
        public bool bindTextureMS;
        public GraphicsFormat graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm;
    }
}
#endif

class ManagedChecks
{
    [DllImport("WarpHost")] static extern void WarpStart(out IntPtr a, out IntPtr b);
    [DllImport("WarpHost")] static extern void WarpIssue(IntPtr callback, int id);
    [DllImport("WarpHost")] static extern void WarpDraw(uint n, uint eye, int center);
    [DllImport("WarpHost")] static extern void WarpComplete();
    [DllImport("WarpHost")] static extern void WarpEnd();
#if UGEVR_V5_MONO
    enum Shape { Single, Typed4x, Unity4x, Mixed, Srgb }
    [DllImport("WarpHost")] static extern void WarpShape(Shape shape);
    [DllImport("WarpHost")] static extern void WarpDebugLifetime();
    [DllImport("UgevrV5Transport", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int V5Open(string path, out int width, out int height);
    [DllImport("UgevrV5Transport", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int V5Open4x(string path, out int width, out int height);
    [DllImport("UgevrV5Transport")] static extern int V5Connect(IntPtr a, IntPtr b, ulong revision);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("WarpHost")] static extern void WarpReset(int after);
    [DllImport("WarpHost")] static extern void WarpBlock(int delay);
    [DllImport("WarpHost")] static extern void WarpOriginalComplete();
    [DllImport("WarpHost")] static extern void WarpReplace(int w, int h, out IntPtr a, out IntPtr b);
    [DllImport("WarpHost")] static extern int WarpLeased();
    [DllImport("WarpHost")] static extern void WarpIssueStale(IntPtr callback, int id);
    [DllImport("UgevrV5Transport")] static extern int V5Retired(ref V5RenderTransport.Identity frame);

    static void Recovery(string mode, V5RenderTransport transport, Action deliver, Func<IntPtr> callback,
                         Func<int> serial, IntPtr a, IntPtr b)
    {
        var desktop = new Camera();
        var active = RenderTexture.active = new RenderTexture();
        var targets = new RenderTexture[2];
        int allocations = 0, releases = 0, draws = 0;
        var binding = new V5CameraBinding(transport, desktop, delegate { return true; },
            delegate(int w, int h) {
                int index = allocations++ % 2;
                if (index == 0 && allocations > 1)
                {
                    Check(releases == allocations - 1);
                    WarpReplace(w, h, out a, out b);
                    draws = 0;
                }
                return targets[index] = new RenderTexture { pointer = index == 0 ? a : b, width = w, height = h,
                    antiAliasing = transport.Resolve4x ? 4 : 1, bindTextureMS = transport.Resolve4x };
            }, delegate(RenderTexture target) {
                Check(WarpLeased() == 0 && target == targets[releases++ % 2]);
                if (target.IsCreated()) target.Release();
            });
        binding.Bind(128, 64);
        Camera.during = delegate(Camera eye) {
            uint index = (uint)(draws % 2);
            Check(eye.targetTexture == targets[index]);
            if (transport.Resolve4x) Check(eye.allowMSAA && !desktop.allowMSAA);
            int center = 64 - (int)(64 * eye.transform.position.x) + (index == 0 ? 4 : -4);
            WarpDraw((uint)draws / 2 + 1, index, center);
            ++draws;
        };
        Action restored = delegate {
            Check(desktop.enabled && !desktop.targetTexture && Camera.onPreRender == null &&
                RenderTexture.active == active && desktop.transform.position.Equals(new Vector3()));
        };
        Action finish = delegate {
            deliver();
            Check(!binding.Tick());
            WarpComplete();
            int polls = 0;
            while (!binding.Tick()) { Check(++polls < 2000); Thread.Sleep(1); }
            restored();
        };
        if (mode == "limit")
        {
            for (ulong n = 1; n <= 4; ++n)
            {
                targets[1].Release();
                if (n < 4) Check(!binding.Tick() && binding.Revision == n + 1);
                else
                {
                    try { binding.Tick(); Check(false); }
                    catch (InvalidOperationException e) { Check(e.Message.Contains("recovery limit")); }
                }
            }
            Check(releases == 8 && allocations == 8 && draws == 0 && !binding.Stop());
            deliver();
            Check(binding.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            restored();
            WarpEnd();
            return;
        }
        Check(!binding.Tick() && draws == 0); // wait for READY
        Check(!binding.Tick() && serial() == 1 && draws == 2);
        var stale = transport.Current;
        var oldCallback = callback();
        bool lifetime = mode == "msaa-lifetime";
        bool recovery = mode == "msaa-recovery";
        bool resize = mode == "resize" || lifetime || recovery;
        bool loss = mode == "target-loss";
        bool session = mode == "session-reset";
        bool privateLoss = mode == "target-private" || mode == "format-private";
        int boundary = resize ? 60 : loss || session ? 3 : 1;
        bool timeout = mode == "timeout";
        bool reset = mode == "reset";
        if (mode == "session-timeout")
        {
            Check(binding.RequestSessionReset(stale));
            deliver();
            for (int n = 1; n < 120; ++n) Check(!binding.Tick());
            try { binding.Tick(); Check(false); }
            catch (TimeoutException e) { Check(e.Message.Contains("session reset")); }
            Check(!binding.Stop() && releases == 0 && allocations == 2 && WarpLeased() == 1);
            WarpComplete();
            Check(!binding.Stop() && serial() == 0 && !binding.RequestSessionReset(stale));
            deliver();
            Check(binding.Stop() && releases == 2 && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            restored();
            WarpEnd();
            return;
        }
        if (resize || loss || session)
        {
            finish();
            for (int n = 2; n <= boundary; ++n)
            {
                Check(!binding.Tick() && serial() == n);
                if (session && n == boundary)
                {
                    var scheduled = transport.Current;
                    var wrong = scheduled;
                    ++wrong.Frame.Generation;
                    Check(!binding.RequestSessionReset(wrong) && !binding.RequestSessionReset(stale));
                    wrong = scheduled;
                    ++wrong.Epoch;
                    Check(!binding.RequestSessionReset(wrong));
                    wrong = scheduled;
                    ++wrong.Revision;
                    Check(!binding.RequestSessionReset(wrong));
                    wrong = scheduled;
                    ++wrong.Frame.Number;
                    Check(!binding.RequestSessionReset(wrong));
                    wrong = scheduled;
                    ++wrong.Frame.DisplayTime;
                    Check(!binding.RequestSessionReset(wrong));
                    bool accepted = true;
                    var other = new Thread(delegate() { accepted = binding.RequestSessionReset(scheduled); });
                    other.Start();
                    other.Join();
                    Check(!accepted && binding.RequestSessionReset(scheduled) && !binding.RequestSessionReset(scheduled));
                    // Delay the GL callback, then each fence separately.
                    Check(!binding.Tick() && releases == 0 && serial() == 3);
                    deliver();
                    Check(!binding.Tick() && releases == 0 && WarpLeased() == 1);
                    WarpBlock(1);
                    WarpComplete();
                    Check(!binding.Tick() && !binding.Tick() && WarpLeased() == 1 &&
                          releases == 0 && allocations == 2 && binding.Revision == 1);
                    WarpBlock(0);
                    Check(binding.Tick() && releases == 0 && !binding.RequestSessionReset(scheduled));
                    Check(targets[0].IsCreated() && targets[1].IsCreated());
                    restored();
                }
                else finish();
            }
            stale = transport.Current;
            oldCallback = transport.LastCopy;
            Check(transport.LastSerial == boundary && oldCallback != IntPtr.Zero);
            if (loss)
            {
                Check(draws == 6 && binding.Revision == 1 && releases == 0);
                targets[1].Release();
                Check(targets[0].IsCreated() && !targets[1].IsCreated());
            }
        }
        else if (mode == "target-producer" || mode == "format-producer")
        {
            deliver();
            if (mode == "format-producer")
                targets[1].graphicsFormat = GraphicsFormat.R8G8B8A8_SRGB;
            else targets[1].Release();
            Check(!binding.Tick() && !binding.Tick() && WarpLeased() == 1 &&
                  allocations == 2 && releases == 0 && binding.Revision == 1);
            WarpComplete();
        }
        else if (mode == "private" || privateLoss)
        {
            deliver();
            WarpBlock(1);
            WarpComplete();
            Check(!binding.Tick()); // submitted but blocked on the private queue
            if (mode == "format-private") targets[0].graphicsFormat = GraphicsFormat.B8G8R8A8_UNorm;
            else if (privateLoss) targets[1].Release();
            else { WarpReset(0); WarpReset(1); }
            Check(!binding.Tick() && !binding.Tick() && releases == 0 && WarpLeased() == 1);
            WarpBlock(0);
        }
        else if (mode == "texture" || mode == "invalid")
        {
            targets[0].Release();
            Check(!binding.Tick() && releases == 0);
            deliver(); // old callback must retire without executing a copy
        }
        else
        {
            deliver();
            WarpReset(0);
            Check(!binding.Tick() && releases == 0 && WarpLeased() == 1);
            WarpReset(1); // replacement fence is ahead of the captured value
            Check(!binding.Tick() && releases == 0 && WarpLeased() == 1);
            if (timeout)
            {
                for (int n = 2; n < 119; ++n) Check(!binding.Tick());
                try { binding.Tick(); Check(false); }
                catch (TimeoutException) {}
                Check(!binding.Stop() && releases == 0 && WarpLeased() == 1);
            }
            WarpOriginalComplete();
        }
        restored();
        if (mode == "invalid")
        {
            try { binding.Tick(); Check(false); }
            catch (InvalidOperationException e) { Check(e.Message.Contains("stereo extent")); }
            Check(allocations == 2 && releases == 0 && !binding.Stop());
            deliver();
            Check(binding.Stop() && releases == 2 && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            restored();
            WarpEnd();
            return;
        }
        if (!timeout)
        {
            if (reset || mode == "private")
            {
                Check(!binding.Tick() && serial() == 2 && binding.Revision == 1 && releases == 0);
                WarpIssue(callback(), 1); // a stale serial cannot confirm the new epoch
                Check(!binding.Tick() && binding.Revision == 1 && releases == 0);
                deliver();
            }
            Check(!binding.Tick() && binding.Revision == 2 && releases == 2 && allocations == 4);
            Check(targets[0].width == (resize ? 256 : 128) && targets[1].height == (resize ? 128 : 64));
        }
        if (!timeout && mode != "private" && !privateLoss)
        {
            if (reset)
            {
                // The first reset retained the original GL thread. Move to
                // another thread before READY on the replacement session.
                WarpReset(0);
                WarpReset(2);
                Check(!binding.Tick() && serial() == 3 && releases == 2);
                Check(!binding.Tick() && binding.Revision == 2);
                deliver();
                Check(!binding.Tick() && binding.Revision == 3 && releases == 4);
            }
            Check(!binding.Tick() && draws == 0);
            Check(!binding.Tick() && draws == 2 && serial() == (reset ? 4 : boundary + 1));
            var fresh = transport.Current;
            Check(fresh.Revision == binding.Revision && fresh.Frame.Generation > stale.Frame.Generation &&
                  fresh.Frame.Number > stale.Frame.Number && fresh.Frame.DisplayTime > stale.Frame.DisplayTime &&
                  (fresh.Epoch != stale.Epoch) == reset);
            WarpIssueStale(oldCallback, boundary);
            if (session) Check(!binding.RequestSessionReset(stale));
            Check(V5Retired(ref stale) < 0 && !binding.Tick());
            finish();
            if (resize || loss || session)
            {
                Check(fresh.Frame.Generation == 2 && fresh.Revision == 2 && fresh.Frame.Number == (ulong)boundary + 1);
                for (int n = boundary + 2; n <= boundary + 3; ++n)
                {
                    Check(!binding.Tick() && serial() == n && transport.LastSerial == n);
                    Check(transport.Current.Frame.Generation == 2 && transport.Current.Epoch == stale.Epoch);
                    if (recovery && n == 63)
                    {
                        var pending = transport.Current;
                        Check(binding.RequestSessionReset(pending) && !binding.RequestSessionReset(pending));
                        Check(!binding.Tick() && releases == 2);
                        deliver();
                        Check(!binding.Tick() && WarpLeased() == 1 && releases == 2);
                        WarpBlock(1);
                        WarpComplete();
                        Check(!binding.Tick() && !binding.Tick() && WarpLeased() == 1 &&
                              allocations == 4 && releases == 2 && binding.Revision == 2);
                        WarpBlock(0);
                        Check(binding.Tick() && releases == 2 && !binding.RequestSessionReset(pending));
                        restored();
                    }
                    else finish();
                }
                Check(draws == 6 && allocations == 4);
            }
        }
        if (recovery)
        {
            var previous = transport.Current;
            var delayed = transport.LastCopy;
            Check(!binding.Tick() && binding.Revision == 3 && allocations == 6 && releases == 4);
            Check(!binding.Tick() && draws == 0 && targets[0].width == 256 && targets[1].height == 128);
            for (int n = 64; n <= 66; ++n)
            {
                Check(!binding.Tick() && serial() == n);
                var current = transport.Current;
                Check(current.Frame.Generation == 3 && current.Frame.Number == (ulong)n &&
                      current.Revision == 3 && current.Epoch == stale.Epoch);
                if (n == 64)
                {
                    WarpIssueStale(oldCallback, 60);
                    WarpIssueStale(delayed, 63);
                    Check(!binding.RequestSessionReset(previous) && !binding.RequestSessionReset(stale));
                    Check(V5Retired(ref previous) < 0 && V5Retired(ref stale) < 0 && !binding.Tick());
                }
                finish();
            }
            Check(draws == 6);
        }
        if (lifetime)
        {
            // 60 original pairs, then 60 resized pairs. Hold the next copy
            // over a simulated epoch change with a different rendering thread.
            for (int n = 64; n <= 120; ++n)
            {
                Check(!binding.Tick() && serial() == n && transport.Current.Frame.Number == (ulong)n &&
                      transport.Current.Epoch == stale.Epoch && binding.Revision == 2);
                finish();
            }
            Check(draws == 120 && !binding.Tick() && serial() == 121 && draws == 122);
            var old = transport.Current;
            Check(old.Frame.Number == 121 && old.Frame.Generation == 2 && old.Revision == 2 &&
                  old.Epoch == stale.Epoch);
            var delayed = callback();
            deliver();
            WarpReset(0);
            WarpReset(2);
            Check(!binding.Tick() && releases == 2 && WarpLeased() == 1);
            Check(!binding.Tick() && allocations == 4 && binding.Revision == 2);
            WarpOriginalComplete();
            Check(!binding.Tick() && serial() == 122 && releases == 2);
            deliver();
            Check(!binding.Tick() && binding.Revision == 3 && releases == 4 && allocations == 6);
            Check(!binding.Tick() && draws == 0 && targets[0].width == 256 && targets[1].height == 128);
            ulong replacementEpoch = 0;
            for (int n = 122; n <= 181; ++n)
            {
                Check(!binding.Tick() && serial() == n + 1);
                var current = transport.Current;
                Check(current.Frame.Generation == 3 && current.Revision == 3 && current.Epoch != old.Epoch &&
                      current.Frame.Number == (ulong)n && current.Frame.DisplayTime == 123456789 + (n - 1) * 11111111);
                if (n == 122)
                {
                    replacementEpoch = current.Epoch;
                    WarpIssueStale(oldCallback, 60);
                    WarpIssueStale(delayed, 121);
                    Check(V5Retired(ref stale) < 0 && V5Retired(ref old) < 0 && !binding.Tick());
                }
                Check(current.Epoch != 0 && current.Epoch == replacementEpoch);
                finish();
            }
            Check(draws == 120 && releases == 4);
        }
        Check(!binding.Stop() && serial() == 0 && releases == allocations - 2);
        deliver();
        if (timeout) { Check(!binding.Stop() && releases == 0); deliver(); }
        Check(binding.Stop() && binding.Stop() && releases == allocations);
        restored();
        Check(GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
        WarpEnd();
    }
#else
    [DllImport("UgevrV5Transport")] static extern int FixtureBind(IntPtr a, IntPtr b, ulong revision);
    [DllImport("UgevrV5Transport")] static extern int FixtureRead(ref V5RenderTransport.Identity id);
#endif
    static void Check(bool ok) { if (!ok) throw new Exception("Transport contract failed"); }

    static void Main(string[] args)
    {
#if UGEVR_V5_MONO
        string mode = args[1];
        if (mode == "msaa-lifetime") WarpDebugLifetime();
        bool request = mode.StartsWith("msaa-", StringComparison.Ordinal);
        bool resolve;
        string path = V5MonoOptions.Loader(new [] { "player", request ? "-ugevrOpenXRV5MSAA4x" : "-ugevrOpenXRV5",
            args[0] }, out resolve);
        Check(path == args[0] && resolve == request);
        WarpShape(mode == "msaa-mixed" ? Shape.Mixed : mode == "msaa-srgb" ? Shape.Srgb :
            mode == "msaa-reset" || mode == "msaa-lifetime" || mode == "msaa-recovery" ? Shape.Unity4x : mode == "default-4x" || (resolve && mode != "msaa-single") ?
            Shape.Typed4x : Shape.Single);
#endif
        IntPtr a, b;
        WarpStart(out a, out b);
        IntPtr queued = IntPtr.Zero;
        int serial = 0;
        // Unity can construct a MonoBehaviour on a loader thread before Start.
        V5RenderTransport transport = null;
        var loader = new Thread(delegate() {
            Action<IntPtr, int> issue = delegate(IntPtr callback, int id) {
                Check(queued == IntPtr.Zero);
                queued = callback;
                serial = id;
            };
#if UGEVR_V5_MONO
            transport = new V5RenderTransport(issue, resolve);
#else
            transport = new V5RenderTransport(issue);
#endif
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
        bool parsed;
        Check(V5MonoOptions.Loader(new [] { "player" }, out parsed) == null && !parsed);
        foreach (string flag in new [] { "-ugevrPairedActions", "-ugevrDepth", "-ugevrOpenXR", "-ugevrOpenXRV5",
                                         "-ugevrOpenXRV5MSAA4x", "-ugevrOpenXRV5MSAA2x" })
        {
            try { V5MonoOptions.Loader(new [] { "player", request ? "-ugevrOpenXRV5MSAA4x" : "-ugevrOpenXRV5",
                path, flag, path }, out parsed); Check(false); }
            catch (ArgumentException) {}
        }
        bool unavailable = args[1] == "no-v5";
        try { Check(transport.Initialized() && !unavailable); }
        catch (InvalidOperationException) { Check(unavailable); }
        int w, h;
        bool resultOpen = transport.Open(path, out w, out h);
        bool refuse = mode == "bad-luid" || mode == "msaa-single" || mode == "msaa-mixed" ||
            mode == "msaa-srgb" || mode == "default-4x";
        if (unavailable || args[1] == "missing") Check(!resultOpen);
        else
        {
            Check(resultOpen && w == 128 && h == 64);
            Check(V5Open(path, out w, out h) == 0 && V5Open4x(path, out w, out h) == 0);
            if (mode == "msaa-reset")
            {
                Recovery("session-reset", transport, deliver, () => queued, () => serial, a, b);
                return;
            }
            if (mode == "msaa-lifetime" || mode == "msaa-recovery" || args[1] == "reset" || args[1] == "texture" || args[1] == "timeout" ||
                args[1] == "resize" || args[1] == "private" || args[1] == "limit" || args[1] == "invalid" ||
                args[1] == "target-loss" || args[1] == "target-private" || args[1] == "target-producer" ||
                args[1] == "session-reset" || args[1] == "session-timeout" ||
                args[1] == "format-producer" || args[1] == "format-private")
            {
                Recovery(args[1], transport, deliver, () => queued, () => serial, a, b);
                return;
            }
            Check(V5Connect(a, b, 42) == (refuse ? 0 : 1));
        }
        if (unavailable || args[1] == "missing" || refuse)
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
        bool four = false;
#if UGEVR_V5_MONO
        four = resolve;
        if (four)
        {
            left.antiAliasing = right.antiAliasing = 4;
            left.bindTextureMS = right.bindTextureMS = true;
        }
        bool d3d12 = true;
        ownership = delegate {
            V5MonoOptions.RequireRuntime(true, d3d12, true);
            return true;
        };
#endif
        var owner = new V5StereoCamera(source, left, right, 42, new TrackingOrigin(), 1, transport, ownership, four);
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
            if (args[1] == "format-loss" && draws == 1) right.graphicsFormat = GraphicsFormat.B8G8R8A8_UNorm;
            if (mode == "msaa-unbound" && draws == 1) right.bindTextureMS = false;
            if (mode == "msaa-deferred" && draws == 1) eye.actualRenderingPath = RenderingPath.DeferredShading;
#endif
        };
        Check(!owner.Tick() && draws == 0 && transport.AwaitingFrame);
#if UGEVR_V5_MONO
        if (mode == "xr-loss" || mode == "graphics-loss" || mode == "format-loss" ||
            mode == "msaa-unbound" || mode == "msaa-deferred")
        {
            bool xr = args[1] == "xr-loss";
            bool format = args[1] == "format-loss" || mode == "msaa-unbound";
            try { owner.Tick(); Check(false); }
            catch (InvalidOperationException error) {
                Check(error.Message.Contains(mode == "msaa-deferred" ? "V5 camera MSAA disabled" : format ? "Eye resource changed" :
                    xr ? "XRSettings.isDeviceActive" : "Built-in linear D3D12"));
            }
            Check(draws == (mode == "graphics-loss" ? 2u : 1u) && queued == IntPtr.Zero && serial == 0);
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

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
    public static class GL { public static bool invertCulling; }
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
    [DllImport("WarpHost")] static extern void WarpGrid(uint frame, uint index, int[] rectangles, int count);
    [DllImport("WarpHost")] static extern void WarpEnd();
#if UGEVR_V5_MONO
    enum Shape { Single, Typed4x, Unity4x, Mixed, Srgb }
    [DllImport("WarpHost")] static extern void WarpShape(Shape shape);
    [DllImport("WarpHost")] static extern uint WarpResolvePairs();
    [DllImport("WarpHost")] static extern void WarpDebugLifetime();
    [DllImport("UgevrV5Transport")] static extern int V5BoundAdapter(out ulong luid);
    [DllImport("UgevrV5Transport")] static extern int V5ExitAfter(ref V5RenderTransport.Identity frame);
    [DllImport("UgevrV5Transport", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int V5Open(string path, out int width, out int height);
    [DllImport("UgevrV5Transport", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int V5Open4x(string path, out int width, out int height);
    [DllImport("UgevrV5Transport")] static extern int V5Connect(IntPtr a, IntPtr b, ulong revision);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("WarpHost")] static extern void WarpReset(int after);
    [DllImport("WarpHost")] static extern void WarpBlock(int delay);
    [DllImport("WarpHost")] static extern void WarpLostFence();
    [DllImport("WarpHost")] static extern void WarpOriginalComplete();
    [DllImport("WarpHost")] static extern void WarpReplace(int w, int h, out IntPtr a, out IntPtr b);
    [DllImport("WarpHost")] static extern int WarpLeased();
    [DllImport("WarpHost")] static extern void WarpIssueStale(IntPtr callback, int id);
    [DllImport("UgevrV5Transport")] static extern int V5Retired(ref V5RenderTransport.Identity frame);

    [DllImport("UgevrV5Transport", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int V5OpenScaled(string path, int scaleMilli, int msaa, out int w, out int h);

    static void MarkerGrid(Camera eye, uint index, uint draw, bool upright, bool flip)
    {
        // Simulate the player's five world quads by projecting their corners
        // with the measured camera and interpolating the two horizontal edges.
        var p = eye.transform.position;
        var q = eye.transform.rotation;
        var m = eye.projectionMatrix;
        double sin = 2 * q.y * q.w, cos = 1 - 2 * q.y * q.y;
        var rects = new System.Collections.Generic.List<int>();
        foreach (var marker in new[] { new Vector3(0, 0, .5f), new Vector3(-.8125f, 0, 1),
                 new Vector3(.8125f, 0, 1), new Vector3(0, -.4375f, 1), new Vector3(upright ? .1875f : 0, .4375f, 1) })
        {
            double z = marker.z - p.z, size = marker.z / 32;
            double a = marker.x - p.x - size, b = marker.x - p.x + size;
            Func<double, double> depth = x => x * sin + z * cos;
            Func<double, double> column = x =>
                128 * ((x * cos - z * sin) * m.n / depth(x) - m.l) / (m.r - m.l);
            double left = column(a), right = column(b);
            Check(depth(a) > m.n && depth(b) > m.n && left >= 0 && right <= 128 && left < right);
            int start = rects.Count;
            for (int u = (int)Math.Round(left); u < (int)Math.Round(right); ++u)
            {
                double t = (u + .5 - left) / (right - left);
                double inv = (1 - t) / depth(a) + t / depth(b);
                // Model Unity's RenderTexture Y reversal before scanning raw rows.
                Func<double, int> row = y => (int)Math.Round(64 * ((y - p.y) * m.n * inv - m.b) / (m.t - m.b));
                int top = row(marker.y + size), bottom = row(marker.y - size);
                Check(top >= 0 && top < bottom && bottom <= 64);
                int n = rects.Count;
                if (n != start && rects[n-3] == top && rects[n-1] == bottom) rects[n-2] = u + 1;
                else rects.AddRange(new[] { u, top, u + 1, bottom });
            }
            Check(rects.Count > start);
        }
        // Flip the rendered spans, not the loader's expected rows.
        if (flip)
            for (int i = 0; i < rects.Count; i += 4)
            {
                int top = rects[i+1];
                rects[i+1] = 64 - rects[i+3];
                rects[i+3] = 64 - top;
            }
        Check(rects.Count <= 64);
        WarpGrid(draw, index, rects.ToArray(), rects.Count / 4);
    }

    static void Grid(Camera eye, uint index, uint draw, int w, int h)
    {
        var m = eye.projectionMatrix;
        double shift = index == 0 ? -.0625 : .0625;
        Check((w == 2 * h || (w == 97 && h == 49) || (w == 101 && h == 53)) &&
              m.n > 0 && Math.Abs(m.l / m.n + 1 - shift) < .00001 &&
              Math.Abs(m.r / m.n - 1 - shift) < .00001 && Math.Abs(m.t / m.n + .5) < .00001 &&
              Math.Abs(m.b / m.n - .5) < .00001 && GL.invertCulling);
        // Project world-space strips through the actual eye frustum. The
        // loader independently computes the expected pattern per pixel.
        // Round projected edges to D3D's 8-bit subpixel grid before the
        // top-left coverage rule so float noise cannot reverse a tie.
        Func<double, int> edge = p => w == 2 * h ? (int)Math.Round(p) :
            (int)Math.Ceiling(Math.Round(p * 256) / 256 - .5);
        Func<double, int> x = world => Math.Max(0, Math.Min(w, edge(
            ((world - eye.transform.position.x) * m.n - m.l) * w / (m.r - m.l))));
        Func<double, int> y = world => edge((world * m.n - m.b) * h / (m.t - m.b));
        var rects = new System.Collections.Generic.List<int>();
        for (int i = -5; i <= 5; ++i)
        {
            double left = i * .25 + .03125;
            int a = x(left), b = x(left + .0625);
            if (a < b) rects.AddRange(new int[] { a, 0, b, h });
        }
        foreach (double top in new double[] { .5, .3125, .125, -.0625, -.25, -.4375 })
            rects.AddRange(new int[] { 0, y(top), w, y(top - .0625) });
        WarpGrid(draw, index, rects.ToArray(), rects.Count / 4);
    }

    static void Recovery(string mode, V5RenderTransport transport, Action deliver, Func<IntPtr> callback,
                         Func<int> serial, IntPtr a, IntPtr b)
    {
        bool odd = mode == "scale-odd";
        int gridWidth = odd ? 97 : mode == "scale75" ? 96 : mode == "scale125" || mode == "msaa-scale125" ? 160 : 0;
        var desktop = new Camera();
        var active = RenderTexture.active = new RenderTexture();
        var targets = new RenderTexture[2];
        int allocations = 0, releases = 0, draws = 0;
        int displayMode = 3;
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
            }, delegate { return displayMode; });
        int initial = gridWidth == 0 ? 128 : gridWidth;
        int initialHeight = odd ? 49 : initial / 2;
        binding.Bind(initial, initialHeight);
        Check(transport.RecommendedWidth == (odd ? 129 : 128) && transport.RecommendedHeight == (odd ? 65 : 64) &&
              transport.AllocatedWidth == initial && transport.AllocatedHeight == initialHeight);
        Camera.during = delegate(Camera eye) {
            uint index = (uint)(draws % 2);
            Check(eye.targetTexture == targets[index]);
            if (transport.Resolve4x) Check(eye.allowMSAA && !desktop.allowMSAA);
            int center = 64 - (int)(64 * eye.transform.position.x) + (index == 0 ? 4 : -4);
            if (gridWidth != 0)
                Grid(eye, index, (uint)draws / 2 + 1, targets[index].width, targets[index].height);
            else WarpDraw((uint)draws / 2 + 1, index, center);
            if (mode == "fullscreen-render") displayMode = 1;
            ++draws;
        };
        Action restored = delegate {
            Check(!GL.invertCulling && desktop.enabled && !desktop.targetTexture && Camera.onPreRender == null &&
                RenderTexture.active == active && desktop.transform.position.Equals(new Vector3()));
        };
        bool continuous = false;
        Action finish = delegate {
            deliver();
            Check(!binding.Tick(continuous));
            WarpComplete();
            int polls = 0;
            while (!binding.Tick(continuous)) { Check(++polls < 2000); Thread.Sleep(1); }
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
        if (mode == "fullscreen-render")
        {
            try { binding.Tick(); Check(false); }
            catch (InvalidOperationException e) { Check(e.Message.Contains("eye binding changed")); }
            Check(draws == 1 && callback() == IntPtr.Zero && allocations == 2 && releases == 0);
            restored();
            Check(!binding.Stop() && serial() == 0);
            deliver();
            Check(binding.Stop() && releases == 2 && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            WarpEnd();
            return;
        }
        Check(!binding.Tick() && serial() == 1 && draws == 2);
        var stale = transport.Current;
        var oldCallback = callback();
        bool lifetime = mode == "msaa-lifetime";
        bool recovery = mode == "msaa-recovery";
        bool resize = mode == "resize" || lifetime || recovery || gridWidth != 0;
        bool loss = mode == "target-loss";
        bool session = mode == "session-reset";
        bool privateLoss = mode == "target-private" || mode == "format-private" || mode == "fullscreen-private";
        int boundary = resize ? 60 : loss || session ? 3 : 1;
        bool timeout = mode == "timeout";
        bool reset = mode == "reset" || mode == "lost-fence";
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
            continuous = mode == "resize" || session;
            finish();
            for (int n = 2; n <= boundary; ++n)
            {
                if (!continuous) Check(!binding.Tick());
                Check(serial() == n && draws == 2 * n && binding.Submitting);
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
                    Check(binding.Tick(true) && releases == 0 && !binding.RequestSessionReset(scheduled) &&
                          serial() == boundary && !binding.Submitting);
                    Check(targets[0].IsCreated() && targets[1].IsCreated());
                    restored();
                }
                else
                {
                    if (n == boundary) stale = transport.Current;
                    finish();
                }
            }
            continuous = false;
            if (mode != "resize") stale = transport.Current;
            oldCallback = transport.LastCopy;
            Check(transport.LastSerial == boundary && oldCallback != IntPtr.Zero);
            if (loss)
            {
                Check(draws == 6 && binding.Revision == 1 && releases == 0);
                targets[1].Release();
                Check(targets[0].IsCreated() && !targets[1].IsCreated());
            }
        }
        else if (mode == "lost-fence")
        {
            WarpLostFence();
            Check(!binding.Tick() && releases == 0 && draws == 2);
            deliver(); // invalidated before recording, no Execute
            Check(!binding.Tick() && binding.Revision == 1 && releases == 0);
            WarpReset(1);
        }
        else if (mode == "fullscreen-producer")
        {
            deliver();
            displayMode = 1;
            Check(!binding.Tick() && WarpLeased() == 1 && releases == 0);
            displayMode = 0; // coalesce the transition while retirement is blocked
            Check(!binding.Tick() && serial() == 1 && draws == 2 && allocations == 2);
            WarpComplete();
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
            if (mode == "fullscreen-private") displayMode = 1;
            else if (mode == "format-private") targets[0].graphicsFormat = GraphicsFormat.B8G8R8A8_UNorm;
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
            // Continuous resize checks the idle extent immediately on retirement 60.
            if (mode != "resize") Check(!binding.Tick());
            Check(binding.Revision == 2 && releases == 2 && allocations == 4);
            int next = odd ? 101 : resize ? 2 * initial : initial;
            int nextHeight = odd ? 53 : next / 2;
            foreach (var target in targets) Check(target.width == next && target.height == nextHeight);
            Check(transport.AllocatedWidth == next && transport.AllocatedHeight == nextHeight &&
                  transport.RecommendedWidth == (odd ? 134 : resize ? 256 : 128) &&
                  transport.RecommendedHeight == (odd ? 70 : resize ? 128 : 64));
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
    [DllImport("UgevrV5Transport")] static extern int FixtureDrain();
    [DllImport("UgevrV5Transport")] static extern int FixtureFocus();
    [DllImport("UgevrV5Transport")] static extern int FixtureFocusGate(int block);
    [DllImport("UgevrV5Transport")] static extern int V5Retired(ref V5RenderTransport.Identity frame);
    [DllImport("UgevrV5Transport")] static extern int FixtureOptics();
    [DllImport("UgevrV5Transport")] static extern int FixtureBind(IntPtr a, IntPtr b, ulong revision);
    static void DrawOptics(Camera eye, uint frame, uint index, bool swap, bool flatten)
    {
        // Check world-space camera axes without using tracking or projection helpers.
        int row = (int)((frame - 1) % 6);
        double side = index == 0 ? -1 : 1;
        double half = side * new double[] {27,27,36,31,33,36}[row] / 1000;
        double yaw = new double[] {0,0,0,12,-10,0}[row] * Math.PI / 180;
        double heading = yaw + side * new double[] {0,7,7,4,10,0}[row] * Math.PI / 180;
        // The first sample recenters the shared 20 mm Y and 80 mm Z offset.
        var p = eye.transform.position;
        var q = eye.transform.rotation;
        double sin = 2 * q.y * q.w, cos = 1 - 2 * q.y * q.y;
        Check(Math.Abs(p.x - half * Math.Cos(yaw)) < 1e-6 && Math.Abs(p.y) < 1e-6 &&
              Math.Abs(p.z + half * Math.Sin(yaw)) < 1e-6 &&
              Math.Abs(q.x) + Math.Abs(q.z) < 1e-6 &&
              Math.Abs(sin - Math.Sin(heading)) < 1e-6 && Math.Abs(cos - Math.Cos(heading)) < 1e-6);
        var m = eye.projectionMatrix;
        Check(m.n > 0 && Math.Abs(m.l / m.n - (index == 0 ? -1.12 : -.86)) < 1e-6 &&
              Math.Abs(m.r / m.n - (index == 0 ? .88 : 1.06)) < 1e-6 &&
              Math.Abs(m.t / m.n - (index == 0 ? .49 : .57)) < 1e-6 &&
              Math.Abs(m.b / m.n - (index == 0 ? -.53 : -.46)) < 1e-6);

        // The negative control draws frame 2 without its seven-degree cant.
        if (flatten) { sin = 0; cos = 1; }
        // Project from the measured camera into its actual near plane.
        var rectangles = new System.Collections.Generic.List<int>();
        foreach (var point in new [] {new Vector3(-.17f,.047f,.52f), new Vector3(.05f,-.14f,.72f),
                                      new Vector3(.32f,.14f,1.04f)})
        {
            double x = point.x - p.x, z = point.z - p.z;
            double depth = x * sin + z * cos;
            Check(depth > m.n && depth < m.f);
            int u = (int)Math.Floor(128 * ((x * cos - z * sin) * m.n / depth - m.l) / (m.r - m.l));
            int v = (int)Math.Floor(64 * (m.t - (point.y - p.y) * m.n / depth) / (m.t - m.b));
            Check(u > 0 && u < 127 && v > 0 && v < 63);
            rectangles.AddRange(new [] {u - 1, v - 1, u + 2, v + 2});
        }
        WarpGrid(frame, swap ? 1 - index : index, rectangles.ToArray(), 3);
    }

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
        int scaleMilli;
        string option = request ? "-ugevrOpenXRV5MSAA4x" : "-ugevrOpenXRV5";
        string[] command = new [] { "player", option, args[0] };
        bool downscale = mode == "scale75" || mode == "scale-odd";
        if (downscale || mode == "scale125" || mode == "msaa-scale125" || mode == "scale-limit")
            command = new [] { "player", "-ugevrV5EyeScale=" + (downscale ? "0.75" : "1.25"), option, args[0] };
        if (mode == "scale-unit")
            command = new [] { "player", "-ugevrV5EyeScale=1", option, args[0] };
        string path = V5MonoOptions.Loader(command, out resolve, out scaleMilli);
        Check(scaleMilli == (downscale ? 750 : mode == "scale-unit" || command.Length == 3 ? 1000 : 1250));
        Check(path == args[0] && resolve == request);
        bool markerResolve = mode == "msaa-upright" || mode == "msaa-flip-right" || mode == "msaa-flip-both";
        WarpShape(mode == "msaa-mixed" ? Shape.Mixed : mode == "msaa-srgb" ? Shape.Srgb :
            markerResolve || mode == "msaa-reset" || mode == "msaa-lifetime" || mode == "msaa-recovery" ? Shape.Unity4x : mode == "default-4x" || (resolve && mode != "msaa-single") ?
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
            transport = new V5RenderTransport(issue, resolve, scaleMilli);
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
        int parsedScale;
        Check(V5MonoOptions.Loader(new [] { "player" }, out parsed, out parsedScale) == null && !parsed && parsedScale == 1000);
        const string scaleOption = "-ugevrV5EyeScale=";
        foreach (string value in new [] { "0.25", "1", "1.125", "2" })
            Check(V5MonoOptions.Loader(new [] { "player", option, path, scaleOption + value }, out parsed, out parsedScale) == path);
        foreach (string value in new [] { "", "0", "0.249", "2.001", "1.0001", "1,5", "-1", "NaN", "auto", "1e0" })
        {
            try { V5MonoOptions.Loader(new [] { "player", option, path, scaleOption + value }, out parsed, out parsedScale); Check(false); }
            catch (ArgumentException) {}
        }
        foreach (var invalid in new [] { new [] { "player", scaleOption + "1" },
            new [] { "player", scaleOption + "1", option, path, scaleOption + "1" } })
        {
            try { V5MonoOptions.Loader(invalid, out parsed, out parsedScale); Check(false); }
            catch (ArgumentException) {}
        }
        foreach (string flag in new [] { "-ugevrPairedActions", "-ugevrDepth", "-ugevrOpenXR", "-ugevrOpenXRV5",
                                         "-ugevrOpenXRV5MSAA4x", "-ugevrOpenXRV5MSAA2x" })
        {
            try { V5MonoOptions.Loader(new [] { "player", request ? "-ugevrOpenXRV5MSAA4x" : "-ugevrOpenXRV5",
                path, flag, path }, out parsed, out parsedScale); Check(false); }
            catch (ArgumentException) {}
        }
        bool unavailable = args[1] == "no-v5";
        try { Check(transport.Initialized() && !unavailable); }
        catch (InvalidOperationException) { Check(unavailable); }
        int w, h;
        Check(V5OpenScaled(path, 249, 0, out w, out h) == 0 && V5OpenScaled(path, 2001, 0, out w, out h) == 0);
        if (mode == "scale-round" || mode == "scale-zero" || mode == "scale-huge")
        {
            int opened = V5OpenScaled(path, mode == "scale-round" ? 500 : 250, 0, out w, out h);
            if (mode == "scale-round") Check(opened == 1 && w == 66 && h == 33);
            else Check(opened == 0);
            Check(!transport.Stop());
            deliver();
            Check(transport.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            WarpEnd();
            return;
        }
        bool resultOpen = transport.Open(path, out w, out h);
        bool refuse = mode == "bad-luid" || mode == "msaa-single" || mode == "msaa-mixed" ||
            mode == "msaa-srgb" || mode == "default-4x";
        if (unavailable || args[1] == "missing" || mode == "scale-limit") Check(!resultOpen);
        else
        {
            if (downscale || mode == "scale125" || mode == "msaa-scale125")
            {
                Check(resultOpen && w == (mode == "scale-odd" ? 97 : downscale ? 96 : 160) &&
                      h == (mode == "scale-odd" ? 49 : w / 2));
                Check(V5Connect(a, b, 1) == 0); // original, unscaled pair
                WarpReplace(w, h, out a, out b);
                Recovery(mode, transport, deliver, () => queued, () => serial, a, b);
                return;
            }
            Check(resultOpen && w == 128 && h == 64);
            Check(V5Open(path, out w, out h) == 0 && V5Open4x(path, out w, out h) == 0);
            if (mode == "msaa-reset")
            {
                Recovery("session-reset", transport, deliver, () => queued, () => serial, a, b);
                return;
            }
            if (mode == "fullscreen-producer" || mode == "fullscreen-private" || mode == "fullscreen-render" || mode == "lost-fence" ||
                mode == "msaa-lifetime" || mode == "msaa-recovery" || args[1] == "reset" || args[1] == "texture" || args[1] == "timeout" ||
                mode == "scale-unit" || args[1] == "resize" || args[1] == "private" || args[1] == "limit" || args[1] == "invalid" ||
                args[1] == "target-loss" || args[1] == "target-private" || args[1] == "target-producer" ||
                args[1] == "session-reset" || args[1] == "session-timeout" ||
                args[1] == "format-producer" || args[1] == "format-private")
            {
                Recovery(mode == "scale-unit" ? "resize" : mode, transport, deliver, () => queued, () => serial, a, b);
                return;
            }
            Check(V5Connect(a, b, 42) == (refuse ? 0 : 1));
        }
        if (unavailable || args[1] == "missing" || refuse || mode == "scale-limit")
        {
            Check(!transport.Stop());
            deliver();
            Check(transport.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            WarpEnd();
            return;
        }
#else
        bool swap = args.Length == 1 && args[0] == "optics-swap";
        bool flat = args.Length == 1 && args[0] == "optics-flat";
        bool focus = args.Length == 1 && args[0] == "focus";
        bool optics = swap || flat || focus || (args.Length == 1 && args[0] == "optics");
        if (optics) Check(FixtureOptics() == 1 && FixtureOptics() == 0);
        if (focus) Check(FixtureFocus() == 1 && FixtureFocus() == 0);
        Check(transport.Initialized() && FixtureBind(a, b, 42) == 1);
#endif
        var left = new RenderTexture { pointer = a, width = 128, height = 64 };
        var right = new RenderTexture { pointer = b, width = 128, height = 64 };
        var source = new Camera();
        Func<bool> ownership = null;
        bool four = false;
#if UGEVR_V5_MONO
        four = resolve;
        // Reuse the single-sample chart and negative controls only after
        // opening the real four-sample route and selecting typeless eyes.
        if (markerResolve)
        {
            Check(four && transport.Resolve4x);
            mode = mode.Substring("msaa-".Length);
        }
        if (four)
        {
            left.antiAliasing = right.antiAliasing = 4;
            left.bindTextureMS = right.bindTextureMS = true;
        }
        bool d3d12 = true;
        bool throwDuringRender = mode == "winding-throw";
        GL.invertCulling = throwDuringRender; // Exercise restoration from either initial value.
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
#if UGEVR_V5_MONO
            Check(GL.invertCulling != throwDuringRender && eye.projectionMatrix.t < eye.projectionMatrix.b);
            if (markerResolve) Check(eye.allowMSAA && eye.targetTexture.antiAliasing == 4 &&
                eye.targetTexture.bindTextureMS && eye.actualRenderingPath == RenderingPath.Forward);
            if (throwDuringRender) throw new InvalidOperationException("Injected render exception");
            if (mode == "markers" || mode == "upright" || mode == "flip-right" || mode == "flip-both")
                MarkerGrid(eye, index, draws / 2 + 1, mode != "markers",
                           mode == "flip-both" || (mode == "flip-right" && draws / 2 == 2 && index == 1));
#else
            if (optics) DrawOptics(eye, draws / 2 + 1, index, swap && draws / 2 == 3, flat && draws / 2 == 1);
#endif
            else WarpDraw(draws / 2 + 1, index, center);
            ++draws;
#if UGEVR_V5_MONO
            if (args[1] == "xr-loss" && draws == 1) UnityEngine.XR.XRSettings.isDeviceActive = true;
            if (args[1] == "graphics-loss" && draws == 2) d3d12 = false;
            if (args[1] == "format-loss" && draws == 1) right.graphicsFormat = GraphicsFormat.B8G8R8A8_UNorm;
            if (mode == "winding-loss" && draws == 1) GL.invertCulling = false;
            if (mode == "msaa-unbound" && draws == 1) right.bindTextureMS = false;
            if (mode == "msaa-deferred" && draws == 1) eye.actualRenderingPath = RenderingPath.DeferredShading;
#endif
        };
        Check(!owner.Tick() && draws == 0 && transport.AwaitingFrame);
#if UGEVR_V5_MONO
        if (mode == "xr-loss" || mode == "graphics-loss" || mode == "format-loss" || mode == "winding-loss" ||
            throwDuringRender || mode == "msaa-unbound" || mode == "msaa-deferred")
        {
            bool xr = args[1] == "xr-loss";
            bool format = args[1] == "format-loss" || mode == "msaa-unbound";
            try { owner.Tick(); Check(false); }
            catch (InvalidOperationException error) {
                Check(error.Message.Contains(throwDuringRender ? "Injected render exception" :
                    mode == "winding-loss" ? "Eye winding changed" :
                    mode == "msaa-deferred" ? "V5 camera MSAA disabled" : format ? "Eye resource changed" :
                    xr ? "XRSettings.isDeviceActive" : "Built-in linear D3D12"));
            }
            Check(GL.invertCulling == throwDuringRender && queued == IntPtr.Zero && serial == 0);
            Check(draws == (throwDuringRender ? 0u : mode == "graphics-loss" ? 2u : 1u));
            Check(source.enabled && !source.targetTexture && Camera.onPreRender == null);
            Check(!owner.Stop() && serial == 0 && GetModuleHandle("openxr_loader.dll") != IntPtr.Zero);
            deliver();
            Check(owner.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
            WarpEnd();
            return;
        }
#endif
#if !UGEVR_V5_MONO
        var stale = new V5RenderTransport.Identity();
        IntPtr oldCallback = IntPtr.Zero;
#endif
        int skipped = 0;
        for (int n = 1; n <= 48; ++n)
        {
#if !UGEVR_V5_MONO
            if (focus && n == 3)
            {
                // Two complete wait/begin/end cycles, no acquired image or camera work.
                for (; skipped < 2; ++skipped)
                {
                    WarpIssue(oldCallback, 2);
                    Check(!owner.Tick() && transport.AwaitingFrame && transport.Current.Frame.Number == 2);
                    Check(serial == 2 && queued == IntPtr.Zero && draws == 4 && V5Retired(ref stale) < 0);
                    Check(source.enabled && !source.targetTexture && Camera.onPreRender == null);
                }
            }
#endif
            Check(!owner.Tick() && serial == n && draws == n * 2);
            var id = transport.Current;
            Check(id.Frame.Number == (ulong)(n + skipped) &&
                  id.Frame.DisplayTime == 123456789 + (n + skipped - 1) * 11111111);
#if !UGEVR_V5_MONO
            if (focus && n == 2) { stale = id; oldCallback = queued; }
            if (focus && n == 3)
            {
                Check(id.Frame.Generation == stale.Frame.Generation && id.Revision == stale.Revision &&
                      id.Epoch == stale.Epoch && V5Retired(ref stale) < 0);
                WarpIssue(oldCallback, 2);
            }
#endif
#if UGEVR_V5_MONO
            if (mode == "exit") Check(V5ExitAfter(ref id) == -1); // callback still pending
#endif
            if (n > 1) WarpIssue(queued, n - 1);
            Check(!owner.Tick() && !owner.Tick() && draws == n * 2);
            deliver();
            Check(!owner.Tick());
#if !UGEVR_V5_MONO
            if (focus && (n == 2 || n == 3))
            {
                // Previous producer completion cannot retire this pair. After
                // the new signal, a separate private queue gate still holds it.
                Check(FixtureFocusGate(1) == 1);
                WarpComplete();
                Check(!owner.Tick() && !owner.Tick() && draws == n * 2 && queued == IntPtr.Zero);
                Check(FixtureFocusGate(0) == 1);
            }
            else
#endif
            WarpComplete();
#if UGEVR_V5_MONO
            Check(!GL.invertCulling);
            if ((mode == "flip-right" && n == 3) || (mode == "flip-both" && n == 1))
            {
                try
                {
                    int polls = 0;
                    while (!owner.Tick()) { Check(++polls < 2000); Thread.Sleep(1); }
                    Check(false);
                }
                catch (InvalidOperationException error)
                {
                    Check(error.Message == "Invalid v5 camera transport state");
                }
                Check(draws == 2 * n && source.enabled && !source.targetTexture && Camera.onPreRender == null);
                if (markerResolve)
                {
                    Check(WarpResolvePairs() == n);
                    Console.WriteLine("WARP four-sample submissions before refusal: " + n);
                }
                Check(!owner.Stop() && serial == 0 && queued != IntPtr.Zero);
                deliver();
                Check(owner.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
                WarpEnd();
                Console.WriteLine(mode == "flip-both" ? "PASS WARP both inverted eyes refused on pair 1 and drained" :
                    "PASS WARP inverted right eye refused on pair 3 and drained");
                return;
            }
#endif
            while (!owner.Tick()) Thread.Sleep(1);
#if !UGEVR_V5_MONO
            int result;
            while ((result = FixtureRead(ref id)) == 0) Thread.Sleep(1);
            if ((swap && n == 4) || (flat && n == 2))
            {
                Check(result == -3 && FixtureDrain() == 1);
                Check(source.enabled && !source.targetTexture && Camera.onPreRender == null);
                Check(!owner.Stop() && serial == 0);
                deliver();
                Check(owner.Stop());
                WarpEnd();
                Console.WriteLine("PASS WARP optics " + (swap ? "swapped" : "uncanted") + " pair refused and drained");
                return;
            }
            Check(result == 1);
#endif
            Check(source.enabled && !source.targetTexture && Camera.onPreRender == null);
#if UGEVR_V5_MONO
            if (mode == "exit")
            {
                ulong luid;
                var staleExit = id;
                ++staleExit.Frame.DisplayTime;
                Check(V5BoundAdapter(out luid) == 1 && luid != 0 && V5ExitAfter(ref staleExit) == -1);
                Check(V5ExitAfter(ref id) == 0 && V5ExitAfter(ref id) == 0);
                int x, y;
                Check(transport.Refresh(42, false, false, out x, out y) == V5RenderTransport.BindingState.Pending);
                Check(V5ExitAfter(ref id) == 1 && draws == 2 && queued == IntPtr.Zero);
                Check(!owner.Stop() && serial == 0);
                deliver();
                Check(owner.Stop() && GetModuleHandle("openxr_loader.dll") == IntPtr.Zero);
                WarpEnd();
                return;
            }
#endif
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
        if (markerResolve)
        {
            Check(WarpResolvePairs() == 48 && !GL.invertCulling);
            Console.WriteLine("PASS WARP upright 48 four-sample pairs, canceled 49 before submission");
        }
#endif
        WarpEnd();
#if !UGEVR_V5_MONO
        if (focus)
        {
            Check(skipped == 2 && draws == 98 && source.enabled && !source.targetTexture && Camera.onPreRender == null);
            Console.WriteLine("PASS WARP optics focus 48 pairs, skipped 3-4, resumed 5, restored and drained");
        }
        else if (optics) Console.WriteLine("PASS WARP optics 48 pairs, six poses, 8192 pixels per eye");
#endif
        Console.WriteLine("PASS managed transport 48 pairs, late events, delayed fence and stop");
    }
}

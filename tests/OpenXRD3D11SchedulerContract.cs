using System;
using System.Threading;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.OpenXRD3D11Scheduler;
using Host = Ugevr.OpenXRD3D11Host;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

// Only the Unity surface is substituted. The real host retains and copies WARP textures.
namespace UnityEngine.Rendering
{
    public enum GraphicsDeviceType { Direct3D11 }
    public sealed class CommandBuffer : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void Event(int ticket, IntPtr data);
        internal List<Action> work = new List<Action>();
        internal bool executed = false;
        internal static int live;
        public CommandBuffer() { ++live; }
        public void Clear() { work.Clear(); executed = false; }
        public void Dispose() { work = null; --live; }
#if !NoEventData
        public void IssuePluginEventAndData(IntPtr callback, int ticket, IntPtr data)
        {
            var render = (Event)Marshal.GetDelegateForFunctionPointer(callback, typeof(Event));
            work.Add(() => { Graphics.order += ticket + " "; render(ticket, data); });
        }
#endif
    }
}

namespace UnityEngine
{
    enum ColorSpace { Gamma, Linear, Uninitialized }
    static class QualitySettings { internal static ColorSpace activeColorSpace = ColorSpace.Gamma; }
    static class SystemInfo { public static GraphicsDeviceType graphicsDeviceType { get { return GraphicsDeviceType.Direct3D11; } } }
    class Texture
    {
        internal IntPtr pointer;
        public IntPtr GetNativeTexturePtr() { return pointer; }
        public static implicit operator bool(Texture value) { return value != null; }
    }
    enum RenderTextureFormat { ARGB32, Other }
    class RenderTexture : Texture
    {
        // Exercise the same linear queue export as the controlled Unity player.
        public RenderTextureFormat format = RenderTextureFormat.ARGB32;
        public bool sRGB = false;
        public int width = 13, height = 7;
        public bool IsCreated() { return true; }
    }
    static class Graphics
    {
        internal static string order = "";
        internal static Action[] pending = null;
        internal static bool fail = false;
#if !NoExecute
        public static void ExecuteCommandBuffer(CommandBuffer buffer)
        {
            if (buffer.executed || pending != null) throw new Exception("buffer replay or overlap");
            buffer.executed = true;
            if (fail) throw new ApplicationException("execute");
            pending = buffer.work.ToArray();
        }
#endif
        internal static void Run(string expected, Action beforeTick = null)
        {
            if (CommandBuffer.live != 1) throw new Exception("buffer leaked");
            for (int i = 0; i < pending.Length; ++i)
            {
                if (i == pending.Length - 1 && beforeTick != null) beforeTick();
                pending[i]();
            }
            if (order != expected) throw new Exception("unexpected order: " + order);
            order = "";
            pending = null;
        }
    }
}

class SchedulerContract
{
    const string Library = "UgevrTestFixture.dll";
    static readonly string Loader = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "openxr_loader.dll");
    [DllImport(Library)] static extern void Setup(out IntPtr left, out IntPtr right);
    [DllImport(Library)] static extern void Verify(string expected, int retained, int copied);
    [DllImport(Library)] static extern void Finish();
    [DllImport(Library)] static extern void Configure(int first, int second, int selected, int storage,
        int noRightView, out IntPtr left, out IntPtr right);
    static IntPtr l = IntPtr.Zero, r = IntPtr.Zero;
    static WeakReference eye;
    static bool Record(CommandBuffer commands, Prediction p, out RenderTexture left, out RenderTexture right)
    {
        Check(p.Id.Generation != 0 && p.Id.DisplayTime != 0 && p.Width == 13 && p.Height == 7);
        left = new RenderTexture { pointer = l };
        right = new RenderTexture { pointer = r };
        eye = new WeakReference(left);
        commands.work.Add(() => Graphics.order += "LR ");
        return true;
    }
    static bool Partial(CommandBuffer commands, Prediction p, out RenderTexture left, out RenderTexture right)
    {
        Record(commands, p, out left, out right);
        right.width++;
        return true;
    }
    static bool ThrowCamera(CommandBuffer commands, Prediction p, out RenderTexture left, out RenderTexture right)
    {
        Record(commands, p, out left, out right);
        throw new ApplicationException("camera");
    }
    static void Check(bool ok) { if (!ok) throw new Exception("scheduler contract failed"); }

    static void Format(ColorSpace scene, int first, int second, int selected, int storage,
        bool noRightView = false, bool changeScene = false, bool allowFallback = true)
    {
        QualitySettings.activeColorSpace = scene;
        Configure(first, second, selected, storage, noRightView ? 1 : 0, out l, out r);
        var scheduler = new Scheduler(Loader, new Texture { pointer = l }, 28, allowFallback);
        Check(scheduler.Pump(Record) == Scheduler.Pass.Tick);
        Graphics.Run("-1 ");
        Host.Status status;
        Check(scheduler.Read(out status));
        int copied = 0;
        Console.WriteLine("Scene {0}, offered {1}/{2}, expected {3}, storage {4}, {5}",
            scene, first, second, selected, storage, status);
        bool mismatch = selected == 29 && storage != 29 && storage != 27;
        if (selected == 0 || mismatch)
        {
            Check(status.State == Host.Phase.Failed && status.Generation == 0 && status.Failure == -26 &&
                status.Stage == (selected == 0 ? 15 : 11));
            Verify(selected == 0 ? "CS" : "CPABS", 0, 0);
        }
        else
        {
            Verify("CPPWL", 0, 0);
            if (changeScene) QualitySettings.activeColorSpace = scene == ColorSpace.Gamma ? ColorSpace.Linear : ColorSpace.Gamma;
            Check(scheduler.Pump(Record) == (changeScene ? Scheduler.Pass.Refused : Scheduler.Pass.Submitted));
            Graphics.Run(changeScene ? "-2 " : "LR 1 -2 ");
            copied = changeScene || noRightView ? 0 : selected == 28 ? 1 : scene == ColorSpace.Gamma ? 3 : 2;
            Verify(changeScene ? "sPWL" : noRightView ? "AwRsPWL" : "AwREPWL", 0, copied);
            if (copied >= 2)
            {
                Check(scheduler.Pump(Record) == Scheduler.Pass.Submitted);
                Graphics.Run("LR 2 -3 ");
                Verify("AwREPWL", 0, copied);
            }
        }
        Check(!scheduler.TryDrain());
        Graphics.Run("0 ");
        Check(scheduler.TryDrain());
        Verify(status.State == Host.Phase.Failed ? "I" : "sABSI", 0, copied);
    }

    // Hold back each trailing tick until the producer starts its next pass.
    // The render thread remains the same throughout the lifetime of the host.
    static void Cadence(Texture device)
    {
        var scheduler = new Scheduler(Loader, device, 28);
        Check(scheduler.Pump(Record) == Scheduler.Pass.Tick);
        Graphics.Run("-1 ");
        Verify("CPPWL", 0, 1);
        Check(scheduler.Pump(Record) == Scheduler.Pass.Submitted);
        for (int i = 1; i <= 12; ++i)
        {
            var work = Graphics.pending;
            Graphics.pending = null;
            work[0]();
            // Alternate between arriving before completion and between events.
            if (i % 2 == 0) work[1]();
            var pass = Scheduler.Pass.Pending;
            using (var started = new ManualResetEvent(false))
            {
                var producer = new Thread(() => {
                    started.Set();
                    pass = scheduler.Pump(Record);
                });
                producer.Start();
                started.WaitOne();
                // Sleep(1) can round to an entire Windows timer quantum.
                var delay = System.Diagnostics.Stopwatch.StartNew();
                while (delay.ElapsedTicks < System.Diagnostics.Stopwatch.Frequency / 2000)
                    Thread.SpinWait(16);
                if (i % 2 != 0) work[1]();
                work[2]();
                producer.Join();
            }
            if (pass != Scheduler.Pass.Submitted || Graphics.order != "LR " + i + " -" + (i+1) + " ")
                throw new Exception("Late pass " + i + ": " + pass + ", events " + Graphics.order);
            Graphics.order = "";
            Verify("AwREPWL", 1, 1);
        }
        Graphics.Run("LR 13 -14 ");
        Verify("AwREPWL", 0, 1);
        Host.Status status;
        Check(scheduler.Read(out status) && status.Tick == 14 && status.Abandoned == 0);
        Check(!scheduler.TryDrain());
        Graphics.Run("0 ");
        Check(scheduler.TryDrain());
        if (CommandBuffer.live != 0) throw new Exception("Live buffers " + CommandBuffer.live);
        Verify("sABSI", 0, 1);
    }

    static void Main()
    {
#if NoEventData || NoExecute
        try { new Scheduler(Loader, null, 28); throw new Exception("missing API accepted"); }
        catch (NotSupportedException e)
        {
#if NoEventData
            Check(e.Message.Contains("IssuePluginEventAndData"));
#else
            Check(e.Message.Contains("ExecuteCommandBuffer"));
#endif
            Console.WriteLine(e.Message);
        }
#else
        Setup(out l, out r);
        var device = new Texture { pointer = l };
        var s = new Scheduler(Loader, device, 28);
        Check(s.Pump(Record) == Scheduler.Pass.Tick);
        // The game thread can advance before the first prediction, or between
        // a completion and the following tick on Unity's render thread.
        Action earlyPump = () => {
            var queued = Graphics.pending;
            Check(s.Pump(ThrowCamera) == Scheduler.Pass.Pending && Graphics.pending == queued);
        };
        earlyPump();
        Verify("", 1, 0);
        Graphics.Run("-1 ");
        Verify("CPPWL", 0, 0);
        Check(s.Pump(Record) == Scheduler.Pass.Submitted);
        GC.Collect();
        Check(eye.IsAlive);
        Verify("", 1, 0);
        earlyPump();
        Graphics.Run("LR 1 -2 ", earlyPump);
        Verify("AwREPWL", 0, 1);
        Check(s.Pump(Partial) == Scheduler.Pass.Skipped);
        Graphics.Run("2 -3 ");
        Check(s.Pump(null) == Scheduler.Pass.Skipped);
        Graphics.Run("3 -4 ");
        Verify("sPWLsPWL", 0, 1);
        Check(s.Pump(Record) == Scheduler.Pass.Submitted);
        Graphics.pending = null; // lost completion and tick
        Check(!s.TryDrain());
        Graphics.pending = null; // lost drain
        try { s.Pump(null); throw new Exception("pumped during stop"); }
        catch (InvalidOperationException) {}
        Verify("", 1, 1);
        Check(!s.TryDrain());
        Graphics.Run("0 ");
        Verify("sABSI", 0, 1);
        Host.Status status;
        Check(s.TryDrain() && s.TryDrain() && s.Read(out status) &&
            status.State == Host.Phase.Drained && status.DestroySession == 0 && status.Abandoned == 1);

        s = new Scheduler(Loader, device, 28);
        s.Pump(null);
        Graphics.Run("-1 ");
        try { s.Pump(ThrowCamera); throw new Exception("camera error swallowed"); }
        catch (ApplicationException e) { Check(e.Message == "camera"); }
        Graphics.Run("1 -2 ");
        Verify("CPPWLsPWL", 0, 1);
        Check(!s.TryDrain());
        Graphics.Run("0 ");
        Check(s.TryDrain());
        Verify("sABSI", 0, 1);

        s = new Scheduler(Loader, device, 28);
        Graphics.fail = true;
        try { s.Pump(null); throw new Exception("execute error swallowed"); }
        catch (ApplicationException e) { Check(e.Message == "execute"); }
        Graphics.fail = false;
        Check(CommandBuffer.live == 1 && !s.TryDrain());
        Graphics.Run("0 ");
        Check(s.TryDrain());
        Verify("", 0, 1);
        Cadence(device);
        Format(ColorSpace.Linear, 29, 28, 28, 27);
        Format(ColorSpace.Linear, 29, 0, 29, 29);
        Format(ColorSpace.Linear, 29, 0, 0, 29, allowFallback: false);
        Format(ColorSpace.Linear, 29, 0, 29, 27);
        Format(ColorSpace.Linear, 91, 29, 91, 90);
        Format(ColorSpace.Gamma, 29, 0, 29, 29);
        Format(ColorSpace.Gamma, 29, 0, 29, 27);
        Format(ColorSpace.Gamma, 91, 0, 91, 91);
        Format(ColorSpace.Gamma, 91, 29, 91, 90);
        Format(ColorSpace.Gamma, 91, 28, 28, 27);
        Format(ColorSpace.Gamma, 87, 10, 0, 87);
        Format(ColorSpace.Gamma, 29, 0, 0, 29, allowFallback: false);
        Format(ColorSpace.Gamma, 29, 0, 29, 87);
        Format(ColorSpace.Gamma, 91, 0, 91, 90, noRightView: true);
        Format(ColorSpace.Gamma, 29, 0, 29, 27, changeScene: true);
        Format(ColorSpace.Gamma, 29, 28, 28, 28);
        Format(ColorSpace.Uninitialized, 91, 0, 0, 91);
        Format(ColorSpace.Linear, 87, 10, 0, 87);
        Format(ColorSpace.Linear, 29, 0, 29, 87);
        Format(ColorSpace.Linear, 29, 0, 29, 27, noRightView: true);
        Format(ColorSpace.Linear, 29, 0, 29, 27, changeScene: true);
        Check(CommandBuffer.live == 0);
        Finish();
        Console.WriteLine("Scheduler passed with delayed commands, scripted host and CPU WARP.");
#endif
    }
}

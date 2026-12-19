using System;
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
        public void Clear() { work.Clear(); }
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
            if (CommandBuffer.live != 0) throw new Exception("buffer leaked");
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
        Check(CommandBuffer.live == 0 && !s.TryDrain());
        Graphics.Run("0 ");
        Check(s.TryDrain());
        Verify("", 0, 1);
        Finish();
        Console.WriteLine("Scheduler passed with delayed commands, scripted host and CPU WARP.");
#endif
    }
}

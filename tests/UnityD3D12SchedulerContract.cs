using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.UnityD3D12Scheduler;
using Texture = Ugevr.UnityD3D12Scheduler.Texture;

namespace UnityEngine.Rendering
{
    public enum GraphicsDeviceType { Other, Direct3D12 }
    public sealed class CommandBuffer : IDisposable
    {
        internal static bool Fail;
        internal IntPtr Callback, Token;
        internal int Id;
        public void IssuePluginEventAndData(IntPtr callback, int id, IntPtr token)
        {
            Contract.Check(Callback == IntPtr.Zero && callback != IntPtr.Zero && id == 0x12345 &&
                token != IntPtr.Zero && token == Scheduler.LastToken);
            Callback = callback;
            Id = id;
            Token = token;
            if (Fail) throw new ApplicationException();
        }
        public void Dispose() { }
    }
}

namespace UnityEngine
{
    public static class SystemInfo { public static GraphicsDeviceType graphicsDeviceType; }
    public static class Graphics
    {
        internal static CommandBuffer Pending;
        internal static bool Fail;
        public static void ExecuteCommandBuffer(CommandBuffer commands)
        {
            Contract.Check(Pending == null && commands.Callback != IntPtr.Zero);
            Pending = commands;
            if (Fail) throw new ApplicationException();
        }
    }
}

static class Contract
{
    const string Fixture = "SchedulerFixture.dll";
    [DllImport(Fixture)] static extern IntPtr Setup([Out] IntPtr[] resources);
    [DllImport(Fixture)] static extern void ResetDevice();
    [DllImport(Fixture)] static extern void CheckPixels(int targets);
    [DllImport(Fixture)] static extern void Block(uint value);
    [DllImport(Fixture)] static extern void Unblock(uint value);
    [DllImport(Fixture)] static extern void CheckUnload();
    [DllImport("UgevrUnityD3D12.dll")] static extern void UnityPluginLoad(IntPtr registry);
    [DllImport("UgevrUnityD3D12.dll")] static extern void UnityPluginUnload();
    delegate void Callback(int id, IntPtr token);

    sealed class Lease : IDisposable
    {
        internal bool Released;
        public void Dispose() { Check(!Released); Released = true; }
    }

    internal static void Check(bool ok)
    {
        if (!ok) throw new Exception("Scheduler assertion failed");
    }

    static void Throws<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T));
    }

    static void Invoke(CommandBuffer commands, int id, IntPtr token)
    {
        var callback = (Callback)Marshal.GetDelegateForFunctionPointer(commands.Callback, typeof(Callback));
        callback(id, token);
    }

    static CommandBuffer Deliver()
    {
        var commands = Graphics.Pending;
        Graphics.Pending = null;
        Invoke(commands, commands.Id, commands.Token);
        return commands;
    }

    static void Run()
    {
        Check(Marshal.SizeOf(typeof(Scheduler.Status)) == 24 && Marshal.SizeOf(typeof(Texture)) == 16);
        var pointers = new IntPtr[5];
        UnityPluginLoad(Setup(pointers));
        var status = Scheduler.Read();
        ulong gen = status.Generation;
        Check(gen != 0 && status.EventId == 0x12345 && status.Result == Scheduler.Result.Ready);
        Throws<ArgumentException>(() => new Texture(pointers[0], null));
        Throws<ArgumentException>(() => new Texture(pointers[0], (Scheduler.State)16));
        Throws<ArgumentException>(() => new Texture(IntPtr.Zero, Scheduler.State.Common));
        Check(new Texture(pointers[0], Scheduler.State.Common).Present);
        var textures = Array.ConvertAll(pointers, p => new Texture(p, Scheduler.State.RenderTarget));
        Texture l = textures[0], r = textures[1], target = textures[2];
        Throws<ArgumentNullException>(() => Scheduler.Copy(gen, null, l, r, target));
        var rejected = new Lease();
        Throws<NotSupportedException>(() => Scheduler.Copy(gen, rejected, l, r, target));
        Check(rejected.Released);
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D12;
        Check(!Scheduler.Copy(gen, new Lease(), l, r, default(Texture)));
        Check(!Scheduler.Copy(gen, new Lease(), l, r, target, default(Texture)));
        CommandBuffer.Fail = true;
        var failed = new Lease();
        Throws<ApplicationException>(() => Scheduler.Copy(gen, failed, l, r, target));
        Check(!Scheduler.Read().Outstanding && failed.Released && Graphics.Pending == null);
        CommandBuffer.Fail = false;

        var stale = new Lease();
        Check(Scheduler.Copy(gen, stale, l, r, target));
        var old = Graphics.Pending;
        Check(!Scheduler.Copy(gen, stale, l, r, target) && !stale.Released);
        var competing = new Lease();
        Check(!Scheduler.Copy(gen, competing, l, r, target) && competing.Released);
        Invoke(old, old.Id + 1, old.Token);
        Invoke(old, old.Id, IntPtr.Zero);
        Check(Scheduler.Read().Outstanding && !stale.Released && !Scheduler.Poll());
        ResetDevice();
        Check(!Scheduler.TryDrain(false) && !stale.Released);
        Graphics.Pending = null; // Controlled stream discard.
        Check(Scheduler.CancelDiscarded(old.Token) && !Scheduler.CancelDiscarded(old.Token));
        Check(Scheduler.TryDrain(false) && stale.Released);
        Check(!Scheduler.Copy(gen, new Lease(), l, r, target));
        Check(Scheduler.Read().Generation > gen);
        gen = Scheduler.Read().Generation;
        var invalid = new Lease();
        Check(Scheduler.Copy(gen, invalid, l, l, target));
        Deliver();
        Check(Scheduler.Read().Result == Scheduler.Result.InvalidTexture && invalid.Released);
        CheckPixels(0);

        var gated = new Lease();
        Block(1);
        Check(Scheduler.Copy(gen, gated, l, r, target));
        Check(!Scheduler.CancelDiscarded(old.Token));
        Invoke(old, old.Id, old.Token);
        Check(Scheduler.Read().Outstanding && Graphics.Pending.Token != old.Token);
        var copy = Deliver();
        status = Scheduler.Read();
        Check(status.Result == Scheduler.Result.Queued && status.InFlight && !gated.Released);
        Check(Scheduler.Poll() && Graphics.Pending.Token != copy.Token);
        Invoke(copy, copy.Id, copy.Token);
        Check(Scheduler.Read().Outstanding);
        Deliver();
        Check(Scheduler.Read().Result == Scheduler.Result.Pending);
        CommandBuffer.Fail = true;
        Throws<ApplicationException>(() => Scheduler.Poll());
        Check(!Scheduler.Read().Outstanding && !gated.Released);
        CommandBuffer.Fail = false;
        ResetDevice();
        Check(Scheduler.Read().RetirementRequired && !Scheduler.TryDrain(false) && !gated.Released);
        Unblock(1);
        CheckPixels(1);
        Check(Scheduler.TryDrain(false) && gated.Released);

        gen = Scheduler.Read().Generation;
        var separate = new Lease();
        Check(Scheduler.Copy(gen, separate, l, r, textures[3], textures[4]));
        Deliver();
        CheckPixels(2);
        Check(Scheduler.Poll());
        Deliver();
        status = Scheduler.Read();
        Check(status.Result == Scheduler.Result.Complete && !status.InFlight && separate.Released);

        Graphics.Fail = true;
        var uncertain = new Lease();
        Block(2);
        Throws<ApplicationException>(() => Scheduler.Copy(gen, uncertain, l, r, target));
        Check(Scheduler.Read().Outstanding && !uncertain.Released && !Scheduler.Poll());
        Deliver();
        Check(Scheduler.Read().InFlight && !Scheduler.Poll());
        Check(!Scheduler.TryDrain(true) && !uncertain.Released);
        Unblock(2);
        CheckPixels(1);
        Check(Scheduler.TryDrain(true) && uncertain.Released && !Scheduler.Poll());
        Check(!Scheduler.Copy(gen, new Lease(), l, r, target));
        UnityPluginUnload();
        CheckUnload();
        Console.WriteLine("Managed D3D12 scheduler: ABI, tickets, stereo, reset, cancellation and drain passed.");
    }

    static int Main()
    {
        try { Run(); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using UGEVR.Pose;

internal static class Program
{
    [DllImport("ControlledPose", CallingConvention = CallingConvention.Cdecl)]
    private static extern PoseStatus Start(ref PoseDescriptor descriptor);
    [DllImport("ControlledPose", CallingConvention = CallingConvention.Cdecl)]
    private static extern PoseStatus Stop();
    [DllImport("ControlledPose", CallingConvention = CallingConvention.Cdecl)]
    private static extern PoseStatus Publish(ulong generation, ulong frame, out int code, out int threw);

    [DllImport("ControlledPose", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Malformed(ref PoseDescriptor descriptor, ulong fault);

    private const ulong Generation = 0x100000002, Frame = 0x200000003;
    private static PoseBorrow saved;
    private static HeadPose copy;
    private static WeakReference registration;
    private static int calls;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Send(ulong generation, ulong frame, PoseStatus expected)
    {
        int code, threw;
        PoseStatus actual = Publish(generation, frame, out code, out threw);
        Check(actual == expected && threw == 0 &&
              code == (expected == PoseStatus.CallbackFailed ? (int)expected : 0),
              "publish returned " + actual + ", code " + code + ", threw " + threw);
    }

    private static void Receive(PoseBorrow borrow)
    {
        HeadPose ignored;
        if (saved != null) Check(saved.TryRead(out ignored) == PoseStatus.Expired, "old borrow");
        saved = borrow;
        Check(borrow.TryRead(out copy) == PoseStatus.Ok, "read");
        var client = (PoseClient)registration.Target;
        Check(client.Stop() == PoseStatus.Busy, "stop during callback");
        PoseStatus read = PoseStatus.Ok, stop = PoseStatus.Ok;
        var worker = new Thread(() => {
            HeadPose value;
            read = borrow.TryRead(out value);
            stop = client.Stop();
        });
        worker.Start();
        worker.Join();
        Check(read == PoseStatus.WrongThread && stop == PoseStatus.WrongThread, "worker");
        ++calls;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Register(Action<PoseBorrow> receive)
    {
        PoseClient client;
        Check(PoseClient.Start(Start, Stop, receive, out client) == PoseStatus.Ok, "start");
        return new WeakReference(client);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Detach()
    {
        var client = (PoseClient)registration.Target;
        Check(client.Stop() == PoseStatus.Ok && client.Stop() == PoseStatus.Ok, "stop");
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static void Main()
    {
        Check(IntPtr.Size == 8 && Marshal.SizeOf(typeof(PoseDescriptor)) == 40 &&
              Marshal.SizeOf(typeof(HeadPose)) == 80, "x64 layout");
        Send(Generation, Frame, PoseStatus.Stopped);
        registration = Register(Receive);
        PoseClient rejected;
        Check(PoseClient.Start(Start, Stop, Receive, out rejected) == PoseStatus.Busy &&
              rejected == null, "duplicate registration");
        Collect();
        Send(Generation, Frame, PoseStatus.Ok);
        HeadPose ignored;
        Check(saved.TryRead(out ignored) == PoseStatus.Expired, "expired after return");
        Check(copy.Generation == Generation && copy.Frame == Frame && copy.X == 1.25 &&
              copy.Y == -2.5 && copy.Z == 3.75 && copy.Qx == 0.1 && copy.Qy == -0.2 &&
              copy.Qz == 0.3 && copy.Qw == 0.9273618495495703, "snapshot");
        Send(Generation, Frame, PoseStatus.Expired);
        Collect();
        Send(Generation + 1, 1, PoseStatus.Ok);
        Check(calls == 2 && copy.Frame == 1 && copy.Generation == Generation + 1, "replacement");
        Detach();
        Collect();
        Check(!registration.IsAlive, "root leaked after stop");
        Send(Generation + 1, 2, PoseStatus.Stopped);

        PoseClient failed;
        Check(PoseClient.Start(Start, Stop, borrow => {
            saved = borrow;
            throw new InvalidOperationException();
        }, out failed) == PoseStatus.Ok, "throwing client");
        saved = null;
        Send(Generation + 1, 2, PoseStatus.CallbackFailed);
        Check(saved.TryRead(out ignored) == PoseStatus.Expired, "expired after throw");
        Send(Generation + 1, 3, PoseStatus.Stopped);
        registration = Register(Receive);
        Check(failed.Stop() == PoseStatus.Ok, "failed client stop");
        Send(Generation + 1, 3, PoseStatus.Ok);
        Detach();
        registration = Register(borrow => { throw new InvalidOperationException(); });
        Send(Generation + 1, 4, PoseStatus.CallbackFailed);
        Collect();
        Check(!registration.IsAlive, "root leaked after callback failure");
        var descriptor = new PoseDescriptor();
        PoseClient probe;
        PoseStatus expected = PoseStatus.Version;
        Check(PoseClient.Start((ref PoseDescriptor d) => { descriptor = d; return PoseStatus.Ok; },
            () => PoseStatus.Ok, borrow => {
                HeadPose rejectedPose;
                Check(borrow.TryRead(out rejectedPose) == expected && rejectedPose.Frame == 0, "invalid host payload");
            }, out probe) == PoseStatus.Ok, "probe registration");
        Check(Malformed(ref descriptor, 1) == 0 && Malformed(ref descriptor, 2) == 0, "size and ABI version");
        expected = PoseStatus.Expired;
        Check(Malformed(ref descriptor, 3) == 0 && probe.Stop() == PoseStatus.Ok, "generation");
        Console.WriteLine("Managed pose SDK x64 passed on CLR " + Environment.Version);
    }
}

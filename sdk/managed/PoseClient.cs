using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace UGEVR.Pose
{
    public enum PoseStatus
    {
        Ok = FrameSubscription.Ok, Invalid = FrameSubscription.Invalid, Version = FrameSubscription.VersionMismatch,
        Unsupported = FrameSubscription.Unsupported, WrongPhase = FrameSubscription.WrongPhase,
        WrongThread = FrameSubscription.WrongThread, Expired = FrameSubscription.Expired,
        Stopped = FrameSubscription.Stopped, Busy = FrameSubscription.Busy,
        CallbackFailed = FrameSubscription.CallbackFailed, Exhausted = FrameSubscription.Exhausted
    }

    // Blittable prefix of ugevr_pose_client for the host's start binding.
    [StructLayout(LayoutKind.Sequential)]
    public struct PoseDescriptor
    {
        public uint Size, Version;
        public ulong RequiredCapabilities;
        public uint Phase, Thread;
        public IntPtr OnPose, User;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HeadPose
    {
        internal uint Size, Version;
        public ulong Generation, Frame;
        public double X, Y, Z, Qx, Qy, Qz, Qw;
    }

    internal static class Abi
    {
        internal const uint Ready = 1;
        internal const ulong Head = 1;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate PoseStatus Read(FrameSubscription.Handle handle, ref HeadPose pose);
    }

    public sealed class PoseBorrow
    {
        private readonly Thread owner = Thread.CurrentThread;
        private readonly FrameSubscription.Handle handle;
        private Abi.Read read;

        internal PoseBorrow(IntPtr function, FrameSubscription.Handle handle)
        {
            this.handle = handle;
            read = (Abi.Read)Marshal.GetDelegateForFunctionPointer(function, typeof(Abi.Read));
        }

        internal void Expire() { read = null; }

        public PoseStatus TryRead(out HeadPose pose)
        {
            pose = default(HeadPose);
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (read == null) return PoseStatus.Expired;
            uint size = (uint)Marshal.SizeOf(typeof(HeadPose));
            var value = new HeadPose { Size = size, Version = FrameSubscription.Version };
            PoseStatus status = read(handle, ref value);
            if (status == PoseStatus.Ok)
                status = (PoseStatus)handle.Validate(value.Size, value.Version, size, value.Generation);
            if (status == PoseStatus.Ok) pose = value;
            return status;
        }
    }

    public sealed class PoseClient
    {
        public delegate PoseStatus StartHost(ref PoseDescriptor descriptor);
        public delegate PoseStatus StopHost();

        private readonly FrameSubscription subscription;
        private readonly Action<PoseBorrow> consume;

        private PoseClient(StopHost stop, Action<PoseBorrow> consume)
        {
            subscription = new FrameSubscription(Abi.Head, Abi.Ready, () => (int)stop(), Deliver);
            this.consume = consume;
        }

        public static PoseStatus Start(StartHost start, StopHost stop, Action<PoseBorrow> consume,
                                       out PoseClient client)
        {
            client = null;
            if (start == null || stop == null || consume == null) return PoseStatus.Invalid;
            var pending = new PoseClient(stop, consume);
            var descriptor = new PoseDescriptor {
                Size = (uint)Marshal.SizeOf(typeof(PoseDescriptor)), Version = FrameSubscription.Version,
                RequiredCapabilities = Abi.Head, Phase = Abi.Ready, Thread = FrameSubscription.Owner,
                OnPose = FrameSubscription.Entry
            };
            var status = (PoseStatus)pending.subscription.Start(user => {
                descriptor.User = user;
                return (int)start(ref descriptor);
            });
            if (status == PoseStatus.Ok) client = pending;
            return status;
        }

        public PoseStatus Stop() { return (PoseStatus)subscription.Stop(); }

        private int Deliver(IntPtr function, FrameSubscription.Handle handle)
        {
            var borrow = new PoseBorrow(function, handle);
            try { consume(borrow); }
            finally { borrow.Expire(); }
            return FrameSubscription.Ok;
        }
    }
}

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace UGEVR.Pose
{
    public enum PoseStatus
    {
        Ok = 0, Invalid = -1, Version = -2, Unsupported = -3, WrongPhase = -4,
        WrongThread = -5, Expired = -6, Stopped = -7, Busy = -8,
        CallbackFailed = -9, Exhausted = -10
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
        internal const uint Version = 1, Ready = 1, Owner = 1;
        internal const ulong Head = 1;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Handle
        {
            public ulong Lease, Generation, Owner;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Api
        {
            public uint Size, Version;
            public ulong Capabilities;
            public uint Phase, Thread;
            public IntPtr Read;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int Callback(IntPtr user, IntPtr api, Handle handle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate PoseStatus Read(Handle handle, ref HeadPose pose);
    }

    public sealed class PoseBorrow
    {
        private readonly Thread owner = Thread.CurrentThread;
        private readonly Abi.Handle handle;
        private Abi.Read read;

        internal PoseBorrow(IntPtr function, Abi.Handle handle)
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
            var value = new HeadPose { Size = (uint)Marshal.SizeOf(typeof(HeadPose)), Version = Abi.Version };
            PoseStatus status = read(handle, ref value);
            if (status == PoseStatus.Ok) pose = value;
            return status;
        }
    }

    public sealed class PoseClient
    {
        public delegate PoseStatus StartHost(ref PoseDescriptor descriptor);
        public delegate PoseStatus StopHost();

        // The trampoline must remain callable through the native return even on failure.
        private static readonly Abi.Callback Trampoline = Dispatch;
        private readonly Thread owner = Thread.CurrentThread;
        private readonly StopHost stop;
        private readonly Action<PoseBorrow> consume;
        private GCHandle root;

        private PoseClient(StopHost stop, Action<PoseBorrow> consume)
        {
            this.stop = stop;
            this.consume = consume;
        }

        public static PoseStatus Start(StartHost start, StopHost stop, Action<PoseBorrow> consume,
                                       out PoseClient client)
        {
            client = null;
            if (start == null || stop == null || consume == null) return PoseStatus.Invalid;
            var pending = new PoseClient(stop, consume);
            var descriptor = new PoseDescriptor {
                Size = (uint)Marshal.SizeOf(typeof(PoseDescriptor)), Version = Abi.Version,
                RequiredCapabilities = Abi.Head, Phase = Abi.Ready, Thread = Abi.Owner,
                OnPose = Marshal.GetFunctionPointerForDelegate(Trampoline)
            };
            pending.root = GCHandle.Alloc(pending);
            try
            {
                descriptor.User = GCHandle.ToIntPtr(pending.root);
                PoseStatus status = start(ref descriptor);
                if (status == PoseStatus.Ok) client = pending;
                return status;
            }
            finally
            {
                if (client == null) pending.root.Free();
            }
        }

        public PoseStatus Stop()
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (!root.IsAllocated) return PoseStatus.Ok;
            PoseStatus status = stop();
            if (status == PoseStatus.Ok) root.Free();
            return status;
        }

#if ENABLE_IL2CPP && !UNITY_EDITOR
        // Unity must emit a reverse P/Invoke wrapper when compiling this client from source.
        [AOT.MonoPInvokeCallback(typeof(Abi.Callback))]
#endif
        private static int Dispatch(IntPtr user, IntPtr api, Abi.Handle handle)
        {
            PoseClient client = null;
            try
            {
                client = (PoseClient)GCHandle.FromIntPtr(user).Target;
                PoseStatus status = client.Deliver(api, handle);
                if (status == PoseStatus.Ok) return 0;
                client.root.Free();
                return (int)status;
            }
            catch
            {
                if (client != null && client.root.IsAllocated) client.root.Free();
                return (int)PoseStatus.CallbackFailed;
            }
        }

        private PoseStatus Deliver(IntPtr pointer, Abi.Handle handle)
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (pointer == IntPtr.Zero || (uint)Marshal.ReadInt32(pointer) < Marshal.SizeOf(typeof(Abi.Api)))
                return PoseStatus.Invalid;
            var api = (Abi.Api)Marshal.PtrToStructure(pointer, typeof(Abi.Api));
            if (api.Version != Abi.Version) return PoseStatus.Version;
            if ((api.Capabilities & Abi.Head) == 0) return PoseStatus.Unsupported;
            if (api.Phase != Abi.Ready) return PoseStatus.WrongPhase;
            if (api.Thread != Abi.Owner) return PoseStatus.WrongThread;
            if (api.Read == IntPtr.Zero) return PoseStatus.Invalid;

            var borrow = new PoseBorrow(api.Read, handle);
            try { consume(borrow); }
            finally { borrow.Expire(); }
            return PoseStatus.Ok;
        }
    }
}

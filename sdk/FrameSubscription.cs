using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace UGEVR
{
    // Compile into each standalone client. Both v1 tables have this prefix
    // and pass the same three-word token to a synchronous cdecl callback.
    internal sealed class FrameSubscription
    {
        internal const uint Version = 1, Owner = 1;
        internal const int Ok = 0, Invalid = -1, VersionMismatch = -2, Unsupported = -3,
            WrongPhase = -4, WrongThread = -5, Expired = -6, Stopped = -7, Busy = -8,
            CallbackFailed = -9, Exhausted = -10;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Handle
        {
            public ulong Lease, Generation, Owner;

            internal int Validate(uint size, uint version, uint required, ulong generation)
            {
                if (size < required || version != Version) return VersionMismatch;
                return generation == Generation ? Ok : Expired;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Api
        {
            public uint Size, Version;
            public ulong Capabilities;
            public uint Phase, Thread;
            public IntPtr Read;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Callback(IntPtr user, IntPtr api, Handle handle);

        // The trampoline stays rooted even when a failing callback releases its client.
        private static readonly Callback Trampoline = Dispatch;
        internal static readonly IntPtr Entry = Marshal.GetFunctionPointerForDelegate(Trampoline);
        private readonly Thread owner = Thread.CurrentThread;
        private readonly ulong capability;
        private readonly uint phase;
        private readonly Func<int> stop;
        private readonly Func<IntPtr, Handle, int> deliver;
        private GCHandle root;

        internal FrameSubscription(ulong capability, uint phase, Func<int> stop, Func<IntPtr, Handle, int> deliver)
        {
            this.capability = capability;
            this.phase = phase;
            this.stop = stop;
            this.deliver = deliver;
        }

        internal int Start(Func<IntPtr, int> start)
        {
            int status = Invalid;
            root = GCHandle.Alloc(this);
            try { return status = start(GCHandle.ToIntPtr(root)); }
            finally { if (status != Ok && root.IsAllocated) root.Free(); }
        }

        internal int Stop()
        {
            if (Thread.CurrentThread != owner) return WrongThread;
            if (!root.IsAllocated) return Ok;
            int status = stop();
            if (status == Ok) root.Free();
            return status;
        }

#if ENABLE_IL2CPP && !UNITY_EDITOR
        [AOT.MonoPInvokeCallback(typeof(Callback))]
#endif
        private static int Dispatch(IntPtr user, IntPtr api, Handle handle)
        {
            FrameSubscription client = null;
            int status = CallbackFailed;
            try
            {
                client = (FrameSubscription)GCHandle.FromIntPtr(user).Target;
                status = client.Deliver(api, handle);
            }
            catch { return CallbackFailed; }
            finally
            {
                if (status != Ok && client != null && client.root.IsAllocated) client.root.Free();
            }
            return status;
        }

        private int Deliver(IntPtr pointer, Handle handle)
        {
            if (Thread.CurrentThread != owner) return WrongThread;
            if (pointer == IntPtr.Zero || (uint)Marshal.ReadInt32(pointer) < Marshal.SizeOf(typeof(Api)))
                return Invalid;
            var api = (Api)Marshal.PtrToStructure(pointer, typeof(Api));
            if (api.Version != Version) return VersionMismatch;
            if ((api.Capabilities & capability) == 0) return Unsupported;
            if (api.Phase != phase) return WrongPhase;
            if (api.Thread != Owner) return WrongThread;
            return api.Read == IntPtr.Zero ? Invalid : deliver(api.Read, handle);
        }
    }
}

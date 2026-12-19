using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace UGEVR.Actions
{
    public enum ActionStatus
    {
        Ok = 0, Invalid = -1, Version = -2, Unsupported = -3, WrongPhase = -4,
        WrongThread = -5, Expired = -6, Stopped = -7, Busy = -8,
        CallbackFailed = -9, Exhausted = -10
    }

    // Blittable prefix of ugevr_action_client for the host's start binding.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionDescriptor
    {
        public uint Size, Version;
        public ulong RequiredCapabilities;
        public uint Phase, Thread;
        public ActionOrigin Origin;
        public IntPtr OnActions, User;
    }

    public enum ActionSource : uint { OpenXR = 1 }
    public enum ActionProfile : uint { Touch = 1, Index = 2 }
    public enum ActionEvent : uint { Admitted = 1, Sample = 2, Cancelled = 3 }
    [Flags]
    public enum ActionButtons : uint { West = 1, South = 2, East = 4, Start = 8 }

    [StructLayout(LayoutKind.Sequential)]
    public struct ActionOrigin
    {
        public ulong Binding;
        public ActionSource Source;
        public ActionProfile Profile;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ActionSnapshot
    {
        internal uint Size, Version;
        public ActionOrigin Origin;
        public ulong Generation, Frame, Epoch;
        public long DisplayTime;
        public ActionEvent Event;
        public ActionButtons Buttons;
        public double MoveX, MoveY, LookX, LookY, Trigger;

        public static ActionSnapshot Create(ActionOrigin origin)
        {
            return new ActionSnapshot {
                Size = (uint)Marshal.SizeOf(typeof(ActionSnapshot)), Version = Abi.Version, Origin = origin
            };
        }
    }

    internal static class Abi
    {
        internal const uint Version = 1, Ready = 2, Owner = 1;
        internal const ulong Actions = 2;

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
        internal delegate ActionStatus Read(Handle handle, ref ActionSnapshot snapshot);
    }

    public sealed class ActionBorrow
    {
        private readonly Thread owner = Thread.CurrentThread;
        private ActionSnapshot snapshot;
        private bool active = true;

        internal ActionBorrow(ActionSnapshot value) { snapshot = value; }
        internal void Expire() { active = false; snapshot = default(ActionSnapshot); }

        public ActionStatus TryRead(out ActionSnapshot value)
        {
            value = default(ActionSnapshot);
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (!active) return ActionStatus.Expired;
            value = snapshot;
            return ActionStatus.Ok;
        }
    }

    public sealed class ActionClient
    {
        public delegate ActionStatus StartHost(ref ActionDescriptor descriptor);
        public delegate ActionStatus StopHost();

        // The trampoline must remain callable through the native return even on failure.
        private static readonly Abi.Callback Trampoline = Dispatch;
        private readonly Thread owner = Thread.CurrentThread;
        private readonly ActionOrigin origin;
        private readonly StopHost stop;
        private readonly Action<ActionBorrow> consume;
        private GCHandle root;

        private ActionClient(ActionOrigin origin, StopHost stop, Action<ActionBorrow> consume)
        {
            this.origin = origin;
            this.stop = stop;
            this.consume = consume;
        }

        public static ActionStatus Start(StartHost start, StopHost stop, ActionOrigin origin,
                                         Action<ActionBorrow> consume, out ActionClient client)
        {
            client = null;
            if (start == null || stop == null || consume == null) return ActionStatus.Invalid;
            var pending = new ActionClient(origin, stop, consume);
            var descriptor = new ActionDescriptor {
                Size = (uint)Marshal.SizeOf(typeof(ActionDescriptor)), Version = Abi.Version,
                RequiredCapabilities = Abi.Actions, Phase = Abi.Ready, Thread = Abi.Owner,
                Origin = origin, OnActions = Marshal.GetFunctionPointerForDelegate(Trampoline)
            };
            pending.root = GCHandle.Alloc(pending);
            try
            {
                descriptor.User = GCHandle.ToIntPtr(pending.root);
                ActionStatus status = start(ref descriptor);
                if (status == ActionStatus.Ok) client = pending;
                return status;
            }
            finally
            {
                if (client == null) pending.root.Free();
            }
        }

        public ActionStatus Stop()
        {
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (!root.IsAllocated) return ActionStatus.Ok;
            ActionStatus status = stop();
            if (status == ActionStatus.Ok) root.Free();
            return status;
        }

        private static int Dispatch(IntPtr user, IntPtr api, Abi.Handle handle)
        {
            ActionClient client = null;
            try
            {
                client = (ActionClient)GCHandle.FromIntPtr(user).Target;
                ActionStatus status = client.Deliver(api, handle);
                if (status == ActionStatus.Ok) return 0;
                client.root.Free();
                return (int)status;
            }
            catch
            {
                if (client != null && client.root.IsAllocated) client.root.Free();
                return (int)ActionStatus.CallbackFailed;
            }
        }

        private ActionStatus Deliver(IntPtr pointer, Abi.Handle handle)
        {
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (pointer == IntPtr.Zero || (uint)Marshal.ReadInt32(pointer) < Marshal.SizeOf(typeof(Abi.Api)))
                return ActionStatus.Invalid;
            var api = (Abi.Api)Marshal.PtrToStructure(pointer, typeof(Abi.Api));
            if (api.Version != Abi.Version) return ActionStatus.Version;
            if ((api.Capabilities & Abi.Actions) == 0) return ActionStatus.Unsupported;
            if (api.Phase != Abi.Ready) return ActionStatus.WrongPhase;
            if (api.Thread != Abi.Owner) return ActionStatus.WrongThread;
            if (api.Read == IntPtr.Zero) return ActionStatus.Invalid;

            var read = (Abi.Read)Marshal.GetDelegateForFunctionPointer(api.Read, typeof(Abi.Read));
            uint size = (uint)Marshal.SizeOf(typeof(ActionSnapshot));
            var value = new ActionSnapshot { Size = size, Version = Abi.Version };
            ActionStatus status = read(handle, ref value);
            if (status != ActionStatus.Ok) return status;
            if (value.Size < size || value.Version != Abi.Version) return ActionStatus.Version;
            if (value.Generation != handle.Generation || value.Origin.Binding != origin.Binding ||
                value.Origin.Source != origin.Source || value.Origin.Profile != origin.Profile)
                return ActionStatus.Expired;
            var borrow = new ActionBorrow(value);
            try { consume(borrow); }
            finally { borrow.Expire(); }
            return ActionStatus.Ok;
        }
    }
}

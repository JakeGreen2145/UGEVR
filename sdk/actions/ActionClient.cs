using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace UGEVR.Actions
{
    public enum ActionStatus
    {
        Ok = FrameSubscription.Ok, Invalid = FrameSubscription.Invalid, Version = FrameSubscription.VersionMismatch,
        Unsupported = FrameSubscription.Unsupported, WrongPhase = FrameSubscription.WrongPhase,
        WrongThread = FrameSubscription.WrongThread, Expired = FrameSubscription.Expired,
        Stopped = FrameSubscription.Stopped, Busy = FrameSubscription.Busy,
        CallbackFailed = FrameSubscription.CallbackFailed, Exhausted = FrameSubscription.Exhausted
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
                Size = (uint)Marshal.SizeOf(typeof(ActionSnapshot)), Version = FrameSubscription.Version, Origin = origin
            };
        }
    }

    internal static class Abi
    {
        internal const uint Ready = 2;
        internal const ulong Actions = 2;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate ActionStatus Read(FrameSubscription.Handle handle, ref ActionSnapshot snapshot);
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

        private readonly FrameSubscription subscription;
        private readonly ActionOrigin origin;
        private readonly Action<ActionBorrow> consume;

        private ActionClient(ActionOrigin origin, StopHost stop, Action<ActionBorrow> consume)
        {
            this.origin = origin;
            subscription = new FrameSubscription(Abi.Actions, Abi.Ready, () => (int)stop(), Deliver);
            this.consume = consume;
        }

        public static ActionStatus Start(StartHost start, StopHost stop, ActionOrigin origin,
                                         Action<ActionBorrow> consume, out ActionClient client)
        {
            client = null;
            if (start == null || stop == null || consume == null) return ActionStatus.Invalid;
            var pending = new ActionClient(origin, stop, consume);
            var descriptor = new ActionDescriptor {
                Size = (uint)Marshal.SizeOf(typeof(ActionDescriptor)), Version = FrameSubscription.Version,
                RequiredCapabilities = Abi.Actions, Phase = Abi.Ready, Thread = FrameSubscription.Owner,
                Origin = origin, OnActions = FrameSubscription.Entry
            };
            var status = (ActionStatus)pending.subscription.Start(user => {
                descriptor.User = user;
                return (int)start(ref descriptor);
            });
            if (status == ActionStatus.Ok) client = pending;
            return status;
        }

        public ActionStatus Stop() { return (ActionStatus)subscription.Stop(); }

        private int Deliver(IntPtr function, FrameSubscription.Handle handle)
        {
            var read = (Abi.Read)Marshal.GetDelegateForFunctionPointer(function, typeof(Abi.Read));
            uint size = (uint)Marshal.SizeOf(typeof(ActionSnapshot));
            var value = new ActionSnapshot { Size = size, Version = FrameSubscription.Version };
            var status = read(handle, ref value);
            if (status != ActionStatus.Ok) return (int)status;
            int validation = handle.Validate(value.Size, value.Version, size, value.Generation);
            if (validation != FrameSubscription.Ok) return validation;
            if (value.Origin.Binding != origin.Binding || value.Origin.Source != origin.Source ||
                value.Origin.Profile != origin.Profile) return FrameSubscription.Expired;
            var borrow = new ActionBorrow(value);
            try { consume(borrow); }
            finally { borrow.Expire(); }
            return FrameSubscription.Ok;
        }
    }
}

using System;
using System.Runtime.InteropServices;
using System.Threading;
using Scheduler = Ugevr.UnityD3D12Scheduler;

namespace Ugevr
{
    // One owned pair. The host supplies a previously authorized compositor and
    // separate scheduler-join and compositor-retirement evidence. Neither a
    // successful Submit nor the producer's copy fence proves consumer retirement.
    // The join proof covers the entire callback lineage ending at the supplied token.
    internal sealed class UnityD3D12OpenVROwner : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Binding
        {
            internal IntPtr Device, Queue;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr CurrentCallback(IntPtr context, Scheduler.Frame frame, IntPtr queue);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool JoinedCallback(IntPtr context, IntPtr token);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool RetiredCallback(IntPtr context, Scheduler.Frame frame);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Callbacks
        {
            internal IntPtr Context;
            internal CurrentCallback Current;
            internal JoinedCallback Joined;
            internal RetiredCallback Retired;
        }

        [DllImport("UgevrUnityD3D12.dll", ExactSpelling = true)]
        internal static extern Binding UgevrD3D12OpenVRBinding(ulong generation);

        readonly Thread issuer = Thread.CurrentThread;
        readonly Scheduler.Frame frame;
        readonly Binding binding;
        readonly IntPtr compositor;
        readonly Func<IntPtr> currentCompositor;
        readonly Func<IntPtr, bool> callbackJoined;
        readonly Func<Scheduler.Frame, bool> compositorRetired;
        // The scheduler permits one native owner. Never reuse a context value,
        // including after an early refusal or a successful park/drain.
        static UnityD3D12OpenVROwner activeOwner;
        static long lastContext;
        static readonly CurrentCallback currentThunk = Current;
        static readonly JoinedCallback joinedThunk = Joined;
        static readonly RetiredCallback retiredThunk = Retired;
        IntPtr context;
        readonly Scheduler.Resources resources;
        bool attempted, refused, joined;

        internal UnityD3D12OpenVROwner(Scheduler.Frame frame, Binding binding, IntPtr compositor,
            IDisposable resources, Func<IntPtr> currentCompositor,
            Func<IntPtr, bool> callbackJoined, Func<Scheduler.Frame, bool> compositorRetired,
            Action<IntPtr> ticketIssued = null)
        {
            if (frame.Generation == 0 || frame.Number == 0 || frame.Revision == 0 ||
                binding.Device == IntPtr.Zero || binding.Queue == IntPtr.Zero ||
                compositor == IntPtr.Zero || resources == null || currentCompositor == null ||
                callbackJoined == null || compositorRetired == null)
                throw new ArgumentException("An exact frame, device, direct queue, compositor and both retirement proofs are required.");
            Scheduler.RequireIssuer();
            this.frame = frame;
            this.binding = binding;
            this.compositor = compositor;
            this.currentCompositor = currentCompositor;
            this.callbackJoined = callbackJoined;
            this.compositorRetired = compositorRetired;
            this.resources = Scheduler.Resources.Claim(resources, ReleaseContext, ticketIssued);
            if (this.resources == null)
                throw new InvalidOperationException("The D3D12 pair resources already have an owner.");
        }

        bool Matches(Scheduler.Frame candidate)
        {
            return candidate.Generation == frame.Generation && candidate.Number == frame.Number &&
                candidate.Revision == frame.Revision;
        }

        Callbacks CreateCallbacks()
        {
            return new Callbacks { Context = context, Current = currentThunk, Joined = joinedThunk, Retired = retiredThunk };
        }

        void ReleaseContext()
        {
            Interlocked.CompareExchange(ref activeOwner, null, this);
        }

        static UnityD3D12OpenVROwner Active(IntPtr requested)
        {
            var owner = Interlocked.CompareExchange(ref activeOwner, null, null);
            return owner != null && requested != IntPtr.Zero && owner.context == requested &&
                owner.resources.Held ? owner : null;
        }

        // Called under the plugin lock. Delegates must not call into the scheduler.
        [AOT.MonoPInvokeCallback(typeof(CurrentCallback))]
        static IntPtr Current(IntPtr context, Scheduler.Frame candidate, IntPtr queue)
        {
            var owner = Active(context);
            if (owner == null || owner.refused || owner.joined) return IntPtr.Zero;
            try
            {
                if (owner.Matches(candidate) && queue == owner.binding.Queue && owner.currentCompositor() == owner.compositor)
                    return owner.compositor;
            }
            catch (Exception) { }
            owner.refused = true;
            return IntPtr.Zero;
        }

        [AOT.MonoPInvokeCallback(typeof(JoinedCallback))]
        static bool Joined(IntPtr context, IntPtr token)
        {
            var owner = Active(context);
            if (owner == null || token == IntPtr.Zero) return false;
            try { return owner.joined = owner.callbackJoined(token); }
            catch (Exception) { return owner.joined = false; }
        }

        [AOT.MonoPInvokeCallback(typeof(RetiredCallback))]
        static bool Retired(IntPtr context, Scheduler.Frame candidate)
        {
            var owner = Active(context);
            if (owner == null || !owner.joined || !owner.Matches(candidate)) return false;
            try { return owner.compositorRetired(candidate); }
            catch (Exception) { return false; }
        }

        internal bool Queue(Scheduler.Texture left, Scheduler.Texture right,
            Scheduler.Texture first, Scheduler.Texture second, Scheduler.FrameRequest submit = null)
        {
            RequireIssuer();
            if (attempted || !resources.Held) return false;
            attempted = true;
            IntPtr native = IntPtr.Zero;
            bool handedOff = false;
            try
            {
                var actual = UgevrD3D12OpenVRBinding(frame.Generation);
                if (actual.Device != binding.Device || actual.Queue != binding.Queue) return false;
                if (lastContext == long.MaxValue) return false;
                context = new IntPtr(++lastContext);
                if (Interlocked.CompareExchange(ref activeOwner, this, null) != null) return false;
                native = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Callbacks)));
                // The plugin copies this table during request. The scheduler
                // owns a reference to this object until both proofs and drain.
                Marshal.StructureToPtr(CreateCallbacks(), native, false);
                handedOff = true;
                return Scheduler.SubmitOwnedOpenVR(frame, native, resources, left, right, first, second, submit);
            }
            finally
            {
                if (native != IntPtr.Zero) Marshal.FreeHGlobal(native);
                if (!handedOff) resources.Dispose();
            }
        }

        void RequireIssuer()
        {
            if (Thread.CurrentThread != issuer) throw new InvalidOperationException("Wrong OpenVR pair issuer.");
        }

        public void Dispose()
        {
            RequireIssuer();
            // After request ownership transfers, only scheduler drain may
            // release a pair. The resource lease owns the callback context.
            if (!attempted) resources.Dispose();
        }
    }
}

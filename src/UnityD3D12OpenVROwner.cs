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
        readonly Callbacks callbacks;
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
            callbacks = new Callbacks { Current = Current, Joined = Joined, Retired = Retired };
            this.resources = Scheduler.Resources.Claim(resources, this, ticketIssued);
            if (this.resources == null)
                throw new InvalidOperationException("The D3D12 pair resources already have an owner.");
        }

        bool Matches(Scheduler.Frame candidate)
        {
            return candidate.Generation == frame.Generation && candidate.Number == frame.Number &&
                candidate.Revision == frame.Revision;
        }

        // Called under the plugin lock. Delegates must not call into the scheduler.
        IntPtr Current(IntPtr context, Scheduler.Frame candidate, IntPtr queue)
        {
            if (!resources.Held || refused || joined) return IntPtr.Zero;
            try
            {
                if (Matches(candidate) && queue == binding.Queue && currentCompositor() == compositor)
                    return compositor;
            }
            catch (Exception) { }
            refused = true;
            return IntPtr.Zero;
        }

        bool Joined(IntPtr context, IntPtr token)
        {
            if (!resources.Held || token == IntPtr.Zero) return false;
            try { return joined = callbackJoined(token); }
            catch (Exception) { return joined = false; }
        }

        bool Retired(IntPtr context, Scheduler.Frame candidate)
        {
            if (!resources.Held || !joined || !Matches(candidate)) return false;
            try { return compositorRetired(candidate); }
            catch (Exception) { return false; }
        }

        internal bool Queue(Scheduler.Texture left, Scheduler.Texture right,
            Scheduler.Texture first, Scheduler.Texture second, bool pattern = false)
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
                native = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Callbacks)));
                // The plugin copies this table during request. The scheduler
                // owns a reference to this object until both proofs and drain.
                Marshal.StructureToPtr(callbacks, native, false);
                handedOff = true;
                return Scheduler.SubmitOwnedOpenVR(frame, native, resources, left, right, first, second, pattern);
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
            // release a pair. Keep callback delegates rooted through the lease.
            if (!attempted) resources.Dispose();
        }
    }
}

using System;
using System.Runtime.InteropServices;
using Scheduler = Ugevr.UnityD3D12Scheduler;

namespace Ugevr
{
    internal sealed class UnityD3D12FixtureTextures : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Allocation
        {
            internal IntPtr Owner;
            internal ulong Generation;
            internal Scheduler.Texture Left, Right, First, Second;
        }

        const string Plugin = "UgevrUnityD3D12.dll";
        [DllImport(Plugin, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12AllocateFixture(ulong generation, out Allocation output);
        [DllImport(Plugin, ExactSpelling = true)]
        static extern void UgevrD3D12ReleaseFixture(IntPtr owner);

        Allocation allocation;
        bool closed;
        int holds = 1;

        UnityD3D12FixtureTextures(Allocation value) { allocation = value; }

        internal static UnityD3D12FixtureTextures Allocate(ulong generation)
        {
            Scheduler.RequireIssuer();
            Allocation value;
            if (generation == 0 || !UgevrD3D12AllocateFixture(generation, out value)) return null;
            try
            {
                if (value.Owner == IntPtr.Zero || value.Generation != generation ||
                    value.Left.KnownState != Scheduler.State.RenderTarget ||
                    value.Right.KnownState != Scheduler.State.RenderTarget ||
                    value.First.KnownState != Scheduler.State.CopySource ||
                    value.Second.KnownState != Scheduler.State.CopySource ||
                    !value.Left.Present || !value.Right.Present || !value.First.Present || !value.Second.Present)
                    throw new InvalidOperationException("Invalid native fixture allocation receipt.");
                return new UnityD3D12FixtureTextures(value);
            }
            catch
            {
                if (value.Owner != IntPtr.Zero) UgevrD3D12ReleaseFixture(value.Owner);
                throw;
            }
        }

        // Intended for the future independently admitted host. Keeps a second
        // custody reference only after canonical identity reservation succeeds.
        internal bool Queue(Scheduler.Frame frame, IntPtr compositor, Func<IntPtr> currentCompositor,
            Func<IntPtr, bool> callbackJoined, Func<Scheduler.Frame, bool> compositorRetired)
        {
            Scheduler.RequireIssuer();
            if (closed || frame.Generation != allocation.Generation) return false;
            return UnityD3D12OpenVRFixtureHost.Queue(frame, compositor, allocation.Left, allocation.Right,
                allocation.First, allocation.Second, Retain, currentCompositor, callbackJoined, compositorRetired, true);
        }

        internal bool Probe(Scheduler.Frame frame)
        {
            Scheduler.RequireIssuer();
            if (closed || frame.Generation != allocation.Generation) return false;
            return Scheduler.ProbePattern(frame, Retain(), allocation.Left, allocation.Right,
                allocation.First, allocation.Second);
        }

        IDisposable Retain()
        {
            var lease = new Lease(this);
            ++holds;
            return lease;
        }

        void Release()
        {
            Scheduler.RequireIssuer();
            if (--holds != 0) return;
            var owner = allocation.Owner;
            allocation = default(Allocation);
            UgevrD3D12ReleaseFixture(owner);
        }

        public void Dispose()
        {
            Scheduler.RequireIssuer();
            if (closed) return;
            closed = true;
            Release();
        }

        sealed class Lease : IDisposable
        {
            UnityD3D12FixtureTextures owner;
            internal Lease(UnityD3D12FixtureTextures owner) { this.owner = owner; }
            public void Dispose()
            {
                if (owner == null) return;
                owner.Release();
                owner = null;
            }
        }
    }
}

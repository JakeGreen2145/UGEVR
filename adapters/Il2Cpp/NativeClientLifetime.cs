using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    // For clients whose native shutdown can be retried until all restores finish.
    // Admission and flags share one word so an unload cannot race a new call.
    internal sealed class NativeClientLifetime<TStatus> where TStatus : struct, Enum
    {
        const int Closed = int.MinValue;
        const int Pending = 1 << 30;
        const int CountMask = Pending - 1;

        // Each native subsystem has its own status type and callback stack.
        [ThreadStatic] static NativeClientLifetime<TStatus> current;
        readonly object gate = new object();
        readonly TStatus notInitialized, shuttingDown, busy;
        IntPtr handle;
        int state;

        internal NativeClientLifetime(IntPtr handle, TStatus notInitialized, TStatus shuttingDown, TStatus busy)
        {
            this.handle = handle;
            this.notInitialized = notInitialized;
            this.shuttingDown = shuttingDown;
            this.busy = busy;
        }

        internal bool IsDisposePending => (Volatile.Read(ref state) & Pending) != 0;
        internal bool IsDisposed { get { lock (gate) return handle == IntPtr.Zero; } }
        internal bool RetainedOnDispose { get { lock (gate) return IsDisposePending && handle != IntPtr.Zero; } }

        internal readonly ref struct Call
        {
            readonly NativeClientLifetime<TStatus> owner, previous;
            internal readonly TStatus Rejection;
            internal bool Admitted => owner != null;

            internal Call(TStatus rejection)
            {
                owner = previous = null;
                Rejection = rejection;
            }

            internal Call(NativeClientLifetime<TStatus> owner)
            {
                this.owner = owner;
                previous = current;
                current = owner;
                Rejection = default;
            }

            public void Dispose()
            {
                if (owner == null) return;
                current = previous;
                if (Interlocked.Decrement(ref owner.state) == (Closed | Pending))
                {
                    lock (owner.gate) Monitor.PulseAll(owner.gate);
                }
            }
        }

        internal Call Enter(bool allowDuringShutdown = false)
        {
            while (true)
            {
                int observed = Volatile.Read(ref state);
                if ((observed & Closed) != 0) return new Call(notInitialized);
                if ((observed & Pending) != 0 && !allowDuringShutdown) return new Call(shuttingDown);
                if ((observed & CountMask) == CountMask) return new Call(busy);
                if (Interlocked.CompareExchange(ref state, observed + 1, observed) == observed)
                    return new Call(this);
            }
        }

        internal bool RequestDisposal()
        {
            lock (gate)
            {
                if ((state & Closed) != 0) return false;
                Interlocked.Or(ref state, Pending);
                // A callback must leave its own call before shutdown can wait for readers.
                return !ReferenceEquals(current, this);
            }
        }

        // Only after native diagnostics confirm shutdown and no outstanding restores.
        internal void Unload()
        {
            if (ReferenceEquals(current, this)) return;
            IntPtr library;
            lock (gate)
            {
                if ((state & (Pending | Closed)) != Pending) return;
                Interlocked.Or(ref state, Closed);
                while ((Volatile.Read(ref state) & CountMask) != 0) Monitor.Wait(gate);
                library = handle;
                handle = IntPtr.Zero;
            }
            NativeLibrary.Free(library);
        }
    }
}

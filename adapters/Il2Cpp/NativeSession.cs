using System;
using System.Collections.Generic;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    // One caller at a time per adapter. The native DLL lifetime is separate:
    // sessions can be restarted, and callers may supply a borrowed client.
    internal sealed class NativeSession<TStatus> : IDisposable where TStatus : struct, Enum
    {
        readonly IDisposable ownedClient;
        readonly Func<TStatus> shutdown;
        readonly Action<bool> shutdownCompleted;
        readonly TStatus ok, notInitialized, wrongThread, busy, shuttingDown;

        // Only the adapter and this object share the monitor. Changes to adapter
        // counters and lifecycle state must be visible in one diagnostics snapshot.
        internal readonly object Gate = new object();
        int callingThread;
        internal int OwnerManagedThreadId { get; private set; }
        internal bool Initialized => OwnerManagedThreadId != 0;
        internal bool Draining { get; private set; }
        internal bool DisposePending { get; private set; }
        internal bool Disposed { get; private set; }
        internal bool Reentrant => callingThread == Environment.CurrentManagedThreadId;

        internal NativeSession(IDisposable ownedClient, Func<TStatus> shutdown, Action<bool> shutdownCompleted,
            TStatus ok, TStatus notInitialized, TStatus wrongThread, TStatus busy, TStatus shuttingDown)
        {
            this.ownedClient = ownedClient;
            this.shutdown = shutdown;
            this.shutdownCompleted = shutdownCompleted;
            this.ok = ok;
            this.notInitialized = notInitialized;
            this.wrongThread = wrongThread;
            this.busy = busy;
            this.shuttingDown = shuttingDown;
        }

        internal readonly ref struct Call
        {
            readonly NativeSession<TStatus> session;
            internal readonly TStatus Rejection;
            internal bool Admitted => session != null;

            internal Call(TStatus rejection)
            {
                session = null;
                Rejection = rejection;
            }

            internal Call(NativeSession<TStatus> owner)
            {
                session = owner;
                Rejection = default;
                owner.callingThread = Environment.CurrentManagedThreadId;
            }

            public void Dispose()
            {
                if (session != null) session.FinishCall();
            }
        }

        internal Call BeginInitialize(TStatus alreadyInitialized)
        {
            lock (Gate)
            {
                if (Disposed) return new Call(notInitialized);
                if (callingThread != 0) return new Call(busy);
                if (Draining) return new Call(shuttingDown);
                if (Initialized) return new Call(alreadyInitialized);
                return new Call(this);
            }
        }

        // Called under Gate after successful initialization. A callback may
        // already have requested disposal, so leave its drain request intact.
        internal void SetOwner() => OwnerManagedThreadId = callingThread;

        internal Call BeginCall(bool allowWhileDraining = false)
        {
            lock (Gate)
            {
                if (Reentrant) return new Call(busy);
                if (!Initialized) return new Call(notInitialized);
                if (Environment.CurrentManagedThreadId != OwnerManagedThreadId) return new Call(wrongThread);
                if (Draining && !allowWhileDraining) return new Call(shuttingDown);
                return new Call(this);
            }
        }

        void FinishCall(bool? stopped = null)
        {
            lock (Gate)
            {
                if (stopped.HasValue)
                {
                    if (stopped.Value)
                    {
                        OwnerManagedThreadId = 0;
                        Draining = false;
                    }
                    shutdownCompleted(stopped.Value);
                }
                callingThread = 0;
                if (!DisposePending) return;
                Monitor.PulseAll(Gate);
                if (Initialized) return;
                Disposed = true;
            }
            ownedClient?.Dispose();
        }

        internal TStatus Shutdown()
        {
            lock (Gate)
            {
                if (Reentrant) return busy;
                if (Disposed) return notInitialized;
                if (!Initialized) return ok;
                if (Environment.CurrentManagedThreadId != OwnerManagedThreadId) return wrongThread;
                Draining = true;
                callingThread = OwnerManagedThreadId;
            }

            // The native owner decides when outstanding restores or GPU leases
            // have drained. Until then the same adapter must remain usable.
            bool stopped = false;
            try
            {
                TStatus status = shutdown();
                stopped = EqualityComparer<TStatus>.Default.Equals(status, ok);
                return status;
            }
            finally
            {
                FinishCall(stopped);
            }
        }

        public void Dispose()
        {
            bool needsShutdown;
            lock (Gate)
            {
                if (Disposed) return;
                DisposePending = Draining = true;
                if (Reentrant) return;
                while (callingThread != 0) Monitor.Wait(Gate);
                if (Disposed) return;
                needsShutdown = Initialized;
                if (needsShutdown && Environment.CurrentManagedThreadId != OwnerManagedThreadId) return;
                if (!needsShutdown) Disposed = true;
            }

            if (needsShutdown) _ = Shutdown();
            else ownedClient?.Dispose();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    // Implemented by the statically typed bindings generated from each ABI.
    internal interface INativeModule<TStatus>
    {
        TStatus Stop();
    }

    internal interface INativeStartup<TStatus, TParams>
    {
        TStatus Start(ref TParams value);
    }

    internal interface INativeModule<TStatus, TDiagnostics> : INativeModule<TStatus>
    {
        TDiagnostics EmptyDiagnostics { get; }
        TStatus Query(ref TDiagnostics value);
    }

    // Admission and flags share one word so an unload cannot race a new call.
    internal sealed class NativeClientLifetime<TStatus> where TStatus : struct, Enum
    {
        const int Closed = int.MinValue;
        const int Pending = 1 << 30;
        // Start and Stop publish ownership after returning from the native lock.
        // Keep them exclusive until the managed owner has also been updated.
        const int Lifecycle = 1 << 29;
        const int CountMask = Lifecycle - 1;

        // Each native subsystem has its own status type and callback stack.
        [ThreadStatic] static NativeClientLifetime<TStatus> current;
        internal static bool InNativeCall => current != null;
        readonly object gate = new object();
        readonly TStatus notInitialized, shuttingDown, busy;
        IntPtr handle;
        int state;
        int ownerThreadId;
        bool unloadOnExit, retainOnExit;
        // The direct engine bridge has an irreversible Drain. Its diagnostics
        // remain readable until Dispose releases this reference.
        internal bool Drained => Volatile.Read(ref drained);
        bool drained;

        internal static NativeClientLifetime<TStatus> Load<TApi>(
            string dllPath, Func<IntPtr, TApi> bind, out TApi api,
            TStatus notInitialized, TStatus shuttingDown, TStatus busy)
            where TApi : struct, INativeModule<TStatus>
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                api = bind(handle);
                return new NativeClientLifetime<TStatus>(handle, notInitialized, shuttingDown, busy);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        NativeClientLifetime(IntPtr handle, TStatus notInitialized, TStatus shuttingDown, TStatus busy)
        {
            this.handle = handle;
            this.notInitialized = notInitialized;
            this.shuttingDown = shuttingDown;
            this.busy = busy;
        }

        // Loading the same DLL twice gives two references to one native session.
        // Only a successful Initialize grants access to its operations and shutdown.
        internal bool OwnsSession => Volatile.Read(ref ownerThreadId) != 0;

        internal TStatus Initialize<TApi, TParams>(in TApi api, ref TParams value)
            where TApi : struct, INativeStartup<TStatus, TParams>
        {
            using var call = EnterLibrary(lifecycle: true);
            if (!call.Admitted) return call.Rejection;
            if (Drained) return shuttingDown;
            var status = api.Start(ref value);
            if (Succeeded(status)) SetOwnership(true);
            return status;
        }

        void SetOwnership(bool acquired)
        {
            lock (gate)
            {
                Volatile.Write(ref ownerThreadId, acquired ? Environment.CurrentManagedThreadId : 0);
                if (acquired && unloadOnExit)
                {
                    // Initialize won a race with callback disposal. Keep the
                    // pending flag so the owner can still restore and shut down.
                    unloadOnExit = false;
                    Interlocked.And(ref state, ~Closed);
                }
            }
        }

        internal bool IsDisposePending => (Volatile.Read(ref state) & Pending) != 0;
        internal bool IsDisposed { get { lock (gate) return handle == IntPtr.Zero; } }
        internal bool RetainedOnDispose { get { lock (gate) return IsDisposePending && handle != IntPtr.Zero; } }

        internal readonly ref struct Call
        {
            readonly NativeClientLifetime<TStatus> owner, previous;
            readonly int admission;
            internal readonly TStatus Rejection;
            internal bool Admitted => owner != null;

            internal Call(TStatus rejection)
            {
                owner = previous = null;
                admission = 0;
                Rejection = rejection;
            }

            internal Call(NativeClientLifetime<TStatus> owner, int admission)
            {
                this.owner = owner;
                this.admission = admission;
                previous = current;
                current = owner;
                Rejection = default;
            }

            public void Dispose()
            {
                if (owner == null) return;
                current = previous;
                if (Interlocked.Add(ref owner.state, -admission) == (Closed | Pending))
                {
                    owner.LastCallExited();
                }
            }
        }

        internal Call Enter(bool allowDuringShutdown = false) =>
            OwnsSession ? EnterLibrary(allowDuringShutdown) : new Call(notInitialized);

        internal Call EnterLibrary(bool allowDuringShutdown = false, bool lifecycle = false)
        {
            int admission = lifecycle ? Lifecycle | 1 : 1;
            while (true)
            {
                int observed = Volatile.Read(ref state);
                if ((observed & Closed) != 0) return new Call(notInitialized);
                if ((observed & Pending) != 0 && !allowDuringShutdown) return new Call(shuttingDown);
                if ((observed & CountMask) == CountMask || (lifecycle && (observed & Lifecycle) != 0))
                    return new Call(busy);
                if (Interlocked.CompareExchange(ref state, observed + admission, observed) == observed)
                    return new Call(this, admission);
            }
        }

        // Every ABI assigns zero to Ok.
        static bool Succeeded(TStatus status) => EqualityComparer<TStatus>.Default.Equals(status, default);

        internal TStatus ReadDiagnostics<TApi, TDiagnostics>(in TApi api, out TDiagnostics value, Action admitted)
            where TApi : struct, INativeModule<TStatus, TDiagnostics>
        {
            value = api.EmptyDiagnostics;
            using var call = EnterLibrary(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            admitted?.Invoke();
            var status = api.Query(ref value);
            if (!Succeeded(status)) value = api.EmptyDiagnostics;
            return status;
        }

        internal TStatus Shutdown<TApi>(in TApi api, bool allowRecovery = false, bool terminal = false)
            where TApi : struct, INativeModule<TStatus>
        {
            using (var call = EnterLibrary(allowDuringShutdown: true, lifecycle: true))
            {
                if (!call.Admitted) return call.Rejection;
                bool recovering = !OwnsSession && allowRecovery && CanRecover;
                if (OwnsSession || recovering)
                {
                    // The common native Shutdown deletes the drained instance under
                    // its lock. A later diagnostics query could see a new session.
                    var status = api.Stop();
                    if (!Succeeded(status)) return status;
                    if (recovering) FinishRecovery(keepSession: false);
                    else SetOwnership(false);
                }
                if (terminal) Volatile.Write(ref drained, true);
            }
            if (IsDisposePending) Unload();
            return default;
        }

        internal bool RequestDisposal()
        {
            lock (gate)
            {
                if ((state & Closed) != 0) return false;
                Interlocked.Or(ref state, Pending);
                // Do not enter native shutdown recursively from a callback.
                if (OwnsSession) return current == null;
            }

            // An unowned client only releases its library reference. Unload
            // rechecks ownership if an admitted Initialize completes meanwhile.
            Unload();
            return false;
        }

        void LastCallExited()
        {
            IntPtr library;
            lock (gate)
            {
                Monitor.PulseAll(gate);
                if (retainOnExit && OwnsSession)
                {
                    RetainForRecovery();
                    return;
                }
                if (!unloadOnExit && !retainOnExit) return;
                unloadOnExit = false;
                library = DetachLibrary();
            }
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
        }

        // Called under the gate after closing admission and draining callers.
        IntPtr DetachLibrary()
        {
            if (OwnsSession)
            {
                Interlocked.And(ref state, ~Closed);
                return IntPtr.Zero;
            }
            // Never call NativeLibrary.Free during CLR/process shutdown to avoid
            // DLL_PROCESS_DETACH loader-lock races and heap corruption (0xC0000374).
            if (Environment.HasShutdownStarted)
            {
                return IntPtr.Zero;
            }
            var library = handle;
            handle = IntPtr.Zero;
            return library;
        }

        // Only the raw stereo API permits recovery through a fresh DLL reference.
        // Publish the old owner only after it is closed and every call has left.
        static class StereoRecovery
        {
            internal static readonly Dictionary<IntPtr, NativeClientLifetime<TStatus>> Retained = new();
        }

        void RetainForRecovery()
        {
            lock (StereoRecovery.Retained) StereoRecovery.Retained.Add(handle, this);
        }

        internal bool CanRecover
        {
            get
            {
                lock (StereoRecovery.Retained)
                    return StereoRecovery.Retained.TryGetValue(handle, out var previous) &&
                        previous.ownerThreadId == Environment.CurrentManagedThreadId;
            }
        }

        // Only after native lease retirement or shutdown succeeds. Our admitted
        // call pins the same library while releasing the closed owner's reference.
        internal void FinishRecovery(bool keepSession)
        {
            NativeClientLifetime<TStatus> previous;
            lock (StereoRecovery.Retained)
            {
                if (!StereoRecovery.Retained.Remove(handle, out previous)) return;
            }
            if (keepSession) SetOwnership(true);
            IntPtr library;
            lock (previous.gate)
            {
                previous.ownerThreadId = 0;
                library = previous.DetachLibrary();
            }
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
        }

        internal void ClosePermanently<TApi>(in TApi api) where TApi : struct, INativeModule<TStatus>
        {
            lock (gate)
            {
                if ((Interlocked.Or(ref state, Pending | Closed) & Closed) != 0) return;
                if (current != null && (state & CountMask) != 0)
                {
                    retainOnExit = true;
                    return;
                }
                while ((Volatile.Read(ref state) & CountMask) != 0) Monitor.Wait(gate);
            }
            if (OwnsSession && !Succeeded(api.Stop()))
            {
                RetainForRecovery();
                return;
            }
            IntPtr library;
            lock (gate)
            {
                ownerThreadId = 0;
                library = DetachLibrary();
            }
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
        }

        void Unload()
        {
            IntPtr library;
            lock (gate)
            {
                if ((state & (Pending | Closed)) != Pending || OwnsSession) return;
                Interlocked.Or(ref state, Closed);
                while ((Volatile.Read(ref state) & CountMask) != 0)
                {
                    // A callback can hold the DLL lock that another client's
                    // last call needs. That caller must finish the unload itself.
                    if (current != null)
                    {
                        unloadOnExit = true;
                        return;
                    }
                    Monitor.Wait(gate);
                }
                library = DetachLibrary();
            }
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
        }
    }
}

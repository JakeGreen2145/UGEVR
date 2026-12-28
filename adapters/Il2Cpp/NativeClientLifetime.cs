using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    // Implemented by the statically typed bindings generated from each ABI.
    internal interface INativeModule<TStatus>
    {
        uint Version { get; }
        TStatus Stop();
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
        const int CountMask = Pending - 1;

        // Each native subsystem has its own status type and callback stack.
        [ThreadStatic] static NativeClientLifetime<TStatus> current;
        readonly object gate = new object();
        readonly TStatus notInitialized, shuttingDown, busy;
        IntPtr handle;
        int state;
        readonly bool sharedCallbackLock;
        bool ownsSession;
        bool unloadOnExit;

        internal static NativeClientLifetime<TStatus> Load<TApi>(
            string dllPath, string name, uint expectedVersion,
            Func<IntPtr, TApi> bind, out TApi api,
            TStatus notInitialized, TStatus shuttingDown, TStatus busy, bool sharedCallbackLock = false)
            where TApi : struct, INativeModule<TStatus>
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                api = bind(handle);
                uint loaded = api.Version;
                if (loaded != expectedVersion)
                    throw new InvalidOperationException(
                        $"{name} ABI version mismatch: expected {expectedVersion}, got {loaded}.");

                return new NativeClientLifetime<TStatus>(handle, notInitialized, shuttingDown, busy, sharedCallbackLock);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        NativeClientLifetime(IntPtr handle, TStatus notInitialized, TStatus shuttingDown, TStatus busy,
            bool sharedCallbackLock = false)
        {
            this.handle = handle;
            this.notInitialized = notInitialized;
            this.shuttingDown = shuttingDown;
            this.busy = busy;
            this.sharedCallbackLock = sharedCallbackLock;
        }

        // Audio and time each have one native session per DLL. A second
        // client may load the exports but must not shut down another owner.
        internal bool OwnsSession => Volatile.Read(ref ownsSession);

        internal void SetOwnership(bool acquired)
        {
            lock (gate)
            {
                Volatile.Write(ref ownsSession, acquired);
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
                    owner.LastCallExited();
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

        // Every ABI assigns zero to Ok.
        static bool Succeeded(TStatus status) => EqualityComparer<TStatus>.Default.Equals(status, default);

        internal TStatus ReadDiagnostics<TApi, TDiagnostics>(in TApi api, out TDiagnostics value, Action admitted)
            where TApi : struct, INativeModule<TStatus, TDiagnostics>
        {
            value = api.EmptyDiagnostics;
            using var call = Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            admitted?.Invoke();
            var status = api.Query(ref value);
            if (!Succeeded(status)) value = api.EmptyDiagnostics;
            return status;
        }

        internal TStatus Shutdown<TApi, TDiagnostics>(in TApi api, Func<TDiagnostics, bool> drained, bool requireOwner = false)
            where TApi : struct, INativeModule<TStatus, TDiagnostics>
        {
            using (var call = Enter(allowDuringShutdown: true))
            {
                if (!call.Admitted) return call.Rejection;
                if (!requireOwner || OwnsSession)
                {
                    var status = api.Stop();
                    if (!Succeeded(status)) return status;
                    if (requireOwner) SetOwnership(false);
                    if (!IsDisposePending) return status;

                    var diag = api.EmptyDiagnostics;
                    if (!Succeeded(api.Query(ref diag)) || !drained(diag)) return status;
                }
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
                if (!sharedCallbackLock) return !ReferenceEquals(current, this);
                if (ownsSession) return current == null;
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
                if (!unloadOnExit) return;
                unloadOnExit = false;
                library = DetachLibrary();
            }
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
        }

        // Called under the gate after closing admission and draining callers.
        IntPtr DetachLibrary()
        {
            if (ownsSession)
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

        // Stereo disposal permanently closes admission before checking GPU
        // leases. A callback cannot wait for its own frame, so retain the DLL.
        internal void ClosePermanently(Func<bool> canRelease)
        {
            lock (gate)
            {
                if ((Interlocked.Or(ref state, Pending | Closed) & Closed) != 0) return;
                if (ReferenceEquals(current, this)) return;
                while ((Volatile.Read(ref state) & CountMask) != 0) Monitor.Wait(gate);
            }
            if (!canRelease()) return;
            IntPtr library;
            lock (gate) library = DetachLibrary();
            if (library != IntPtr.Zero) NativeLibrary.Free(library);
        }

        void Unload()
        {
            if (!sharedCallbackLock && ReferenceEquals(current, this)) return;
            IntPtr library;
            lock (gate)
            {
                if ((state & (Pending | Closed)) != Pending || ownsSession) return;
                Interlocked.Or(ref state, Closed);
                while ((Volatile.Read(ref state) & CountMask) != 0)
                {
                    // A time callback can hold the DLL lock that another client's
                    // last call needs. That caller must finish the unload itself.
                    if (sharedCallbackLock && current != null)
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

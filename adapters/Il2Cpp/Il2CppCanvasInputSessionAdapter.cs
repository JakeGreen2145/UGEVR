using System;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public struct Il2CppCanvasInputSessionDiagnostics
    {
        public bool Initialized;
        public bool Draining;
        public bool DisposePending;
        public bool Disposed;
        public bool RetainedNativeLibraryOnDispose;
        public int OwnerManagedThreadId;
        public uint AdaptedCanvasCount;
        public ulong CanvasInspections;
        public ulong CanvasAdaptations;
        public ulong CanvasRestorations;
        public ulong SceneTransitionRestores;
        public ulong RestoreFailures;
        public ulong InputReads;
        public ulong InputResets;
        public UgevrIl2CppCIDiagnosticsNative NativeDiagnostics;
        public bool HasNativeDiagnostics;
    }

    // High-level zero-allocation managed session adapter composing Il2CppCanvasInputClient.
    // Manages reversible ScreenSpaceOverlay -> ScreenSpaceCamera adaptation across scene
    // transitions, zero-alloc legacy UnityEngine.Input polling, owner-thread discipline,
    // same-thread callback Busy reentrancy protection, and deferred Dispose() custody so
    // RestoreCanvas/RestoreAllCanvases/Shutdown remain callable until cleanup completes cleanly.
    public sealed class Il2CppCanvasInputSessionAdapter : IDisposable
    {
        [ThreadStatic]
        static Il2CppCanvasInputSessionAdapter currentCallSession;

        readonly object sessionLock = new object();
        readonly Il2CppCanvasInputClient client;
        readonly bool ownsClient;

        bool initialized;
        bool draining;
        bool disposePending;
        bool disposed;
        bool inNativeCall;
        int ownerManagedThreadId;

        uint adaptedCanvasCount;
        ulong canvasInspections;
        ulong canvasAdaptations;
        ulong canvasRestorations;
        ulong sceneTransitionRestores;
        ulong restoreFailures;
        ulong inputReads;
        ulong inputResets;

        public uint LoadedAbiVersion => client.LoadedAbiVersion;
        public bool IsDisposed { get { lock (sessionLock) return disposed; } }
        public bool IsDisposePending { get { lock (sessionLock) return disposePending; } }
        public bool IsDraining { get { lock (sessionLock) return draining; } }
        public bool RetainedNativeLibraryOnDispose
        {
            get
            {
                bool pending;
                lock (sessionLock) pending = disposePending && !disposed;
                return pending || client.RetainedNativeLibraryOnDispose;
            }
        }

        public Il2CppCanvasInputSessionAdapter(string runtimeDllPath)
            : this(new Il2CppCanvasInputClient(runtimeDllPath), ownsClient: true)
        {
        }

        public Il2CppCanvasInputSessionAdapter(Il2CppCanvasInputClient runtimeClient, bool ownsClient = true)
        {
            client = runtimeClient ?? throw new ArgumentNullException(nameof(runtimeClient));
            this.ownsClient = ownsClient;
        }

        bool TryBeginOwnerCall(
            bool allowWhileDraining,
            out Il2CppCanvasInputSessionAdapter previousSession,
            out UgevrIl2CppCIStatus rejectStatus)
        {
            previousSession = currentCallSession;
            if (ReferenceEquals(currentCallSession, this))
            {
                rejectStatus = UgevrIl2CppCIStatus.Busy;
                return false;
            }

            int callerTid = Environment.CurrentManagedThreadId;
            lock (sessionLock)
            {
                if (disposed || !initialized)
                {
                    rejectStatus = UgevrIl2CppCIStatus.NotInitialized;
                    return false;
                }
                if (callerTid != ownerManagedThreadId)
                {
                    rejectStatus = UgevrIl2CppCIStatus.WrongThread;
                    return false;
                }
                if (inNativeCall)
                {
                    rejectStatus = UgevrIl2CppCIStatus.Busy;
                    return false;
                }
                if ((draining || disposePending) && !allowWhileDraining)
                {
                    rejectStatus = UgevrIl2CppCIStatus.ShuttingDown;
                    return false;
                }
                inNativeCall = true;
            }

            currentCallSession = this;
            rejectStatus = UgevrIl2CppCIStatus.Ok;
            return true;
        }

        public UgevrIl2CppCIStatus Initialize(
            IntPtr gameAssemblyModule,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppCIStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppCanvasInputSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed) return UgevrIl2CppCIStatus.NotInitialized;
                if (inNativeCall) return UgevrIl2CppCIStatus.Busy;
                if (draining || disposePending) return UgevrIl2CppCIStatus.ShuttingDown;
                if (initialized) return UgevrIl2CppCIStatus.AlreadyInitialized;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.Initialize(gameAssemblyModule, marshalObject, marshalUser);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok)
                    {
                        initialized = true;
                        draining = false;
                        ownerManagedThreadId = callerTid;
                        adaptedCanvasCount = 0u;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus InspectCanvas(IntPtr canvasObject, out UgevrIl2CppCICanvasInfoNative info)
        {
            info = default;
            if (!TryBeginOwnerCall(true, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.InspectCanvas(canvasObject, out info);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) canvasInspections++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus AdaptOverlayCanvas(
            IntPtr canvasObject,
            IntPtr uiCameraObject,
            float optionalPlaneDistance = 0.0f)
        {
            if (!float.IsFinite(optionalPlaneDistance) || optionalPlaneDistance < 0.0f)
                return UgevrIl2CppCIStatus.InvalidValue;
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            UgevrIl2CppCIDiagnosticsNative nativeDiag = default;
            bool gotDiag = false;
            try
            {
                status = client.ConvertOverlayToCamera(canvasObject, uiCameraObject, optionalPlaneDistance);
                if (status == UgevrIl2CppCIStatus.Ok)
                {
                    gotDiag = (client.ReadDiagnostics(out nativeDiag) == UgevrIl2CppCIStatus.Ok);
                }
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok)
                    {
                        canvasAdaptations++;
                        if (gotDiag) adaptedCanvasCount = nativeDiag.AdaptedCanvasCount;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus RestoreCanvas(IntPtr canvasObject, out bool skippedDestroyedCamera)
        {
            skippedDestroyedCamera = false;
            if (!TryBeginOwnerCall(true, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            UgevrIl2CppCIDiagnosticsNative nativeDiag = default;
            bool gotDiag = false;
            try
            {
                status = client.RestoreCanvas(canvasObject, out skippedDestroyedCamera);
                gotDiag = (client.ReadDiagnostics(out nativeDiag) == UgevrIl2CppCIStatus.Ok);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) canvasRestorations++;
                    else if (status != UgevrIl2CppCIStatus.NotAdapted && status != UgevrIl2CppCIStatus.InvalidArgument) restoreFailures++;
                    if (gotDiag) adaptedCanvasCount = nativeDiag.AdaptedCanvasCount;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative summary)
        {
            summary = default;
            if (!TryBeginOwnerCall(true, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            UgevrIl2CppCIDiagnosticsNative nativeDiag = default;
            bool gotDiag = false;
            try
            {
                status = client.RestoreAllCanvases(out summary);
                gotDiag = (client.ReadDiagnostics(out nativeDiag) == UgevrIl2CppCIStatus.Ok);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    canvasRestorations += summary.RestoredCount;
                    if (status != UgevrIl2CppCIStatus.Ok) restoreFailures++;
                    if (gotDiag) adaptedCanvasCount = nativeDiag.AdaptedCanvasCount;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        // Restores all currently adapted overlays cleanly across a Unity scene transition.
        public UgevrIl2CppCIStatus OnSceneTransition(out UgevrIl2CppCIRestoreSummaryNative summary)
        {
            summary = default;
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            UgevrIl2CppCIDiagnosticsNative nativeDiag = default;
            bool gotDiag = false;
            try
            {
                status = client.RestoreAllCanvases(out summary);
                gotDiag = (client.ReadDiagnostics(out nativeDiag) == UgevrIl2CppCIStatus.Ok);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    sceneTransitionRestores++;
                    canvasRestorations += summary.RestoredCount;
                    if (status != UgevrIl2CppCIStatus.Ok) restoreFailures++;
                    if (gotDiag) adaptedCanvasCount = nativeDiag.AdaptedCanvasCount;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus GetAxisRaw(string axisName, out float value)
        {
            value = 0.0f;
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.GetAxisRaw(axisName, out value);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) inputReads++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus GetKeyInt(int keyCode, out bool pressed)
        {
            pressed = false;
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.GetKeyInt(keyCode, out pressed);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) inputReads++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus GetMouseButton(int button, out bool pressed)
        {
            pressed = false;
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.GetMouseButton(button, out pressed);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) inputReads++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus GetMousePosition(out UgevrIl2CppCIVec3Native position)
        {
            position = default;
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.GetMousePosition(out position);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) inputReads++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus ResetInputAxes()
        {
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.ResetInputAxes();
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) inputResets++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus ProbeJoystickCount(out uint count)
        {
            count = 0u;
            if (!TryBeginOwnerCall(false, out Il2CppCanvasInputSessionAdapter prev, out UgevrIl2CppCIStatus reject))
                return reject;

            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            try
            {
                status = client.ProbeJoystickCount(out count);
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok) inputReads++;
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }
            }
        }

        public UgevrIl2CppCIStatus Shutdown()
        {
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppCIStatus.Busy;

            int callerTid = Environment.CurrentManagedThreadId;
            Il2CppCanvasInputSessionAdapter prev = currentCallSession;

            lock (sessionLock)
            {
                if (disposed) return UgevrIl2CppCIStatus.NotInitialized;
                if (!initialized) return UgevrIl2CppCIStatus.Ok;
                if (callerTid != ownerManagedThreadId) return UgevrIl2CppCIStatus.WrongThread;
                if (inNativeCall) return UgevrIl2CppCIStatus.Busy;
                draining = true;
                inNativeCall = true;
            }

            currentCallSession = this;
            UgevrIl2CppCIStatus status = UgevrIl2CppCIStatus.InternalError;
            bool finalizeOwnedClientDispose = false;
            try
            {
                status = client.Shutdown();
                return status;
            }
            finally
            {
                currentCallSession = prev;
                lock (sessionLock)
                {
                    if (status == UgevrIl2CppCIStatus.Ok)
                    {
                        initialized = false;
                        draining = false;
                        ownerManagedThreadId = 0;
                        adaptedCanvasCount = 0u;
                        if (disposePending && !disposed)
                        {
                            disposed = true;
                            finalizeOwnedClientDispose = ownsClient;
                        }
                    }
                    else
                    {
                        restoreFailures++;
                    }
                    inNativeCall = false;
                    if (disposePending) Monitor.PulseAll(sessionLock);
                }

                if (finalizeOwnedClientDispose)
                {
                    client.Dispose();
                }
            }
        }

        public UgevrIl2CppCIStatus ReadDiagnostics(out Il2CppCanvasInputSessionDiagnostics diagnostics)
        {
            diagnostics = default;
            if (ReferenceEquals(currentCallSession, this)) return UgevrIl2CppCIStatus.Busy;

            bool isDisposedSnapshot;
            bool pendingSnapshot;
            lock (sessionLock)
            {
                diagnostics.Initialized = initialized;
                diagnostics.Draining = draining;
                diagnostics.DisposePending = disposePending;
                diagnostics.Disposed = disposed;
                diagnostics.OwnerManagedThreadId = ownerManagedThreadId;
                diagnostics.AdaptedCanvasCount = adaptedCanvasCount;
                diagnostics.CanvasInspections = canvasInspections;
                diagnostics.CanvasAdaptations = canvasAdaptations;
                diagnostics.CanvasRestorations = canvasRestorations;
                diagnostics.SceneTransitionRestores = sceneTransitionRestores;
                diagnostics.RestoreFailures = restoreFailures;
                diagnostics.InputReads = inputReads;
                diagnostics.InputResets = inputResets;
                isDisposedSnapshot = disposed;
                pendingSnapshot = disposePending && !disposed;
            }

            diagnostics.RetainedNativeLibraryOnDispose = pendingSnapshot || client.RetainedNativeLibraryOnDispose;
            if (!isDisposedSnapshot)
            {
                if (client.ReadDiagnostics(out diagnostics.NativeDiagnostics) == UgevrIl2CppCIStatus.Ok)
                {
                    diagnostics.HasNativeDiagnostics = true;
                }
                else
                {
                    diagnostics.NativeDiagnostics = default;
                }
            }
            return UgevrIl2CppCIStatus.Ok;
        }

        public void Dispose()
        {
            bool isReentrant = ReferenceEquals(currentCallSession, this);
            int callerTid = Environment.CurrentManagedThreadId;
            bool canTryOwnerShutdown = false;
            bool finalizeImmediately = false;

            lock (sessionLock)
            {
                if (disposed) return;
                disposePending = true;
                draining = true;

                if (isReentrant)
                {
                    // Reentrant Dispose() from inside a native callback: quiesce future
                    // adaptations/input without deadlocking, and keep Restore/Shutdown usable.
                    return;
                }

                while (inNativeCall)
                {
                    Monitor.Wait(sessionLock);
                }

                if (disposed) return;

                if (!initialized)
                {
                    disposed = true;
                    finalizeImmediately = ownsClient;
                }
                else if (callerTid == ownerManagedThreadId)
                {
                    canTryOwnerShutdown = true;
                }
                // If called from a non-owner thread while initialized, leave disposePending = true
                // and client alive so the owner thread can restore canvases and shut down cleanly.
            }

            if (canTryOwnerShutdown)
            {
                _ = Shutdown();
            }
            else if (finalizeImmediately)
            {
                client.Dispose();
            }
        }
    }
}

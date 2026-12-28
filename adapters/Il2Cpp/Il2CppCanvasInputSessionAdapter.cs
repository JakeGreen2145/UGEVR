using System;
using Status = Ugevr.Il2Cpp.UgevrIl2CppCIStatus;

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
        readonly Il2CppCanvasInputClient client;
        readonly NativeSession<Status> session;

        uint adaptedCanvasCount;
        ulong canvasInspections;
        ulong canvasAdaptations;
        ulong canvasRestorations;
        ulong sceneTransitionRestores;
        ulong restoreFailures;
        ulong inputReads;
        ulong inputResets;

        public uint LoadedAbiVersion => client.LoadedAbiVersion;
        public bool IsDisposed { get { lock (session.Gate) return session.Disposed; } }
        public bool IsDisposePending { get { lock (session.Gate) return session.DisposePending; } }
        public bool IsDraining { get { lock (session.Gate) return session.Draining; } }
        public bool RetainedNativeLibraryOnDispose
        {
            get
            {
                lock (session.Gate)
                    if (session.DisposePending && !session.Disposed) return true;
                return client.RetainedNativeLibraryOnDispose;
            }
        }

        public Il2CppCanvasInputSessionAdapter(string runtimeDllPath)
            : this(new Il2CppCanvasInputClient(runtimeDllPath), ownsClient: true)
        {
        }

        public Il2CppCanvasInputSessionAdapter(Il2CppCanvasInputClient runtimeClient, bool ownsClient = true)
        {
            client = runtimeClient ?? throw new ArgumentNullException(nameof(runtimeClient));
            session = new NativeSession<Status>(ownsClient ? client : null, client.Shutdown, OnShutdown,
                Status.Ok, Status.NotInitialized, Status.WrongThread, Status.Busy, Status.ShuttingDown);
        }

        public Status Initialize(
            IntPtr gameAssemblyModule,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return Status.InvalidArgument;
            using var call = session.BeginInitialize(Status.AlreadyInitialized);
            if (!call.Admitted) return call.Rejection;
            var status = client.Initialize(gameAssemblyModule, marshalObject, marshalUser);
            if (status == Status.Ok)
            {
                lock (session.Gate)
                {
                    session.SetOwner();
                    adaptedCanvasCount = 0;
                }
            }
            return status;
        }

        public Status InspectCanvas(IntPtr canvasObject, out UgevrIl2CppCICanvasInfoNative info)
        {
            info = default;
            using var call = session.BeginCall(allowWhileDraining: true);
            if (!call.Admitted) return call.Rejection;
            var status = client.InspectCanvas(canvasObject, out info);
            if (status == Status.Ok) lock (session.Gate) canvasInspections++;
            return status;
        }

        public Status AdaptOverlayCanvas(
            IntPtr canvasObject,
            IntPtr uiCameraObject,
            float optionalPlaneDistance = 0.0f)
        {
            if (!float.IsFinite(optionalPlaneDistance) || optionalPlaneDistance < 0.0f)
                return Status.InvalidValue;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;

            Status status = Status.InternalError;
            UgevrIl2CppCIDiagnosticsNative nativeDiag = default;
            bool gotDiag = false;
            try
            {
                status = client.ConvertOverlayToCamera(canvasObject, uiCameraObject, optionalPlaneDistance);
                if (status == Status.Ok)
                {
                    gotDiag = (client.ReadDiagnostics(out nativeDiag) == Status.Ok);
                }
                return status;
            }
            finally
            {
                lock (session.Gate)
                {
                    if (status == Status.Ok)
                    {
                        canvasAdaptations++;
                        if (gotDiag) adaptedCanvasCount = nativeDiag.AdaptedCanvasCount;
                    }
                }
            }
        }

        public Status RestoreCanvas(IntPtr canvasObject, out bool skippedDestroyedCamera)
        {
            skippedDestroyedCamera = false;
            using var call = session.BeginCall(allowWhileDraining: true);
            if (!call.Admitted) return call.Rejection;

            Status status = Status.InternalError;
            UgevrIl2CppCIDiagnosticsNative nativeDiag = default;
            bool gotDiag = false;
            try
            {
                status = client.RestoreCanvas(canvasObject, out skippedDestroyedCamera);
                gotDiag = (client.ReadDiagnostics(out nativeDiag) == Status.Ok);
                return status;
            }
            finally
            {
                lock (session.Gate)
                {
                    if (status == Status.Ok) canvasRestorations++;
                    else if (status != Status.NotAdapted && status != Status.InvalidArgument) restoreFailures++;
                    if (gotDiag) adaptedCanvasCount = nativeDiag.AdaptedCanvasCount;
                }
            }
        }

        public Status RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative summary)
            => RestoreAll(false, out summary);

        public Status OnSceneTransition(out UgevrIl2CppCIRestoreSummaryNative summary)
            => RestoreAll(true, out summary);

        Status RestoreAll(bool sceneTransition, out UgevrIl2CppCIRestoreSummaryNative summary)
        {
            summary = default;
            using var call = session.BeginCall(allowWhileDraining: !sceneTransition);
            if (!call.Admitted) return call.Rejection;
            Status status = Status.InternalError;
            UgevrIl2CppCIDiagnosticsNative nativeDiag = default;
            bool gotDiag = false;
            try
            {
                status = client.RestoreAllCanvases(out summary);
                gotDiag = (client.ReadDiagnostics(out nativeDiag) == Status.Ok);
                return status;
            }
            finally
            {
                lock (session.Gate)
                {
                    if (sceneTransition) sceneTransitionRestores++;
                    canvasRestorations += summary.RestoredCount;
                    if (status != Status.Ok) restoreFailures++;
                    if (gotDiag) adaptedCanvasCount = nativeDiag.AdaptedCanvasCount;
                }
            }
        }

        public Status GetAxisRaw(string axisName, out float value)
        {
            value = 0.0f;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.GetAxisRaw(axisName, out value);
            if (status == Status.Ok) lock (session.Gate) inputReads++;
            return status;
        }

        public Status GetKeyInt(int keyCode, out bool pressed)
        {
            pressed = false;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.GetKeyInt(keyCode, out pressed);
            if (status == Status.Ok) lock (session.Gate) inputReads++;
            return status;
        }

        public Status GetMouseButton(int button, out bool pressed)
        {
            pressed = false;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.GetMouseButton(button, out pressed);
            if (status == Status.Ok) lock (session.Gate) inputReads++;
            return status;
        }

        public Status GetMousePosition(out UgevrIl2CppCIVec3Native position)
        {
            position = default;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.GetMousePosition(out position);
            if (status == Status.Ok) lock (session.Gate) inputReads++;
            return status;
        }

        public Status ResetInputAxes()
        {
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.ResetInputAxes();
            if (status == Status.Ok) lock (session.Gate) inputResets++;
            return status;
        }

        public Status ProbeJoystickCount(out uint count)
        {
            count = 0u;
            using var call = session.BeginCall();
            if (!call.Admitted) return call.Rejection;
            var status = client.ProbeJoystickCount(out count);
            if (status == Status.Ok) lock (session.Gate) inputReads++;
            return status;
        }

        public Status Shutdown() => session.Shutdown();

        void OnShutdown(bool stopped)
        {
            if (stopped) adaptedCanvasCount = 0;
            else restoreFailures++;
        }

        public Status ReadDiagnostics(out Il2CppCanvasInputSessionDiagnostics diagnostics)
        {
            diagnostics = default;
            lock (session.Gate)
            {
                if (session.Reentrant) return Status.Busy;
                diagnostics.Initialized = session.Initialized;
                diagnostics.Draining = session.Draining;
                diagnostics.DisposePending = session.DisposePending;
                diagnostics.Disposed = session.Disposed;
                diagnostics.OwnerManagedThreadId = session.OwnerManagedThreadId;
                diagnostics.AdaptedCanvasCount = adaptedCanvasCount;
                diagnostics.CanvasInspections = canvasInspections;
                diagnostics.CanvasAdaptations = canvasAdaptations;
                diagnostics.CanvasRestorations = canvasRestorations;
                diagnostics.SceneTransitionRestores = sceneTransitionRestores;
                diagnostics.RestoreFailures = restoreFailures;
                diagnostics.InputReads = inputReads;
                diagnostics.InputResets = inputResets;
            }

            diagnostics.RetainedNativeLibraryOnDispose = (diagnostics.DisposePending && !diagnostics.Disposed) || client.RetainedNativeLibraryOnDispose;
            if (!diagnostics.Disposed)
            {
                if (client.ReadDiagnostics(out diagnostics.NativeDiagnostics) == Status.Ok)
                {
                    diagnostics.HasNativeDiagnostics = true;
                }
                else
                {
                    diagnostics.NativeDiagnostics = default;
                }
            }
            return Status.Ok;
        }

        public void Dispose() => session.Dispose();
    }
}

using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppCIStatus : int
    {
        Ok = 0,
        NotInitialized = 1,
        AlreadyInitialized = 2,
        ShuttingDown = 3,
        WrongThread = 4,
        InvalidArgument = 5,
        InvalidValue = 6,
        AbiVersionMismatch = 7,
        StructSizeMismatch = 8,
        MissingCapabilities = 9,
        InvalidObjectType = 10,
        DestroyedObject = 11,
        ReadFault = 12,
        NotOverlayCanvas = 13,
        NotRootCanvas = 14,
        UnmarshalledCamera = 15,
        CapacityReached = 16,
        MutationVerificationFailed = 17,
        NotAdapted = 18,
        AllocationFailed = 19,
        OutOfMemory = 20,
        InternalError = 21,
        Busy = 22
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
        public IntPtr MarshalObject;
        public IntPtr MarshalUser;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIVec3Native
    {
        public float X;
        public float Y;
        public float Z;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppCICanvasInfoNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public int RenderMode;
        public float PlaneDistance;
        public IntPtr ManagedObject;
        public IntPtr NativePtr;
        public IntPtr WorldCameraManaged;
        public IntPtr WorldCameraNativePtr;
        public byte IsRootCanvas;
        public byte IsActiveAndEnabled;
        public byte HasRenderMode;
        public byte HasWorldCamera;
        public byte HasPlaneDistance;
        public byte HasIsRootCanvas;
        public byte HasIsActiveAndEnabled;
        public byte IsCurrentlyAdapted;
        public fixed byte Name[64];

        public string ReadName()
        {
            fixed (byte* p = Name)
            {
                int len = 0;
                while (len < 64 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIRestoreSummaryNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint AttemptedCount;
        public uint RestoredCount;
        public uint SkippedDestroyedCanvases;
        public uint SkippedDestroyedCameras;
        public uint FaultCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppCIDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint CanvasAbiMode;
        public uint InputAbiMode;
        public uint AdaptedCanvasCount;
        public uint CanvasResolvedIcallCount;
        public uint InputResolvedIcallCount;
        public uint CachedAxisCount;
        public byte Initialized;
        public byte ShuttingDown;
        public byte HasCanvasDiscovery;
        public byte HasInputBridge;
        public byte SupportsOverlayAdaptation;
        public byte HasGetAxisRaw;
        public byte HasGetKeyInt;
        public byte HasGetMouseButton;
        public byte HasGetMousePosition;
        public byte HasResetInputAxes;
        public byte HasGetJoystickNames;
        public byte Reserved;
        public ulong CanvasTotalInspections;
        public ulong CanvasTotalAdaptations;
        public ulong CanvasTotalRestorations;
        public ulong CanvasRollbackFailures;
        public ulong CanvasDestroyedSkips;
        public ulong CanvasReadFaults;
        public ulong InputAxisCacheHits;
        public ulong InputAxisCacheMisses;
        public ulong InputSehFaults;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppCanvasInput.dll.
    // Binds all 14 UgevrIl2CppCI_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with strict ABI-version & struct-size checks, retryable quiescing Shutdown(), and
    // reentrant/concurrent Dispose() safety that never clears export pointers or frees the
    // native DLL while admitted calls are active or canvas restores remain pending.
    public sealed unsafe class Il2CppCanvasInputClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        // Bit 31 (sign bit): FinalizingOrDisposedBit (no calls admitted; Reject = NotInitialized).
        // Bit 30: DisposePendingBit (only allowDuringDisposePending calls admitted; otherwise ShuttingDown).
        // Bits 0..29: active in-flight call count.
        // Lock-free on steady-state TryEnterCall/ExitCall; lifecycleLock is only taken
        // during Dispose/TryFinalizeUnloadIfClean and on the activeCount==0 edge after
        // DisposePendingBit or FinalizingOrDisposedBit is set.
        const int FinalizingOrDisposedBit = unchecked((int)0x80000000);
        const int DisposePendingBit = 0x40000000;
        const int StateFlagsMask = FinalizingOrDisposedBit | DisposePendingBit;
        const int ActiveCountMask = ~StateFlagsMask;

        [ThreadStatic]
        static Il2CppCanvasInputClient currentCallClient;

        readonly object lifecycleLock = new object();
        IntPtr libraryHandle;
        bool disposePending;
        bool finalizingUnload;
        bool disposed;
        bool retainedLibraryForPendingState;
        int callState;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIDiagnosticsNative*, int> fnReadDiagnostics;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppCICanvasInfoNative*, int> fnInspectCanvas;
        readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr, float, int> fnConvertOverlayToCamera;
        readonly delegate* unmanaged[Cdecl]<IntPtr, byte*, int> fnRestoreCanvas;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIRestoreSummaryNative*, int> fnRestoreAllCanvases;
        readonly delegate* unmanaged[Cdecl]<byte*, float*, int> fnGetAxisRaw;
        readonly delegate* unmanaged[Cdecl]<int, byte*, int> fnGetKeyInt;
        readonly delegate* unmanaged[Cdecl]<int, byte*, int> fnGetMouseButton;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppCIVec3Native*, int> fnGetMousePosition;
        readonly delegate* unmanaged[Cdecl]<int> fnResetInputAxes;
        readonly delegate* unmanaged[Cdecl]<uint*, int> fnProbeJoystickCount;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool IsDisposePending { get { lock (lifecycleLock) return disposePending; } }
        public bool IsDisposed { get { lock (lifecycleLock) return disposed; } }
        public bool RetainedNativeLibraryOnDispose { get { lock (lifecycleLock) return retainedLibraryForPendingState; } }

        public Il2CppCanvasInputClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_Initialize");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_Shutdown");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ReadDiagnostics");
                fnInspectCanvas = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppCICanvasInfoNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_InspectCanvas");
                fnConvertOverlayToCamera = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, float, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ConvertOverlayToCamera");
                fnRestoreCanvas = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_RestoreCanvas");
                fnRestoreAllCanvases = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIRestoreSummaryNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_RestoreAllCanvases");
                fnGetAxisRaw = (delegate* unmanaged[Cdecl]<byte*, float*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetAxisRaw");
                fnGetKeyInt = (delegate* unmanaged[Cdecl]<int, byte*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetKeyInt");
                fnGetMouseButton = (delegate* unmanaged[Cdecl]<int, byte*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetMouseButton");
                fnGetMousePosition = (delegate* unmanaged[Cdecl]<UgevrIl2CppCIVec3Native*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_GetMousePosition");
                fnResetInputAxes = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ResetInputAxes");
                fnProbeJoystickCount = (delegate* unmanaged[Cdecl]<uint*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppCI_ProbeJoystickCount");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppCanvasInput.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
                }

                LoadedAbiVersion = ver;
                libraryHandle = handle;
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        void SetCallStateBit(int bit)
        {
            while (true)
            {
                int state = Volatile.Read(ref callState);
                if ((state & bit) != 0) return;
                if (Interlocked.CompareExchange(ref callState, state | bit, state) == state)
                    return;
            }
        }

        bool TryEnterCall(
            bool allowDuringDisposePending,
            out Il2CppCanvasInputClient previousClient,
            out UgevrIl2CppCIStatus rejectStatus)
        {
            previousClient = currentCallClient;
            while (true)
            {
                int state = Volatile.Read(ref callState);
                if (state < 0)
                {
                    rejectStatus = UgevrIl2CppCIStatus.NotInitialized;
                    return false;
                }
                if ((state & DisposePendingBit) != 0 && !allowDuringDisposePending)
                {
                    rejectStatus = UgevrIl2CppCIStatus.ShuttingDown;
                    return false;
                }
                if ((state & ActiveCountMask) == ActiveCountMask)
                {
                    rejectStatus = UgevrIl2CppCIStatus.Busy;
                    return false;
                }
                if (Interlocked.CompareExchange(ref callState, state + 1, state) == state)
                {
                    currentCallClient = this;
                    rejectStatus = UgevrIl2CppCIStatus.Ok;
                    return true;
                }
            }
        }

        void ExitCall(Il2CppCanvasInputClient previousClient)
        {
            currentCallClient = previousClient;
            int after = Interlocked.Decrement(ref callState);
            if ((after & ActiveCountMask) == 0 && (after & StateFlagsMask) != 0)
            {
                lock (lifecycleLock)
                {
                    Monitor.PulseAll(lifecycleLock);
                }
            }
        }

        void TryFinalizeUnloadIfClean()
        {
            if (ReferenceEquals(currentCallClient, this)) return;

            IntPtr handleToFree = IntPtr.Zero;
            lock (lifecycleLock)
            {
                if (disposed || finalizingUnload || !disposePending || libraryHandle == IntPtr.Zero)
                {
                    return;
                }
                finalizingUnload = true;
                SetCallStateBit(FinalizingOrDisposedBit);
                while ((Volatile.Read(ref callState) & ActiveCountMask) > 0)
                {
                    Monitor.Wait(lifecycleLock);
                }
                handleToFree = libraryHandle;
                libraryHandle = IntPtr.Zero;
                disposed = true;
                retainedLibraryForPendingState = false;
            }

            if (handleToFree != IntPtr.Zero)
            {
                NativeLibrary.Free(handleToFree);
            }
        }

        public UgevrIl2CppCIStatus Initialize(
            IntPtr gameAssemblyModule,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                UgevrIl2CppCIInitParamsNative p = default;
                p.StructSize = (uint)sizeof(UgevrIl2CppCIInitParamsNative);
                p.AbiVersion = ExpectedAbiVersion;
                p.GameAssemblyModule = gameAssemblyModule;
                p.MarshalObject = marshalObject;
                p.MarshalUser = marshalUser;
                return (UgevrIl2CppCIStatus)fnInitialize(&p);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus InitializeRaw(ref UgevrIl2CppCIInitParamsNative rawParams)
        {
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppCIInitParamsNative* p = &rawParams)
                {
                    return (UgevrIl2CppCIStatus)fnInitialize(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus Shutdown()
        {
            if (!TryEnterCall(true, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            UgevrIl2CppCIStatus shutSt = UgevrIl2CppCIStatus.InternalError;
            bool canFinalizeUnload = false;
            try
            {
                shutSt = (UgevrIl2CppCIStatus)fnShutdown();
                if (shutSt == UgevrIl2CppCIStatus.Ok)
                {
                    if ((Volatile.Read(ref callState) & DisposePendingBit) != 0)
                    {
                        UgevrIl2CppCIDiagnosticsNative diag = default;
                        diag.StructSize = (uint)sizeof(UgevrIl2CppCIDiagnosticsNative);
                        diag.AbiVersion = ExpectedAbiVersion;
                        UgevrIl2CppCIStatus diagSt = (UgevrIl2CppCIStatus)fnReadDiagnostics(&diag);
                        canFinalizeUnload =
                            diagSt == UgevrIl2CppCIStatus.Ok &&
                            diag.Initialized == 0 &&
                            diag.AdaptedCanvasCount == 0;
                    }
                }
                return shutSt;
            }
            finally
            {
                ExitCall(prev);
                if (canFinalizeUnload)
                {
                    TryFinalizeUnloadIfClean();
                }
            }
        }

        public UgevrIl2CppCIStatus ReadDiagnostics(out UgevrIl2CppCIDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppCIDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(true, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                Action admittedHook = OnDiagnosticsAdmittedForTest;
                if (admittedHook != null) admittedHook();
                fixed (UgevrIl2CppCIDiagnosticsNative* p = &diagnostics)
                {
                    return (UgevrIl2CppCIStatus)fnReadDiagnostics(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus InspectCanvas(IntPtr canvasObject, out UgevrIl2CppCICanvasInfoNative info)
        {
            info = default;
            info.StructSize = (uint)sizeof(UgevrIl2CppCICanvasInfoNative);
            info.AbiVersion = ExpectedAbiVersion;
            if (canvasObject == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(true, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppCICanvasInfoNative* p = &info)
                {
                    return (UgevrIl2CppCIStatus)fnInspectCanvas(canvasObject, p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus ConvertOverlayToCamera(
            IntPtr canvasObject,
            IntPtr uiCameraObject,
            float optionalPlaneDistance = 0.0f)
        {
            if (canvasObject == IntPtr.Zero || uiCameraObject == IntPtr.Zero)
                return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                return (UgevrIl2CppCIStatus)fnConvertOverlayToCamera(canvasObject, uiCameraObject, optionalPlaneDistance);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus RestoreCanvas(IntPtr canvasObject, out bool skippedDestroyedCamera)
        {
            skippedDestroyedCamera = false;
            if (canvasObject == IntPtr.Zero) return UgevrIl2CppCIStatus.InvalidArgument;
            if (!TryEnterCall(true, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                byte skipped = 0;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnRestoreCanvas(canvasObject, &skipped);
                skippedDestroyedCamera = (skipped != 0);
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppCIRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(true, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppCIRestoreSummaryNative* p = &summary)
                {
                    return (UgevrIl2CppCIStatus)fnRestoreAllCanvases(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        // Zero-allocation ASCII axis reader (encodes <= 63 ASCII chars onto stackalloc).
        public UgevrIl2CppCIStatus GetAxisRaw(string axisName, out float value)
        {
            value = 0.0f;
            if (string.IsNullOrEmpty(axisName) || axisName.Length > 63)
                return UgevrIl2CppCIStatus.InvalidArgument;

            byte* stackName = stackalloc byte[64];
            for (int i = 0; i < axisName.Length; i++)
            {
                char ch = axisName[i];
                if (ch < 0x20 || ch > 0x7E) return UgevrIl2CppCIStatus.InvalidArgument;
                stackName[i] = (byte)ch;
            }
            stackName[axisName.Length] = 0;

            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                float v = 0.0f;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetAxisRaw(stackName, &v);
                if (st == UgevrIl2CppCIStatus.Ok) value = v;
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus GetKeyInt(int keyCode, out bool pressed)
        {
            pressed = false;
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                byte raw = 0;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetKeyInt(keyCode, &raw);
                if (st == UgevrIl2CppCIStatus.Ok) pressed = (raw != 0);
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus GetMouseButton(int button, out bool pressed)
        {
            pressed = false;
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                byte raw = 0;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnGetMouseButton(button, &raw);
                if (st == UgevrIl2CppCIStatus.Ok) pressed = (raw != 0);
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus GetMousePosition(out UgevrIl2CppCIVec3Native position)
        {
            position = default;
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppCIVec3Native* p = &position)
                {
                    return (UgevrIl2CppCIStatus)fnGetMousePosition(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus ResetInputAxes()
        {
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                return (UgevrIl2CppCIStatus)fnResetInputAxes();
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppCIStatus ProbeJoystickCount(out uint count)
        {
            count = 0u;
            if (!TryEnterCall(false, out Il2CppCanvasInputClient prev, out UgevrIl2CppCIStatus reject)) return reject;
            try
            {
                uint c = 0u;
                UgevrIl2CppCIStatus st = (UgevrIl2CppCIStatus)fnProbeJoystickCount(&c);
                if (st == UgevrIl2CppCIStatus.Ok) count = c;
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public void Dispose()
        {
            lock (lifecycleLock)
            {
                if (disposed || finalizingUnload) return;
                disposePending = true;
                retainedLibraryForPendingState = true;
                SetCallStateBit(DisposePendingBit);
                if (ReferenceEquals(currentCallClient, this))
                {
                    // Reentrant Dispose() from inside a native callback on this thread:
                    // block future adaptations/input calls without deadlocking on activeCalls,
                    // keep export pointers and DLL handle intact, and keep Restore/Shutdown
                    // callable on this client once the callback returns.
                    return;
                }
            }

            // Attempt orderly shutdown through the same lifecycle gate; if Shutdown() fails
            // (e.g. MutationVerificationFailed / WrongThread / Busy), final disposal stays
            // deferred so the caller can retry RestoreCanvas/RestoreAllCanvases/Shutdown on
            // this same client instance.
            _ = Shutdown();
        }
    }
}

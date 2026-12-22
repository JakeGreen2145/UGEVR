using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppTimeStatus : int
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
        ReadFault = 10,
        WriteVerificationFailed = 11,
        OutOfMemory = 12,
        InternalError = 13,
        Busy = 14
    }

    public enum UgevrIl2CppTimeAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppTimeInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
        public uint AbiOverride;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppTimeTelemetryNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public float DeltaTime;
        public float UnscaledDeltaTime;
        public float FixedDeltaTime;
        public float TimeScale;
        public int FrameCount;
        public byte HasDeltaTime;
        public byte HasUnscaledDeltaTime;
        public byte HasFixedDeltaTime;
        public byte HasTimeScale;
        public byte HasFrameCount;
        public fixed byte Reserved[3];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppTimeDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint AbiMode;
        public uint ResolvedIcallCount;
        public float OriginalFixedDeltaTime;
        public float AppliedFixedDeltaTime;
        public byte Initialized;
        public byte ShuttingDown;
        public byte HasGetDeltaTime;
        public byte HasGetUnscaledDeltaTime;
        public byte HasGetFixedDeltaTime;
        public byte HasSetFixedDeltaTime;
        public byte HasGetTimeScale;
        public byte HasGetFrameCount;
        public byte SupportsTelemetry;
        public byte SupportsReversibleFixedDeltaTime;
        public byte OverrideActive;
        public byte Reserved;
        public ulong TotalTelemetryReads;
        public ulong TotalFixedDeltaWrites;
        public ulong TotalRestorations;
        public ulong ReadFaults;
        public ulong VerificationFailures;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppTimePhysics.dll.
    // Binds all 8 UgevrIl2CppTime_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with lock-free packed callState admission, Unsafe.SkipInit on admitted struct-out hot paths,
    // strict ABI-version & struct-size checks, per-instance native session ownership gating,
    // retryable quiescing Shutdown(), and deferred Dispose() custody.
    public sealed unsafe class Il2CppTimeAndPhysicsClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        // Bit 31 (sign bit): FinalizingOrDisposedBit (no calls admitted; Reject = NotInitialized).
        // Bit 30: DisposePendingBit (only allowDuringDisposePending calls admitted; otherwise ShuttingDown).
        // Bits 0..29: active in-flight call count.
        const int FinalizingOrDisposedBit = unchecked((int)0x80000000);
        const int DisposePendingBit = 0x40000000;
        const int StateFlagsMask = FinalizingOrDisposedBit | DisposePendingBit;
        const int ActiveCountMask = ~StateFlagsMask;

        [ThreadStatic]
        static int activeTimeAbiCallDepth;

        readonly object lifecycleLock = new object();
        IntPtr libraryHandle;
        bool disposePending;
        bool deferUnloadOnExit;
        bool finalizingUnload;
        bool disposed;
        bool retainedLibraryForPendingState;
        bool ownsNativeSession;
        int callState;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppTimeInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppTimeDiagnosticsNative*, int> fnReadDiagnostics;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppTimeTelemetryNative*, int> fnReadTelemetry;
        readonly delegate* unmanaged[Cdecl]<float, int> fnApplyFixedDeltaTime;
        readonly delegate* unmanaged[Cdecl]<float, int> fnApplyRefreshRateHz;
        readonly delegate* unmanaged[Cdecl]<int> fnRestoreFixedDeltaTime;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool OwnsNativeSession { get { return Volatile.Read(ref ownsNativeSession); } }
        public bool IsDisposePending { get { return Volatile.Read(ref disposePending); } }
        public bool IsDisposed { get { return Volatile.Read(ref disposed); } }
        public bool RetainedNativeLibraryOnDispose { get { return Volatile.Read(ref retainedLibraryForPendingState); } }

        public Il2CppTimeAndPhysicsClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            if (sizeof(UgevrIl2CppTimeInitParamsNative) != 24 ||
                sizeof(UgevrIl2CppTimeTelemetryNative) != 36 ||
                sizeof(UgevrIl2CppTimeDiagnosticsNative) != 80)
            {
                throw new InvalidOperationException("Native time/physics struct layout mismatch.");
            }

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppTimeInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_Initialize");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_Shutdown");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppTimeDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_ReadDiagnostics");
                fnReadTelemetry = (delegate* unmanaged[Cdecl]<UgevrIl2CppTimeTelemetryNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_ReadTelemetry");
                fnApplyFixedDeltaTime = (delegate* unmanaged[Cdecl]<float, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_ApplyFixedDeltaTime");
                fnApplyRefreshRateHz = (delegate* unmanaged[Cdecl]<float, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_ApplyRefreshRateHz");
                fnRestoreFixedDeltaTime = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppTime_RestoreFixedDeltaTime");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppTimePhysics.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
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

        void ClearCallStateBit(int bit)
        {
            while (true)
            {
                int state = Volatile.Read(ref callState);
                if ((state & bit) == 0) return;
                if (Interlocked.CompareExchange(ref callState, state & ~bit, state) == state)
                    return;
            }
        }

        bool TryEnterCall(
            bool allowDuringDisposePending,
            out UgevrIl2CppTimeStatus rejectStatus)
        {
            while (true)
            {
                int state = Volatile.Read(ref callState);
                if (state < 0)
                {
                    rejectStatus = UgevrIl2CppTimeStatus.NotInitialized;
                    return false;
                }
                if ((state & DisposePendingBit) != 0 && !allowDuringDisposePending)
                {
                    rejectStatus = UgevrIl2CppTimeStatus.ShuttingDown;
                    return false;
                }
                if ((state & ActiveCountMask) == ActiveCountMask)
                {
                    rejectStatus = UgevrIl2CppTimeStatus.Busy;
                    return false;
                }
                if (Interlocked.CompareExchange(ref callState, state + 1, state) == state)
                {
                    activeTimeAbiCallDepth++;
                    rejectStatus = UgevrIl2CppTimeStatus.Ok;
                    return true;
                }
            }
        }

        void ExitCall()
        {
            activeTimeAbiCallDepth--;
            int after = Interlocked.Decrement(ref callState);
            if ((after & ActiveCountMask) == 0 && (after & StateFlagsMask) != 0)
            {
                bool shouldFinalize;
                lock (lifecycleLock)
                {
                    Monitor.PulseAll(lifecycleLock);
                    shouldFinalize = deferUnloadOnExit && !disposed && !finalizingUnload && disposePending && !ownsNativeSession;
                }
                if (shouldFinalize)
                {
                    TryFinalizeUnloadIfClean();
                }
            }
        }

        void TryFinalizeUnloadIfClean()
        {
            IntPtr handleToFree = IntPtr.Zero;
            bool inTimeAbiCallback = activeTimeAbiCallDepth > 0;
            lock (lifecycleLock)
            {
                if (disposed || finalizingUnload || !disposePending || ownsNativeSession || libraryHandle == IntPtr.Zero)
                {
                    return;
                }

                if (inTimeAbiCallback)
                {
                    // Inside a native time-ABI callback on this thread (same client or another client
                    // sharing the native ABI lock): never block in Monitor.Wait for an active call on
                    // another thread that may be waiting on the same native lock. Reject further calls
                    // immediately and finalize either right now (if no active calls remain) or
                    // automatically when the last admitted call exits in ExitCall().
                    deferUnloadOnExit = true;
                    SetCallStateBit(FinalizingOrDisposedBit);
                    if ((Volatile.Read(ref callState) & ActiveCountMask) > 0)
                    {
                        return;
                    }
                    if (ownsNativeSession)
                    {
                        deferUnloadOnExit = false;
                        ClearCallStateBit(FinalizingOrDisposedBit);
                        return;
                    }
                    finalizingUnload = true;
                    deferUnloadOnExit = false;
                    handleToFree = libraryHandle;
                    libraryHandle = IntPtr.Zero;
                    Volatile.Write(ref disposed, true);
                    Volatile.Write(ref retainedLibraryForPendingState, false);
                }
                else
                {
                    finalizingUnload = true;
                    deferUnloadOnExit = false;
                    SetCallStateBit(FinalizingOrDisposedBit);
                    while ((Volatile.Read(ref callState) & ActiveCountMask) > 0)
                    {
                        Monitor.Wait(lifecycleLock);
                    }
                    if (ownsNativeSession)
                    {
                        // An in-flight Initialize() acquired native session ownership before draining;
                        // retain the DLL until the owning session shuts down cleanly.
                        finalizingUnload = false;
                        ClearCallStateBit(FinalizingOrDisposedBit);
                        return;
                    }
                    handleToFree = libraryHandle;
                    libraryHandle = IntPtr.Zero;
                    Volatile.Write(ref disposed, true);
                    Volatile.Write(ref retainedLibraryForPendingState, false);
                }
            }

            if (handleToFree != IntPtr.Zero)
            {
                NativeLibrary.Free(handleToFree);
            }
        }

        public UgevrIl2CppTimeStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppTimeAbiMode abiOverride = UgevrIl2CppTimeAbiMode.Auto)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppTimeStatus.InvalidArgument;
            if (!TryEnterCall(false, out UgevrIl2CppTimeStatus reject)) return reject;
            try
            {
                UgevrIl2CppTimeInitParamsNative p = default;
                p.StructSize = (uint)sizeof(UgevrIl2CppTimeInitParamsNative);
                p.AbiVersion = ExpectedAbiVersion;
                p.GameAssemblyModule = gameAssemblyModule;
                p.AbiOverride = (uint)abiOverride;
                UgevrIl2CppTimeStatus st = (UgevrIl2CppTimeStatus)fnInitialize(&p);
                if (st == UgevrIl2CppTimeStatus.Ok)
                {
                    lock (lifecycleLock)
                    {
                        Volatile.Write(ref ownsNativeSession, true);
                        if (deferUnloadOnExit)
                        {
                            deferUnloadOnExit = false;
                            ClearCallStateBit(FinalizingOrDisposedBit);
                        }
                    }
                }
                return st;
            }
            finally
            {
                ExitCall();
            }
        }

        public UgevrIl2CppTimeStatus InitializeRaw(ref UgevrIl2CppTimeInitParamsNative rawParams)
        {
            if (!TryEnterCall(false, out UgevrIl2CppTimeStatus reject)) return reject;
            try
            {
                UgevrIl2CppTimeStatus st;
                fixed (UgevrIl2CppTimeInitParamsNative* p = &rawParams)
                {
                    st = (UgevrIl2CppTimeStatus)fnInitialize(p);
                }
                if (st == UgevrIl2CppTimeStatus.Ok)
                {
                    lock (lifecycleLock)
                    {
                        Volatile.Write(ref ownsNativeSession, true);
                        if (deferUnloadOnExit)
                        {
                            deferUnloadOnExit = false;
                            ClearCallStateBit(FinalizingOrDisposedBit);
                        }
                    }
                }
                return st;
            }
            finally
            {
                ExitCall();
            }
        }

        public UgevrIl2CppTimeStatus Shutdown()
        {
            if (!TryEnterCall(true, out UgevrIl2CppTimeStatus reject)) return reject;
            UgevrIl2CppTimeStatus shutSt = UgevrIl2CppTimeStatus.InternalError;
            bool canFinalizeUnload = false;
            try
            {
                bool ownsSession;
                lock (lifecycleLock)
                {
                    ownsSession = ownsNativeSession;
                    if (!ownsSession)
                    {
                        canFinalizeUnload = disposePending;
                    }
                }
                if (!ownsSession)
                {
                    // Non-owning client (never initialized, AlreadyInitialized, or already shut down):
                    // never tear down another client's active native session; only release our own DLL ref if disposing.
                    return UgevrIl2CppTimeStatus.Ok;
                }

                shutSt = (UgevrIl2CppTimeStatus)fnShutdown();
                if (shutSt == UgevrIl2CppTimeStatus.Ok)
                {
                    bool pending;
                    lock (lifecycleLock)
                    {
                        Volatile.Write(ref ownsNativeSession, false);
                        pending = disposePending;
                    }
                    if (pending)
                    {
                        UgevrIl2CppTimeDiagnosticsNative diag = default;
                        diag.StructSize = (uint)sizeof(UgevrIl2CppTimeDiagnosticsNative);
                        diag.AbiVersion = ExpectedAbiVersion;
                        UgevrIl2CppTimeStatus diagSt = (UgevrIl2CppTimeStatus)fnReadDiagnostics(&diag);
                        canFinalizeUnload =
                            diagSt == UgevrIl2CppTimeStatus.Ok &&
                            diag.Initialized == 0 &&
                            diag.OverrideActive == 0;
                    }
                }
                return shutSt;
            }
            finally
            {
                ExitCall();
                if (canFinalizeUnload)
                {
                    TryFinalizeUnloadIfClean();
                }
            }
        }

        public UgevrIl2CppTimeStatus ReadDiagnostics(out UgevrIl2CppTimeDiagnosticsNative diagnostics)
        {
            if (!TryEnterCall(true, out UgevrIl2CppTimeStatus reject))
            {
                diagnostics = default;
                diagnostics.StructSize = (uint)sizeof(UgevrIl2CppTimeDiagnosticsNative);
                diagnostics.AbiVersion = ExpectedAbiVersion;
                return reject;
            }
            Unsafe.SkipInit(out diagnostics);
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppTimeDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            try
            {
                Action admittedHook = OnDiagnosticsAdmittedForTest;
                if (admittedHook != null) admittedHook();
                UgevrIl2CppTimeStatus st;
                fixed (UgevrIl2CppTimeDiagnosticsNative* p = &diagnostics)
                {
                    st = (UgevrIl2CppTimeStatus)fnReadDiagnostics(p);
                }
                if (st != UgevrIl2CppTimeStatus.Ok)
                {
                    diagnostics = default;
                    diagnostics.StructSize = (uint)sizeof(UgevrIl2CppTimeDiagnosticsNative);
                    diagnostics.AbiVersion = ExpectedAbiVersion;
                }
                return st;
            }
            finally
            {
                ExitCall();
            }
        }

        public UgevrIl2CppTimeStatus ReadTelemetry(out UgevrIl2CppTimeTelemetryNative telemetry)
        {
            if (!TryEnterCall(true, out UgevrIl2CppTimeStatus reject))
            {
                telemetry = default;
                telemetry.StructSize = (uint)sizeof(UgevrIl2CppTimeTelemetryNative);
                telemetry.AbiVersion = ExpectedAbiVersion;
                return reject;
            }
            Unsafe.SkipInit(out telemetry);
            telemetry.StructSize = (uint)sizeof(UgevrIl2CppTimeTelemetryNative);
            telemetry.AbiVersion = ExpectedAbiVersion;
            try
            {
                if (!Volatile.Read(ref ownsNativeSession))
                {
                    telemetry = default;
                    telemetry.StructSize = (uint)sizeof(UgevrIl2CppTimeTelemetryNative);
                    telemetry.AbiVersion = ExpectedAbiVersion;
                    return UgevrIl2CppTimeStatus.NotInitialized;
                }
                UgevrIl2CppTimeStatus st;
                fixed (UgevrIl2CppTimeTelemetryNative* p = &telemetry)
                {
                    st = (UgevrIl2CppTimeStatus)fnReadTelemetry(p);
                }
                if (st != UgevrIl2CppTimeStatus.Ok)
                {
                    telemetry = default;
                    telemetry.StructSize = (uint)sizeof(UgevrIl2CppTimeTelemetryNative);
                    telemetry.AbiVersion = ExpectedAbiVersion;
                }
                return st;
            }
            finally
            {
                ExitCall();
            }
        }

        public UgevrIl2CppTimeStatus ApplyFixedDeltaTime(float targetSeconds)
        {
            if (!TryEnterCall(false, out UgevrIl2CppTimeStatus reject)) return reject;
            try
            {
                if (!Volatile.Read(ref ownsNativeSession)) return UgevrIl2CppTimeStatus.NotInitialized;
                return (UgevrIl2CppTimeStatus)fnApplyFixedDeltaTime(targetSeconds);
            }
            finally
            {
                ExitCall();
            }
        }

        public UgevrIl2CppTimeStatus ApplyRefreshRateHz(float refreshHz)
        {
            if (!TryEnterCall(false, out UgevrIl2CppTimeStatus reject)) return reject;
            try
            {
                if (!Volatile.Read(ref ownsNativeSession)) return UgevrIl2CppTimeStatus.NotInitialized;
                return (UgevrIl2CppTimeStatus)fnApplyRefreshRateHz(refreshHz);
            }
            finally
            {
                ExitCall();
            }
        }

        public UgevrIl2CppTimeStatus RestoreFixedDeltaTime()
        {
            if (!TryEnterCall(true, out UgevrIl2CppTimeStatus reject)) return reject;
            try
            {
                if (!Volatile.Read(ref ownsNativeSession)) return UgevrIl2CppTimeStatus.NotInitialized;
                return (UgevrIl2CppTimeStatus)fnRestoreFixedDeltaTime();
            }
            finally
            {
                ExitCall();
            }
        }

        public void Dispose()
        {
            bool ownsSession;
            bool inTimeAbiCallback = activeTimeAbiCallDepth > 0;
            lock (lifecycleLock)
            {
                if (disposed || finalizingUnload) return;
                Volatile.Write(ref disposePending, true);
                Volatile.Write(ref retainedLibraryForPendingState, true);
                SetCallStateBit(DisposePendingBit);
                ownsSession = ownsNativeSession;
                if (inTimeAbiCallback && ownsSession)
                {
                    // Reentrant Dispose() from inside a native callback while owning the session:
                    // quiesce future overrides without deadlocking on activeCalls, keeping export
                    // pointers, DLL handle, ReadTelemetry/RestoreFixedDeltaTime, ReadDiagnostics,
                    // and Shutdown usable.
                    return;
                }
            }

            if (ownsSession)
            {
                _ = Shutdown();
            }
            else
            {
                TryFinalizeUnloadIfClean();
            }
        }
    }
}

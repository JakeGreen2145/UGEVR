using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppDepthStatus : int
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
        CapacityReached = 13,
        NotTracked = 14,
        WriteVerificationFailed = 15,
        AllocationFailed = 16,
        OutOfMemory = 17,
        InternalError = 18,
        Busy = 19
    }

    public enum UgevrIl2CppDepthAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    [Flags]
    public enum UgevrIl2CppDepthModeFlags : uint
    {
        None = 0u,
        Depth = 1u << 0,
        DepthNormals = 1u << 1,
        MotionVectors = 1u << 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppDepthInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
        public uint AbiOverride;
        public uint Reserved;
        public IntPtr MarshalObject;
        public IntPtr MarshalUser;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppDepthGlobalTexInfoNative
    {
        public IntPtr ManagedObject;
        public IntPtr UnityNativePtr;
        public IntPtr NativeGpuTexturePtr;
        public int Width;
        public int Height;
        public byte Available;
        public fixed byte Reserved[7];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppDepthGlobalSnapshotNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public int DepthPropertyId;
        public int MotionVectorsPropertyId;
        public UgevrIl2CppDepthGlobalTexInfoNative DepthTexture;
        public UgevrIl2CppDepthGlobalTexInfoNative MotionVectorsTexture;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppDepthRestoreSummaryNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint AttemptedCount;
        public uint RestoredCount;
        public uint SkippedDestroyedOrReplacedCount;
        public uint FaultCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppDepthDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint AbiMode;
        public uint ResolvedIcallCount;
        public uint TrackedCameraCount;
        public int DepthPropertyId;
        public int MotionVectorsPropertyId;
        public byte Initialized;
        public byte ShuttingDown;
        public byte HasGetDepthTextureMode;
        public byte HasSetDepthTextureMode;
        public byte HasPropertyToId;
        public byte HasGetGlobalTexture;
        public byte HasGetNativeTexturePtr;
        public byte HasTextureDimensions;
        public byte SupportsDepthModeControl;
        public byte SupportsGlobalTextureQuery;
        public fixed byte Reserved[6];
        public ulong TotalModeReads;
        public ulong TotalModeWrites;
        public ulong TotalRestorations;
        public ulong TotalTextureQueries;
        public ulong DestroyedOrReplacedSkips;
        public ulong ReadFaults;
        public ulong VerificationFailures;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppDepthTexture.dll.
    // Binds all 9 UgevrIl2CppDepth_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with lock-free packed callState admission, strict ABI-version & struct-size checks,
    // retryable quiescing Shutdown(), and deferred Dispose() custody that keeps RestoreCamera,
    // RestoreAllCameras, ReadDepthTextureMode, Shutdown, and ReadDiagnostics callable on the
    // same client until cleanup succeeds cleanly with zero leaked handles or premature unloads.
    public sealed unsafe class Il2CppDepthTextureClient : IDisposable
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
        static Il2CppDepthTextureClient currentCallClient;

        readonly object lifecycleLock = new object();
        IntPtr libraryHandle;
        bool disposePending;
        bool finalizingUnload;
        bool disposed;
        bool retainedLibraryForPendingState;
        int callState;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppDepthInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppDepthDiagnosticsNative*, int> fnReadDiagnostics;
        readonly delegate* unmanaged[Cdecl]<IntPtr, uint*, int> fnReadDepthTextureMode;
        readonly delegate* unmanaged[Cdecl]<IntPtr, uint, byte, int> fnConfigureDepthTextureMode;
        readonly delegate* unmanaged[Cdecl]<IntPtr, int> fnRestoreCamera;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppDepthRestoreSummaryNative*, int> fnRestoreAll;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppDepthGlobalSnapshotNative*, int> fnQueryGlobalTextures;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool IsDisposePending { get { lock (lifecycleLock) return disposePending; } }
        public bool IsDisposed { get { lock (lifecycleLock) return disposed; } }
        public bool RetainedNativeLibraryOnDispose { get { lock (lifecycleLock) return retainedLibraryForPendingState; } }

        public Il2CppDepthTextureClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            if (sizeof(UgevrIl2CppDepthInitParamsNative) != 40 ||
                sizeof(UgevrIl2CppDepthGlobalTexInfoNative) != 40 ||
                sizeof(UgevrIl2CppDepthGlobalSnapshotNative) != 96 ||
                sizeof(UgevrIl2CppDepthRestoreSummaryNative) != 24 ||
                sizeof(UgevrIl2CppDepthDiagnosticsNative) != 104)
            {
                throw new InvalidOperationException("Native depth texture struct layout mismatch.");
            }

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppDepthInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_Initialize");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_Shutdown");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppDepthDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_ReadDiagnostics");
                fnReadDepthTextureMode = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_ReadDepthTextureMode");
                fnConfigureDepthTextureMode = (delegate* unmanaged[Cdecl]<IntPtr, uint, byte, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_ConfigureDepthTextureMode");
                fnRestoreCamera = (delegate* unmanaged[Cdecl]<IntPtr, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_RestoreCamera");
                fnRestoreAll = (delegate* unmanaged[Cdecl]<UgevrIl2CppDepthRestoreSummaryNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_RestoreAll");
                fnQueryGlobalTextures = (delegate* unmanaged[Cdecl]<UgevrIl2CppDepthGlobalSnapshotNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppDepth_QueryGlobalTextures");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppDepthTexture.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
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
            out Il2CppDepthTextureClient previousClient,
            out UgevrIl2CppDepthStatus rejectStatus)
        {
            previousClient = currentCallClient;
            while (true)
            {
                int state = Volatile.Read(ref callState);
                if (state < 0)
                {
                    rejectStatus = UgevrIl2CppDepthStatus.NotInitialized;
                    return false;
                }
                if ((state & DisposePendingBit) != 0 && !allowDuringDisposePending)
                {
                    rejectStatus = UgevrIl2CppDepthStatus.ShuttingDown;
                    return false;
                }
                if ((state & ActiveCountMask) == ActiveCountMask)
                {
                    rejectStatus = UgevrIl2CppDepthStatus.Busy;
                    return false;
                }
                if (Interlocked.CompareExchange(ref callState, state + 1, state) == state)
                {
                    currentCallClient = this;
                    rejectStatus = UgevrIl2CppDepthStatus.Ok;
                    return true;
                }
            }
        }

        void ExitCall(Il2CppDepthTextureClient previousClient)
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

        public UgevrIl2CppDepthStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppDepthAbiMode abiOverride = UgevrIl2CppDepthAbiMode.Auto,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            if (!TryEnterCall(false, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject)) return reject;
            try
            {
                UgevrIl2CppDepthInitParamsNative p = default;
                p.StructSize = (uint)sizeof(UgevrIl2CppDepthInitParamsNative);
                p.AbiVersion = ExpectedAbiVersion;
                p.GameAssemblyModule = gameAssemblyModule;
                p.AbiOverride = (uint)abiOverride;
                p.MarshalObject = marshalObject;
                p.MarshalUser = marshalUser;
                return (UgevrIl2CppDepthStatus)fnInitialize(&p);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppDepthStatus InitializeRaw(ref UgevrIl2CppDepthInitParamsNative rawParams)
        {
            if (!TryEnterCall(false, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppDepthInitParamsNative* p = &rawParams)
                {
                    return (UgevrIl2CppDepthStatus)fnInitialize(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppDepthStatus Shutdown()
        {
            if (!TryEnterCall(true, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject)) return reject;
            UgevrIl2CppDepthStatus shutSt = UgevrIl2CppDepthStatus.InternalError;
            bool canFinalizeUnload = false;
            try
            {
                shutSt = (UgevrIl2CppDepthStatus)fnShutdown();
                if (shutSt == UgevrIl2CppDepthStatus.Ok)
                {
                    bool pending;
                    lock (lifecycleLock) pending = disposePending;
                    if (pending)
                    {
                        UgevrIl2CppDepthDiagnosticsNative diag = default;
                        diag.StructSize = (uint)sizeof(UgevrIl2CppDepthDiagnosticsNative);
                        diag.AbiVersion = ExpectedAbiVersion;
                        UgevrIl2CppDepthStatus diagSt = (UgevrIl2CppDepthStatus)fnReadDiagnostics(&diag);
                        canFinalizeUnload =
                            diagSt == UgevrIl2CppDepthStatus.Ok &&
                            diag.Initialized == 0 &&
                            diag.TrackedCameraCount == 0u;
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

        public UgevrIl2CppDepthStatus ReadDiagnostics(out UgevrIl2CppDepthDiagnosticsNative diagnostics)
        {
            if (!TryEnterCall(true, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject))
            {
                diagnostics = default;
                diagnostics.StructSize = (uint)sizeof(UgevrIl2CppDepthDiagnosticsNative);
                diagnostics.AbiVersion = ExpectedAbiVersion;
                return reject;
            }
            Unsafe.SkipInit(out diagnostics);
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppDepthDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            try
            {
                Action admittedHook = OnDiagnosticsAdmittedForTest;
                if (admittedHook != null) admittedHook();
                UgevrIl2CppDepthStatus st;
                fixed (UgevrIl2CppDepthDiagnosticsNative* p = &diagnostics)
                {
                    st = (UgevrIl2CppDepthStatus)fnReadDiagnostics(p);
                }
                if (st != UgevrIl2CppDepthStatus.Ok)
                {
                    diagnostics = default;
                    diagnostics.StructSize = (uint)sizeof(UgevrIl2CppDepthDiagnosticsNative);
                    diagnostics.AbiVersion = ExpectedAbiVersion;
                }
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppDepthStatus ReadDepthTextureMode(IntPtr cameraObject, out uint modeFlags)
        {
            if (cameraObject == IntPtr.Zero)
            {
                modeFlags = 0u;
                return UgevrIl2CppDepthStatus.InvalidArgument;
            }
            if (!TryEnterCall(true, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject))
            {
                modeFlags = 0u;
                return reject;
            }
            modeFlags = 0u;
            try
            {
                UgevrIl2CppDepthStatus st;
                fixed (uint* p = &modeFlags)
                {
                    st = (UgevrIl2CppDepthStatus)fnReadDepthTextureMode(cameraObject, p);
                }
                if (st != UgevrIl2CppDepthStatus.Ok) modeFlags = 0u;
                return st;
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppDepthStatus ConfigureDepthTextureMode(
            IntPtr cameraObject,
            UgevrIl2CppDepthModeFlags modeFlags,
            bool replaceExisting = false)
        {
            if (cameraObject == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            if (!TryEnterCall(false, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject)) return reject;
            try
            {
                return (UgevrIl2CppDepthStatus)fnConfigureDepthTextureMode(
                    cameraObject,
                    (uint)modeFlags,
                    replaceExisting ? (byte)1 : (byte)0);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppDepthStatus RestoreCamera(IntPtr cameraObject)
        {
            if (cameraObject == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            if (!TryEnterCall(true, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject)) return reject;
            try
            {
                return (UgevrIl2CppDepthStatus)fnRestoreCamera(cameraObject);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppDepthStatus RestoreAllCameras(out UgevrIl2CppDepthRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppDepthRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(true, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppDepthRestoreSummaryNative* p = &summary)
                {
                    return (UgevrIl2CppDepthStatus)fnRestoreAll(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppDepthStatus QueryGlobalTextures(out UgevrIl2CppDepthGlobalSnapshotNative snapshot)
        {
            if (!TryEnterCall(false, out Il2CppDepthTextureClient prev, out UgevrIl2CppDepthStatus reject))
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
                return reject;
            }
            Unsafe.SkipInit(out snapshot);
            snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
            snapshot.AbiVersion = ExpectedAbiVersion;
            try
            {
                UgevrIl2CppDepthStatus st;
                fixed (UgevrIl2CppDepthGlobalSnapshotNative* p = &snapshot)
                {
                    st = (UgevrIl2CppDepthStatus)fnQueryGlobalTextures(p);
                }
                if (st != UgevrIl2CppDepthStatus.Ok)
                {
                    snapshot = default;
                    snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
                    snapshot.AbiVersion = ExpectedAbiVersion;
                }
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
                    // Reentrant Dispose() from inside a native callback: quiesce future mutations
                    // and queries without deadlocking on activeCalls, keeping export pointers,
                    // DLL handle, RestoreCamera/RestoreAllCameras, ReadDiagnostics, and Shutdown usable.
                    return;
                }
            }

            _ = Shutdown();
        }
    }
}

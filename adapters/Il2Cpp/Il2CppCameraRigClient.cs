using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppRigStatus : int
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

    public enum UgevrIl2CppRigAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppRigInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
        public uint AbiOverride;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppRigPoseNative
    {
        public float PosX;
        public float PosY;
        public float PosZ;
        public float RotX;
        public float RotY;
        public float RotZ;
        public float RotW;

        public UgevrIl2CppRigPoseNative(
            float posX, float posY, float posZ,
            float rotX, float rotY, float rotZ, float rotW)
        {
            PosX = posX;
            PosY = posY;
            PosZ = posZ;
            RotX = rotX;
            RotY = rotY;
            RotZ = rotZ;
            RotW = rotW;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppRigRestoreSummaryNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint AttemptedCount;
        public uint RestoredCount;
        public uint SkippedDestroyedCount;
        public uint FaultCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppRigDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint AbiMode;
        public uint ResolvedIcallCount;
        public uint TrackedMountCount;
        public byte Initialized;
        public byte ShuttingDown;
        public byte HasWorldRead;
        public byte HasWorldWrite;
        public byte HasLocalRead;
        public byte HasLocalWrite;
        public byte SupportsReversibleWorldWrite;
        public byte SupportsReversibleLocalWrite;
        public ulong TotalPoseReads;
        public ulong TotalPoseWrites;
        public ulong TotalRestorations;
        public ulong DestroyedSkips;
        public ulong ReadFaults;
        public ulong VerificationFailures;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppCameraRig.dll.
    // Binds all 10 UgevrIl2CppRig_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with lock-free packed callState admission, strict ABI-version & struct-size checks,
    // retryable quiescing Shutdown(), and deferred Dispose() custody that never clears export
    // pointers or unloads the native DLL while admitted calls are active or mount restores remain pending.
    public sealed unsafe class Il2CppCameraRigClient : IDisposable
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
        static Il2CppCameraRigClient currentCallClient;

        readonly object lifecycleLock = new object();
        IntPtr libraryHandle;
        bool disposePending;
        bool finalizingUnload;
        bool disposed;
        bool retainedLibraryForPendingState;
        int callState;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppRigInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppRigDiagnosticsNative*, int> fnReadDiagnostics;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int> fnReadWorldPose;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int> fnReadLocalPose;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int> fnWriteWorldPose;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int> fnWriteLocalPose;
        readonly delegate* unmanaged[Cdecl]<IntPtr, int> fnRestoreMount;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppRigRestoreSummaryNative*, int> fnRestoreAll;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool IsDisposePending { get { lock (lifecycleLock) return disposePending; } }
        public bool IsDisposed { get { lock (lifecycleLock) return disposed; } }
        public bool RetainedNativeLibraryOnDispose { get { lock (lifecycleLock) return retainedLibraryForPendingState; } }

        public Il2CppCameraRigClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppRigInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_Initialize");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_Shutdown");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppRigDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_ReadDiagnostics");
                fnReadWorldPose = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_ReadWorldPose");
                fnReadLocalPose = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_ReadLocalPose");
                fnWriteWorldPose = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_WriteWorldPose");
                fnWriteLocalPose = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppRigPoseNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_WriteLocalPose");
                fnRestoreMount = (delegate* unmanaged[Cdecl]<IntPtr, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_RestoreMount");
                fnRestoreAll = (delegate* unmanaged[Cdecl]<UgevrIl2CppRigRestoreSummaryNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppRig_RestoreAll");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppCameraRig.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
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
            out Il2CppCameraRigClient previousClient,
            out UgevrIl2CppRigStatus rejectStatus)
        {
            previousClient = currentCallClient;
            while (true)
            {
                int state = Volatile.Read(ref callState);
                if (state < 0)
                {
                    rejectStatus = UgevrIl2CppRigStatus.NotInitialized;
                    return false;
                }
                if ((state & DisposePendingBit) != 0 && !allowDuringDisposePending)
                {
                    rejectStatus = UgevrIl2CppRigStatus.ShuttingDown;
                    return false;
                }
                if ((state & ActiveCountMask) == ActiveCountMask)
                {
                    rejectStatus = UgevrIl2CppRigStatus.Busy;
                    return false;
                }
                if (Interlocked.CompareExchange(ref callState, state + 1, state) == state)
                {
                    currentCallClient = this;
                    rejectStatus = UgevrIl2CppRigStatus.Ok;
                    return true;
                }
            }
        }

        void ExitCall(Il2CppCameraRigClient previousClient)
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

        public UgevrIl2CppRigStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppRigAbiMode abiOverride = UgevrIl2CppRigAbiMode.Auto)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryEnterCall(false, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                UgevrIl2CppRigInitParamsNative p = default;
                p.StructSize = (uint)sizeof(UgevrIl2CppRigInitParamsNative);
                p.AbiVersion = ExpectedAbiVersion;
                p.GameAssemblyModule = gameAssemblyModule;
                p.AbiOverride = (uint)abiOverride;
                return (UgevrIl2CppRigStatus)fnInitialize(&p);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus InitializeRaw(ref UgevrIl2CppRigInitParamsNative rawParams)
        {
            if (!TryEnterCall(false, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppRigInitParamsNative* p = &rawParams)
                {
                    return (UgevrIl2CppRigStatus)fnInitialize(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus Shutdown()
        {
            if (!TryEnterCall(true, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            UgevrIl2CppRigStatus shutSt = UgevrIl2CppRigStatus.InternalError;
            bool canFinalizeUnload = false;
            try
            {
                shutSt = (UgevrIl2CppRigStatus)fnShutdown();
                if (shutSt == UgevrIl2CppRigStatus.Ok)
                {
                    bool pending;
                    lock (lifecycleLock) pending = disposePending;
                    if (pending)
                    {
                        UgevrIl2CppRigDiagnosticsNative diag = default;
                        diag.StructSize = (uint)sizeof(UgevrIl2CppRigDiagnosticsNative);
                        diag.AbiVersion = ExpectedAbiVersion;
                        UgevrIl2CppRigStatus diagSt = (UgevrIl2CppRigStatus)fnReadDiagnostics(&diag);
                        canFinalizeUnload =
                            diagSt == UgevrIl2CppRigStatus.Ok &&
                            diag.Initialized == 0 &&
                            diag.TrackedMountCount == 0u;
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

        public UgevrIl2CppRigStatus ReadDiagnostics(out UgevrIl2CppRigDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppRigDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(true, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                Action admittedHook = OnDiagnosticsAdmittedForTest;
                if (admittedHook != null) admittedHook();
                fixed (UgevrIl2CppRigDiagnosticsNative* p = &diagnostics)
                {
                    return (UgevrIl2CppRigStatus)fnReadDiagnostics(p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus ReadWorldPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryEnterCall(true, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppRigPoseNative* p = &pose)
                {
                    return (UgevrIl2CppRigStatus)fnReadWorldPose(transformObject, p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus ReadLocalPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryEnterCall(true, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppRigPoseNative* p = &pose)
                {
                    return (UgevrIl2CppRigStatus)fnReadLocalPose(transformObject, p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus WriteWorldPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryEnterCall(false, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppRigPoseNative* p = &pose)
                {
                    return (UgevrIl2CppRigStatus)fnWriteWorldPose(transformObject, p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus WriteLocalPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryEnterCall(false, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppRigPoseNative* p = &pose)
                {
                    return (UgevrIl2CppRigStatus)fnWriteLocalPose(transformObject, p);
                }
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus RestoreMount(IntPtr transformObject)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            if (!TryEnterCall(true, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                return (UgevrIl2CppRigStatus)fnRestoreMount(transformObject);
            }
            finally
            {
                ExitCall(prev);
            }
        }

        public UgevrIl2CppRigStatus RestoreAll(out UgevrIl2CppRigRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppRigRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            if (!TryEnterCall(true, out Il2CppCameraRigClient prev, out UgevrIl2CppRigStatus reject)) return reject;
            try
            {
                fixed (UgevrIl2CppRigRestoreSummaryNative* p = &summary)
                {
                    return (UgevrIl2CppRigStatus)fnRestoreAll(p);
                }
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
                    // Reentrant Dispose() from inside a native callback: quiesce future pose
                    // writes without deadlocking on activeCalls, keeping export pointers,
                    // DLL handle, and Restore/Shutdown callable on this client.
                    return;
                }
            }

            _ = Shutdown();
        }
    }
}

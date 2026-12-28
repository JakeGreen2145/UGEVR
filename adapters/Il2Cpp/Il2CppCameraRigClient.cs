using System;
using System.Runtime.InteropServices;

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

        readonly NativeClientLifetime<UgevrIl2CppRigStatus> lifetime;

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
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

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
                lifetime = new NativeClientLifetime<UgevrIl2CppRigStatus>(handle,
                    UgevrIl2CppRigStatus.NotInitialized, UgevrIl2CppRigStatus.ShuttingDown, UgevrIl2CppRigStatus.Busy);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        public UgevrIl2CppRigStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppRigAbiMode abiOverride = UgevrIl2CppRigAbiMode.Auto)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            UgevrIl2CppRigInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppRigInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.AbiOverride = (uint)abiOverride;
            return (UgevrIl2CppRigStatus)fnInitialize(&p);
        }

        public UgevrIl2CppRigStatus InitializeRaw(ref UgevrIl2CppRigInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigInitParamsNative* p = &rawParams)
            {
                return (UgevrIl2CppRigStatus)fnInitialize(p);
            }
        }

        public UgevrIl2CppRigStatus Shutdown()
        {
            using (var call = lifetime.Enter(allowDuringShutdown: true))
            {
                if (!call.Admitted) return call.Rejection;
                var status = (UgevrIl2CppRigStatus)fnShutdown();
                if (status != UgevrIl2CppRigStatus.Ok || !IsDisposePending) return status;
                UgevrIl2CppRigDiagnosticsNative diag = default;
                diag.StructSize = (uint)sizeof(UgevrIl2CppRigDiagnosticsNative);
                diag.AbiVersion = ExpectedAbiVersion;
                var diagnosticsStatus = (UgevrIl2CppRigStatus)fnReadDiagnostics(&diag);
                if (diagnosticsStatus != UgevrIl2CppRigStatus.Ok ||
                    diag.Initialized != 0 ||
                    diag.TrackedMountCount != 0u) return status;
            }
            lifetime.Unload();
            return UgevrIl2CppRigStatus.Ok;
        }

        public UgevrIl2CppRigStatus ReadDiagnostics(out UgevrIl2CppRigDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppRigDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            Action admittedHook = OnDiagnosticsAdmittedForTest;
            if (admittedHook != null) admittedHook();
            fixed (UgevrIl2CppRigDiagnosticsNative* p = &diagnostics)
            {
                return (UgevrIl2CppRigStatus)fnReadDiagnostics(p);
            }
        }

        public UgevrIl2CppRigStatus ReadWorldPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)fnReadWorldPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus ReadLocalPose(IntPtr transformObject, out UgevrIl2CppRigPoseNative pose)
        {
            pose = default;
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)fnReadLocalPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus WriteWorldPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)fnWriteWorldPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus WriteLocalPose(IntPtr transformObject, in UgevrIl2CppRigPoseNative pose)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigPoseNative* p = &pose)
            {
                return (UgevrIl2CppRigStatus)fnWriteLocalPose(transformObject, p);
            }
        }

        public UgevrIl2CppRigStatus RestoreMount(IntPtr transformObject)
        {
            if (transformObject == IntPtr.Zero) return UgevrIl2CppRigStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppRigStatus)fnRestoreMount(transformObject);
        }

        public UgevrIl2CppRigStatus RestoreAll(out UgevrIl2CppRigRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppRigRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppRigRestoreSummaryNative* p = &summary)
            {
                return (UgevrIl2CppRigStatus)fnRestoreAll(p);
            }
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}

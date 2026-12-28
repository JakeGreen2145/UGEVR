using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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

        readonly NativeClientLifetime<UgevrIl2CppDepthStatus> lifetime;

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
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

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
                lifetime = new NativeClientLifetime<UgevrIl2CppDepthStatus>(handle,
                    UgevrIl2CppDepthStatus.NotInitialized, UgevrIl2CppDepthStatus.ShuttingDown, UgevrIl2CppDepthStatus.Busy);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        public UgevrIl2CppDepthStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppDepthAbiMode abiOverride = UgevrIl2CppDepthAbiMode.Auto,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            UgevrIl2CppDepthInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppDepthInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.AbiOverride = (uint)abiOverride;
            p.MarshalObject = marshalObject;
            p.MarshalUser = marshalUser;
            return (UgevrIl2CppDepthStatus)fnInitialize(&p);
        }

        public UgevrIl2CppDepthStatus InitializeRaw(ref UgevrIl2CppDepthInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppDepthInitParamsNative* p = &rawParams)
            {
                return (UgevrIl2CppDepthStatus)fnInitialize(p);
            }
        }

        public UgevrIl2CppDepthStatus Shutdown()
        {
            using (var call = lifetime.Enter(allowDuringShutdown: true))
            {
                if (!call.Admitted) return call.Rejection;
                var status = (UgevrIl2CppDepthStatus)fnShutdown();
                if (status != UgevrIl2CppDepthStatus.Ok || !IsDisposePending) return status;
                UgevrIl2CppDepthDiagnosticsNative diag = default;
                diag.StructSize = (uint)sizeof(UgevrIl2CppDepthDiagnosticsNative);
                diag.AbiVersion = ExpectedAbiVersion;
                var diagnosticsStatus = (UgevrIl2CppDepthStatus)fnReadDiagnostics(&diag);
                if (diagnosticsStatus != UgevrIl2CppDepthStatus.Ok ||
                    diag.Initialized != 0 ||
                    diag.TrackedCameraCount != 0u) return status;
            }
            lifetime.Unload();
            return UgevrIl2CppDepthStatus.Ok;
        }

        public UgevrIl2CppDepthStatus ReadDiagnostics(out UgevrIl2CppDepthDiagnosticsNative diagnostics)
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                diagnostics = default;
                diagnostics.StructSize = (uint)sizeof(UgevrIl2CppDepthDiagnosticsNative);
                diagnostics.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out diagnostics);
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppDepthDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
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

        public UgevrIl2CppDepthStatus ReadDepthTextureMode(IntPtr cameraObject, out uint modeFlags)
        {
            if (cameraObject == IntPtr.Zero)
            {
                modeFlags = 0u;
                return UgevrIl2CppDepthStatus.InvalidArgument;
            }
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                modeFlags = 0u;
                return call.Rejection;
            }
            modeFlags = 0u;
            UgevrIl2CppDepthStatus st;
            fixed (uint* p = &modeFlags)
            {
                st = (UgevrIl2CppDepthStatus)fnReadDepthTextureMode(cameraObject, p);
            }
            if (st != UgevrIl2CppDepthStatus.Ok) modeFlags = 0u;
            return st;
        }

        public UgevrIl2CppDepthStatus ConfigureDepthTextureMode(
            IntPtr cameraObject,
            UgevrIl2CppDepthModeFlags modeFlags,
            bool replaceExisting = false)
        {
            if (cameraObject == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppDepthStatus)fnConfigureDepthTextureMode(
                cameraObject,
                (uint)modeFlags,
                replaceExisting ? (byte)1 : (byte)0);
        }

        public UgevrIl2CppDepthStatus RestoreCamera(IntPtr cameraObject)
        {
            if (cameraObject == IntPtr.Zero) return UgevrIl2CppDepthStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppDepthStatus)fnRestoreCamera(cameraObject);
        }

        public UgevrIl2CppDepthStatus RestoreAllCameras(out UgevrIl2CppDepthRestoreSummaryNative summary)
        {
            summary = default;
            summary.StructSize = (uint)sizeof(UgevrIl2CppDepthRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppDepthRestoreSummaryNative* p = &summary)
            {
                return (UgevrIl2CppDepthStatus)fnRestoreAll(p);
            }
        }

        public UgevrIl2CppDepthStatus QueryGlobalTextures(out UgevrIl2CppDepthGlobalSnapshotNative snapshot)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out snapshot);
            snapshot.StructSize = (uint)sizeof(UgevrIl2CppDepthGlobalSnapshotNative);
            snapshot.AbiVersion = ExpectedAbiVersion;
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

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}

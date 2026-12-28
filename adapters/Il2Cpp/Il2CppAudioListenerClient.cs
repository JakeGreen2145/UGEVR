using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppAudioStatus : int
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
        NoActiveListener = 12,
        ReadFault = 13,
        CapacityReached = 14,
        NotTracked = 15,
        WriteVerificationFailed = 16,
        AllocationFailed = 17,
        OutOfMemory = 18,
        InternalError = 19,
        Busy = 20
    }

    public enum UgevrIl2CppAudioAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppAudioInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
        public uint AbiOverride;
        public uint ArrayDataOffset;
        public IntPtr MarshalObject;
        public IntPtr MarshalUser;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppAudioPoseNative
    {
        public float PosX;
        public float PosY;
        public float PosZ;
        public float RotX;
        public float RotY;
        public float RotZ;
        public float RotW;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppAudioListenerInfoNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr ListenerObject;
        public IntPtr ListenerNativePtr;
        public IntPtr TransformObject;
        public IntPtr TransformNativePtr;
        public UgevrIl2CppAudioPoseNative WorldPose;
        public byte Found;
        public byte IsActiveAndEnabled;
        public fixed byte Reserved[2];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppAudioRestoreSummaryNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint AttemptedCount;
        public uint RestoredCount;
        public uint SkippedDestroyedOrReplacedCount;
        public uint FaultCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppAudioDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint AbiMode;
        public uint ResolvedIcallCount;
        public uint TrackedListenerCount;
        public byte Initialized;
        public byte ShuttingDown;
        public byte HasFindObjectsOfType;
        public byte HasIsActiveAndEnabled;
        public byte HasGetTransform;
        public byte HasWorldPoseRead;
        public byte HasWorldPoseWrite;
        public byte SupportsDiscovery;
        public byte SupportsReversibleSync;
        public fixed byte Reserved[7];
        public ulong DiscoveryScans;
        public ulong TotalPoseReads;
        public ulong TotalPoseSyncs;
        public ulong TotalRestorations;
        public ulong DestroyedOrReplacedSkips;
        public ulong ReadFaults;
        public ulong VerificationFailures;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppAudioListener.dll.
    // Binds all 10 UgevrIl2CppAudio_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with lock-free call admission, strict ABI-version & struct-size checks,
    // Unsafe.SkipInit on admitted struct-out hot paths, retryable quiescing Shutdown(), and
    // deferred Dispose() custody that keeps ReadListenerPose, RestoreListener, RestoreAllListeners,
    // Shutdown, and ReadDiagnostics callable on the same client until cleanup succeeds cleanly.
    public sealed unsafe class Il2CppAudioListenerClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        readonly NativeClientLifetime<UgevrIl2CppAudioStatus> lifetime;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppAudioInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppAudioDiagnosticsNative*, int> fnReadDiagnostics;
        readonly delegate* unmanaged[Cdecl]<byte, UgevrIl2CppAudioListenerInfoNative*, int> fnDiscoverActiveListener;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppAudioPoseNative*, int> fnReadListenerPose;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppAudioPoseNative*, byte, UgevrIl2CppAudioListenerInfoNative*, int> fnSyncActiveListenerPose;
        readonly delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppAudioPoseNative*, int> fnSyncListenerPose;
        readonly delegate* unmanaged[Cdecl]<IntPtr, int> fnRestoreListener;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppAudioRestoreSummaryNative*, int> fnRestoreAll;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool OwnsNativeSession => lifetime.OwnsSession;
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

        public Il2CppAudioListenerClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            if (sizeof(UgevrIl2CppAudioInitParamsNative) != 40 ||
                sizeof(UgevrIl2CppAudioPoseNative) != 28 ||
                sizeof(UgevrIl2CppAudioListenerInfoNative) != 72 ||
                sizeof(UgevrIl2CppAudioRestoreSummaryNative) != 24 ||
                sizeof(UgevrIl2CppAudioDiagnosticsNative) != 96)
            {
                throw new InvalidOperationException("Native audio listener struct layout mismatch.");
            }

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppAudioInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_Initialize");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_Shutdown");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppAudioDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_ReadDiagnostics");
                fnDiscoverActiveListener = (delegate* unmanaged[Cdecl]<byte, UgevrIl2CppAudioListenerInfoNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_DiscoverActiveListener");
                fnReadListenerPose = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppAudioPoseNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_ReadListenerPose");
                fnSyncActiveListenerPose = (delegate* unmanaged[Cdecl]<UgevrIl2CppAudioPoseNative*, byte, UgevrIl2CppAudioListenerInfoNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_SyncActiveListenerPose");
                fnSyncListenerPose = (delegate* unmanaged[Cdecl]<IntPtr, UgevrIl2CppAudioPoseNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_SyncListenerPose");
                fnRestoreListener = (delegate* unmanaged[Cdecl]<IntPtr, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_RestoreListener");
                fnRestoreAll = (delegate* unmanaged[Cdecl]<UgevrIl2CppAudioRestoreSummaryNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppAudio_RestoreAll");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppAudioListener.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
                }

                LoadedAbiVersion = ver;
                lifetime = new NativeClientLifetime<UgevrIl2CppAudioStatus>(handle,
                    UgevrIl2CppAudioStatus.NotInitialized, UgevrIl2CppAudioStatus.ShuttingDown, UgevrIl2CppAudioStatus.Busy);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        public UgevrIl2CppAudioStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppAudioAbiMode abiOverride = UgevrIl2CppAudioAbiMode.Auto,
            IntPtr marshalObject = default,
            IntPtr marshalUser = default,
            uint arrayDataOffset = 0u)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppAudioStatus.InvalidArgument;
            UgevrIl2CppAudioInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppAudioInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.AbiOverride = (uint)abiOverride;
            p.ArrayDataOffset = arrayDataOffset;
            p.MarshalObject = marshalObject;
            p.MarshalUser = marshalUser;
            return InitializeRaw(ref p);
        }

        public UgevrIl2CppAudioStatus InitializeRaw(ref UgevrIl2CppAudioInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppAudioInitParamsNative* p = &rawParams)
            {
                var status = (UgevrIl2CppAudioStatus)fnInitialize(p);
                if (status == UgevrIl2CppAudioStatus.Ok) lifetime.SetOwnership(true);
                return status;
            }
        }

        public UgevrIl2CppAudioStatus Shutdown()
        {
            using (var call = lifetime.Enter(allowDuringShutdown: true))
            {
                if (!call.Admitted) return call.Rejection;
                if (OwnsNativeSession)
                {
                    var status = (UgevrIl2CppAudioStatus)fnShutdown();
                    if (status != UgevrIl2CppAudioStatus.Ok) return status;
                    lifetime.SetOwnership(false);
                    if (!IsDisposePending) return status;

                    UgevrIl2CppAudioDiagnosticsNative diag = default;
                    diag.StructSize = (uint)sizeof(UgevrIl2CppAudioDiagnosticsNative);
                    diag.AbiVersion = ExpectedAbiVersion;
                    var diagnosticsStatus = (UgevrIl2CppAudioStatus)fnReadDiagnostics(&diag);
                    if (diagnosticsStatus != UgevrIl2CppAudioStatus.Ok ||
                        diag.Initialized != 0 || diag.TrackedListenerCount != 0u) return status;
                }
            }
            if (IsDisposePending) lifetime.Unload();
            return UgevrIl2CppAudioStatus.Ok;
        }

        public UgevrIl2CppAudioStatus ReadDiagnostics(out UgevrIl2CppAudioDiagnosticsNative diagnostics)
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                diagnostics = default;
                diagnostics.StructSize = (uint)sizeof(UgevrIl2CppAudioDiagnosticsNative);
                diagnostics.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out diagnostics);
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppAudioDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            Action admittedHook = OnDiagnosticsAdmittedForTest;
            if (admittedHook != null) admittedHook();
            UgevrIl2CppAudioStatus st;
            fixed (UgevrIl2CppAudioDiagnosticsNative* p = &diagnostics)
            {
                st = (UgevrIl2CppAudioStatus)fnReadDiagnostics(p);
            }
            if (st != UgevrIl2CppAudioStatus.Ok)
            {
                diagnostics = default;
                diagnostics.StructSize = (uint)sizeof(UgevrIl2CppAudioDiagnosticsNative);
                diagnostics.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public UgevrIl2CppAudioStatus DiscoverActiveListener(
            out UgevrIl2CppAudioListenerInfoNative info,
            bool forceRediscover = false)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                info = default;
                info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                info.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out info);
            info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
            info.AbiVersion = ExpectedAbiVersion;
            if (!OwnsNativeSession)
            {
                info = default;
                info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                info.AbiVersion = ExpectedAbiVersion;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
            UgevrIl2CppAudioStatus st;
            fixed (UgevrIl2CppAudioListenerInfoNative* p = &info)
            {
                st = (UgevrIl2CppAudioStatus)fnDiscoverActiveListener(forceRediscover ? (byte)1 : (byte)0, p);
            }
            if (st != UgevrIl2CppAudioStatus.Ok)
            {
                info = default;
                info.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                info.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public UgevrIl2CppAudioStatus ReadListenerPose(IntPtr listenerObject, out UgevrIl2CppAudioPoseNative pose)
        {
            if (listenerObject == IntPtr.Zero)
            {
                pose = default;
                return UgevrIl2CppAudioStatus.InvalidArgument;
            }
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                pose = default;
                return call.Rejection;
            }
            Unsafe.SkipInit(out pose);
            if (!OwnsNativeSession)
            {
                pose = default;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
            UgevrIl2CppAudioStatus st;
            fixed (UgevrIl2CppAudioPoseNative* p = &pose)
            {
                st = (UgevrIl2CppAudioStatus)fnReadListenerPose(listenerObject, p);
            }
            if (st != UgevrIl2CppAudioStatus.Ok) pose = default;
            return st;
        }

        public UgevrIl2CppAudioStatus SyncActiveListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            out UgevrIl2CppAudioListenerInfoNative syncedInfo,
            bool forceRediscover = false)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                syncedInfo = default;
                syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                syncedInfo.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out syncedInfo);
            syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
            syncedInfo.AbiVersion = ExpectedAbiVersion;
            if (!OwnsNativeSession)
            {
                syncedInfo = default;
                syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                syncedInfo.AbiVersion = ExpectedAbiVersion;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
            UgevrIl2CppAudioStatus st;
            fixed (UgevrIl2CppAudioPoseNative* pPose = &hmdWorldPose)
            fixed (UgevrIl2CppAudioListenerInfoNative* pInfo = &syncedInfo)
            {
                st = (UgevrIl2CppAudioStatus)fnSyncActiveListenerPose(pPose, forceRediscover ? (byte)1 : (byte)0, pInfo);
            }
            if (st != UgevrIl2CppAudioStatus.Ok)
            {
                syncedInfo = default;
                syncedInfo.StructSize = (uint)sizeof(UgevrIl2CppAudioListenerInfoNative);
                syncedInfo.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public UgevrIl2CppAudioStatus SyncActiveListenerPose(
            in UgevrIl2CppAudioPoseNative hmdWorldPose,
            bool forceRediscover = false)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppAudioStatus.NotInitialized;
            fixed (UgevrIl2CppAudioPoseNative* pPose = &hmdWorldPose)
            {
                return (UgevrIl2CppAudioStatus)fnSyncActiveListenerPose(pPose, forceRediscover ? (byte)1 : (byte)0, null);
            }
        }

        public UgevrIl2CppAudioStatus SyncListenerPose(IntPtr listenerObject, in UgevrIl2CppAudioPoseNative hmdWorldPose)
        {
            if (listenerObject == IntPtr.Zero) return UgevrIl2CppAudioStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppAudioStatus.NotInitialized;
            fixed (UgevrIl2CppAudioPoseNative* pPose = &hmdWorldPose)
            {
                return (UgevrIl2CppAudioStatus)fnSyncListenerPose(listenerObject, pPose);
            }
        }

        public UgevrIl2CppAudioStatus RestoreListener(IntPtr listenerObject)
        {
            if (listenerObject == IntPtr.Zero) return UgevrIl2CppAudioStatus.InvalidArgument;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppAudioStatus.NotInitialized;
            return (UgevrIl2CppAudioStatus)fnRestoreListener(listenerObject);
        }

        public UgevrIl2CppAudioStatus RestoreAllListeners(out UgevrIl2CppAudioRestoreSummaryNative summary)
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                summary = default;
                summary.StructSize = (uint)sizeof(UgevrIl2CppAudioRestoreSummaryNative);
                summary.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out summary);
            summary.StructSize = (uint)sizeof(UgevrIl2CppAudioRestoreSummaryNative);
            summary.AbiVersion = ExpectedAbiVersion;
            if (!OwnsNativeSession)
            {
                summary = default;
                summary.StructSize = (uint)sizeof(UgevrIl2CppAudioRestoreSummaryNative);
                summary.AbiVersion = ExpectedAbiVersion;
                return UgevrIl2CppAudioStatus.NotInitialized;
            }
            fixed (UgevrIl2CppAudioRestoreSummaryNative* p = &summary)
            {
                return (UgevrIl2CppAudioStatus)fnRestoreAll(p);
            }
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}

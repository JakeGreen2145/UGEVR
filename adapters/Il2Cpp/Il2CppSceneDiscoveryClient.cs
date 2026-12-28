using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppSceneStatus : int
    {
        Ok = 0,
        NotInitialized = 1,
        AlreadyInitialized = 2,
        WrongThread = 3,
        InvalidArgument = 4,
        InvalidValue = 5,
        AbiVersionMismatch = 6,
        StructSizeMismatch = 7,
        MissingCapabilities = 8,
        Fault = 9,
        OutOfMemory = 10,
        InternalError = 11,
        Busy = 12,
        ShuttingDown = 13
    }

    public enum UgevrIl2CppSceneAbiMode : uint
    {
        Unknown = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppSceneInitParamsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public IntPtr GameAssemblyModule;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UgevrIl2CppSceneEntryNative
    {
        public int Handle;
        public int RootCount;
        public byte IsLoaded;
        public fixed byte Reserved[3];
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
    public unsafe struct UgevrIl2CppSceneSnapshotNative
    {
        public const int MaxEnumeratedScenes = 32;
        public const int SceneEntryByteSize = 76;

        public uint StructSize;
        public uint AbiVersion;
        public uint SceneGeneration;
        public int ActiveSceneHandle;
        public int ActiveSceneRootCount;
        public int SceneCount;
        public uint EnumeratedCount;
        public byte Changed;
        public byte ActiveSceneLoaded;
        public byte Truncated;
        public byte Reserved;
        public ulong LoadedScenesHash;
        public fixed byte ActiveSceneName[64];
        public fixed byte ActiveScenePath[128];
        public fixed byte ScenesRaw[MaxEnumeratedScenes * SceneEntryByteSize];

        public string ReadActiveSceneName()
        {
            fixed (byte* p = ActiveSceneName)
            {
                int len = 0;
                while (len < 64 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }

        public string ReadActiveScenePath()
        {
            fixed (byte* p = ActiveScenePath)
            {
                int len = 0;
                while (len < 128 && p[len] != 0) len++;
                return Encoding.ASCII.GetString(p, len);
            }
        }

        public UgevrIl2CppSceneEntryNative GetSceneEntry(int index)
        {
            if (index < 0 || index >= MaxEnumeratedScenes)
                throw new ArgumentOutOfRangeException(nameof(index));
            fixed (byte* p = ScenesRaw)
            {
                return ((UgevrIl2CppSceneEntryNative*)p)[index];
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UgevrIl2CppSceneDiagnosticsNative
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OwnerThreadId;
        public uint AbiMode;
        public uint ResolvedIcallCount;
        public uint CurrentGeneration;
        public byte Initialized;
        public byte HasGetActiveScene;
        public byte HasGetSceneCount;
        public byte HasGetSceneAt;
        public byte HasGetName;
        public byte HasGetPath;
        public byte HasGetIsLoaded;
        public byte HasGetRootCount;
        public ulong TotalPolls;
        public ulong TransitionCount;
        public ulong SehFaults;
    }

    // Zero-allocation managed P/Invoke client for UgevrIl2CppSceneDiscovery.dll.
    // Binds all 5 UgevrIl2CppScene_* exports via readonly delegate* unmanaged[Cdecl] pointers
    // with lock-free packed callState admission, strict ABI-version & struct-size checks,
    // retryable quiescing Shutdown(), and deferred Dispose() custody that never clears export
    // pointers or unloads the native DLL while admitted calls are active or owner shutdown is pending.
    public sealed unsafe class Il2CppSceneDiscoveryClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        readonly NativeClientLifetime<UgevrIl2CppSceneStatus> lifetime;

        readonly delegate* unmanaged[Cdecl]<uint> fnGetAbiVersion;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppSceneInitParamsNative*, int> fnInitialize;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppSceneSnapshotNative*, int> fnPollScene;
        readonly delegate* unmanaged[Cdecl]<UgevrIl2CppSceneDiagnosticsNative*, int> fnReadDiagnostics;
        readonly delegate* unmanaged[Cdecl]<int> fnShutdown;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion { get; }
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

        public Il2CppSceneDiscoveryClient(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath))
                throw new ArgumentException("DLL path must be non-empty.", nameof(dllPath));

            if (sizeof(UgevrIl2CppSceneInitParamsNative) != 16 ||
                sizeof(UgevrIl2CppSceneEntryNative) != 76 ||
                sizeof(UgevrIl2CppSceneSnapshotNative) != 2664 ||
                sizeof(UgevrIl2CppSceneDiagnosticsNative) != 56)
            {
                throw new InvalidOperationException("Native scene discovery struct layout mismatch.");
            }

            IntPtr handle = NativeLibrary.Load(dllPath);
            try
            {
                fnGetAbiVersion = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "UgevrIl2CppScene_GetAbiVersion");
                fnInitialize = (delegate* unmanaged[Cdecl]<UgevrIl2CppSceneInitParamsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppScene_Initialize");
                fnPollScene = (delegate* unmanaged[Cdecl]<UgevrIl2CppSceneSnapshotNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppScene_PollScene");
                fnReadDiagnostics = (delegate* unmanaged[Cdecl]<UgevrIl2CppSceneDiagnosticsNative*, int>)NativeLibrary.GetExport(handle, "UgevrIl2CppScene_ReadDiagnostics");
                fnShutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(handle, "UgevrIl2CppScene_Shutdown");

                uint ver = fnGetAbiVersion();
                if (ver != ExpectedAbiVersion)
                {
                    throw new InvalidOperationException(
                        $"UgevrIl2CppSceneDiscovery.dll ABI version mismatch: expected {ExpectedAbiVersion}, got {ver}.");
                }

                LoadedAbiVersion = ver;
                lifetime = new NativeClientLifetime<UgevrIl2CppSceneStatus>(handle,
                    UgevrIl2CppSceneStatus.NotInitialized, UgevrIl2CppSceneStatus.ShuttingDown, UgevrIl2CppSceneStatus.Busy);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        public UgevrIl2CppSceneStatus Initialize(IntPtr gameAssemblyModule)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppSceneStatus.InvalidArgument;
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            UgevrIl2CppSceneInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppSceneInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            return (UgevrIl2CppSceneStatus)fnInitialize(&p);
        }

        public UgevrIl2CppSceneStatus InitializeRaw(ref UgevrIl2CppSceneInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppSceneInitParamsNative* p = &rawParams)
            {
                return (UgevrIl2CppSceneStatus)fnInitialize(p);
            }
        }

        public UgevrIl2CppSceneStatus PollScene(out UgevrIl2CppSceneSnapshotNative snapshot)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted)
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppSceneSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            // Skip redundant 2,664-byte managed zero-fill: UgevrIl2CppScene_PollScene writes
            // the full struct via memcpy on steady-state or zeroes it via ClearOutputKeepingHeader on error.
            Unsafe.SkipInit(out snapshot);
            snapshot.StructSize = (uint)sizeof(UgevrIl2CppSceneSnapshotNative);
            snapshot.AbiVersion = ExpectedAbiVersion;
            UgevrIl2CppSceneStatus st;
            fixed (UgevrIl2CppSceneSnapshotNative* p = &snapshot)
            {
                st = (UgevrIl2CppSceneStatus)fnPollScene(p);
            }
            if (st != UgevrIl2CppSceneStatus.Ok)
            {
                snapshot = default;
                snapshot.StructSize = (uint)sizeof(UgevrIl2CppSceneSnapshotNative);
                snapshot.AbiVersion = ExpectedAbiVersion;
            }
            return st;
        }

        public UgevrIl2CppSceneStatus ReadDiagnostics(out UgevrIl2CppSceneDiagnosticsNative diagnostics)
        {
            diagnostics = default;
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppSceneDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            Action admittedHook = OnDiagnosticsAdmittedForTest;
            if (admittedHook != null) admittedHook();
            fixed (UgevrIl2CppSceneDiagnosticsNative* p = &diagnostics)
            {
                return (UgevrIl2CppSceneStatus)fnReadDiagnostics(p);
            }
        }

        public UgevrIl2CppSceneStatus Shutdown()
        {
            using (var call = lifetime.Enter(allowDuringShutdown: true))
            {
                if (!call.Admitted) return call.Rejection;
                var status = (UgevrIl2CppSceneStatus)fnShutdown();
                if (status != UgevrIl2CppSceneStatus.Ok || !IsDisposePending) return status;
                UgevrIl2CppSceneDiagnosticsNative diag = default;
                diag.StructSize = (uint)sizeof(UgevrIl2CppSceneDiagnosticsNative);
                diag.AbiVersion = ExpectedAbiVersion;
                var diagnosticsStatus = (UgevrIl2CppSceneStatus)fnReadDiagnostics(&diag);
                if (diagnosticsStatus != UgevrIl2CppSceneStatus.Ok ||
                    diag.Initialized != 0) return status;
            }
            lifetime.Unload();
            return UgevrIl2CppSceneStatus.Ok;
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}

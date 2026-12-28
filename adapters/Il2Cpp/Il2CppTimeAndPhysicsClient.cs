using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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
    // with lock-free call admission, Unsafe.SkipInit on admitted struct-out hot paths,
    // strict ABI-version & struct-size checks, per-instance native session ownership gating,
    // retryable quiescing Shutdown(), and deferred Dispose() custody.
    public sealed unsafe class Il2CppTimeAndPhysicsClient : IDisposable
    {
        public const uint ExpectedAbiVersion = 1u;

        readonly NativeClientLifetime<UgevrIl2CppTimeStatus> lifetime;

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
        public bool OwnsNativeSession => lifetime.OwnsSession;
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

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
                lifetime = new NativeClientLifetime<UgevrIl2CppTimeStatus>(handle,
                    UgevrIl2CppTimeStatus.NotInitialized, UgevrIl2CppTimeStatus.ShuttingDown, UgevrIl2CppTimeStatus.Busy, sharedCallbackLock: true);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        public UgevrIl2CppTimeStatus Initialize(
            IntPtr gameAssemblyModule,
            UgevrIl2CppTimeAbiMode abiOverride = UgevrIl2CppTimeAbiMode.Auto)
        {
            if (gameAssemblyModule == IntPtr.Zero) return UgevrIl2CppTimeStatus.InvalidArgument;
            UgevrIl2CppTimeInitParamsNative p = default;
            p.StructSize = (uint)sizeof(UgevrIl2CppTimeInitParamsNative);
            p.AbiVersion = ExpectedAbiVersion;
            p.GameAssemblyModule = gameAssemblyModule;
            p.AbiOverride = (uint)abiOverride;
            return InitializeRaw(ref p);
        }

        public UgevrIl2CppTimeStatus InitializeRaw(ref UgevrIl2CppTimeInitParamsNative rawParams)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            fixed (UgevrIl2CppTimeInitParamsNative* p = &rawParams)
            {
                var status = (UgevrIl2CppTimeStatus)fnInitialize(p);
                if (status == UgevrIl2CppTimeStatus.Ok) lifetime.SetOwnership(true);
                return status;
            }
        }

        public UgevrIl2CppTimeStatus Shutdown()
        {
            using (var call = lifetime.Enter(allowDuringShutdown: true))
            {
                if (!call.Admitted) return call.Rejection;
                if (OwnsNativeSession)
                {
                    var status = (UgevrIl2CppTimeStatus)fnShutdown();
                    if (status != UgevrIl2CppTimeStatus.Ok) return status;
                    lifetime.SetOwnership(false);
                    if (!IsDisposePending) return status;

                    UgevrIl2CppTimeDiagnosticsNative diag = default;
                    diag.StructSize = (uint)sizeof(UgevrIl2CppTimeDiagnosticsNative);
                    diag.AbiVersion = ExpectedAbiVersion;
                    var diagnosticsStatus = (UgevrIl2CppTimeStatus)fnReadDiagnostics(&diag);
                    if (diagnosticsStatus != UgevrIl2CppTimeStatus.Ok ||
                        diag.Initialized != 0 || diag.OverrideActive != 0) return status;
                }
            }
            if (IsDisposePending) lifetime.Unload();
            return UgevrIl2CppTimeStatus.Ok;
        }

        public UgevrIl2CppTimeStatus ReadDiagnostics(out UgevrIl2CppTimeDiagnosticsNative diagnostics)
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                diagnostics = default;
                diagnostics.StructSize = (uint)sizeof(UgevrIl2CppTimeDiagnosticsNative);
                diagnostics.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out diagnostics);
            diagnostics.StructSize = (uint)sizeof(UgevrIl2CppTimeDiagnosticsNative);
            diagnostics.AbiVersion = ExpectedAbiVersion;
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

        public UgevrIl2CppTimeStatus ReadTelemetry(out UgevrIl2CppTimeTelemetryNative telemetry)
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted)
            {
                telemetry = default;
                telemetry.StructSize = (uint)sizeof(UgevrIl2CppTimeTelemetryNative);
                telemetry.AbiVersion = ExpectedAbiVersion;
                return call.Rejection;
            }
            Unsafe.SkipInit(out telemetry);
            telemetry.StructSize = (uint)sizeof(UgevrIl2CppTimeTelemetryNative);
            telemetry.AbiVersion = ExpectedAbiVersion;
            if (!OwnsNativeSession)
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

        public UgevrIl2CppTimeStatus ApplyFixedDeltaTime(float targetSeconds)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppTimeStatus.NotInitialized;
            return (UgevrIl2CppTimeStatus)fnApplyFixedDeltaTime(targetSeconds);
        }

        public UgevrIl2CppTimeStatus ApplyRefreshRateHz(float refreshHz)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppTimeStatus.NotInitialized;
            return (UgevrIl2CppTimeStatus)fnApplyRefreshRateHz(refreshHz);
        }

        public UgevrIl2CppTimeStatus RestoreFixedDeltaTime()
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppTimeStatus.NotInitialized;
            return (UgevrIl2CppTimeStatus)fnRestoreFixedDeltaTime();
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}

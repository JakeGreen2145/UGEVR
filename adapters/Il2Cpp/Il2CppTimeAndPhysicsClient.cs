using System;
using System.Runtime.CompilerServices;

namespace Ugevr.Il2Cpp
{
    public enum UgevrIl2CppTimeAbiMode : uint
    {
        Auto = 0u,
        Direct2018To2023 = 1u,
        Marshalled6000 = 2u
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

        readonly Il2CppTimeAndPhysicsApi api;

        // Deterministic concurrency test seam invoked after ReadDiagnostics() admission
        // and before invoking the native export. Always null in production.
        internal Action OnDiagnosticsAdmittedForTest;

        public uint LoadedAbiVersion => ExpectedAbiVersion;
        public bool OwnsNativeSession => lifetime.OwnsSession;
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;
        public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;

        public Il2CppTimeAndPhysicsClient(string dllPath)
        {
            if (sizeof(UgevrIl2CppTimeInitParamsNative) != 24 ||
                sizeof(UgevrIl2CppTimeTelemetryNative) != 36 ||
                sizeof(UgevrIl2CppTimeDiagnosticsNative) != 80)
            {
                throw new InvalidOperationException("Native time/physics struct layout mismatch.");
            }

            lifetime = NativeClientLifetime<UgevrIl2CppTimeStatus>.Load(
                dllPath, Il2CppModules.TimePhysicsDllFileName, ExpectedAbiVersion,
                static handle => new Il2CppTimeAndPhysicsApi(handle), out api,
                UgevrIl2CppTimeStatus.NotInitialized, UgevrIl2CppTimeStatus.ShuttingDown, UgevrIl2CppTimeStatus.Busy, sharedCallbackLock: true);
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
                var status = (UgevrIl2CppTimeStatus)api.Initialize(p);
                if (status == UgevrIl2CppTimeStatus.Ok) lifetime.SetOwnership(true);
                return status;
            }
        }

        public UgevrIl2CppTimeStatus Shutdown() =>
            lifetime.Shutdown(api, static (UgevrIl2CppTimeDiagnosticsNative diag) =>
                diag.Initialized == 0 && diag.OverrideActive == 0, requireOwner: true);

        public UgevrIl2CppTimeStatus ReadDiagnostics(out UgevrIl2CppTimeDiagnosticsNative diagnostics) =>
            lifetime.ReadDiagnostics(api, out diagnostics, OnDiagnosticsAdmittedForTest);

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
                st = (UgevrIl2CppTimeStatus)api.ReadTelemetry(p);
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
            return (UgevrIl2CppTimeStatus)api.ApplyFixedDeltaTime(targetSeconds);
        }

        public UgevrIl2CppTimeStatus ApplyRefreshRateHz(float refreshHz)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppTimeStatus.NotInitialized;
            return (UgevrIl2CppTimeStatus)api.ApplyRefreshRateHz(refreshHz);
        }

        public UgevrIl2CppTimeStatus RestoreFixedDeltaTime()
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            if (!OwnsNativeSession) return UgevrIl2CppTimeStatus.NotInitialized;
            return (UgevrIl2CppTimeStatus)api.RestoreFixedDeltaTime();
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}

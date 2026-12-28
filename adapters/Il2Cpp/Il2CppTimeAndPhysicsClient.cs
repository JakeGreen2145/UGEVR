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

    public sealed unsafe partial class Il2CppTimeAndPhysicsClient : IDisposable
    {
        public bool OwnsNativeSession => lifetime.OwnsSession;
        public bool IsDisposePending => lifetime.IsDisposePending;
        public bool IsDisposed => lifetime.IsDisposed;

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

        public UgevrIl2CppTimeStatus Shutdown() => lifetime.Shutdown(api);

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
            return (UgevrIl2CppTimeStatus)api.ApplyFixedDeltaTime(targetSeconds);
        }

        public UgevrIl2CppTimeStatus ApplyRefreshRateHz(float refreshHz)
        {
            using var call = lifetime.Enter();
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppTimeStatus)api.ApplyRefreshRateHz(refreshHz);
        }

        public UgevrIl2CppTimeStatus RestoreFixedDeltaTime()
        {
            using var call = lifetime.Enter(allowDuringShutdown: true);
            if (!call.Admitted) return call.Rejection;
            return (UgevrIl2CppTimeStatus)api.RestoreFixedDeltaTime();
        }

        public void Dispose()
        {
            if (lifetime.RequestDisposal()) _ = Shutdown();
        }
    }
}

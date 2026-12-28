#include "../../src/Il2CppTimeAndPhysicsAbi.h"

#include <cmath>
#include <limits>

#include "Il2CppAbiContract.h"

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kFaultOnGetDeltaTime = 1u << 4;
constexpr uint32_t kRoundRestoreNearby = 1u << 7;

bool Near(float a, float b, float eps = 1e-4f) {
    return std::fabs(a - b) <= eps;
}

struct MockExports {
    HMODULE mod;
    void (*ResetState)(uint32_t) = Symbol<decltype(ResetState)>(mod, "MockResetState");
    void (*SetFlags)(uint32_t) = Symbol<decltype(SetFlags)>(mod, "MockSetFlags");
    void (*SetReentrancyHook)(void(__cdecl*)()) = Symbol<decltype(SetReentrancyHook)>(mod, "MockSetReentrancyHook");
    float (*GetFixedDeltaTimeDirect)() = Symbol<decltype(GetFixedDeltaTimeDirect)>(mod, "MockGetFixedDeltaTimeDirect");
    uint32_t (*GetSetterCalls)() = Symbol<decltype(GetSetterCalls)>(mod, "MockGetSetterCalls");
};

int RunSuite(const AbiExports& abi, HMODULE mockMod, bool isUnity6000) {
    MockExports mock{mockMod};
    mock.ResetState(0u);
    {
        UgevrIl2CppTimeInitParams p{sizeof(p), UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION, mockMod};
        p.abiOverride = 9u;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_InvalidValue, "Expected InvalidValue on bad abiOverride");

        // Dirty-buffer zero-on-error when uninitialized.
        UgevrIl2CppTimeTelemetryC dirtyTel{};
        std::memset(&dirtyTel, 0xAA, sizeof(dirtyTel));
        dirtyTel.structSize = sizeof(dirtyTel);
        dirtyTel.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadTelemetry(&dirtyTel) == UgevrIl2CppTime_NotInitialized, "Expected NotInitialized");
        Require(dirtyTel.deltaTime == 0.0f && dirtyTel.fixedDeltaTime == 0.0f &&
                dirtyTel.frameCount == 0 && dirtyTel.hasDeltaTime == 0u &&
                dirtyTel.reserved[0] == 0u && dirtyTel.reserved[2] == 0u,
            "Dirty telemetry buffer must be zeroed on error");

        UgevrIl2CppTimeDiagnosticsC dirtyDiag{};
        std::memset(&dirtyDiag, 0xBB, sizeof(dirtyDiag));
        dirtyDiag.structSize = sizeof(dirtyDiag);
        dirtyDiag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadDiagnostics(&dirtyDiag) == UgevrIl2CppTime_Ok &&
                dirtyDiag.initialized == 0u && dirtyDiag.ownerThreadId == 0u && dirtyDiag.reserved == 0u,
            "Uninitialized ReadDiagnostics must zero dirty buffer");
    }

    // Full lifecycle: Initialize, dirty-buffer success overwrite (no stale reserved bytes),
    //    telemetry, reversible 90/120 Hz apply, invalid value refusal, dirty-buffer zero-on-fault,
    //    WrongThread + concurrent ReadDiagnostics, Reentrancy Busy, 1000-frame 0-alloc,
    //    nearby-rounded restore exact-equality retryable Shutdown!
    mock.ResetState(0u);
    {
        UgevrIl2CppTimeInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        p.abiOverride = 0u;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_Ok, "Initialize failed");
        Require(abi.Initialize(&p) == UgevrIl2CppTime_AlreadyInitialized, "Expected AlreadyInitialized");

        // Dirty buffer on success must write EVERY field including reserved bytes deterministically.
        UgevrIl2CppTimeTelemetryC tel{};
        std::memset(&tel, 0xEE, sizeof(tel));
        tel.structSize = sizeof(tel);
        tel.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadTelemetry(&tel) == UgevrIl2CppTime_Ok &&
                tel.hasDeltaTime == 1u && tel.hasUnscaledDeltaTime == 1u &&
                tel.hasFixedDeltaTime == 1u && tel.hasTimeScale == 1u && tel.hasFrameCount == 1u &&
                Near(tel.fixedDeltaTime, 0.02f) && tel.reserved[0] == 0u && tel.reserved[1] == 0u && tel.reserved[2] == 0u,
            "Success ReadTelemetry must deterministically write all fields & reserved bytes");

        UgevrIl2CppTimeDiagnosticsC diag{};
        std::memset(&diag, 0xEE, sizeof(diag));
        diag.structSize = sizeof(diag);
        diag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadDiagnostics(&diag) == UgevrIl2CppTime_Ok &&
                diag.initialized == 1u && diag.reserved == 0u &&
                diag.abiMode == (isUnity6000 ? 2u : 1u) &&
                diag.supportsTelemetry == 1u && diag.supportsReversibleFixedDeltaTime == 1u,
            "Success ReadDiagnostics must deterministically write all fields & reserved byte");

        // Invalid NaN/out-of-bounds rejected before lock with 0 writes.
        const float nanVal = std::numeric_limits<float>::quiet_NaN();
        Require(abi.ApplyFixedDeltaTime(nanVal) == UgevrIl2CppTime_InvalidValue, "NaN seconds must fail");
        Require(abi.ApplyFixedDeltaTime(0.0f) == UgevrIl2CppTime_InvalidValue, "0s must fail");
        Require(abi.ApplyFixedDeltaTime(1.0f / 250.0f) == UgevrIl2CppTime_InvalidValue, "< 1/240s must fail");
        Require(abi.ApplyFixedDeltaTime(1.0f / 20.0f) == UgevrIl2CppTime_InvalidValue, "> 1/30s must fail");
        Require(abi.ApplyRefreshRateHz(29.0f) == UgevrIl2CppTime_InvalidValue, "< 30 Hz must fail");
        Require(abi.ApplyRefreshRateHz(241.0f) == UgevrIl2CppTime_InvalidValue, "> 240 Hz must fail");
        Require(mock.GetSetterCalls() == 0u, "Invalid values must perform 0 setter calls");

        // Apply 90 Hz -> 120 Hz.
        Require(abi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_Ok &&
                Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f),
            "Apply 90 Hz failed");
        Require(abi.ApplyRefreshRateHz(120.0f) == UgevrIl2CppTime_Ok &&
                Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 120.0f),
            "Apply 120 Hz failed");

        // Dirty-buffer zero-on-fault during ReadTelemetry.
        mock.SetFlags(kFaultOnGetDeltaTime);
        std::memset(&tel, 0xCC, sizeof(tel));
        tel.structSize = sizeof(tel);
        tel.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadTelemetry(&tel) == UgevrIl2CppTime_ReadFault &&
                tel.deltaTime == 0.0f && tel.fixedDeltaTime == 0.0f &&
                tel.hasDeltaTime == 0u && tel.frameCount == 0 && tel.reserved[0] == 0u,
            "SEH fault must zero dirty telemetry buffer");
        mock.SetFlags(0u);

        // Wrong-thread refusal + concurrent ReadDiagnostics.
        const auto bgDiag = CheckWorker<UgevrIl2CppTimeDiagnosticsC>(abi, UgevrIl2CppTime_WrongThread, [&] {
            UgevrIl2CppTimeTelemetryC t{};
            t.structSize = sizeof(t);
            t.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
            Require(abi.ReadTelemetry(&t) == UgevrIl2CppTime_WrongThread, "worker ReadTelemetry");
            Require(abi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_WrongThread, "worker ApplyRefreshRateHz");
            Require(abi.RestoreFixedDeltaTime() == UgevrIl2CppTime_WrongThread, "worker RestoreFixedDeltaTime");
        });
        Require(bgDiag.overrideActive == 1u && bgDiag.originalFixedDeltaTime == 0.02f &&
                bgDiag.abiMode == (isUnity6000 ? 2u : 1u),
            "Concurrent ReadDiagnostics mismatch");

        // Same-thread reentrancy Busy guard on both exclusive & shared exports.
        CheckReentry<UgevrIl2CppTimeDiagnosticsC>(abi, UgevrIl2CppTime_Busy, mock.SetReentrancyHook,
            [&] { return abi.ReadTelemetry(&tel); }, [&] {
                UgevrIl2CppTimeTelemetryC dirty;
                std::memset(&dirty, 0xCC, sizeof(dirty));
                dirty.structSize = sizeof(dirty);
                dirty.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
                Require(abi.ReadTelemetry(&dirty) == UgevrIl2CppTime_Busy && !dirty.hasDeltaTime, "reentrant telemetry");
                Require(abi.ApplyRefreshRateHz(90) == UgevrIl2CppTime_Busy, "reentrant timing change");
                Require(abi.RestoreFixedDeltaTime() == UgevrIl2CppTime_Busy, "reentrant timing restore");
            });

        CheckSteadyState([&](int i) {
            UgevrIl2CppTimeTelemetryC t{};
            t.structSize = sizeof(t);
            t.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
            UgevrIl2CppTimeDiagnosticsC d{};
            d.structSize = sizeof(d);
            d.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
            Require(abi.ReadTelemetry(&t) == UgevrIl2CppTime_Ok && t.hasFixedDeltaTime == 1u,
                "1000-frame ReadTelemetry failed");
            Require(abi.ApplyRefreshRateHz((i & 1) ? 120.0f : 90.0f) == UgevrIl2CppTime_Ok,
                "1000-frame ApplyRefreshRateHz failed");
            Require(abi.ReadDiagnostics(&d) == UgevrIl2CppTime_Ok && d.initialized == 1u,
                "1000-frame ReadDiagnostics failed");
        });

        // Nearby-value rounded restore (0.02005f vs exact 0.02f): Shutdown must fail closed & stay retryable!
        mock.SetFlags(kRoundRestoreNearby);
        Require(abi.Shutdown() == UgevrIl2CppTime_WriteVerificationFailed,
            "Shutdown must fail closed on nearby-rounded restore");
        Require(abi.Initialize(&p) == UgevrIl2CppTime_ShuttingDown, "cannot replace a draining owner");

        // While shuttingDown, Apply* must reject with ShuttingDown while ReadTelemetry/Restore/Shutdown stay callable.
        Require(abi.ApplyFixedDeltaTime(1.0f / 90.0f) == UgevrIl2CppTime_ShuttingDown,
            "ApplyFixedDeltaTime must reject with ShuttingDown during quiesce");
        Require(abi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_ShuttingDown,
            "ApplyRefreshRateHz must reject with ShuttingDown during quiesce");
        Require(abi.ReadTelemetry(&tel) == UgevrIl2CppTime_Ok && tel.fixedDeltaTime == 0.02005f,
            "ReadTelemetry must remain callable during quiesce");
        UgevrIl2CppTimeDiagnosticsC qDiag{};
        qDiag.structSize = sizeof(qDiag);
        qDiag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadDiagnostics(&qDiag) == UgevrIl2CppTime_Ok &&
                qDiag.shuttingDown == 1u && qDiag.overrideActive == 1u && qDiag.originalFixedDeltaTime == 0.02f,
            "Quiesce diagnostics mismatch");

        // Unblock restore and retry Shutdown() -> restores exact 0.02f & tears down cleanly!
        mock.SetFlags(0u);
        Require(abi.Shutdown() == UgevrIl2CppTime_Ok && mock.GetFixedDeltaTimeDirect() == 0.02f,
            "Retry Shutdown failed to restore exact 0.02f");
        Require(abi.Shutdown() == UgevrIl2CppTime_Ok, "Idempotent Shutdown failed");
    }

    // Stripped icalls fail closed.
    mock.ResetState(kStripAll);
    {
        UgevrIl2CppTimeInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_MissingCapabilities, "Stripped icalls must fail closed");
    }
    return 0;
}

void TestUnload(const AbiExports& abi, HMODULE mockMod, HMODULE dll) {
    MockExports mock{mockMod};
    mock.ResetState(0u);

    UgevrIl2CppTimeInitParams p{};
    p.structSize = sizeof(p);
    p.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
    p.gameAssemblyModule = mockMod;
    Require(abi.Initialize(&p) == UgevrIl2CppTime_Ok, "Off-thread unload test init failed");
    Require(abi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_Ok, "Off-thread unload test apply failed");

    const uint32_t settersBefore = mock.GetSetterCalls();
    UnloadOffThread(dll);
    Require(mock.GetSetterCalls() == settersBefore,
        "Off-thread FreeLibrary MUST NOT invoke Unity set_fixedDeltaTime off-thread!");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunAbiContract<UgevrIl2CppTimeInitParams, UgevrIl2CppTimeDiagnosticsC>(argc, argv,
        {UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION, UgevrIl2CppTime_InvalidArgument,
         UgevrIl2CppTime_AbiVersionMismatch, UgevrIl2CppTime_StructSizeMismatch},
        RunSuite, TestUnload);
}

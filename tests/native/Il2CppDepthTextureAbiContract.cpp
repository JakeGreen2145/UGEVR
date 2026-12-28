#include "../../src/Il2CppDepthTextureAbi.h"

#include "Il2CppAbiContract.h"

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnGetGlobalTexture = 1u << 5;

struct MockExports {
    HMODULE mod;
    void (*ResetState)(uint32_t) = Symbol<decltype(ResetState)>(mod, "MockResetState");
    void (*SetFlags)(uint32_t) = Symbol<decltype(SetFlags)>(mod, "MockSetFlags");
    void (*SetReentrancyHook)(void(__cdecl*)()) = Symbol<decltype(SetReentrancyHook)>(mod, "MockSetReentrancyHook");
    void* (*GetMainCamera)() = Symbol<decltype(GetMainCamera)>(mod, "MockGetMainCamera");
    void* (*GetOverlayCamera)() = Symbol<decltype(GetOverlayCamera)>(mod, "MockGetOverlayCamera");
    void (*ReplaceMainCameraNativePtr)() = Symbol<decltype(ReplaceMainCameraNativePtr)>(mod, "MockReplaceMainCameraNativePtr");
    uint32_t (*GetReplacementSetterCalls)() = Symbol<decltype(GetReplacementSetterCalls)>(mod, "MockGetReplacementSetterCalls");
    uint32_t (*ActiveGcHandles)() = Symbol<decltype(ActiveGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*FreeGcHandleCalls)() = Symbol<decltype(FreeGcHandleCalls)>(mod, "MockFreeGcHandleCalls");
    void* (*MarshalNativeToManaged)(void*, void*) = Symbol<decltype(MarshalNativeToManaged)>(mod, "MockMarshalNativeToManaged");
};

int RunSuite(const AbiExports& abi, HMODULE mockMod, bool isUnity6000) {
    MockExports mock{mockMod};
    mock.ResetState(0u);
    {
        UgevrIl2CppDepthInitParams p{sizeof(p), UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION, mockMod};
        p.abiOverride = 9u;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_InvalidValue, "Expected InvalidValue on bad abiOverride");

        // Dirty buffer zero-on-error when not initialized.
        UgevrIl2CppDepthGlobalSnapshotC dirtySnap{};
        std::memset(&dirtySnap, 0xAA, sizeof(dirtySnap));
        dirtySnap.structSize = sizeof(dirtySnap);
        dirtySnap.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.QueryGlobalTextures(&dirtySnap) == UgevrIl2CppDepth_NotInitialized, "Expected NotInitialized");
        Require(dirtySnap.depthPropertyId == 0 && dirtySnap.depthTexture.available == 0u &&
                dirtySnap.depthTexture.nativeGpuTexturePtr == nullptr,
            "Dirty snapshot buffer must be zeroed on error");

        uint32_t dirtyMode = 0xDEADBEEFu;
        Require(abi.ReadDepthTextureMode(mock.GetMainCamera(), &dirtyMode) == UgevrIl2CppDepth_NotInitialized &&
                dirtyMode == 0u,
            "Dirty mode output must be zeroed on error");
    }

    // Full lifecycle: Initialize, Configure/Read, QueryGlobalTextures, WrongThread + concurrent ReadDiagnostics,
    //    Reentrancy Busy, Rejected-restore retryable Shutdown, Dirty-buffer zero-on-fault.
    mock.ResetState(0u);
    {
        UgevrIl2CppDepthInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        p.abiOverride = 0u;
        p.marshalObject = isUnity6000 ? reinterpret_cast<void*>(mock.MarshalNativeToManaged) : nullptr;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_Ok, "Initialize failed");
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_AlreadyInitialized, "Expected AlreadyInitialized");

        void* mainCam = mock.GetMainCamera();
        void* overlayCam = mock.GetOverlayCamera();

        Require(abi.ConfigureDepthTextureMode(mainCam, 5u, 0u) == UgevrIl2CppDepth_Ok, "Configure mainCam failed");
        Require(abi.ConfigureDepthTextureMode(overlayCam, 4u, 0u) == UgevrIl2CppDepth_Ok, "Configure overlayCam failed");

        uint32_t mode = 0u;
        Require(abi.ReadDepthTextureMode(mainCam, &mode) == UgevrIl2CppDepth_Ok && mode == 5u, "Read mainCam mode mismatch");
        Require(abi.ReadDepthTextureMode(overlayCam, &mode) == UgevrIl2CppDepth_Ok && mode == 5u, "Read overlayCam mode mismatch");

        UgevrIl2CppDepthGlobalSnapshotC snap{};
        snap.structSize = sizeof(snap);
        snap.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.QueryGlobalTextures(&snap) == UgevrIl2CppDepth_Ok, "QueryGlobalTextures failed");
        Require(snap.depthPropertyId == 401 && snap.motionVectorsPropertyId == 402 &&
                snap.depthTexture.available == 1u &&
                snap.depthTexture.nativeGpuTexturePtr == reinterpret_cast<void*>(0xDEADBEEF0001ull) &&
                snap.motionVectorsTexture.available == 1u &&
                snap.motionVectorsTexture.nativeGpuTexturePtr == reinterpret_cast<void*>(0xDEADBEEF0002ull),
            "Global depth/motion snapshot mismatch");

        // Dirty-buffer zero-on-fault during QueryGlobalTextures.
        mock.SetFlags(kFaultOnGetGlobalTexture);
        std::memset(&snap, 0xCC, sizeof(snap));
        snap.structSize = sizeof(snap);
        snap.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.QueryGlobalTextures(&snap) == UgevrIl2CppDepth_ReadFault &&
                snap.depthPropertyId == 0 && snap.depthTexture.available == 0u &&
                snap.depthTexture.nativeGpuTexturePtr == nullptr,
            "Fault must zero dirty snapshot buffer");
        mock.SetFlags(0u);

        // Wrong-thread refusal + concurrent ReadDiagnostics.
        const auto bgDiag = CheckWorker<UgevrIl2CppDepthDiagnosticsC>(abi, UgevrIl2CppDepth_WrongThread, [&] {
            uint32_t m = 0u;
            UgevrIl2CppDepthGlobalSnapshotC s{};
            s.structSize = sizeof(s);
            s.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
            Require(abi.ReadDepthTextureMode(mainCam, &m) == UgevrIl2CppDepth_WrongThread, "worker ReadDepthTextureMode");
            Require(abi.ConfigureDepthTextureMode(mainCam, 1u, 0u) == UgevrIl2CppDepth_WrongThread, "worker ConfigureDepthTextureMode");
            Require(abi.QueryGlobalTextures(&s) == UgevrIl2CppDepth_WrongThread, "worker QueryGlobalTextures");
        });
        Require(bgDiag.trackedCameraCount == 2u && bgDiag.abiMode == (isUnity6000 ? 2u : 1u),
            "Concurrent ReadDiagnostics mismatch");

        // Same-thread reentrancy Busy guard on both exclusive & shared exports.
        CheckReentry<UgevrIl2CppDepthDiagnosticsC>(abi, UgevrIl2CppDepth_Busy, mock.SetReentrancyHook,
            [&] { return abi.ReadDepthTextureMode(mainCam, &mode); }, [&] {
                UgevrIl2CppDepthGlobalSnapshotC globals{sizeof(globals), UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION};
                UgevrIl2CppDepthRestoreSummaryC sum{sizeof(sum), UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION};
                Require(abi.QueryGlobalTextures(&globals) == UgevrIl2CppDepth_Busy, "reentrant texture query");
                Require(abi.RestoreAll(&sum) == UgevrIl2CppDepth_Busy, "reentrant depth restore");
            });

        CheckSteadyState([&](int) {
            uint32_t m = 0u;
            UgevrIl2CppDepthGlobalSnapshotC s{};
            s.structSize = sizeof(s);
            s.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
            UgevrIl2CppDepthDiagnosticsC d{};
            d.structSize = sizeof(d);
            d.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
            Require(abi.ReadDepthTextureMode(mainCam, &m) == UgevrIl2CppDepth_Ok, "1000-frame Read failed");
            Require(abi.ConfigureDepthTextureMode(mainCam, 5u, 0u) == UgevrIl2CppDepth_Ok, "1000-frame Configure failed");
            Require(abi.QueryGlobalTextures(&s) == UgevrIl2CppDepth_Ok &&
                    s.depthTexture.available == 1u && s.motionVectorsTexture.available == 1u,
                "1000-frame QueryGlobalTextures failed");
            Require(abi.ReadDiagnostics(&d) == UgevrIl2CppDepth_Ok && d.initialized == 1u,
                "1000-frame ReadDiagnostics failed");
        });

        // Rejected-restore retryable quiescing Shutdown!
        mock.SetFlags(kRejectRestoreWriteOnly);
        Require(abi.Shutdown() == UgevrIl2CppDepth_WriteVerificationFailed,
            "Shutdown must fail closed on rejected restore");
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_ShuttingDown, "cannot replace a draining owner");

        // While shuttingDown, Configure & Query must return ShuttingDown while Read/Restore/Shutdown stay callable.
        Require(abi.ConfigureDepthTextureMode(mainCam, 1u, 0u) == UgevrIl2CppDepth_ShuttingDown,
            "Configure must reject with ShuttingDown during quiesce");
        Require(abi.QueryGlobalTextures(&snap) == UgevrIl2CppDepth_ShuttingDown,
            "QueryGlobalTextures must reject with ShuttingDown during quiesce");
        UgevrIl2CppDepthDiagnosticsC quiesceDiag{};
        quiesceDiag.structSize = sizeof(quiesceDiag);
        quiesceDiag.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.ReadDiagnostics(&quiesceDiag) == UgevrIl2CppDepth_Ok &&
                quiesceDiag.shuttingDown == 1u && quiesceDiag.trackedCameraCount == 1u,
            "Quiesce diagnostics mismatch (overlayCam restored, mainCam retained)");
        Require(mock.ActiveGcHandles() == 1u, "Retained camera GC handle must remain alive for retry");

        // Unblock restore and retry Shutdown() -> completes cleanly!
        mock.SetFlags(0u);
        Require(abi.Shutdown() == UgevrIl2CppDepth_Ok && mock.ActiveGcHandles() == 0u,
            "Retry Shutdown failed");
        Require(abi.Shutdown() == UgevrIl2CppDepth_Ok, "Idempotent Shutdown failed");
    }

    // Stripped icalls fail-closed.
    mock.ResetState(kStripAll);
    {
        UgevrIl2CppDepthInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_MissingCapabilities, "Stripped icalls must fail closed");
    }
    return 0;
}

void TestUnload(const AbiExports& abi, HMODULE mockMod, HMODULE dll) {
    MockExports mock{mockMod};
    mock.ResetState(0u);

    UgevrIl2CppDepthInitParams p{};
    p.structSize = sizeof(p);
    p.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
    p.gameAssemblyModule = mockMod;
    Require(abi.Initialize(&p) == UgevrIl2CppDepth_Ok, "Off-thread unload test init failed");
    Require(abi.ConfigureDepthTextureMode(mock.GetMainCamera(), 1u, 0u) == UgevrIl2CppDepth_Ok,
        "Off-thread unload test configure failed");
    Require(mock.ActiveGcHandles() == 1u, "Expected 1 GC handle before off-thread FreeLibrary");

    const uint32_t freesBefore = mock.FreeGcHandleCalls();
    UnloadOffThread(dll);
    Require(mock.FreeGcHandleCalls() == freesBefore,
        "Off-thread FreeLibrary MUST NOT call il2cpp_gchandle_free!");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunAbiContract<UgevrIl2CppDepthInitParams, UgevrIl2CppDepthDiagnosticsC>(argc, argv,
        {UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION, UgevrIl2CppDepth_InvalidArgument,
         UgevrIl2CppDepth_AbiVersionMismatch, UgevrIl2CppDepth_StructSizeMismatch},
        RunSuite, TestUnload);
}

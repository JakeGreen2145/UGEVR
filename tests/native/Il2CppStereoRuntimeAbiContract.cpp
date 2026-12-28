// Dynamic-DLL contract tests for UgevrIl2CppStereoRuntime.dll (Il2CppStereoRuntimeAbi).
// Loads the compiled C-ABI DLL dynamically via LoadLibraryW + GetProcAddress and exercises
// Direct 2018-2023 and Unity 6000 _Injected mocks end-to-end.
#include "MockIl2CppStereoFlags.h"
#include "../../src/Il2CppStereoRuntimeAbi.h"

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include <cstdio>
#include <cstring>
#include <thread>

namespace {

using namespace stereo_mock;

struct AbiExports {
    uint32_t (__cdecl* getAbiVersion)() = nullptr;
    int32_t (__cdecl* initialize)(const UgevrIl2CppInitParams*) = nullptr;
    int32_t (__cdecl* pollSrp)(UgevrIl2CppSrpInfoC*) = nullptr;
    int32_t (__cdecl* renderStereoFrame)(const UgevrIl2CppFrameDescC*, UgevrIl2CppSubmissionC*) = nullptr;
    int32_t (__cdecl* retireFrameLease)(uint64_t) = nullptr;
    int32_t (__cdecl* shutdown)() = nullptr;
    int32_t (__cdecl* readDiagnostics)(UgevrIl2CppDiagnosticsC*) = nullptr;
};

struct MockExports {
    void (*resetAll)(uint32_t) = nullptr;
    void (*setSrpMode)(int32_t) = nullptr;
    Il2CppMarshalObjectFn marshalNative = nullptr;
    uint32_t (*releaseCalls)() = nullptr;
    uint32_t (*destroyImmediateCalls)() = nullptr;
    uint32_t (*liveGpuResources)() = nullptr;
    uint32_t (*liveNativeRts)() = nullptr;
    uint32_t (*rtGcHandles)() = nullptr;
};

bool LoadAbiExports(HMODULE dll, AbiExports& out) {
    auto load = [dll](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(dll, name));
    };
    out.getAbiVersion = reinterpret_cast<decltype(out.getAbiVersion)>(load("UgevrIl2Cpp_GetAbiVersion"));
    out.initialize = reinterpret_cast<decltype(out.initialize)>(load("UgevrIl2Cpp_Initialize"));
    out.pollSrp = reinterpret_cast<decltype(out.pollSrp)>(load("UgevrIl2Cpp_PollSrp"));
    out.renderStereoFrame = reinterpret_cast<decltype(out.renderStereoFrame)>(load("UgevrIl2Cpp_RenderStereoFrame"));
    out.retireFrameLease = reinterpret_cast<decltype(out.retireFrameLease)>(load("UgevrIl2Cpp_RetireFrameLease"));
    out.shutdown = reinterpret_cast<decltype(out.shutdown)>(load("UgevrIl2Cpp_Shutdown"));
    out.readDiagnostics = reinterpret_cast<decltype(out.readDiagnostics)>(load("UgevrIl2Cpp_ReadDiagnostics"));
    return out.getAbiVersion && out.initialize && out.pollSrp && out.renderStereoFrame &&
           out.retireFrameLease && out.shutdown && out.readDiagnostics;
}

bool LoadMockExports(HMODULE mod, MockExports& out) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    out.resetAll = reinterpret_cast<decltype(out.resetAll)>(load("MockResetAll"));
    out.setSrpMode = reinterpret_cast<decltype(out.setSrpMode)>(load("MockSetSrpMode"));
    out.marshalNative = reinterpret_cast<Il2CppMarshalObjectFn>(load("MockMarshalNativeToManaged"));
    out.releaseCalls = reinterpret_cast<decltype(out.releaseCalls)>(load("MockReleaseCalls"));
    out.destroyImmediateCalls = reinterpret_cast<decltype(out.destroyImmediateCalls)>(load("MockDestroyImmediateCalls"));
    out.liveGpuResources = reinterpret_cast<decltype(out.liveGpuResources)>(load("MockLiveGpuResources"));
    out.liveNativeRts = reinterpret_cast<decltype(out.liveNativeRts)>(load("MockLiveNativeRts"));
    out.rtGcHandles = reinterpret_cast<decltype(out.rtGcHandles)>(load("MockRtGcHandles"));
    return out.resetAll && out.setSrpMode && out.marshalNative && out.releaseCalls &&
           out.destroyImmediateCalls && out.liveGpuResources && out.liveNativeRts && out.rtGcHandles;
}

Il2CppMat4 MakeMat(float diag, float tx) {
    Il2CppMat4 m{};
    m.m[0] = diag;
    m.m[5] = diag;
    m.m[10] = -diag;
    m.m[15] = 1.0f;
    m.m[12] = tx;
    return m;
}

UgevrIl2CppFrameDescC MakeFrameDesc(int32_t w, int32_t h) {
    UgevrIl2CppFrameDescC d{};
    d.structSize = sizeof(UgevrIl2CppFrameDescC);
    d.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
    d.width = w;
    d.height = h;
    d.graphicsFormat = 8;
    d.legacyFormat = 0;
    d.depthStencilFormat = 94;
    d.depthBits = 24;
    d.antiAliasing = 1;
    d.configureSrgb = 1u;
    d.srgb = 1u;
    d.viewMatrixRestoreMode = 1u;       // ResetToAutomatic
    d.projectionMatrixRestoreMode = 1u; // ResetToAutomatic
    d.lookupRigRoot = 1u;
    d.rigRootCaseInsensitive = 1u;
    d.maxRigRootAscent = 8u;
    d.rigRootName = "VRRig";
    d.leftWorldToCameraMatrix = MakeMat(1.0f, -0.032f);
    d.leftProjectionMatrix = MakeMat(1.25f, -0.05f);
    d.rightWorldToCameraMatrix = MakeMat(1.0f, +0.032f);
    d.rightProjectionMatrix = MakeMat(1.25f, +0.05f);
    return d;
}

struct PartialFailCtx {
    uint32_t workCount = 0u;
    const AbiExports* abi = nullptr;
    int32_t reentrantDiagStatus = 0;
    int32_t reentrantShutdownStatus = 0;
    int32_t reentrantPollSrpStatus = 0;
};

Il2CppStatus __cdecl FallbackQueueWorkThenFail(void* user, void*) {
    if (auto* ctx = static_cast<PartialFailCtx*>(user)) {
        ++ctx->workCount;
        if (ctx->abi) {
            UgevrIl2CppDiagnosticsC d{};
            d.structSize = sizeof(UgevrIl2CppDiagnosticsC);
            d.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
            ctx->reentrantDiagStatus = ctx->abi->readDiagnostics(&d);
            ctx->reentrantShutdownStatus = ctx->abi->shutdown();
            UgevrIl2CppSrpInfoC s{};
            s.structSize = sizeof(UgevrIl2CppSrpInfoC);
            s.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
            ctx->reentrantPollSrpStatus = ctx->abi->pollSrp(&s);
        }
    }
    return Il2CppBusy;
}

int RunAbiSuite(const wchar_t* mockDllName, bool isUnity6000, const AbiExports& abi) {
    HMODULE mockMod = LoadLibraryW(mockDllName);
    if (!mockMod) {
        std::fprintf(stderr, "Failed to load mock DLL (err=%lu)\n", GetLastError());
        return 1;
    }

    MockExports mock{};
    if (!LoadMockExports(mockMod, mock)) {
        FreeLibrary(mockMod);
        return 2;
    }

    int rc = 0;
    mock.resetAll(0u);

    // 1. ABI version & struct size gating before initialization
    {
        UgevrIl2CppInitParams badVer{};
        badVer.structSize = sizeof(UgevrIl2CppInitParams);
        badVer.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION + 1u;
        badVer.gameAssemblyModule = mockMod;
        if (abi.initialize(&badVer) != UgevrIl2CppAbi_AbiVersionMismatch) { rc = 5; goto done; }

        UgevrIl2CppInitParams badSz{};
        badSz.structSize = 8u;
        badSz.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        badSz.gameAssemblyModule = mockMod;
        if (abi.initialize(&badSz) != UgevrIl2CppAbi_StructSizeMismatch) { rc = 6; goto done; }

        UgevrIl2CppSrpInfoC srp{};
        srp.structSize = sizeof(UgevrIl2CppSrpInfoC);
        srp.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.pollSrp(&srp) != UgevrIl2CppAbi_NotInitialized) { rc = 7; goto done; }

        UgevrIl2CppDiagnosticsC diag{};
        diag.structSize = sizeof(UgevrIl2CppDiagnosticsC);
        diag.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.readDiagnostics(&diag) != UgevrIl2CppAbi_Ok || diag.initialized != 0u) { rc = 8; goto done; }
    }

    // 2. Initialize C-ABI host
    {
        UgevrIl2CppInitParams init{};
        init.structSize = sizeof(UgevrIl2CppInitParams);
        init.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        init.gameAssemblyModule = mockMod;
        init.unityVersionOverride = isUnity6000 ? "6000.0.23f1" : nullptr;
        init.marshalObject = isUnity6000 ? mock.marshalNative : nullptr;
        if (abi.initialize(&init) != UgevrIl2CppAbi_Ok) { rc = 10; goto done; }
        // Double-init fails closed
        if (abi.initialize(&init) != UgevrIl2CppAbi_AlreadyInitialized) { rc = 11; goto done; }
    }

    // 3. SRP discovery polling & pipeline swap detection (Built-In -> URP -> HDRP)
    {
        UgevrIl2CppSrpInfoC srp{};
        srp.structSize = sizeof(UgevrIl2CppSrpInfoC);
        srp.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.pollSrp(&srp) != UgevrIl2CppAbi_Ok || srp.kind != 1u /*BuiltIn*/ || srp.changed != 1u) {
            rc = 15; goto done;
        }
        mock.setSrpMode(1); // URP
        if (abi.pollSrp(&srp) != UgevrIl2CppAbi_Ok || srp.kind != 2u /*URP*/ || srp.changed != 1u ||
            srp.pipelineGeneration != 2u || std::strcmp(srp.className, "UniversalRenderPipelineAsset") != 0) {
            rc = 16; goto done;
        }
        mock.setSrpMode(2); // HDRP
        if (abi.pollSrp(&srp) != UgevrIl2CppAbi_Ok || srp.kind != 3u /*HDRP*/ || srp.changed != 1u ||
            srp.pipelineGeneration != 3u) {
            rc = 17; goto done;
        }
    }

    // 4. Render-to-retire lifecycle, same-size lease guard, resize quarantine, cross-thread guard, quiescing shutdown
    {
        const UgevrIl2CppFrameDescC desc2k = MakeFrameDesc(2048, 2048);
        UgevrIl2CppSubmissionC sub1{};
        sub1.structSize = sizeof(UgevrIl2CppSubmissionC);
        sub1.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.renderStereoFrame(&desc2k, &sub1) != UgevrIl2CppAbi_Ok) { rc = 20; goto done; }
        if (!sub1.hasValidLease || !sub1.leaseRetained || sub1.leaseToken == 0ull ||
            !sub1.leftEyeRendered || !sub1.rightEyeRendered || !sub1.restoredCleanly ||
            !sub1.leftNativeTexturePtr || !sub1.rightNativeTexturePtr ||
            sub1.leftNativeTexturePtr == sub1.rightNativeTexturePtr ||
            std::strcmp(sub1.rigRootName, "VRRig") != 0) {
            rc = 21; goto done;
        }

        // Same-size frame while lease active -> InFlightLeaseActive
        UgevrIl2CppSubmissionC busySub{};
        busySub.structSize = sizeof(UgevrIl2CppSubmissionC);
        busySub.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.renderStereoFrame(&desc2k, &busySub) != UgevrIl2CppAbi_InFlightLeaseActive) { rc = 22; goto done; }

        // Resize while lease active -> quarantines gen 1, allocates & renders gen 2
        const UgevrIl2CppFrameDescC desc2448 = MakeFrameDesc(2448, 2448);
        UgevrIl2CppSubmissionC sub2{};
        sub2.structSize = sizeof(UgevrIl2CppSubmissionC);
        sub2.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.renderStereoFrame(&desc2448, &sub2) != UgevrIl2CppAbi_Ok ||
            sub2.textureGeneration != 2u || mock.liveGpuResources() != 4u || mock.releaseCalls() != 0u) {
            rc = 23; goto done;
        }

        // Cross-thread RenderStereoFrame / Shutdown -> WrongThread; ReadDiagnostics from worker thread -> Ok!
        int32_t workerRenderSt = 0;
        int32_t workerShutSt = 0;
        int32_t workerDiagSt = 0;
        uint32_t workerQuarantine = 0u;
        std::thread worker([&]() {
            UgevrIl2CppSubmissionC ws{};
            ws.structSize = sizeof(UgevrIl2CppSubmissionC);
            ws.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
            workerRenderSt = abi.renderStereoFrame(&desc2448, &ws);
            workerShutSt = abi.shutdown();
            UgevrIl2CppDiagnosticsC wd{};
            wd.structSize = sizeof(UgevrIl2CppDiagnosticsC);
            wd.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
            workerDiagSt = abi.readDiagnostics(&wd);
            workerQuarantine = wd.quarantinedPairCount;
        });
        worker.join();
        if (workerRenderSt != UgevrIl2CppAbi_WrongThread ||
            workerShutSt != UgevrIl2CppAbi_WrongThread ||
            workerDiagSt != UgevrIl2CppAbi_Ok || workerQuarantine != 1u) {
            rc = 24; goto done;
        }

        // Quiescing Shutdown while leases remain active -> InFlightLeaseActive, rejects new frames with ShuttingDown
        if (abi.shutdown() != UgevrIl2CppAbi_InFlightLeaseActive || mock.releaseCalls() != 0u) { rc = 25; goto done; }
        UgevrIl2CppSubmissionC shutSub{};
        shutSub.structSize = sizeof(UgevrIl2CppSubmissionC);
        shutSub.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.renderStereoFrame(&desc2448, &shutSub) != UgevrIl2CppAbi_ShuttingDown) { rc = 26; goto done; }

        // Retire both leases -> deterministic cleanup -> retry Shutdown succeeds!
        if (abi.retireFrameLease(sub1.leaseToken) != UgevrIl2CppAbi_Ok ||
            abi.retireFrameLease(sub2.leaseToken) != UgevrIl2CppAbi_Ok) {
            rc = 27; goto done;
        }
        if (mock.liveGpuResources() != 0u || mock.liveNativeRts() != 0u || mock.rtGcHandles() != 0u) {
            rc = 28; goto done;
        }
        if (abi.shutdown() != UgevrIl2CppAbi_Ok) { rc = 29; goto done; }
    }

    // 5. Partial-render failure retains GPU lease across shutdown retries AND same-thread
    //    callback re-entry into ReadDiagnostics / Shutdown / PollSrp fails closed with Busy (no deadlock)!
    {
        mock.resetAll(kStripCameraRenderOnly);
        PartialFailCtx failCtx{};
        failCtx.abi = &abi;
        Il2CppFallbackTable fb{};
        fb.size = sizeof(Il2CppFallbackTable);
        fb.user = &failCtx;
        fb.cameraRender = &FallbackQueueWorkThenFail;

        UgevrIl2CppInitParams init{};
        init.structSize = sizeof(UgevrIl2CppInitParams);
        init.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        init.gameAssemblyModule = mockMod;
        init.unityVersionOverride = isUnity6000 ? "6000.0.23f1" : nullptr;
        init.fallbacks = &fb;
        init.marshalObject = isUnity6000 ? mock.marshalNative : nullptr;
        if (abi.initialize(&init) != UgevrIl2CppAbi_Ok) { rc = 30; goto done; }

        const UgevrIl2CppFrameDescC desc2k = MakeFrameDesc(2048, 2048);
        UgevrIl2CppSubmissionC partialSub{};
        partialSub.structSize = sizeof(UgevrIl2CppSubmissionC);
        partialSub.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.renderStereoFrame(&desc2k, &partialSub) != UgevrIl2CppAbi_RenderFailed) { rc = 31; goto done; }
        if (failCtx.workCount != 1u ||
            failCtx.reentrantDiagStatus != UgevrIl2CppAbi_Busy ||
            failCtx.reentrantShutdownStatus != UgevrIl2CppAbi_Busy ||
            failCtx.reentrantPollSrpStatus != UgevrIl2CppAbi_Busy ||
            !partialSub.leftEyeRenderAttempted || partialSub.leftEyeRendered ||
            !partialSub.hasValidLease || !partialSub.leaseRetained || partialSub.leaseToken == 0ull) {
            rc = 32; goto done;
        }
        if (abi.shutdown() != UgevrIl2CppAbi_InFlightLeaseActive ||
            mock.releaseCalls() != 0u || mock.liveGpuResources() != 2u) {
            rc = 33; goto done;
        }
        if (abi.retireFrameLease(partialSub.leaseToken) != UgevrIl2CppAbi_Ok) { rc = 34; goto done; }
        if (abi.shutdown() != UgevrIl2CppAbi_Ok ||
            mock.liveGpuResources() != 0u || mock.rtGcHandles() != 0u) {
            rc = 35; goto done;
        }
    }

done:
    FreeLibrary(mockMod);
    return rc;
}

int TestUnloadWhileLeasedCustody() {
    HMODULE mockMod = LoadLibraryW(L"MockIl2CppStereo2021.dll");
    HMODULE abiDll = LoadLibraryW(L"UgevrIl2CppStereoRuntime.dll");
    if (!mockMod || !abiDll) return 70;

    MockExports mock{};
    AbiExports abi{};
    if (!LoadMockExports(mockMod, mock) || !LoadAbiExports(abiDll, abi)) {
        FreeLibrary(abiDll);
        FreeLibrary(mockMod);
        return 71;
    }

    mock.resetAll(0u);
    const uint32_t rtGcBefore = mock.rtGcHandles();

    UgevrIl2CppInitParams init{};
    init.structSize = sizeof(UgevrIl2CppInitParams);
    init.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
    init.gameAssemblyModule = mockMod;
    if (abi.initialize(&init) != UgevrIl2CppAbi_Ok) { FreeLibrary(abiDll); FreeLibrary(mockMod); return 72; }

    const UgevrIl2CppFrameDescC desc = MakeFrameDesc(1024, 1024);
    UgevrIl2CppSubmissionC sub{};
    sub.structSize = sizeof(UgevrIl2CppSubmissionC);
    sub.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
    if (abi.renderStereoFrame(&desc, &sub) != UgevrIl2CppAbi_Ok || !sub.leaseRetained) {
        FreeLibrary(abiDll); FreeLibrary(mockMod); return 73;
    }

    // Unload DLL WITHOUT retiring lease: zero DllMain / zero static destructor guarantees
    // NO premature Release() / DestroyImmediate() / FreeGcHandle() while GPU work is unproven!
    FreeLibrary(abiDll);

    int rc = 0;
    if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u ||
        mock.liveGpuResources() != 2u || mock.liveNativeRts() != 2u ||
        (mock.rtGcHandles() - rtGcBefore) != 2u) {
        rc = 74;
    }
    FreeLibrary(mockMod);
    return rc;
}

} // namespace

int main() {
    HMODULE abiDll = LoadLibraryW(L"UgevrIl2CppStereoRuntime.dll");
    if (!abiDll) {
        std::fprintf(stderr, "Failed to load UgevrIl2CppStereoRuntime.dll (err=%lu)\n", GetLastError());
        return 1;
    }

    AbiExports abi{};
    if (!LoadAbiExports(abiDll, abi)) {
        std::fprintf(stderr, "Missing required UgevrIl2Cpp_* C-ABI export(s)\n");
        FreeLibrary(abiDll);
        return 2;
    }
    if (abi.getAbiVersion() != UGEVR_IL2CPP_STEREO_ABI_VERSION) {
        std::fprintf(stderr, "Unexpected ABI version: %u\n", abi.getAbiVersion());
        FreeLibrary(abiDll);
        return 3;
    }

    if (const int rc = RunAbiSuite(L"MockIl2CppStereo2021.dll", false, abi)) {
        std::fprintf(stderr, "Direct2018To2023 C-ABI suite failed: %d\n", rc);
        FreeLibrary(abiDll);
        return rc;
    }
    if (const int rc = RunAbiSuite(L"MockIl2CppStereo6000.dll", true, abi)) {
        std::fprintf(stderr, "Marshalled6000 C-ABI suite failed: %d\n", rc);
        FreeLibrary(abiDll);
        return rc;
    }

    FreeLibrary(abiDll);

    if (const int rc = TestUnloadWhileLeasedCustody()) {
        std::fprintf(stderr, "TestUnloadWhileLeasedCustody failed: %d\n", rc);
        return rc;
    }

    std::printf("Il2CppStereoRuntimeAbi dynamic-DLL contract tests passed (Direct 2018-2023 + Marshalled 6000)\n");
    return 0;
}

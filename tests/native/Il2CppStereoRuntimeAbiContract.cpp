#include "MockIl2CppStereoFlags.h"
#include "../../src/Il2CppStereoRuntimeAbi.h"

#include "Il2CppAbiContract.h"

namespace {

using namespace stereo_mock;

struct MockExports {
    HMODULE mod;
    void (*resetAll)(uint32_t) = Symbol<decltype(resetAll)>(mod, "MockResetAll");
    void (*setSrpMode)(int32_t) = Symbol<decltype(setSrpMode)>(mod, "MockSetSrpMode");
    Il2CppMarshalObjectFn marshalNative = Symbol<decltype(marshalNative)>(mod, "MockMarshalNativeToManaged");
    uint32_t (*releaseCalls)() = Symbol<decltype(releaseCalls)>(mod, "MockReleaseCalls");
    uint32_t (*destroyImmediateCalls)() = Symbol<decltype(destroyImmediateCalls)>(mod, "MockDestroyImmediateCalls");
    uint32_t (*liveGpuResources)() = Symbol<decltype(liveGpuResources)>(mod, "MockLiveGpuResources");
    uint32_t (*liveNativeRts)() = Symbol<decltype(liveNativeRts)>(mod, "MockLiveNativeRts");
    uint32_t (*rtGcHandles)() = Symbol<decltype(rtGcHandles)>(mod, "MockRtGcHandles");
};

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
            ctx->reentrantDiagStatus = ctx->abi->ReadDiagnostics(&d);
            ctx->reentrantShutdownStatus = ctx->abi->Shutdown();
            UgevrIl2CppSrpInfoC s{};
            s.structSize = sizeof(UgevrIl2CppSrpInfoC);
            s.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
            ctx->reentrantPollSrpStatus = ctx->abi->PollSrp(&s);
        }
    }
    return Il2CppBusy;
}

int RunSuite(const AbiExports& abi, HMODULE mockMod, bool isUnity6000) {
    MockExports mock{mockMod};
    mock.resetAll(0u);

    {
        UgevrIl2CppSrpInfoC srp{};
        srp.structSize = sizeof(UgevrIl2CppSrpInfoC);
        srp.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.PollSrp(&srp) != UgevrIl2CppAbi_NotInitialized) { return 7; }

        UgevrIl2CppDiagnosticsC diag{};
        diag.structSize = sizeof(UgevrIl2CppDiagnosticsC);
        diag.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppAbi_Ok || diag.initialized != 0u) { return 8; }
    }

    UgevrIl2CppInitParams init{sizeof(init), UGEVR_IL2CPP_STEREO_ABI_VERSION, mockMod};
    init.unityVersionOverride = isUnity6000 ? "6000.0.23f1" : nullptr;
    init.marshalObject = isUnity6000 ? mock.marshalNative : nullptr;
    if (abi.Initialize(&init) != UgevrIl2CppAbi_Ok) { return 10; }
    if (abi.Initialize(&init) != UgevrIl2CppAbi_AlreadyInitialized) { return 11; }

    // SRP discovery polling & pipeline swap detection (Built-In -> URP -> HDRP)
    {
        UgevrIl2CppSrpInfoC srp{};
        srp.structSize = sizeof(UgevrIl2CppSrpInfoC);
        srp.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.PollSrp(&srp) != UgevrIl2CppAbi_Ok || srp.kind != 1u /*BuiltIn*/ || srp.changed != 1u) {
            return 15;
        }
        mock.setSrpMode(1); // URP
        if (abi.PollSrp(&srp) != UgevrIl2CppAbi_Ok || srp.kind != 2u /*URP*/ || srp.changed != 1u ||
            srp.pipelineGeneration != 2u || std::strcmp(srp.className, "UniversalRenderPipelineAsset") != 0) {
            return 16;
        }
        mock.setSrpMode(2); // HDRP
        if (abi.PollSrp(&srp) != UgevrIl2CppAbi_Ok || srp.kind != 3u /*HDRP*/ || srp.changed != 1u ||
            srp.pipelineGeneration != 3u) {
            return 17;
        }
    }

    // Render-to-retire lifecycle, same-size lease guard, resize quarantine, cross-thread guard, quiescing shutdown
    {
        const UgevrIl2CppFrameDescC desc2k = MakeFrameDesc(2048, 2048);
        UgevrIl2CppSubmissionC sub1{};
        sub1.structSize = sizeof(UgevrIl2CppSubmissionC);
        sub1.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.RenderStereoFrame(&desc2k, &sub1) != UgevrIl2CppAbi_Ok) { return 20; }
        if (!sub1.hasValidLease || !sub1.leaseRetained || sub1.leaseToken == 0ull ||
            !sub1.leftEyeRendered || !sub1.rightEyeRendered || !sub1.restoredCleanly ||
            !sub1.leftNativeTexturePtr || !sub1.rightNativeTexturePtr ||
            sub1.leftNativeTexturePtr == sub1.rightNativeTexturePtr ||
            std::strcmp(sub1.rigRootName, "VRRig") != 0) {
            return 21;
        }

        // Same-size frame while lease active -> InFlightLeaseActive
        UgevrIl2CppSubmissionC busySub{};
        busySub.structSize = sizeof(UgevrIl2CppSubmissionC);
        busySub.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.RenderStereoFrame(&desc2k, &busySub) != UgevrIl2CppAbi_InFlightLeaseActive) { return 22; }

        // Resize while lease active -> quarantines gen 1, allocates & renders gen 2
        const UgevrIl2CppFrameDescC desc2448 = MakeFrameDesc(2448, 2448);
        UgevrIl2CppSubmissionC sub2{};
        sub2.structSize = sizeof(UgevrIl2CppSubmissionC);
        sub2.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.RenderStereoFrame(&desc2448, &sub2) != UgevrIl2CppAbi_Ok ||
            sub2.textureGeneration != 2u || mock.liveGpuResources() != 4u || mock.releaseCalls() != 0u) {
            return 23;
        }

        const auto workerDiag = CheckWorker<UgevrIl2CppDiagnosticsC>(abi, UgevrIl2CppAbi_WrongThread, [&] {
            UgevrIl2CppSubmissionC ws{sizeof(ws), UGEVR_IL2CPP_STEREO_ABI_VERSION};
            Require(abi.RenderStereoFrame(&desc2448, &ws) == UgevrIl2CppAbi_WrongThread, "worker render");
            Require(abi.RetireFrameLease(sub2.leaseToken) == UgevrIl2CppAbi_WrongThread, "worker lease retirement");
        });
        Require(workerDiag.quarantinedPairCount == 1, "worker diagnostics lost quarantine");

        // Quiescing Shutdown while leases remain active -> InFlightLeaseActive, rejects new frames with ShuttingDown
        if (abi.Shutdown() != UgevrIl2CppAbi_InFlightLeaseActive || mock.releaseCalls() != 0u) { return 25; }
        Require(abi.Initialize(&init) == UgevrIl2CppAbi_InFlightLeaseActive, "cannot replace a draining owner");
        UgevrIl2CppSubmissionC shutSub{};
        shutSub.structSize = sizeof(UgevrIl2CppSubmissionC);
        shutSub.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.RenderStereoFrame(&desc2448, &shutSub) != UgevrIl2CppAbi_ShuttingDown) { return 26; }

        // Retire both leases -> deterministic cleanup -> retry Shutdown succeeds!
        if (abi.RetireFrameLease(sub1.leaseToken) != UgevrIl2CppAbi_Ok ||
            abi.RetireFrameLease(sub2.leaseToken) != UgevrIl2CppAbi_Ok) {
            return 27;
        }
        if (mock.liveGpuResources() != 0u || mock.liveNativeRts() != 0u || mock.rtGcHandles() != 0u) {
            return 28;
        }
        if (abi.Shutdown() != UgevrIl2CppAbi_Ok) { return 29; }
    }

    // Warm a fresh pair before counting render + lease retirement operations.
    mock.resetAll(0u);
    {
        Require(abi.Initialize(&init) == UgevrIl2CppAbi_Ok, "steady-state stereo init");
        const auto desc = MakeFrameDesc(1024, 1024);
        auto frame = [&](int) {
            UgevrIl2CppSubmissionC sub{sizeof(sub), UGEVR_IL2CPP_STEREO_ABI_VERSION};
            Require(abi.RenderStereoFrame(&desc, &sub) == UgevrIl2CppAbi_Ok &&
                    sub.leftEyeRendered && sub.rightEyeRendered && sub.leaseRetained && sub.restoredCleanly,
                    "steady-state stereo render");
            Require(abi.RetireFrameLease(sub.leaseToken) == UgevrIl2CppAbi_Ok, "steady-state stereo retire");
        };
        frame(0);
        CheckSteadyState(frame);
        Require(abi.Shutdown() == UgevrIl2CppAbi_Ok && !mock.liveGpuResources() && !mock.rtGcHandles(),
                "steady-state stereo shutdown");
    }

    // Partial-render failure retains GPU lease across shutdown retries AND same-thread
    //    callback re-entry into ReadDiagnostics / Shutdown / PollSrp fails closed with Busy (no deadlock)!
    {
        mock.resetAll(kStripCameraRenderOnly);
        PartialFailCtx failCtx{};
        failCtx.abi = &abi;
        Il2CppFallbackTable fb{};
        fb.size = sizeof(Il2CppFallbackTable);
        fb.user = &failCtx;
        fb.cameraRender = &FallbackQueueWorkThenFail;

        auto fallbackInit = init;
        fallbackInit.fallbacks = &fb;
        if (abi.Initialize(&fallbackInit) != UgevrIl2CppAbi_Ok) { return 30; }

        const UgevrIl2CppFrameDescC desc2k = MakeFrameDesc(2048, 2048);
        UgevrIl2CppSubmissionC partialSub{};
        partialSub.structSize = sizeof(UgevrIl2CppSubmissionC);
        partialSub.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        if (abi.RenderStereoFrame(&desc2k, &partialSub) != UgevrIl2CppAbi_RenderFailed) { return 31; }
        if (failCtx.workCount != 1u ||
            failCtx.reentrantDiagStatus != UgevrIl2CppAbi_Busy ||
            failCtx.reentrantShutdownStatus != UgevrIl2CppAbi_Busy ||
            failCtx.reentrantPollSrpStatus != UgevrIl2CppAbi_Busy ||
            !partialSub.leftEyeRenderAttempted || partialSub.leftEyeRendered ||
            !partialSub.hasValidLease || !partialSub.leaseRetained || partialSub.leaseToken == 0ull) {
            return 32;
        }
        if (abi.Shutdown() != UgevrIl2CppAbi_InFlightLeaseActive ||
            mock.releaseCalls() != 0u || mock.liveGpuResources() != 2u) {
            return 33;
        }
        if (abi.RetireFrameLease(partialSub.leaseToken) != UgevrIl2CppAbi_Ok) { return 34; }
        if (abi.Shutdown() != UgevrIl2CppAbi_Ok ||
            mock.liveGpuResources() != 0u || mock.rtGcHandles() != 0u) {
            return 35;
        }
    }

    return 0;
}

void TestUnload(const AbiExports& abi, HMODULE mockMod, HMODULE dll) {
    MockExports mock{mockMod};
    mock.resetAll(0u);
    const uint32_t rtGcBefore = mock.rtGcHandles();

    UgevrIl2CppInitParams init{};
    init.structSize = sizeof(UgevrIl2CppInitParams);
    init.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
    init.gameAssemblyModule = mockMod;
    Require(abi.Initialize(&init) == UgevrIl2CppAbi_Ok, "unload init");
    const auto desc = MakeFrameDesc(1024, 1024);
    UgevrIl2CppSubmissionC sub{sizeof(sub), UGEVR_IL2CPP_STEREO_ABI_VERSION};
    Require(abi.RenderStereoFrame(&desc, &sub) == UgevrIl2CppAbi_Ok && sub.leaseRetained, "unload lease");
    Require(FreeLibrary(dll) != 0, "unload leased stereo DLL");
    Require(!mock.releaseCalls() && !mock.destroyImmediateCalls() &&
            mock.liveGpuResources() == 2 && mock.liveNativeRts() == 2 &&
            mock.rtGcHandles() - rtGcBefore == 2, "unloading retired live stereo resources");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunAbiContract<UgevrIl2CppInitParams, UgevrIl2CppDiagnosticsC>(argc, argv,
        {UGEVR_IL2CPP_STEREO_ABI_VERSION, UgevrIl2CppAbi_InvalidArgument,
         UgevrIl2CppAbi_AbiVersionMismatch, UgevrIl2CppAbi_StructSizeMismatch},
        RunSuite, TestUnload);
}

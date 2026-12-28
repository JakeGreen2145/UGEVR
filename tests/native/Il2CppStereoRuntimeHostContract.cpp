// Native contract tests for Il2CppStereoRuntimeHost composing Il2CppRuntimeApi,
// Il2CppRenderTextureBridge, Il2CppEyeTexturePool, and Il2CppStereoCoordinator across
// Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABIs.
#include "MockIl2CppStereoFlags.h"
#include "../../src/Il2CppStereoRuntimeHost.h"

#include "AllocationProbe.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>

namespace {

using namespace ugevr::il2cpp;

using namespace stereo_mock;

struct FailingRenderContext {
    uint32_t queuedGpuWorkCount = 0u;
};

Il2CppStatus __cdecl FallbackRenderQueueWorkThenFail(void* user, void*) {
    if (auto* ctx = static_cast<FailingRenderContext*>(user)) {
        ++ctx->queuedGpuWorkCount;
    }
    return Il2CppBusy;
}

struct MockApi {
    void (*resetAll)(uint32_t) = nullptr;
    void* (*marshalNative)(void*, void*) = nullptr;
    uint32_t (*releaseCalls)() = nullptr;
    uint32_t (*destroyImmediateCalls)() = nullptr;
    uint32_t (*liveGpuResources)() = nullptr;
    uint32_t (*liveNativeRts)() = nullptr;
    uint32_t (*rtGcHandles)() = nullptr;
    uint32_t (*renderCalls)() = nullptr;
    uint32_t (*deadIcallCount)() = nullptr;
    void (*setD3D11EyeTextures)(void*, void*) = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetAll = reinterpret_cast<decltype(m.resetAll)>(load("MockResetAll"));
    m.marshalNative = reinterpret_cast<decltype(m.marshalNative)>(load("MockMarshalNativeToManaged"));
    m.releaseCalls = reinterpret_cast<decltype(m.releaseCalls)>(load("MockReleaseCalls"));
    m.destroyImmediateCalls = reinterpret_cast<decltype(m.destroyImmediateCalls)>(load("MockDestroyImmediateCalls"));
    m.liveGpuResources = reinterpret_cast<decltype(m.liveGpuResources)>(load("MockLiveGpuResources"));
    m.liveNativeRts = reinterpret_cast<decltype(m.liveNativeRts)>(load("MockLiveNativeRts"));
    m.rtGcHandles = reinterpret_cast<decltype(m.rtGcHandles)>(load("MockRtGcHandles"));
    m.renderCalls = reinterpret_cast<decltype(m.renderCalls)>(load("MockRenderCalls"));
    m.deadIcallCount = reinterpret_cast<decltype(m.deadIcallCount)>(load("MockDeadIcallCount"));
    m.setD3D11EyeTextures = reinterpret_cast<decltype(m.setD3D11EyeTextures)>(load("MockSetD3D11EyeTextures"));
    return m.resetAll && m.marshalNative && m.releaseCalls && m.destroyImmediateCalls &&
           m.liveGpuResources && m.liveNativeRts && m.rtGcHandles &&
           m.renderCalls && m.deadIcallCount && m.setD3D11EyeTextures;
}

void* UnmarshallViaRuntimeApi(void* managedObj, void* user) {
    auto* api = static_cast<Il2CppRuntimeApi*>(user);
    void* nativePtr = nullptr;
    if (!api || !managedObj) return nullptr;
    if (api->TryReadCachedNativePtr(static_cast<Il2CppObject*>(managedObj), &nativePtr) != Il2CppRuntimeStatus::Ok) {
        return nullptr;
    }
    return nativePtr;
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

Il2CppStereoHostFrameDesc MakeFrameDesc(int32_t w, int32_t h) {
    Il2CppStereoHostFrameDesc d{};
    d.eyeTextureDesc.width = w;
    d.eyeTextureDesc.height = h;
    d.eyeTextureDesc.graphicsFormat = 8;
    d.eyeTextureDesc.legacyFormat = 0;
    d.eyeTextureDesc.depthStencilFormat = 94;
    d.eyeTextureDesc.depthBits = 24;
    d.eyeTextureDesc.antiAliasing = 1;
    d.eyeTextureDesc.configureSrgb = true;
    d.eyeTextureDesc.srgb = true;

    d.leftWorldToCameraMatrix = MakeMat(1.0f, -0.032f);
    d.leftProjectionMatrix = MakeMat(1.25f, -0.05f);
    d.rightWorldToCameraMatrix = MakeMat(1.0f, +0.032f);
    d.rightProjectionMatrix = MakeMat(1.25f, +0.05f);
    d.viewMatrixRestoreMode = Il2CppMatrixRestoreMode::ResetToAutomatic;
    d.projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::ResetToAutomatic;
    d.lookupRigRoot = true;
    d.rigRootName = "VRRig";
    return d;
}

bool BindBridge(
    HMODULE mod,
    bool isUnity6000,
    Il2CppRuntimeApi& api,
    const MockApi& mock,
    ugevr::Il2CppIcallBridge& bridge,
    const Il2CppFallbackTable* fallbacks = nullptr) {
    const Il2CppStatus st = isUnity6000
        ? bridge.BindFromModule(mod, "6000.0.23f1", fallbacks,
                                &UnmarshallViaRuntimeApi,
                                mock.marshalNative,
                                &api)
        : bridge.BindFromModule(mod, nullptr, fallbacks);
    return st == Il2CppOk;
}

int RunAbiSuite(const char* dllName, bool isUnity6000) {
    HMODULE mod = LoadLibraryA(dllName);
    if (!mod) {
        std::fprintf(stderr, "Failed to load %s (err=%lu)\n", dllName, GetLastError());
        return 1;
    }

    MockApi mock{};
    if (!LoadMockApi(mod, mock)) {
        FreeLibrary(mod);
        return 2;
    }

    int suiteRc = 0;
    {
        // --- 1. Full frame-to-retire lifecycle & pre-validation ---
        mock.resetAll(0u);
        Il2CppRuntimeApi api;
        if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { suiteRc = 3; goto cleanup; }

        ugevr::Il2CppIcallBridge bridge;
        if (!BindBridge(mod, isUnity6000, api, mock, bridge)) { suiteRc = 4; goto cleanup; }

        Il2CppStereoRuntimeHost host;
        if (host.Initialize(api, bridge) != Il2CppStereoHostStatus::Ok) { suiteRc = 5; goto cleanup; }
        if (!host.IsInitialized() || host.IsShuttingDown() || host.HasOutstandingLeases()) {
            suiteRc = 6; goto cleanup;
        }

        // Unspecified restore mode or non-finite matrix fails closed BEFORE allocating any pool textures.
        {
            Il2CppStereoHostFrameDesc bad = MakeFrameDesc(2048, 2048);
            bad.viewMatrixRestoreMode = Il2CppMatrixRestoreMode::Unspecified;
            Il2CppStereoSubmission sub{};
            if (host.RenderStereoFrame(bad, &sub) != Il2CppStereoHostStatus::InvalidArgument) { suiteRc = 7; goto cleanup; }

            bad = MakeFrameDesc(2048, 2048);
            bad.rightProjectionMatrix.m[0] = std::numeric_limits<float>::quiet_NaN();
            if (host.RenderStereoFrame(bad, &sub) != Il2CppStereoHostStatus::InvalidValue) { suiteRc = 8; goto cleanup; }
            if (mock.liveGpuResources() != 0u || mock.rtGcHandles() != 0u || mock.renderCalls() != 0u) {
                suiteRc = 9; goto cleanup;
            }
        }

        // Render frame 1 -> acquires leased eye textures + renders L/R + returns GPU pointers + unique leaseToken.
        const Il2CppStereoHostFrameDesc desc2k = MakeFrameDesc(2048, 2048);
        Il2CppStereoSubmission sub1{};
        if (host.RenderStereoFrame(desc2k, &sub1) != Il2CppStereoHostStatus::Ok) { suiteRc = 10; goto cleanup; }
        auto published = [](const Il2CppStereoSubmission& frame) {
            return frame.hasValidLease && frame.leaseRetained && frame.leaseToken != 0ull &&
                   frame.textureGeneration == 1u && frame.reallocatedTextures &&
                   frame.leftNativeTexturePtr && frame.rightNativeTexturePtr &&
                   frame.leftNativeTexturePtr != frame.rightNativeTexturePtr &&
                   frame.width == 2048 && frame.height == 2048;
        };
        if (!published(sub1)) {
            suiteRc = 11; goto cleanup;
        }
        if (!sub1.coordinatorReport.BothEyesRendered() || !sub1.coordinatorReport.restoredCleanly ||
            !sub1.coordinatorReport.hasRigRoot || std::strcmp(sub1.coordinatorReport.rigRootPose.name, "VRRig") != 0) {
            suiteRc = 13; goto cleanup;
        }
        if (!host.HasOutstandingLeases() || mock.liveGpuResources() != 2u || mock.rtGcHandles() != 2u) {
            suiteRc = 14; goto cleanup;
        }

        // Same-size second frame while frame 1's lease is STILL open MUST fail closed with InFlightLeaseActive
        // so leased GPU textures are NEVER overwritten while a consumer is still reading them!
        {
            const uint32_t rendersBeforeBusy = mock.renderCalls();
            Il2CppStereoSubmission busySub{};
            if (host.RenderStereoFrame(desc2k, &busySub) != Il2CppStereoHostStatus::InFlightLeaseActive) {
                suiteRc = 14; goto cleanup;
            }
            if (busySub.hasValidLease || busySub.leaseRetained || busySub.leaseToken != 0ull ||
                mock.renderCalls() != rendersBeforeBusy ||
                host.Diagnostics().rejectedWhilePairLeased != 1u) {
                suiteRc = 14; goto cleanup;
            }
        }

        // Retire frame 1 lease (and reject duplicate retirement).
        if (host.RetireFrameLease(sub1.leaseToken) != Il2CppStereoHostStatus::Ok) { suiteRc = 15; goto cleanup; }
        if (host.RetireFrameLease(sub1.leaseToken) != Il2CppStereoHostStatus::InvalidArgument) { suiteRc = 16; goto cleanup; }
        if (host.HasOutstandingLeases()) { suiteRc = 17; goto cleanup; }

        // --- 2. 1,000-frame steady-state 0-allocation frame-to-retire loop ---
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
        int* probe = new int(42);
        delete probe;
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) == 0u) { suiteRc = 18; goto cleanup; }

        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
        for (int frame = 0; frame < 1000; ++frame) {
            Il2CppStereoSubmission sub{};
            if (host.RenderStereoFrame(desc2k, &sub) != Il2CppStereoHostStatus::Ok ||
                !sub.hasValidLease || sub.reallocatedTextures ||
                sub.leftNativeTexturePtr != sub1.leftNativeTexturePtr ||
                sub.rightNativeTexturePtr != sub1.rightNativeTexturePtr ||
                host.RetireFrameLease(sub.leaseToken) != Il2CppStereoHostStatus::Ok) {
                g_countAllocs.store(false, std::memory_order_release);
                suiteRc = 19; goto cleanup;
            }
        }
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "%s 1000-frame steady-state allocated %llu times\n",
                         dllName, static_cast<unsigned long long>(g_allocCount.load()));
            suiteRc = 20; goto cleanup;
        }
        if (host.Diagnostics().framesSucceeded != 1001u || host.Diagnostics().retiredLeases != 1001u) {
            suiteRc = 21; goto cleanup;
        }

        // --- 3. Resize while in-flight quarantines old pair until explicit RetireFrameLease ---
        Il2CppStereoSubmission inFlightOld{};
        if (host.RenderStereoFrame(desc2k, &inFlightOld) != Il2CppStereoHostStatus::Ok) { suiteRc = 25; goto cleanup; }
        const Il2CppStereoHostFrameDesc desc2448 = MakeFrameDesc(2448, 2448);
        Il2CppStereoSubmission resizedSub{};
        if (host.RenderStereoFrame(desc2448, &resizedSub) != Il2CppStereoHostStatus::Ok) { suiteRc = 26; goto cleanup; }
        if (resizedSub.textureGeneration != 2u || !resizedSub.reallocatedTextures ||
            resizedSub.width != 2448 || resizedSub.height != 2448) {
            suiteRc = 27; goto cleanup;
        }
        // Old gen 1 pair MUST be quarantined with ZERO premature Release()/DestroyImmediate()!
        if (host.Diagnostics().quarantinedPairCount != 1u ||
            mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u ||
            mock.liveGpuResources() != 4u || mock.rtGcHandles() != 4u) {
            suiteRc = 28; goto cleanup;
        }

        // Retiring old lease releases gen 1 deterministically while gen 2 stays alive & leased!
        if (host.RetireFrameLease(inFlightOld.leaseToken) != Il2CppStereoHostStatus::Ok) { suiteRc = 29; goto cleanup; }
        if (host.Diagnostics().quarantinedPairCount != 0u ||
            mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u ||
            mock.liveGpuResources() != 2u || mock.rtGcHandles() != 2u) {
            suiteRc = 30; goto cleanup;
        }

        // --- 4. Quiescing Shutdown() while lease active refuses premature teardown ---
        if (host.Shutdown() != Il2CppStereoHostStatus::InFlightLeaseActive) { suiteRc = 35; goto cleanup; }
        if (!host.IsShuttingDown() || mock.releaseCalls() != 2u || mock.liveGpuResources() != 2u) {
            suiteRc = 36; goto cleanup;
        }
        // New frames MUST be rejected while shutting down!
        Il2CppStereoSubmission rejectedSub{};
        if (host.RenderStereoFrame(desc2448, &rejectedSub) != Il2CppStereoHostStatus::ShuttingDown ||
            host.Diagnostics().rejectedWhileShuttingDown != 1u) {
            suiteRc = 37; goto cleanup;
        }
        // Retire final lease during shutdown -> quarantined gen 2 deterministically released!
        if (host.RetireFrameLease(resizedSub.leaseToken) != Il2CppStereoHostStatus::Ok) { suiteRc = 38; goto cleanup; }
        if (mock.releaseCalls() != 4u || mock.destroyImmediateCalls() != 4u ||
            mock.liveGpuResources() != 0u || mock.liveNativeRts() != 0u || mock.rtGcHandles() != 0u) {
            suiteRc = 39; goto cleanup;
        }
        // Second Shutdown() now completes cleanly!
        if (host.Shutdown() != Il2CppStereoHostStatus::Ok || host.IsInitialized() || host.IsShuttingDown()) {
            suiteRc = 40; goto cleanup;
        }

        // --- 5a. Pre-render coordinator failure (NoPrimaryCamera: NEITHER eye rendered) auto-releases lease ---
        mock.resetAll(kNoPrimaryCamera);
        if (host.Initialize(api, bridge) != Il2CppStereoHostStatus::Ok) { suiteRc = 41; goto cleanup; }
        {
            Il2CppStereoSubmission noCamSub{};
            if (host.RenderStereoFrame(desc2k, &noCamSub) != Il2CppStereoHostStatus::NoPrimaryCamera) {
                suiteRc = 42; goto cleanup;
            }
            if (noCamSub.hasValidLease || noCamSub.leaseRetained || noCamSub.leaseToken != 0ull ||
                noCamSub.coordinatorReport.leftEye.rendered || noCamSub.coordinatorReport.rightEye.rendered) {
                suiteRc = 43; goto cleanup;
            }
            if (host.HasOutstandingLeases() || host.Diagnostics().autoReleasedFailedLeases != 1u) {
                suiteRc = 44; goto cleanup;
            }
            if (host.Shutdown() != Il2CppStereoHostStatus::Ok ||
                mock.liveGpuResources() != 0u || mock.liveNativeRts() != 0u || mock.rtGcHandles() != 0u) {
                suiteRc = 44; goto cleanup;
            }
        }

        // --- 5b. Partial render failure (Left eye rendered, camera destroyed before Right eye) RETAINS GPU lease ---
        mock.resetAll(kDestroyCameraOnFirstRender);
        if (host.Initialize(api, bridge) != Il2CppStereoHostStatus::Ok) { suiteRc = 45; goto cleanup; }
        Il2CppStereoSubmission failedSub{};
        if (host.RenderStereoFrame(desc2k, &failedSub) != Il2CppStereoHostStatus::DestroyedObject) {
            suiteRc = 46; goto cleanup;
        }
        if (!published(failedSub) ||
            !failedSub.coordinatorReport.leftEye.rendered || failedSub.coordinatorReport.rightEye.rendered ||
            !failedSub.coordinatorReport.cameraDestroyedMidFrame) {
            suiteRc = 47; goto cleanup;
        }
        if (!host.HasOutstandingLeases() || host.Diagnostics().retainedPartialFailureLeases != 1u ||
            host.Diagnostics().autoReleasedFailedLeases != 0u || mock.deadIcallCount() != 0u) {
            suiteRc = 48; goto cleanup;
        }
        // Shutdown MUST refuse premature teardown while left-eye GPU work is still unretired!
        if (host.Shutdown() != Il2CppStereoHostStatus::InFlightLeaseActive ||
            mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u ||
            mock.liveGpuResources() != 2u || mock.rtGcHandles() != 2u) {
            suiteRc = 49; goto cleanup;
        }
        // Once caller retires the retained lease token, textures release deterministically and Shutdown succeeds!
        if (host.RetireFrameLease(failedSub.leaseToken) != Il2CppStereoHostStatus::Ok) { suiteRc = 50; goto cleanup; }
        if (host.Shutdown() != Il2CppStereoHostStatus::Ok ||
            mock.liveGpuResources() != 0u || mock.liveNativeRts() != 0u || mock.rtGcHandles() != 0u) {
            suiteRc = 51; goto cleanup;
        }

        // --- 5c. First CameraRender() queues GPU work and then fails (leftEye.renderAttempted == true, rendered == false):
        //     Host MUST STILL retain GPU lease custody until caller invokes RetireFrameLease(leaseToken)! ---
        {
            mock.resetAll(kStripCameraRenderOnly);
            FailingRenderContext failCtx{};
            Il2CppFallbackTable fb{};
            fb.size = sizeof(Il2CppFallbackTable);
            fb.user = &failCtx;
            fb.cameraRender = &FallbackRenderQueueWorkThenFail;

            ugevr::Il2CppIcallBridge failRenderBridge;
            if (!BindBridge(mod, isUnity6000, api, mock, failRenderBridge, &fb)) { suiteRc = 52; goto cleanup; }
            if (host.Initialize(api, failRenderBridge) != Il2CppStereoHostStatus::Ok) { suiteRc = 52; goto cleanup; }

            Microsoft::WRL::ComPtr<ID3D11Device> device;
            Microsoft::WRL::ComPtr<ID3D11Texture2D> left, right;
            const CD3D11_TEXTURE2D_DESC color(DXGI_FORMAT_R8G8B8A8_UNORM, 2048, 2048,
                1, 1, D3D11_BIND_RENDER_TARGET);
            if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
                    D3D11_SDK_VERSION, &device, nullptr, nullptr)) ||
                FAILED(device->CreateTexture2D(&color, nullptr, &left)) ||
                FAILED(device->CreateTexture2D(&color, nullptr, &right))) { suiteRc = 76; goto cleanup; }
            mock.setD3D11EyeTextures(left.Get(), right.Get());
            const float triangle[] = {-1, 1, 0, 1, -1, 0};
            UgevrIl2CppPerformanceOptionsC performance{};
            performance.eyeScale = 1.0f;
            performance.d3d11 = 1;
            performance.reversedZ = 1;
            performance.leftHiddenAreaXY = performance.rightHiddenAreaXY = triangle;
            performance.leftHiddenAreaFloatCount = performance.rightHiddenAreaFloatCount = 6;
            unsigned phase = 0;
            performance.scheduleUser = &phase;
            performance.scheduleEye = reinterpret_cast<void*>(+[](void* user, void* camera, uint32_t eye,
                    uint32_t after, const UgevrIl2CppEyeEventsC* events) {
                auto& phase = *static_cast<unsigned*>(user);
                if (camera && eye == 0 && after == phase && events->hiddenAreaCallback &&
                    events->hiddenAreaEvent == 2 && !events->vrsCallback) ++phase;
            });
            Il2CppStereoSubmission firstEyeFailSub{};
            if (host.RenderStereoFrame(desc2k, &firstEyeFailSub, &performance) != Il2CppStereoHostStatus::RenderFailed ||
                phase != 2) {
                suiteRc = 53; goto cleanup;
            }
            if (failCtx.queuedGpuWorkCount != 1u ||
                !firstEyeFailSub.coordinatorReport.leftEye.renderAttempted ||
                firstEyeFailSub.coordinatorReport.leftEye.rendered ||
                firstEyeFailSub.coordinatorReport.rightEye.renderAttempted ||
                !published(firstEyeFailSub) || !host.HasOutstandingLeases()) {
                suiteRc = 53; goto cleanup;
            }
            // Shutdown MUST refuse premature release while the failed first CameraRender()'s GPU work is unretired!
            if (host.Shutdown() != Il2CppStereoHostStatus::InFlightLeaseActive ||
                mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u ||
                mock.liveGpuResources() != 2u || mock.rtGcHandles() != 2u) {
                suiteRc = 54; goto cleanup;
            }
            if (host.RetireFrameLease(firstEyeFailSub.leaseToken) != Il2CppStereoHostStatus::Ok) {
                suiteRc = 54; goto cleanup;
            }
            if (host.Shutdown() != Il2CppStereoHostStatus::Ok ||
                mock.liveGpuResources() != 0u || mock.liveNativeRts() != 0u || mock.rtGcHandles() != 0u) {
                suiteRc = 54; goto cleanup;
            }
        }

        // --- 6. Stripped icalls fail closed during Initialize() ---
        mock.resetAll(kStripRtInternalCreate);
        if (host.Initialize(api, bridge) != Il2CppStereoHostStatus::MissingCapabilities ||
            host.IsInitialized() || host.Diagnostics().hasEyeTexturePool) {
            suiteRc = 55; goto cleanup;
        }

        mock.resetAll(kStripCoreStereo);
        ugevr::Il2CppIcallBridge strippedBridge;
        if (!BindBridge(mod, isUnity6000, api, mock, strippedBridge)) { suiteRc = 56; goto cleanup; }
        if (host.Initialize(api, strippedBridge) != Il2CppStereoHostStatus::MissingCapabilities ||
            host.IsInitialized() || host.Diagnostics().hasStereoCoordinator) {
            suiteRc = 57; goto cleanup;
        }

        // Scale changes share the normal lease path. An equivalent step cannot
        // write to a leased pair and a different step uses distinct resources.
        mock.resetAll(0u);
        if (host.Initialize(api, bridge) != Il2CppStereoHostStatus::Ok) { suiteRc = 70; goto cleanup; }
        {
            auto frame = MakeFrameDesc(1600, 1200);
            UgevrIl2CppPerformanceOptionsC options{};
            options.eyeScale = 0.76f;
            options.foveatedRendering = 2;
            options.d3d11 = 1;
            unsigned scheduled = 0;
            options.scheduleUser = &scheduled;
            options.scheduleEye = reinterpret_cast<void*>(+[](void* user, void*, uint32_t, uint32_t,
                    const UgevrIl2CppEyeEventsC*) { ++*static_cast<unsigned*>(user); });
            Il2CppStereoSubmission first{}, second{}, base{};
            if (host.RenderStereoFrame(frame, &first, &options) != Il2CppStereoHostStatus::Ok ||
                first.width != 1200 || first.height != 900 || !first.hasValidLease || scheduled != 0) {
                suiteRc = 71; goto cleanup;
            }
            options.eyeScale = 0.74f;
            if (host.RenderStereoFrame(frame, &second, &options) != Il2CppStereoHostStatus::InFlightLeaseActive) {
                suiteRc = 72; goto cleanup;
            }
            options.eyeScale = 0.85f;
            if (host.RenderStereoFrame(frame, &second, &options) != Il2CppStereoHostStatus::Ok ||
                second.width != 1360 || second.height != 1020 || first.leftNativeTexturePtr == second.leftNativeTexturePtr ||
                mock.liveGpuResources() != 4u) {
                suiteRc = 73; goto cleanup;
            }
            options.eyeScale = 0.95f;
            if (host.RenderStereoFrame(frame, &base, &options) != Il2CppStereoHostStatus::PoolError ||
                base.poolStatus != Il2CppEyeTexturePoolStatus::ScaledBudgetExceeded || mock.liveGpuResources() != 4u) {
                suiteRc = 74; goto cleanup;
            }
            options.eyeScale = 0.84f;
            const auto generation = second.textureGeneration;
            if (host.RetireFrameLease(second.leaseToken) != Il2CppStereoHostStatus::Ok ||
                host.RenderStereoFrame(frame, &second, &options) != Il2CppStereoHostStatus::Ok ||
                second.reallocatedTextures || second.textureGeneration != generation) {
                suiteRc = 77; goto cleanup;
            }
            if (host.RenderStereoFrame(frame, &base) != Il2CppStereoHostStatus::Ok ||
                base.width != 1600 || base.height != 1200 || mock.liveGpuResources() != 6u ||
                host.RetireFrameLease(second.leaseToken) != Il2CppStereoHostStatus::Ok ||
                host.RetireFrameLease(first.leaseToken) != Il2CppStereoHostStatus::Ok ||
                host.RetireFrameLease(base.leaseToken) != Il2CppStereoHostStatus::Ok ||
                host.Shutdown() != Il2CppStereoHostStatus::Ok || mock.liveGpuResources() != 0u) {
                suiteRc = 75; goto cleanup;
            }
        }

        // --- 7. Destructor-while-leased custody: retains strong GC handles & GPU textures for leased pair ---
        mock.resetAll(0u);
        const uint32_t rtGcBefore = mock.rtGcHandles();
        {
            Il2CppStereoRuntimeHost scopedHost;
            if (scopedHost.Initialize(api, bridge) != Il2CppStereoHostStatus::Ok) { suiteRc = 60; goto cleanup; }
            Il2CppStereoSubmission unprovenSub{};
            if (scopedHost.RenderStereoFrame(desc2k, &unprovenSub) != Il2CppStereoHostStatus::Ok ||
                !unprovenSub.hasValidLease) {
                suiteRc = 61; goto cleanup;
            }
        } // ~Il2CppStereoRuntimeHost() runs with unprovenSub still leased!
        if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u ||
            mock.liveGpuResources() != 2u || mock.liveNativeRts() != 2u ||
            (mock.rtGcHandles() - rtGcBefore) != 2u) {
            suiteRc = 62; goto cleanup;
        }
    }
cleanup:
    FreeLibrary(mod);
    return suiteRc;
}

int TestUninitializedHost() {
    Il2CppStereoRuntimeHost host;
    Il2CppRuntimeApi uninitApi;
    ugevr::Il2CppIcallBridge uninitBridge;
    if (host.Initialize(uninitApi, uninitBridge) != Il2CppStereoHostStatus::NotInitialized) return 100;
    Il2CppStereoHostFrameDesc desc = MakeFrameDesc(1024, 1024);
    Il2CppStereoSubmission sub{};
    if (host.RenderStereoFrame(desc, nullptr) != Il2CppStereoHostStatus::InvalidArgument) return 101;
    if (host.RenderStereoFrame(desc, &sub) != Il2CppStereoHostStatus::NotInitialized) return 102;
    if (host.RetireFrameLease(1ull) != Il2CppStereoHostStatus::NotInitialized) return 103;
    if (host.Shutdown() != Il2CppStereoHostStatus::Ok) return 104;
    return 0;
}

} // namespace

int main() {
    if (const int rc = TestUninitializedHost()) {
        std::fprintf(stderr, "TestUninitializedHost failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppStereo2021.dll", false)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppStereo6000.dll", true)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppStereoRuntimeHost contract tests passed (Direct 2018-2023 + Marshalled 6000, 1000-frame 0-alloc)\n");
    return 0;
}

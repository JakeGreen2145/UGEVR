// Native contract tests for Il2CppEyeTexturePool composing Il2CppRuntimeApi +
// Il2CppRenderTextureBridge across Unity 2018-2023 direct and Unity 6000 _Injected ABIs.
#include "../../src/Il2CppEyeTexturePool.h"

#include "AllocationProbe.h"
#include <cstdio>
#include <cstdlib>

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripInternalCreate = 1u << 0;
constexpr uint32_t kStripSetWidthHeight = 1u << 1;
constexpr uint32_t kStripFormatSetters = 1u << 2;
constexpr uint32_t kStripSrgbSetter = 1u << 3;
constexpr uint32_t kFailSecondCreate = 1u << 4;
constexpr uint32_t kNullSecondGpuPtr = 1u << 5;
constexpr uint32_t kAliasSecondGpuPtr = 1u << 6;
constexpr uint32_t kClampAaTo4 = 1u << 7;

struct MockApi {
    void (*resetPool)(uint32_t) = nullptr;
    void (*externalDestroy)(void*) = nullptr;
    void (*replaceColor)(void*, void*) = nullptr;
    void (*externalReleaseGpu)(void*) = nullptr;
    uint32_t (*activeGcHandles)() = nullptr;
    uint32_t (*liveGpuResources)() = nullptr;
    uint32_t (*liveNativeObjects)() = nullptr;
    uint32_t (*releaseCalls)() = nullptr;
    uint32_t (*destroyImmediateCalls)() = nullptr;
    uint32_t (*deadIcallCount)() = nullptr;
    uint32_t (*uncreatedNativePtrCalls)() = nullptr;
    void (*setActiveRt)(void*) = nullptr;
    uint32_t (*releasedWhileActiveCount)() = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetPool = reinterpret_cast<decltype(m.resetPool)>(load("MockResetPool"));
    m.externalDestroy = reinterpret_cast<decltype(m.externalDestroy)>(load("MockExternalDestroyRenderTexture"));
    m.replaceColor = reinterpret_cast<decltype(m.replaceColor)>(load("MockReplaceColor"));
    m.externalReleaseGpu = reinterpret_cast<decltype(m.externalReleaseGpu)>(load("MockExternalReleaseGpuResource"));
    m.activeGcHandles = reinterpret_cast<decltype(m.activeGcHandles)>(load("MockActiveGcHandles"));
    m.liveGpuResources = reinterpret_cast<decltype(m.liveGpuResources)>(load("MockLiveGpuResources"));
    m.liveNativeObjects = reinterpret_cast<decltype(m.liveNativeObjects)>(load("MockLiveNativeObjects"));
    m.releaseCalls = reinterpret_cast<decltype(m.releaseCalls)>(load("MockReleaseCalls"));
    m.destroyImmediateCalls = reinterpret_cast<decltype(m.destroyImmediateCalls)>(load("MockDestroyImmediateCalls"));
    m.deadIcallCount = reinterpret_cast<decltype(m.deadIcallCount)>(load("MockDeadIcallCount"));
    m.uncreatedNativePtrCalls = reinterpret_cast<decltype(m.uncreatedNativePtrCalls)>(load("MockUncreatedNativePtrCalls"));
    m.setActiveRt = reinterpret_cast<decltype(m.setActiveRt)>(load("MockSetActiveRenderTexture"));
    m.releasedWhileActiveCount = reinterpret_cast<decltype(m.releasedWhileActiveCount)>(load("MockReleasedWhileActiveCount"));
    return m.resetPool && m.replaceColor && m.externalDestroy && m.externalReleaseGpu &&
           m.activeGcHandles && m.liveGpuResources && m.liveNativeObjects &&
           m.releaseCalls && m.destroyImmediateCalls && m.deadIcallCount &&
           m.uncreatedNativePtrCalls && m.setActiveRt && m.releasedWhileActiveCount;
}

Il2CppEyeTextureDesc MakeDesc(int32_t w, int32_t h, int32_t aa = 1, bool srgb = true) {
    Il2CppEyeTextureDesc d{};
    d.width = w;
    d.height = h;
    d.graphicsFormat = 8; // R8G8B8A8_SRGB
    d.legacyFormat = 0;   // ARGB32
    d.depthStencilFormat = 94; // D24_UNorm_S8_UInt
    d.depthBits = 24;
    d.antiAliasing = aa;
    d.configureSrgb = true;
    d.srgb = srgb;
    return d;
}

int RunAbiSuite(const char* dllName, Il2CppRenderTextureAbiMode expectedAbi) {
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
        // --- 1. Full allocation, steady-state reuse, resize reallocation, and teardown ---
        mock.resetPool(0u);
        Il2CppRuntimeApi api;
        if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { suiteRc = 3; goto cleanup; }

        Il2CppRenderTextureBridge rtBridge;
        if (rtBridge.Initialize(api) != Il2CppRuntimeStatus::Ok || rtBridge.AbiMode() != expectedAbi) {
            suiteRc = 4; goto cleanup;
        }

        Il2CppEyeTexturePool pool;
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 5; goto cleanup; }
        if (!pool.IsInitialized() || pool.Diagnostics().abiMode != expectedAbi) { suiteRc = 6; goto cleanup; }

        // Invalid descriptors fail closed without allocating anything.
        {
            Il2CppEyeTexturePair pair{};
            Il2CppEyeTextureDesc bad = MakeDesc(0, 1024);
            if (pool.AcquirePair(bad, &pair) != Il2CppEyeTexturePoolStatus::InvalidArgument) { suiteRc = 7; goto cleanup; }
            bad = MakeDesc(1024, 1024, 3); // invalid AA
            if (pool.AcquirePair(bad, &pair) != Il2CppEyeTexturePoolStatus::InvalidArgument) { suiteRc = 8; goto cleanup; }
            if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u) { suiteRc = 9; goto cleanup; }
        }

        const Il2CppEyeTextureDesc desc1 = MakeDesc(2048, 2048, 1, true);
        Il2CppEyeTexturePair pair1{};
        if (pool.AcquirePair(desc1, &pair1) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 10; goto cleanup; }
        if (!pair1.reallocatedThisCall || pair1.generation != 1u) { suiteRc = 11; goto cleanup; }
        if (!pair1.left.managedObject || !pair1.right.managedObject ||
            pair1.left.managedObject == pair1.right.managedObject ||
            !pair1.left.nativeTexturePtr || !pair1.right.nativeTexturePtr ||
            pair1.left.nativeTexturePtr == pair1.right.nativeTexturePtr) { suiteRc = 12; goto cleanup; }
        if (pair1.left.width != 2048 || pair1.left.height != 2048 ||
            pair1.right.width != 2048 || pair1.right.height != 2048 ||
            !pair1.left.srgb || !pair1.right.srgb ||
            pair1.left.graphicsFormat != 8 || pair1.right.depthStencilFormat != 94) { suiteRc = 13; goto cleanup; }
        if (mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
            suiteRc = 14; goto cleanup;
        }

        // --- 2. 1,000-frame steady-state 0-allocation reuse ---
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
        int* probe = new int(7);
        delete probe;
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) == 0u) { suiteRc = 15; goto cleanup; }

        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
        Il2CppEyeTexturePair reusePair{};
        for (int frame = 0; frame < 1000; ++frame) {
            if (pool.AcquirePair(desc1, &reusePair) != Il2CppEyeTexturePoolStatus::Ok ||
                reusePair.reallocatedThisCall || reusePair.generation != 1u ||
                reusePair.left.nativeTexturePtr != pair1.left.nativeTexturePtr ||
                reusePair.right.nativeTexturePtr != pair1.right.nativeTexturePtr) {
                g_countAllocs.store(false, std::memory_order_release);
                suiteRc = 16; goto cleanup;
            }
            // Exercise GPU consumer lease acquire + retirement every steady-state frame (0-alloc!).
            uint64_t frameLeaseToken = 0ull;
            if (pool.AcquireLease(reusePair.generation, &frameLeaseToken) != Il2CppEyeTexturePoolStatus::Ok ||
                frameLeaseToken == 0ull ||
                pool.ReleaseLease(frameLeaseToken) != Il2CppEyeTexturePoolStatus::Ok) {
                g_countAllocs.store(false, std::memory_order_release);
                suiteRc = 16; goto cleanup;
            }
        }
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "%s steady-state 1000 frames allocated %llu times\n",
                         dllName, static_cast<unsigned long long>(g_allocCount.load()));
            suiteRc = 17; goto cleanup;
        }
        if (pool.Diagnostics().steadyStateReuses != 1000u) { suiteRc = 18; goto cleanup; }

        // --- 3. Resize / format / AA / sRGB change triggers clean release + reallocation ---
        const Il2CppEyeTextureDesc desc2 = MakeDesc(2448, 2448, 4, false);
        Il2CppEyeTexturePair pair2{};
        if (pool.AcquirePair(desc2, &pair2) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 20; goto cleanup; }
        if (!pair2.reallocatedThisCall || !pair2.recoveredFromConfigChange || pair2.generation != 2u) {
            suiteRc = 21; goto cleanup;
        }
        if (pair2.left.width != 2448 || pair2.right.height != 2448 ||
            pair2.left.antiAliasing != 4 || pair2.left.srgb) { suiteRc = 22; goto cleanup; }
        if (pair2.left.managedObject == pair1.left.managedObject ||
            pair2.left.nativeTexturePtr == pair1.left.nativeTexturePtr) { suiteRc = 23; goto cleanup; }
        // Old 2 targets deterministically released + destroyed -> STILL exactly 2 active GC handles & GPU textures!
        if (mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
            suiteRc = 24; goto cleanup;
        }
        if (mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u) { suiteRc = 25; goto cleanup; }

        // --- 4. Mid-session external target destruction recovery (zero icalls on dead object) ---
        mock.externalDestroy(pair2.left.managedObject);
        Il2CppEyeTexturePair pair3{};
        if (pool.AcquirePair(desc2, &pair3) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 30; goto cleanup; }
        if (!pair3.reallocatedThisCall || !pair3.recoveredFromDestruction || pair3.generation != 3u) {
            suiteRc = 31; goto cleanup;
        }
        if (mock.deadIcallCount() != 0u) { suiteRc = 32; goto cleanup; }
        if (mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
            suiteRc = 33; goto cleanup;
        }

        // Also test mid-session external GPU Release() (device reset: m_CachedPtr still live, IsCreated == false).
        // Verify neither InspectIfCreated() nor AcquirePair() revalidation invokes GetNativeTexturePtr()
        // or GetNativeDepthBufferPtr() on the uncreated texture.
        mock.externalReleaseGpu(pair3.right.managedObject);
        {
            Il2CppRenderTextureInfo releasedInfo{};
            const Il2CppRenderTextureHandle releasedHandle{pair3.right.managedObject, pair3.right.nativeObjectPtr};
            if (rtBridge.InspectIfCreated(releasedHandle, &releasedInfo) != Il2CppRuntimeStatus::Ok ||
                !releasedInfo.hasIsCreated || releasedInfo.isCreated ||
                releasedInfo.hasNativeTexturePtr || releasedInfo.hasNativeDepthBufferPtr ||
                mock.uncreatedNativePtrCalls() != 0u) {
                suiteRc = 33; goto cleanup;
            }
        }
        Il2CppEyeTexturePair pair4{};
        if (pool.AcquirePair(desc2, &pair4) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 34; goto cleanup; }
        if (!pair4.reallocatedThisCall || !pair4.recoveredFromDestruction || pair4.generation != 4u) {
            suiteRc = 35; goto cleanup;
        }
        if (mock.uncreatedNativePtrCalls() != 0u ||
            mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
            suiteRc = 36; goto cleanup;
        }

        // Teardown releases everything cleanly.
        if (pool.ReleasePair() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 37; goto cleanup; }
        if (pool.HasActivePair() || mock.activeGcHandles() != 0u ||
            mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 37; goto cleanup;
        }
        if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 37; goto cleanup; }

        // --- 4b. GPU-work retirement & unique lease-token quarantine across resize and teardown ---
        {
            mock.resetPool(0u);
            if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 61; goto cleanup; }

            // Two independent consumers borrow gen 1 with unique monotonic lease tokens.
            Il2CppEyeTexturePair leasedPair1{};
            if (pool.AcquirePair(desc1, &leasedPair1) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 62; goto cleanup; }
            uint64_t token1a = 0ull;
            uint64_t token1b = 0ull;
            if (pool.AcquireLease(leasedPair1.generation, &token1a) != Il2CppEyeTexturePoolStatus::Ok ||
                pool.AcquireLease(leasedPair1.generation, &token1b) != Il2CppEyeTexturePoolStatus::Ok ||
                token1a == 0ull || token1b == 0ull || token1a == token1b) {
                suiteRc = 63; goto cleanup;
            }
            // Wrong generation or null output token must fail closed.
            uint64_t badTok = 0ull;
            if (pool.AcquireLease(leasedPair1.generation + 99u, &badTok) != Il2CppEyeTexturePoolStatus::InvalidArgument ||
                pool.AcquireLease(leasedPair1.generation, nullptr) != Il2CppEyeTexturePoolStatus::InvalidArgument) {
                suiteRc = 64; goto cleanup;
            }

            // Resize while gen 1 has 2 in-flight leases -> gen 1 moves to quarantine with ZERO Release/DestroyImmediate!
            Il2CppEyeTexturePair leasedPair2{};
            if (pool.AcquirePair(desc2, &leasedPair2) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 65; goto cleanup; }
            if (pool.QuarantinedPairCount() != 1u || !pool.HasOutstandingLeases()) { suiteRc = 66; goto cleanup; }
            if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) { suiteRc = 67; goto cleanup; }
            if (mock.activeGcHandles() != 4u || mock.liveGpuResources() != 4u || mock.liveNativeObjects() != 4u) {
                suiteRc = 68; goto cleanup;
            }

            // Consumer also leases gen 2, then calls ReleasePair() and Reset() BEFORE retiring leases.
            uint64_t token2 = 0ull;
            if (pool.AcquireLease(leasedPair2.generation, &token2) != Il2CppEyeTexturePoolStatus::Ok || token2 == 0ull) {
                suiteRc = 69; goto cleanup;
            }
            if (pool.ReleasePair() != Il2CppEyeTexturePoolStatus::DeferredInFlight) { suiteRc = 70; goto cleanup; }
            if (pool.QuarantinedPairCount() != 2u || mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) {
                suiteRc = 71; goto cleanup;
            }
            if (pool.Reset() != Il2CppEyeTexturePoolStatus::InFlightLeaseActive) { suiteRc = 72; goto cleanup; }
            if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u || mock.liveGpuResources() != 4u) {
                suiteRc = 73; goto cleanup;
            }

            // Retire token1a -> gen 1 STILL held by token1b (zero Release/DestroyImmediate)!
            if (pool.ReleaseLease(token1a) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 74; goto cleanup; }
            if (pool.QuarantinedPairCount() != 2u || mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) {
                suiteRc = 74; goto cleanup;
            }
            // Duplicate ReleaseLease(token1a) while token1b is active MUST fail closed and MUST NOT retire token1b!
            if (pool.ReleaseLease(token1a) != Il2CppEyeTexturePoolStatus::InvalidArgument) { suiteRc = 75; goto cleanup; }
            if (pool.QuarantinedPairCount() != 2u || mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u ||
                mock.activeGcHandles() != 4u || mock.liveGpuResources() != 4u) {
                suiteRc = 75; goto cleanup;
            }

            // Now retire token1b -> gen 1 is deterministically released while gen 2 stays alive!
            if (pool.ReleaseLease(token1b) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 76; goto cleanup; }
            if (pool.QuarantinedPairCount() != 1u || mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u ||
                mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
                suiteRc = 76; goto cleanup;
            }

            // Retire token2 -> gen 2 is released completely, allowing Reset() to succeed cleanly.
            if (pool.ReleaseLease(token2) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 77; goto cleanup; }
            if (pool.QuarantinedPairCount() != 0u || pool.HasOutstandingLeases() ||
                mock.releaseCalls() != 4u || mock.destroyImmediateCalls() != 4u ||
                mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
                suiteRc = 78; goto cleanup;
            }
            if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 79; goto cleanup; }

            // Quarantine saturation: kMaxQuarantinedPairs leased in quarantine + 1 active leased pair ->
            // next resize fails closed with QuarantineFull without releasing the active pair!
            mock.resetPool(0u);
            if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 80; goto cleanup; }
            uint64_t leasedTokens[Il2CppEyeTexturePool::kMaxQuarantinedPairs + 1u]{};
            for (size_t i = 0u; i <= Il2CppEyeTexturePool::kMaxQuarantinedPairs; ++i) {
                Il2CppEyeTexturePair p{};
                const auto d = MakeDesc(1024 + static_cast<int32_t>(i) * 64, 1024);
                if (pool.AcquirePair(d, &p) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 81; goto cleanup; }
                if (pool.AcquireLease(p.generation, &leasedTokens[i]) != Il2CppEyeTexturePoolStatus::Ok) {
                    suiteRc = 82; goto cleanup;
                }
            }
            Il2CppEyeTexturePair overflowPair{};
            if (pool.AcquirePair(MakeDesc(4096, 4096), &overflowPair) != Il2CppEyeTexturePoolStatus::QuarantineFull) {
                suiteRc = 83; goto cleanup;
            }
            if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) { suiteRc = 84; goto cleanup; }
            for (size_t i = 0u; i <= Il2CppEyeTexturePool::kMaxQuarantinedPairs; ++i) {
                if (pool.ReleaseLease(leasedTokens[i]) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 85; goto cleanup; }
            }
            if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 86; goto cleanup; }
            if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
                suiteRc = 87; goto cleanup;
            }
        }

        // --- 5. Right-eye Create() failure rolls back Left eye with ZERO leaks ---
        mock.resetPool(kFailSecondCreate);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 40; goto cleanup; }
        Il2CppEyeTexturePair failedPair{};
        const auto failSt = pool.AcquirePair(desc1, &failedPair);
        if (failSt != Il2CppEyeTexturePoolStatus::NativePointerUnavailable) { suiteRc = 41; goto cleanup; }
        if (pool.HasActivePair() || pool.Diagnostics().rollbacks != 1u ||
            mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 42; goto cleanup;
        }
        pool.Reset();

        // --- 6. Right-eye null GetNativeTexturePtr() rolls back BOTH created GPU resources ---
        mock.resetPool(kNullSecondGpuPtr);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 43; goto cleanup; }
        if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::NativePointerUnavailable) {
            suiteRc = 44; goto cleanup;
        }
        if (pool.HasActivePair() || mock.activeGcHandles() != 0u ||
            mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 45; goto cleanup;
        }
        pool.Reset();

        // --- 7. Right-eye aliased GPU texture pointer rejected & rolled back cleanly ---
        mock.resetPool(kAliasSecondGpuPtr);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 46; goto cleanup; }
        if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::ValidationFailed) {
            suiteRc = 47; goto cleanup;
        }
        if (pool.HasActivePair() || mock.activeGcHandles() != 0u ||
            mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 48; goto cleanup;
        }
        pool.Reset();

        // A live wrapper can return another eye's GPU pointer on reuse.
        mock.resetPool(0);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok ||
            pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 110; goto cleanup; }
        mock.replaceColor(failedPair.right.managedObject, failedPair.left.nativeTexturePtr);
        if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::Ok ||
            !failedPair.reallocatedThisCall || failedPair.generation != 2u ||
            failedPair.left.nativeTexturePtr == failedPair.right.nativeTexturePtr ||
            mock.liveGpuResources() != 2u || mock.activeGcHandles() != 2u) { suiteRc = 111; goto cleanup; }
        pool.Reset();

        // --- 8. Clamped AA mismatch fails closed during creation (prevents infinite realloc loop) ---
        mock.resetPool(kClampAaTo4);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 49; goto cleanup; }
        if (pool.AcquirePair(MakeDesc(1024, 1024, 8, true), &failedPair) != Il2CppEyeTexturePoolStatus::ValidationFailed) {
            suiteRc = 50; goto cleanup;
        }
        if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 51; goto cleanup;
        }
        pool.Reset();

        // --- 9. Stripped icalls fail closed cleanly ---
        mock.resetPool(kStripInternalCreate);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::MissingExport ||
            pool.IsInitialized() || pool.Diagnostics().hasInternalCreate) {
            suiteRc = 55; goto cleanup;
        }

        mock.resetPool(kStripSetWidthHeight);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::MissingExport ||
            pool.IsInitialized() || pool.Diagnostics().hasSetWidth || pool.Diagnostics().hasSetHeight) {
            suiteRc = 56; goto cleanup;
        }

        // Optional format/sRGB setters stripped: init succeeds, requesting those fields fails closed,
        // while a minimal width/height descriptor still works cleanly!
        mock.resetPool(kStripFormatSetters | kStripSrgbSetter);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 57; goto cleanup; }
        if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::MissingExport) {
            suiteRc = 58; goto cleanup;
        }
        Il2CppEyeTextureDesc minimalDesc{};
        minimalDesc.width = 1024;
        minimalDesc.height = 1024;
        minimalDesc.antiAliasing = 1;
        minimalDesc.configureSrgb = false;
        Il2CppEyeTexturePair minimalPair{};
        if (pool.AcquirePair(minimalDesc, &minimalPair) != Il2CppEyeTexturePoolStatus::Ok) {
            suiteRc = 59; goto cleanup;
        }
        if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 60; goto cleanup; }
        if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 60; goto cleanup;
        }

        // --- 10. Destructor-while-leased custody: intentionally detaches strong GC handles ---
        mock.resetPool(0u);
        const uint32_t gcBeforeDtorTest = mock.activeGcHandles();
        {
            Il2CppEyeTexturePool scopedPool;
            if (scopedPool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 88; goto cleanup; }
            Il2CppEyeTexturePair p1{};
            if (scopedPool.AcquirePair(desc1, &p1) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 89; goto cleanup; }
            uint64_t unprovenToken = 0ull;
            if (scopedPool.AcquireLease(p1.generation, &unprovenToken) != Il2CppEyeTexturePoolStatus::Ok) {
                suiteRc = 90; goto cleanup;
            }
            // Resize to gen 2 (unleased) while gen 1 stays quarantined with unprovenToken.
            Il2CppEyeTexturePair p2{};
            if (scopedPool.AcquirePair(desc2, &p2) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 91; goto cleanup; }
        } // ~Il2CppEyeTexturePool() runs here!
        // Gen 2 (unleased) was released (2 release + 2 destroyImmediate), while Gen 1 (still leased)
        // retained BOTH its 2 strong GC handles AND its 2 GPU/native textures intact!
        if (mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u ||
            mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u ||
            (mock.activeGcHandles() - gcBeforeDtorTest) != 2u) {
            suiteRc = 92; goto cleanup;
        }
        // --- 11. Active RenderTexture guard on teardown ---
        // If an eye RenderTexture is still bound as Unity's RenderTexture.active during
        // teardown, DestroySlot must unbind RenderTexture.active before calling Release().
        mock.resetPool(0u);
        {
            Il2CppEyeTexturePool activePool;
            if (activePool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 93; goto cleanup; }
            Il2CppEyeTexturePair ap{};
            if (activePool.AcquirePair(desc1, &ap) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 94; goto cleanup; }
            void* activeTarget = (expectedAbi == Il2CppRenderTextureAbiMode::Marshalled6000)
                ? ap.left.nativeObjectPtr
                : static_cast<void*>(ap.left.managedObject);
            mock.setActiveRt(activeTarget);
            if (activePool.ReleasePair() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 95; goto cleanup; }
            if (activePool.Diagnostics().clearedActiveTargets != 1u || mock.releasedWhileActiveCount() != 0u) {
                suiteRc = 96; goto cleanup;
            }
            if (activePool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 97; goto cleanup; }
        }
    }
cleanup:
    FreeLibrary(mod);
    return suiteRc;
}

int TestUninitializedPool() {
    Il2CppEyeTexturePool pool;
    Il2CppRuntimeApi uninitApi;
    Il2CppRenderTextureBridge uninitBridge;
    if (pool.Initialize(uninitApi, uninitBridge) != Il2CppEyeTexturePoolStatus::NotInitialized) return 100;
    Il2CppEyeTextureDesc d = MakeDesc(1024, 1024);
    Il2CppEyeTexturePair p{};
    if (pool.AcquirePair(d, nullptr) != Il2CppEyeTexturePoolStatus::InvalidArgument) return 101;
    if (pool.AcquirePair(d, &p) != Il2CppEyeTexturePoolStatus::NotInitialized) return 102;
    return 0;
}

} // namespace

int main() {
    if (const int rc = TestUninitializedPool()) {
        std::fprintf(stderr, "TestUninitializedPool failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppEyeTexturePool2021.dll", Il2CppRenderTextureAbiMode::Direct2018To2023)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppEyeTexturePool6000.dll", Il2CppRenderTextureAbiMode::Marshalled6000)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppEyeTexturePool contract tests passed (Direct 2018-2023 + Marshalled 6000, 1000-frame 0-alloc)\n");
    return 0;
}

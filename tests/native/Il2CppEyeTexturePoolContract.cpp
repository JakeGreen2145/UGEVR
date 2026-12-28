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
    HMODULE mod;
    void (*resetPool)(uint32_t) = Symbol<decltype(resetPool)>(mod, "MockResetPool");
    void (*externalDestroy)(void*) = Symbol<decltype(externalDestroy)>(mod, "MockExternalDestroyRenderTexture");
    void (*replaceColor)(void*, void*) = Symbol<decltype(replaceColor)>(mod, "MockReplaceColor");
    void (*externalReleaseGpu)(void*) = Symbol<decltype(externalReleaseGpu)>(mod, "MockExternalReleaseGpuResource");
    uint32_t (*activeGcHandles)() = Symbol<decltype(activeGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*liveGpuResources)() = Symbol<decltype(liveGpuResources)>(mod, "MockLiveGpuResources");
    uint32_t (*liveNativeObjects)() = Symbol<decltype(liveNativeObjects)>(mod, "MockLiveNativeObjects");
    uint32_t (*releaseCalls)() = Symbol<decltype(releaseCalls)>(mod, "MockReleaseCalls");
    uint32_t (*destroyImmediateCalls)() = Symbol<decltype(destroyImmediateCalls)>(mod, "MockDestroyImmediateCalls");
    uint32_t (*deadIcallCount)() = Symbol<decltype(deadIcallCount)>(mod, "MockDeadIcallCount");
    uint32_t (*uncreatedNativePtrCalls)() = Symbol<decltype(uncreatedNativePtrCalls)>(mod, "MockUncreatedNativePtrCalls");
    void (*setActiveRt)(void*) = Symbol<decltype(setActiveRt)>(mod, "MockSetActiveRenderTexture");
    uint32_t (*releasedWhileActiveCount)() = Symbol<decltype(releasedWhileActiveCount)>(mod, "MockReleasedWhileActiveCount");
};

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

int RunAbiSuite(HMODULE mod, bool isUnity6000) {
    const auto expectedAbi = isUnity6000 ? Il2CppRenderTextureAbiMode::Marshalled6000 : Il2CppRenderTextureAbiMode::Direct2018To2023;
    const char* dllName = isUnity6000 ? "Unity 6000" : "Direct";
    MockApi mock{mod};

    // --- 1. Full allocation, steady-state reuse, resize reallocation, and teardown ---
    mock.resetPool(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { return 3; }

    Il2CppRenderTextureBridge rtBridge;
    if (rtBridge.Initialize(api) != Il2CppRuntimeStatus::Ok || rtBridge.AbiMode() != expectedAbi) {
        return 4;
    }

    Il2CppEyeTexturePool pool;
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 5; }
    if (!pool.IsInitialized() || pool.Diagnostics().abiMode != expectedAbi) { return 6; }

    // Invalid descriptors fail closed without allocating anything.
    {
        Il2CppEyeTexturePair pair{};
        Il2CppEyeTextureDesc bad = MakeDesc(0, 1024);
        if (pool.AcquirePair(bad, &pair) != Il2CppEyeTexturePoolStatus::InvalidArgument) { return 7; }
        bad = MakeDesc(1024, 1024, 3); // invalid AA
        if (pool.AcquirePair(bad, &pair) != Il2CppEyeTexturePoolStatus::InvalidArgument) { return 8; }
        if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u) { return 9; }
    }

    const Il2CppEyeTextureDesc desc1 = MakeDesc(2048, 2048, 1, true);
    Il2CppEyeTexturePair pair1{};
    if (pool.AcquirePair(desc1, &pair1) != Il2CppEyeTexturePoolStatus::Ok) { return 10; }
    if (!pair1.reallocatedThisCall || pair1.generation != 1u) { return 11; }
    if (!pair1.left.managedObject || !pair1.right.managedObject ||
        pair1.left.managedObject == pair1.right.managedObject ||
        !pair1.left.nativeTexturePtr || !pair1.right.nativeTexturePtr ||
        pair1.left.nativeTexturePtr == pair1.right.nativeTexturePtr) { return 12; }
    if (pair1.left.width != 2048 || pair1.left.height != 2048 ||
        pair1.right.width != 2048 || pair1.right.height != 2048 ||
        !pair1.left.srgb || !pair1.right.srgb ||
        pair1.left.graphicsFormat != 8 || pair1.right.depthStencilFormat != 94) { return 13; }
    if (mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
        return 14;
    }

    // --- 2. 1,000-frame steady-state 0-allocation reuse ---
    CheckAllocationProbe();

    {
        Il2CppEyeTexturePair pair{};
        auto scaled = MakeDesc(4096, 4096, 2);
        if (Il2CppEyeTexturePool::ApplyScale(scaled, 1.01f) ||
            !Il2CppEyeTexturePool::ApplyScale(scaled, 0.51f) || scaled.width != 2048 ||
            pool.AcquirePair(scaled, &pair, true) != Il2CppEyeTexturePoolStatus::ScaledBudgetExceeded) {
            return 80;
        }
    }

    g_allocCount.store(0u, std::memory_order_relaxed);
    g_countAllocs.store(true, std::memory_order_release);
    Il2CppEyeTexturePair reusePair{};
    for (int frame = 0; frame < 1000; ++frame) {
        if (pool.AcquirePair(desc1, &reusePair) != Il2CppEyeTexturePoolStatus::Ok ||
            reusePair.reallocatedThisCall || reusePair.generation != 1u ||
            reusePair.left.nativeTexturePtr != pair1.left.nativeTexturePtr ||
            reusePair.right.nativeTexturePtr != pair1.right.nativeTexturePtr) {
            g_countAllocs.store(false, std::memory_order_release);
            return 16;
        }
        // Exercise GPU consumer lease acquire + retirement every steady-state frame (0-alloc!).
        uint64_t frameLeaseToken = 0ull;
        if (pool.AcquireLease(reusePair.generation, &frameLeaseToken) != Il2CppEyeTexturePoolStatus::Ok ||
            frameLeaseToken == 0ull ||
            pool.ReleaseLease(frameLeaseToken) != Il2CppEyeTexturePoolStatus::Ok) {
            g_countAllocs.store(false, std::memory_order_release);
            return 16;
        }
    }
    g_countAllocs.store(false, std::memory_order_release);
    if (g_allocCount.load(std::memory_order_acquire) != 0u) {
        std::fprintf(stderr, "%s steady-state 1000 frames allocated %llu times\n",
                     dllName, static_cast<unsigned long long>(g_allocCount.load()));
        return 17;
    }
    if (pool.Diagnostics().steadyStateReuses != 1000u) { return 18; }

    // --- 3. Resize / format / AA / sRGB change triggers clean release + reallocation ---
    const Il2CppEyeTextureDesc desc2 = MakeDesc(2448, 2448, 4, false);
    Il2CppEyeTexturePair pair2{};
    if (pool.AcquirePair(desc2, &pair2) != Il2CppEyeTexturePoolStatus::Ok) { return 20; }
    if (!pair2.reallocatedThisCall || !pair2.recoveredFromConfigChange || pair2.generation != 2u) {
        return 21;
    }
    if (pair2.left.width != 2448 || pair2.right.height != 2448 ||
        pair2.left.antiAliasing != 4 || pair2.left.srgb) { return 22; }
    if (pair2.left.managedObject == pair1.left.managedObject ||
        pair2.left.nativeTexturePtr == pair1.left.nativeTexturePtr) { return 23; }
    // Old 2 targets deterministically released + destroyed -> STILL exactly 2 active GC handles & GPU textures!
    if (mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
        return 24;
    }
    if (mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u) { return 25; }

    // --- 4. Mid-session external target destruction recovery (zero icalls on dead object) ---
    mock.externalDestroy(pair2.left.managedObject);
    Il2CppEyeTexturePair pair3{};
    if (pool.AcquirePair(desc2, &pair3) != Il2CppEyeTexturePoolStatus::Ok) { return 30; }
    if (!pair3.reallocatedThisCall || !pair3.recoveredFromDestruction || pair3.generation != 3u) {
        return 31;
    }
    if (mock.deadIcallCount() != 0u) { return 32; }
    if (mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
        return 33;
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
            return 33;
        }
    }
    Il2CppEyeTexturePair pair4{};
    if (pool.AcquirePair(desc2, &pair4) != Il2CppEyeTexturePoolStatus::Ok) { return 34; }
    if (!pair4.reallocatedThisCall || !pair4.recoveredFromDestruction || pair4.generation != 4u) {
        return 35;
    }
    if (mock.uncreatedNativePtrCalls() != 0u ||
        mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
        return 36;
    }

    // Teardown releases everything cleanly.
    if (pool.ReleasePair() != Il2CppEyeTexturePoolStatus::Ok) { return 37; }
    if (pool.HasActivePair() || mock.activeGcHandles() != 0u ||
        mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
        return 37;
    }
    if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { return 37; }

    // --- 4b. GPU-work retirement & unique lease-token quarantine across resize and teardown ---
    {
        mock.resetPool(0u);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 61; }

        // Two independent consumers borrow gen 1 with unique monotonic lease tokens.
        Il2CppEyeTexturePair leasedPair1{};
        if (pool.AcquirePair(desc1, &leasedPair1) != Il2CppEyeTexturePoolStatus::Ok) { return 62; }
        uint64_t token1a = 0ull;
        uint64_t token1b = 0ull;
        if (pool.AcquireLease(leasedPair1.generation, &token1a) != Il2CppEyeTexturePoolStatus::Ok ||
            pool.AcquireLease(leasedPair1.generation, &token1b) != Il2CppEyeTexturePoolStatus::Ok ||
            token1a == 0ull || token1b == 0ull || token1a == token1b) {
            return 63;
        }
        // Wrong generation or null output token must fail closed.
        uint64_t badTok = 0ull;
        if (pool.AcquireLease(leasedPair1.generation + 99u, &badTok) != Il2CppEyeTexturePoolStatus::InvalidArgument ||
            pool.AcquireLease(leasedPair1.generation, nullptr) != Il2CppEyeTexturePoolStatus::InvalidArgument) {
            return 64;
        }

        // Resize while gen 1 has 2 in-flight leases -> gen 1 moves to quarantine with ZERO Release/DestroyImmediate!
        Il2CppEyeTexturePair leasedPair2{};
        if (pool.AcquirePair(desc2, &leasedPair2) != Il2CppEyeTexturePoolStatus::Ok) { return 65; }
        if (pool.QuarantinedPairCount() != 1u || !pool.HasOutstandingLeases()) { return 66; }
        if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) { return 67; }
        if (mock.activeGcHandles() != 4u || mock.liveGpuResources() != 4u || mock.liveNativeObjects() != 4u) {
            return 68;
        }

        // Consumer also leases gen 2, then calls ReleasePair() and Reset() BEFORE retiring leases.
        uint64_t token2 = 0ull;
        if (pool.AcquireLease(leasedPair2.generation, &token2) != Il2CppEyeTexturePoolStatus::Ok || token2 == 0ull) {
            return 69;
        }
        if (pool.ReleasePair() != Il2CppEyeTexturePoolStatus::DeferredInFlight) { return 70; }
        if (pool.QuarantinedPairCount() != 2u || mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) {
            return 71;
        }
        if (pool.Reset() != Il2CppEyeTexturePoolStatus::InFlightLeaseActive) { return 72; }
        if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u || mock.liveGpuResources() != 4u) {
            return 73;
        }

        // Retire token1a -> gen 1 STILL held by token1b (zero Release/DestroyImmediate)!
        if (pool.ReleaseLease(token1a) != Il2CppEyeTexturePoolStatus::Ok) { return 74; }
        if (pool.QuarantinedPairCount() != 2u || mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) {
            return 74;
        }
        // Duplicate ReleaseLease(token1a) while token1b is active MUST fail closed and MUST NOT retire token1b!
        if (pool.ReleaseLease(token1a) != Il2CppEyeTexturePoolStatus::InvalidArgument) { return 75; }
        if (pool.QuarantinedPairCount() != 2u || mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u ||
            mock.activeGcHandles() != 4u || mock.liveGpuResources() != 4u) {
            return 75;
        }

        // Now retire token1b -> gen 1 is deterministically released while gen 2 stays alive!
        if (pool.ReleaseLease(token1b) != Il2CppEyeTexturePoolStatus::Ok) { return 76; }
        if (pool.QuarantinedPairCount() != 1u || mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u ||
            mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
            return 76;
        }

        // Retire token2 -> gen 2 is released completely, allowing Reset() to succeed cleanly.
        if (pool.ReleaseLease(token2) != Il2CppEyeTexturePoolStatus::Ok) { return 77; }
        if (pool.QuarantinedPairCount() != 0u || pool.HasOutstandingLeases() ||
            mock.releaseCalls() != 4u || mock.destroyImmediateCalls() != 4u ||
            mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            return 78;
        }
        if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { return 79; }

        // Quarantine saturation: kMaxQuarantinedPairs leased in quarantine + 1 active leased pair ->
        // next resize fails closed with QuarantineFull without releasing the active pair!
        mock.resetPool(0u);
        if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 80; }
        uint64_t leasedTokens[Il2CppEyeTexturePool::kMaxQuarantinedPairs + 1u]{};
        for (size_t i = 0u; i <= Il2CppEyeTexturePool::kMaxQuarantinedPairs; ++i) {
            Il2CppEyeTexturePair p{};
            const auto d = MakeDesc(1024 + static_cast<int32_t>(i) * 64, 1024);
            if (pool.AcquirePair(d, &p) != Il2CppEyeTexturePoolStatus::Ok) { return 81; }
            if (pool.AcquireLease(p.generation, &leasedTokens[i]) != Il2CppEyeTexturePoolStatus::Ok) {
                return 82;
            }
        }
        Il2CppEyeTexturePair overflowPair{};
        if (pool.AcquirePair(MakeDesc(4096, 4096), &overflowPair) != Il2CppEyeTexturePoolStatus::QuarantineFull) {
            return 83;
        }
        if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) { return 84; }
        for (size_t i = 0u; i <= Il2CppEyeTexturePool::kMaxQuarantinedPairs; ++i) {
            if (pool.ReleaseLease(leasedTokens[i]) != Il2CppEyeTexturePoolStatus::Ok) { return 85; }
        }
        if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { return 86; }
        if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            return 87;
        }
    }

    // --- 5. Right-eye Create() failure rolls back Left eye with ZERO leaks ---
    mock.resetPool(kFailSecondCreate);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 40; }
    Il2CppEyeTexturePair failedPair{};
    const auto failSt = pool.AcquirePair(desc1, &failedPair);
    if (failSt != Il2CppEyeTexturePoolStatus::NativePointerUnavailable) { return 41; }
    if (pool.HasActivePair() || pool.Diagnostics().rollbacks != 1u ||
        mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
        return 42;
    }
    pool.Reset();

    // --- 6. Right-eye null GetNativeTexturePtr() rolls back BOTH created GPU resources ---
    mock.resetPool(kNullSecondGpuPtr);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 43; }
    if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::NativePointerUnavailable) {
        return 44;
    }
    if (pool.HasActivePair() || mock.activeGcHandles() != 0u ||
        mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
        return 45;
    }
    pool.Reset();

    // --- 7. Right-eye aliased GPU texture pointer rejected & rolled back cleanly ---
    mock.resetPool(kAliasSecondGpuPtr);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 46; }
    if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::ValidationFailed) {
        return 47;
    }
    if (pool.HasActivePair() || mock.activeGcHandles() != 0u ||
        mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
        return 48;
    }
    pool.Reset();

    // A live wrapper can return another eye's GPU pointer on reuse.
    mock.resetPool(0);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok ||
        pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::Ok) { return 110; }
    mock.replaceColor(failedPair.right.managedObject, failedPair.left.nativeTexturePtr);
    if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::Ok ||
        !failedPair.reallocatedThisCall || failedPair.generation != 2u ||
        failedPair.left.nativeTexturePtr == failedPair.right.nativeTexturePtr ||
        mock.liveGpuResources() != 2u || mock.activeGcHandles() != 2u) { return 111; }
    pool.Reset();

    // --- 8. Clamped AA mismatch fails closed during creation (prevents infinite realloc loop) ---
    mock.resetPool(kClampAaTo4);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 49; }
    if (pool.AcquirePair(MakeDesc(1024, 1024, 8, true), &failedPair) != Il2CppEyeTexturePoolStatus::ValidationFailed) {
        return 50;
    }
    if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
        return 51;
    }
    pool.Reset();

    // --- 9. Stripped icalls fail closed cleanly ---
    mock.resetPool(kStripInternalCreate);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::MissingExport ||
        pool.IsInitialized() || pool.Diagnostics().hasInternalCreate) {
        return 55;
    }

    mock.resetPool(kStripSetWidthHeight);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::MissingExport ||
        pool.IsInitialized() || pool.Diagnostics().hasSetWidth || pool.Diagnostics().hasSetHeight) {
        return 56;
    }

    // Optional format/sRGB setters stripped: init succeeds, requesting those fields fails closed,
    // while a minimal width/height descriptor still works cleanly!
    mock.resetPool(kStripFormatSetters | kStripSrgbSetter);
    if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 57; }
    if (pool.AcquirePair(desc1, &failedPair) != Il2CppEyeTexturePoolStatus::MissingExport) {
        return 58;
    }
    Il2CppEyeTextureDesc minimalDesc{};
    minimalDesc.width = 1024;
    minimalDesc.height = 1024;
    minimalDesc.antiAliasing = 1;
    minimalDesc.configureSrgb = false;
    Il2CppEyeTexturePair minimalPair{};
    if (pool.AcquirePair(minimalDesc, &minimalPair) != Il2CppEyeTexturePoolStatus::Ok) {
        return 59;
    }
    if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { return 60; }
    if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
        return 60;
    }

    // --- 10. Destructor-while-leased custody: intentionally detaches strong GC handles ---
    mock.resetPool(0u);
    const uint32_t gcBeforeDtorTest = mock.activeGcHandles();
    {
        Il2CppEyeTexturePool scopedPool;
        if (scopedPool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 88; }
        Il2CppEyeTexturePair p1{};
        if (scopedPool.AcquirePair(desc1, &p1) != Il2CppEyeTexturePoolStatus::Ok) { return 89; }
        uint64_t unprovenToken = 0ull;
        if (scopedPool.AcquireLease(p1.generation, &unprovenToken) != Il2CppEyeTexturePoolStatus::Ok) {
            return 90;
        }
        // Resize to gen 2 (unleased) while gen 1 stays quarantined with unprovenToken.
        Il2CppEyeTexturePair p2{};
        if (scopedPool.AcquirePair(desc2, &p2) != Il2CppEyeTexturePoolStatus::Ok) { return 91; }
    } // ~Il2CppEyeTexturePool() runs here!
    // Gen 2 (unleased) was released (2 release + 2 destroyImmediate), while Gen 1 (still leased)
    // retained BOTH its 2 strong GC handles AND its 2 GPU/native textures intact!
    if (mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u ||
        mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u ||
        (mock.activeGcHandles() - gcBeforeDtorTest) != 2u) {
        return 92;
    }
    // --- 11. Active RenderTexture guard on teardown ---
    // If an eye RenderTexture is still bound as Unity's RenderTexture.active during
    // teardown, DestroySlot must unbind RenderTexture.active before calling Release().
    mock.resetPool(0u);
    {
        Il2CppEyeTexturePool activePool;
        if (activePool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { return 93; }
        Il2CppEyeTexturePair ap{};
        if (activePool.AcquirePair(desc1, &ap) != Il2CppEyeTexturePoolStatus::Ok) { return 94; }
        void* activeTarget = (expectedAbi == Il2CppRenderTextureAbiMode::Marshalled6000)
            ? ap.left.nativeObjectPtr
            : static_cast<void*>(ap.left.managedObject);
        mock.setActiveRt(activeTarget);
        if (activePool.ReleasePair() != Il2CppEyeTexturePoolStatus::Ok) { return 95; }
        if (activePool.Diagnostics().clearedActiveTargets != 1u || mock.releasedWhileActiveCount() != 0u) {
            return 96;
        }
        if (activePool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { return 97; }
    }
    return 0;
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

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, RunAbiSuite, TestUninitializedPool);
}

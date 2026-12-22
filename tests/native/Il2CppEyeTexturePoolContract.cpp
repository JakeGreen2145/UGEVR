// Native contract tests for Il2CppEyeTexturePool composing Il2CppRuntimeApi +
// Il2CppRenderTextureBridge across Unity 2018-2023 direct and Unity 6000 _Injected ABIs.
#include "../../src/Il2CppEyeTexturePool.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <new>

namespace {

std::atomic<bool> g_trackAllocations{false};
std::atomic<uint64_t> g_allocationCount{0u};

} // namespace

void* operator new(std::size_t size) {
    if (g_trackAllocations.load(std::memory_order_relaxed)) {
        g_allocationCount.fetch_add(1u, std::memory_order_relaxed);
    }
    void* p = std::malloc(size ? size : 1u);
    if (!p) throw std::bad_alloc();
    return p;
}

void operator delete(void* p) noexcept {
    std::free(p);
}

void operator delete(void* p, std::size_t) noexcept {
    std::free(p);
}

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
    void (*externalReleaseGpu)(void*) = nullptr;
    uint32_t (*activeGcHandles)() = nullptr;
    uint32_t (*liveGpuResources)() = nullptr;
    uint32_t (*liveNativeObjects)() = nullptr;
    uint32_t (*releaseCalls)() = nullptr;
    uint32_t (*destroyImmediateCalls)() = nullptr;
    uint32_t (*deadIcallCount)() = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetPool = reinterpret_cast<decltype(m.resetPool)>(load("MockResetPool"));
    m.externalDestroy = reinterpret_cast<decltype(m.externalDestroy)>(load("MockExternalDestroyRenderTexture"));
    m.externalReleaseGpu = reinterpret_cast<decltype(m.externalReleaseGpu)>(load("MockExternalReleaseGpuResource"));
    m.activeGcHandles = reinterpret_cast<decltype(m.activeGcHandles)>(load("MockActiveGcHandles"));
    m.liveGpuResources = reinterpret_cast<decltype(m.liveGpuResources)>(load("MockLiveGpuResources"));
    m.liveNativeObjects = reinterpret_cast<decltype(m.liveNativeObjects)>(load("MockLiveNativeObjects"));
    m.releaseCalls = reinterpret_cast<decltype(m.releaseCalls)>(load("MockReleaseCalls"));
    m.destroyImmediateCalls = reinterpret_cast<decltype(m.destroyImmediateCalls)>(load("MockDestroyImmediateCalls"));
    m.deadIcallCount = reinterpret_cast<decltype(m.deadIcallCount)>(load("MockDeadIcallCount"));
    return m.resetPool && m.externalDestroy && m.externalReleaseGpu &&
           m.activeGcHandles && m.liveGpuResources && m.liveNativeObjects &&
           m.releaseCalls && m.destroyImmediateCalls && m.deadIcallCount;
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
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(7);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { suiteRc = 15; goto cleanup; }

        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        Il2CppEyeTexturePair reusePair{};
        for (int frame = 0; frame < 1000; ++frame) {
            if (pool.AcquirePair(desc1, &reusePair) != Il2CppEyeTexturePoolStatus::Ok ||
                reusePair.reallocatedThisCall || reusePair.generation != 1u ||
                reusePair.left.nativeTexturePtr != pair1.left.nativeTexturePtr ||
                reusePair.right.nativeTexturePtr != pair1.right.nativeTexturePtr) {
                g_trackAllocations.store(false, std::memory_order_release);
                suiteRc = 16; goto cleanup;
            }
            // Exercise GPU consumer lease acquire + retirement every steady-state frame (0-alloc!).
            if (pool.AcquireLease(reusePair.generation) != Il2CppEyeTexturePoolStatus::Ok ||
                pool.ReleaseLease(reusePair.generation) != Il2CppEyeTexturePoolStatus::Ok) {
                g_trackAllocations.store(false, std::memory_order_release);
                suiteRc = 16; goto cleanup;
            }
        }
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "%s steady-state 1000 frames allocated %llu times\n",
                         dllName, static_cast<unsigned long long>(g_allocationCount.load()));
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

        // Also test mid-session external GPU Release() (device reset: m_CachedPtr still live, IsCreated == false)
        mock.externalReleaseGpu(pair3.right.managedObject);
        Il2CppEyeTexturePair pair4{};
        if (pool.AcquirePair(desc2, &pair4) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 34; goto cleanup; }
        if (!pair4.reallocatedThisCall || !pair4.recoveredFromDestruction || pair4.generation != 4u) {
            suiteRc = 35; goto cleanup;
        }
        if (mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
            suiteRc = 36; goto cleanup;
        }

        // Teardown releases everything cleanly.
        if (pool.ReleasePair() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 37; goto cleanup; }
        if (pool.HasActivePair() || mock.activeGcHandles() != 0u ||
            mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 37; goto cleanup;
        }
        if (pool.Reset() != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 37; goto cleanup; }

        // --- 4b. GPU-work retirement & lease quarantine across resize and teardown ---
        {
            mock.resetPool(0u);
            if (pool.Initialize(api, rtBridge) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 61; goto cleanup; }

            // Consumer acquires gen 1 and holds an in-flight GPU lease.
            Il2CppEyeTexturePair leasedPair1{};
            if (pool.AcquirePair(desc1, &leasedPair1) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 62; goto cleanup; }
            if (pool.AcquireLease(leasedPair1.generation) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 63; goto cleanup; }
            // Wrong generation lease must fail closed.
            if (pool.AcquireLease(leasedPair1.generation + 99u) != Il2CppEyeTexturePoolStatus::InvalidArgument) {
                suiteRc = 64; goto cleanup;
            }

            // Resize while gen 1 is STILL in-flight -> gen 1 MUST move to quarantine with ZERO Release/DestroyImmediate!
            Il2CppEyeTexturePair leasedPair2{};
            if (pool.AcquirePair(desc2, &leasedPair2) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 65; goto cleanup; }
            if (pool.QuarantinedPairCount() != 1u || !pool.HasOutstandingLeases()) { suiteRc = 66; goto cleanup; }
            if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) { suiteRc = 67; goto cleanup; }
            if (mock.activeGcHandles() != 4u || mock.liveGpuResources() != 4u || mock.liveNativeObjects() != 4u) {
                suiteRc = 68; goto cleanup;
            }

            // Consumer also leases gen 2, then calls ReleasePair() and Reset() BEFORE retiring leases.
            if (pool.AcquireLease(leasedPair2.generation) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 69; goto cleanup; }
            if (pool.ReleasePair() != Il2CppEyeTexturePoolStatus::DeferredInFlight) { suiteRc = 70; goto cleanup; }
            if (pool.QuarantinedPairCount() != 2u || mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) {
                suiteRc = 71; goto cleanup;
            }
            if (pool.Reset() != Il2CppEyeTexturePoolStatus::InFlightLeaseActive) { suiteRc = 72; goto cleanup; }
            if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u || mock.liveGpuResources() != 4u) {
                suiteRc = 73; goto cleanup;
            }

            // Retiring gen 1 deterministically releases ONLY gen 1 while gen 2 stays alive.
            if (pool.ReleaseLease(leasedPair1.generation) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 74; goto cleanup; }
            if (pool.QuarantinedPairCount() != 1u || mock.releaseCalls() != 2u || mock.destroyImmediateCalls() != 2u ||
                mock.activeGcHandles() != 2u || mock.liveGpuResources() != 2u || mock.liveNativeObjects() != 2u) {
                suiteRc = 75; goto cleanup;
            }
            // Double-retiring gen 1 must fail closed.
            if (pool.ReleaseLease(leasedPair1.generation) != Il2CppEyeTexturePoolStatus::InvalidArgument) {
                suiteRc = 76; goto cleanup;
            }

            // Retiring gen 2 releases gen 2 completely, allowing Reset() to succeed cleanly.
            if (pool.ReleaseLease(leasedPair2.generation) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 77; goto cleanup; }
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
            uint32_t leasedGens[Il2CppEyeTexturePool::kMaxQuarantinedPairs + 1u]{};
            for (size_t i = 0u; i <= Il2CppEyeTexturePool::kMaxQuarantinedPairs; ++i) {
                Il2CppEyeTexturePair p{};
                const auto d = MakeDesc(1024 + static_cast<int32_t>(i) * 64, 1024);
                if (pool.AcquirePair(d, &p) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 81; goto cleanup; }
                if (pool.AcquireLease(p.generation) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 82; goto cleanup; }
                leasedGens[i] = p.generation;
            }
            Il2CppEyeTexturePair overflowPair{};
            if (pool.AcquirePair(MakeDesc(4096, 4096), &overflowPair) != Il2CppEyeTexturePoolStatus::QuarantineFull) {
                suiteRc = 83; goto cleanup;
            }
            if (mock.releaseCalls() != 0u || mock.destroyImmediateCalls() != 0u) { suiteRc = 84; goto cleanup; }
            for (size_t i = 0u; i <= Il2CppEyeTexturePool::kMaxQuarantinedPairs; ++i) {
                if (pool.ReleaseLease(leasedGens[i]) != Il2CppEyeTexturePoolStatus::Ok) { suiteRc = 85; goto cleanup; }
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
        pool.Reset();
        if (mock.activeGcHandles() != 0u || mock.liveGpuResources() != 0u || mock.liveNativeObjects() != 0u) {
            suiteRc = 60; goto cleanup;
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

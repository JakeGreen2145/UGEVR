// Native contract tests for Il2CppSrpDiscovery across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs: Built-in / URP / LWRP / HDRP / Custom SRP,
// pipeline swaps, destroyed & PAGE_NOACCESS asset safety, stripped fallbacks, and
// 1,000-frame zero-allocation steady-state polling.
#include "../../src/Il2CppSrpDiscovery.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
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

void operator delete(void* p) noexcept { std::free(p); }
void operator delete(void* p, std::size_t) noexcept { std::free(p); }

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripGraphicsCurrent = 1u << 1;
constexpr uint32_t kStripQualityAndDefault = 1u << 2;
constexpr uint32_t kStripManagerIcall = 1u << 3;
constexpr uint32_t kStripManagerStaticField = 1u << 4;
constexpr uint32_t kStripGraphicsDefault = 1u << 5;

struct MockApi {
    void (*resetState)(uint32_t) = nullptr;
    Il2CppObject* (*marshalNative)(void*, void*) = nullptr;
    void (*setGraphicsCurrent)(void*) = nullptr;
    void (*setQualityPipeline)(void*) = nullptr;
    void (*setGraphicsDefault)(void*) = nullptr;
    void (*setManagerIcall)(void*) = nullptr;
    void (*setManagerStaticField)(void*) = nullptr;
    void* (*getUrpLow)(uint8_t) = nullptr;
    void* (*getUrpHigh)(uint8_t) = nullptr;
    void* (*getUrpSub)(uint8_t) = nullptr;
    void* (*getLwrp)(uint8_t) = nullptr;
    void* (*getHdrp)(uint8_t) = nullptr;
    void* (*getCustom)(uint8_t) = nullptr;
    void* (*getDestroyed)() = nullptr;
    void* (*getWrongCam)(uint8_t) = nullptr;
    void* (*getUrpInstance)() = nullptr;
    void* (*getHdrpInstance)() = nullptr;
    void* (*getCustomInstance)() = nullptr;
    uint32_t (*classMetadataWalkCalls)() = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetState = reinterpret_cast<decltype(m.resetState)>(load("MockResetState"));
    m.marshalNative = reinterpret_cast<decltype(m.marshalNative)>(load("MockMarshalNativeToManaged"));
    m.setGraphicsCurrent = reinterpret_cast<decltype(m.setGraphicsCurrent)>(load("MockSetGraphicsCurrent"));
    m.setQualityPipeline = reinterpret_cast<decltype(m.setQualityPipeline)>(load("MockSetQualityPipeline"));
    m.setGraphicsDefault = reinterpret_cast<decltype(m.setGraphicsDefault)>(load("MockSetGraphicsDefault"));
    m.setManagerIcall = reinterpret_cast<decltype(m.setManagerIcall)>(load("MockSetManagerIcall"));
    m.setManagerStaticField = reinterpret_cast<decltype(m.setManagerStaticField)>(load("MockSetManagerStaticField"));
    m.getUrpLow = reinterpret_cast<decltype(m.getUrpLow)>(load("MockGetUrpLowAsset"));
    m.getUrpHigh = reinterpret_cast<decltype(m.getUrpHigh)>(load("MockGetUrpHighAsset"));
    m.getUrpSub = reinterpret_cast<decltype(m.getUrpSub)>(load("MockGetUrpSubAsset"));
    m.getLwrp = reinterpret_cast<decltype(m.getLwrp)>(load("MockGetLwrpAsset"));
    m.getHdrp = reinterpret_cast<decltype(m.getHdrp)>(load("MockGetHdrpAsset"));
    m.getCustom = reinterpret_cast<decltype(m.getCustom)>(load("MockGetCustomAsset"));
    m.getDestroyed = reinterpret_cast<decltype(m.getDestroyed)>(load("MockGetDestroyedAsset"));
    m.getWrongCam = reinterpret_cast<decltype(m.getWrongCam)>(load("MockGetWrongCameraObj"));
    m.getUrpInstance = reinterpret_cast<decltype(m.getUrpInstance)>(load("MockGetUrpInstance"));
    m.getHdrpInstance = reinterpret_cast<decltype(m.getHdrpInstance)>(load("MockGetHdrpInstance"));
    m.getCustomInstance = reinterpret_cast<decltype(m.getCustomInstance)>(load("MockGetCustomInstance"));
    m.classMetadataWalkCalls = reinterpret_cast<decltype(m.classMetadataWalkCalls)>(load("MockClassMetadataWalkCalls"));
    return m.resetState && m.marshalNative && m.setGraphicsCurrent && m.setQualityPipeline &&
           m.setGraphicsDefault && m.setManagerIcall && m.setManagerStaticField &&
           m.getUrpLow && m.getUrpHigh && m.getUrpSub && m.getLwrp && m.getHdrp &&
           m.getCustom && m.getDestroyed && m.getWrongCam && m.getUrpInstance &&
           m.getHdrpInstance && m.getCustomInstance && m.classMetadataWalkCalls;
}

int RunAbiSuite(const char* dllName, Il2CppSrpAbiMode expectedAbi) {
    const uint8_t wantNative = (expectedAbi == Il2CppSrpAbiMode::Marshalled6000) ? 1u : 0u;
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
        mock.resetState(0u);
        Il2CppRuntimeApi api;
        if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { suiteRc = 3; goto cleanup; }

        Il2CppSrpDiscovery disc;
        if (disc.Initialize(api, wantNative ? mock.marshalNative : nullptr, nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
            suiteRc = 4; goto cleanup;
        }
        if (!disc.IsInitialized() || disc.AbiMode() != expectedAbi ||
            disc.Diagnostics().resolvedSourceCount != 5u) {
            suiteRc = 5; goto cleanup;
        }

        // --- 1. Built-In detection (all sources return nullptr) ---
        Il2CppSrpInfo info{};
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { suiteRc = 10; goto cleanup; }
        if (info.kind != Il2CppSrpKind::BuiltIn || !info.changed || info.pipelineGeneration != 1u) {
            suiteRc = 11; goto cleanup;
        }
        // Steady-state Built-in poll reports changed == false and same generation.
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
            info.kind != Il2CppSrpKind::BuiltIn || info.changed || info.pipelineGeneration != 1u) {
            suiteRc = 12; goto cleanup;
        }

        // --- 2. Built-In -> URP -> URP (different quality asset) -> Subclass URP -> LWRP -> HDRP -> Custom SRP swaps ---
        mock.setGraphicsCurrent(mock.getUrpLow(wantNative));
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { suiteRc = 15; goto cleanup; }
        if (info.kind != Il2CppSrpKind::URP || !info.changed || info.pipelineGeneration != 2u ||
            info.isLightweightLegacyUrp || info.isCustomSubclassOfStandardSrp ||
            std::strcmp(info.className, "UniversalRenderPipelineAsset") != 0) {
            suiteRc = 16; goto cleanup;
        }

        // Swap to a DIFFERENT URP quality asset (same kind & class, different native pointer) -> MUST detect swap!
        mock.setGraphicsCurrent(mock.getUrpHigh(wantNative));
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { suiteRc = 17; goto cleanup; }
        if (info.kind != Il2CppSrpKind::URP || !info.changed || info.pipelineGeneration != 3u) {
            suiteRc = 18; goto cleanup;
        }

        // Game subclass of UniversalRenderPipelineAsset -> classified as URP with isCustomSubclassOfStandardSrp=true!
        mock.setGraphicsCurrent(mock.getUrpSub(wantNative));
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { suiteRc = 19; goto cleanup; }
        if (info.kind != Il2CppSrpKind::URP || !info.changed || info.pipelineGeneration != 4u ||
            !info.isCustomSubclassOfStandardSrp || std::strcmp(info.className, "GameUrpAsset") != 0) {
            suiteRc = 20; goto cleanup;
        }

        // Legacy LWRP asset -> classified as URP with isLightweightLegacyUrp=true!
        mock.setGraphicsCurrent(mock.getLwrp(wantNative));
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { suiteRc = 21; goto cleanup; }
        if (info.kind != Il2CppSrpKind::URP || !info.isLightweightLegacyUrp || info.pipelineGeneration != 5u) {
            suiteRc = 22; goto cleanup;
        }

        // HDRP asset
        mock.setGraphicsCurrent(mock.getHdrp(wantNative));
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { suiteRc = 23; goto cleanup; }
        if (info.kind != Il2CppSrpKind::HDRP || !info.changed || info.pipelineGeneration != 6u ||
            std::strcmp(info.className, "HDRenderPipelineAsset") != 0) {
            suiteRc = 24; goto cleanup;
        }

        // Custom SRP asset
        mock.setGraphicsCurrent(mock.getCustom(wantNative));
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { suiteRc = 25; goto cleanup; }
        if (info.kind != Il2CppSrpKind::CustomSrp || !info.changed || info.pipelineGeneration != 7u ||
            std::strcmp(info.classNamespace, "Studio.CustomRender") != 0 ||
            std::strcmp(info.className, "MyCustomPipelineAsset") != 0) {
            suiteRc = 26; goto cleanup;
        }

        // --- 3. 1,000-frame steady-state 0-allocation polling verification ---
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(99);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { suiteRc = 27; goto cleanup; }

        const uint32_t walksBeforeSteady = mock.classMetadataWalkCalls();
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        for (int frame = 0; frame < 1000; ++frame) {
            if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
                info.kind != Il2CppSrpKind::CustomSrp || info.changed || info.pipelineGeneration != 7u) {
                g_trackAllocations.store(false, std::memory_order_release);
                suiteRc = 28; goto cleanup;
            }
        }
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "%s steady-state 1000 polls allocated %llu times\n",
                         dllName, static_cast<unsigned long long>(g_allocationCount.load()));
            suiteRc = 29; goto cleanup;
        }
        if (mock.classMetadataWalkCalls() != walksBeforeSteady) {
            std::fprintf(stderr, "%s steady-state 1000 polls performed %u unexpected class-metadata walks\n",
                         dllName, mock.classMetadataWalkCalls() - walksBeforeSteady);
            suiteRc = 31; goto cleanup;
        }
        if (disc.Diagnostics().pipelineSwapCount != 6u) { suiteRc = 30; goto cleanup; }

        // --- 4. Destroyed asset, wrong-type object, and unreadable PAGE_NOACCESS safety ---
        {
            // Wrong type (UnityEngine.Camera returned instead of RenderPipelineAsset) -> InvalidObjectType!
            mock.setGraphicsCurrent(mock.getWrongCam(wantNative));
            if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::InvalidObjectType ||
                info.kind != Il2CppSrpKind::Unknown) {
                suiteRc = 35; goto cleanup;
            }

            // Destroyed asset (m_CachedPtr == nullptr) -> DestroyedAsset!
            Il2CppSrpDiscovery destroyedDisc;
            if (destroyedDisc.Initialize(api, wantNative ? mock.marshalNative : nullptr,
                                         wantNative ? mock.getDestroyed() : nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
                suiteRc = 36; goto cleanup;
            }
            mock.setGraphicsCurrent(wantNative ? mock.getUrpLow(1u) : mock.getDestroyed());
            if (destroyedDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::DestroyedAsset ||
                info.kind != Il2CppSrpKind::Unknown ||
                destroyedDisc.Diagnostics().destroyedAssetFaults != 1u) {
                suiteRc = 37; goto cleanup;
            }

            // Unreadable PAGE_NOACCESS asset pointer -> SEH ReadFault!
            void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
            if (!noAccessPage) { suiteRc = 38; goto cleanup; }
            Il2CppSrpDiscovery faultDisc;
            if (faultDisc.Initialize(api, wantNative ? mock.marshalNative : nullptr,
                                     wantNative ? noAccessPage : nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
                VirtualFree(noAccessPage, 0u, MEM_RELEASE);
                suiteRc = 39; goto cleanup;
            }
            mock.setGraphicsCurrent(wantNative ? mock.getUrpLow(1u) : noAccessPage);
            const auto faultSt = faultDisc.Poll(&info);
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            if (faultSt != Il2CppSrpDiscoveryStatus::ReadFault ||
                info.kind != Il2CppSrpKind::Unknown ||
                faultDisc.Diagnostics().readFaults != 1u) {
                suiteRc = 40; goto cleanup;
            }
        }

        // --- 5. Unity 6000 without marshal callback falls back to RenderPipelineManager or fails closed ---
        if (expectedAbi == Il2CppSrpAbiMode::Marshalled6000) {
            mock.resetState(0u);
            Il2CppSrpDiscovery noMarshalDisc;
            if (noMarshalDisc.Initialize(api, nullptr, nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
                suiteRc = 45; goto cleanup;
            }
            mock.setGraphicsCurrent(mock.getHdrp(1u));
            // Without RenderPipelineManager instance, fails closed honestly with UnmarshalledNativeAsset.
            if (noMarshalDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset ||
                info.kind != Il2CppSrpKind::Unknown) {
                suiteRc = 46; goto cleanup;
            }
            // With RenderPipelineManager managed instance present, classifies cleanly as HDRP!
            mock.setManagerStaticField(mock.getHdrpInstance());
            if (noMarshalDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
                info.kind != Il2CppSrpKind::HDRP ||
                info.source != Il2CppSrpSource::RenderPipelineManagerStaticField) {
                suiteRc = 47; goto cleanup;
            }
        }

        // --- 6. Stripped icall fallback chain (QualitySettings -> default+override BuiltIn proof -> static field -> full strip) ---
        {
            // 6a. ONLY QualitySettings.renderPipeline present (GraphicsSettings current & default stripped):
            //     - non-null quality override -> classifies HDRP
            //     - null quality override -> MUST return Unknown / MissingExport (NOT BuiltIn!), since default SRP isn't ruled out.
            mock.resetState(kStripGraphicsCurrent | kStripGraphicsDefault | kStripManagerIcall | kStripManagerStaticField);
            Il2CppSrpDiscovery qualityOnlyDisc;
            if (qualityOnlyDisc.Initialize(api, wantNative ? mock.marshalNative : nullptr, nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
                suiteRc = 48; goto cleanup;
            }
            if (qualityOnlyDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::MissingExport ||
                info.kind != Il2CppSrpKind::Unknown) {
                suiteRc = 49; goto cleanup;
            }
            mock.setQualityPipeline(mock.getHdrp(wantNative));
            if (qualityOnlyDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
                info.kind != Il2CppSrpKind::HDRP ||
                info.source != Il2CppSrpSource::QualitySettingsRenderPipeline) {
                suiteRc = 50; goto cleanup;
            }

            // 6b. GraphicsSettings.currentRenderPipeline stripped, BOTH QualitySettings AND GraphicsSettings.defaultRenderPipeline present:
            //     both returning null authoritatively proves BuiltIn!
            mock.resetState(kStripGraphicsCurrent);
            Il2CppSrpDiscovery qDisc;
            if (qDisc.Initialize(api, wantNative ? mock.marshalNative : nullptr, nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
                suiteRc = 51; goto cleanup;
            }
            if (qDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
                info.kind != Il2CppSrpKind::BuiltIn) {
                suiteRc = 51; goto cleanup;
            }
            mock.setQualityPipeline(mock.getHdrp(wantNative));
            if (qDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
                info.kind != Il2CppSrpKind::HDRP ||
                info.source != Il2CppSrpSource::QualitySettingsRenderPipeline) {
                suiteRc = 51; goto cleanup;
            }

            // Strip all GraphicsSettings & QualitySettings & Manager icalls -> falls back to static field s_CurrentPipeline!
            mock.resetState(kStripGraphicsCurrent | kStripQualityAndDefault | kStripManagerIcall);
            Il2CppSrpDiscovery staticFieldDisc;
            if (staticFieldDisc.Initialize(api) != Il2CppSrpDiscoveryStatus::Ok ||
                !staticFieldDisc.Diagnostics().hasRenderPipelineManagerStaticField) {
                suiteRc = 52; goto cleanup;
            }
            mock.setManagerStaticField(mock.getUrpInstance());
            if (staticFieldDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
                info.kind != Il2CppSrpKind::URP ||
                info.source != Il2CppSrpSource::RenderPipelineManagerStaticField) {
                suiteRc = 53; goto cleanup;
            }

            // Also verify PAGE_NOACCESS in managed RenderPipelineManager instance is caught by SEH!
            void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
            if (!noAccessPage) { suiteRc = 54; goto cleanup; }
            mock.setManagerStaticField(noAccessPage);
            const auto mgrFault = staticFieldDisc.Poll(&info);
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            if (mgrFault != Il2CppSrpDiscoveryStatus::ReadFault) { suiteRc = 55; goto cleanup; }

            // Complete strip (all icalls + static field stripped) -> Initialize fails closed with MissingExport.
            mock.resetState(kStripAll);
            Il2CppSrpDiscovery strippedDisc;
            if (strippedDisc.Initialize(api) != Il2CppSrpDiscoveryStatus::MissingExport ||
                strippedDisc.IsInitialized() || strippedDisc.Diagnostics().resolvedSourceCount != 0u) {
                suiteRc = 56; goto cleanup;
            }
        }
    }
cleanup:
    FreeLibrary(mod);
    return suiteRc;
}

int TestUninitialized() {
    Il2CppSrpDiscovery disc;
    Il2CppRuntimeApi uninitApi;
    if (disc.Initialize(uninitApi) != Il2CppSrpDiscoveryStatus::NotInitialized) return 100;
    Il2CppSrpInfo info{};
    if (disc.Poll(nullptr) != Il2CppSrpDiscoveryStatus::InvalidArgument) return 101;
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::NotInitialized) return 102;
    return 0;
}

} // namespace

int main() {
    if (const int rc = TestUninitialized()) {
        std::fprintf(stderr, "TestUninitialized failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppSrp2021.dll", Il2CppSrpAbiMode::Direct2018To2023)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppSrp6000.dll", Il2CppSrpAbiMode::Marshalled6000)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppSrpDiscovery contract tests passed (Direct 2018-2023 + Marshalled 6000, 1000-frame 0-alloc)\n");
    return 0;
}

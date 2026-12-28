// Native contract tests for Il2CppSrpDiscovery across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs: Built-in / URP / LWRP / HDRP / Custom SRP,
// pipeline swaps, destroyed & PAGE_NOACCESS asset safety, stripped fallbacks, and
// 1,000-frame zero-allocation steady-state polling.
#include "../../src/Il2CppSrpDiscovery.h"

#include "AllocationProbe.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripGraphicsCurrent = 1u << 1;
constexpr uint32_t kStripQualityAndDefault = 1u << 2;
constexpr uint32_t kStripManagerIcall = 1u << 3;
constexpr uint32_t kStripManagerStaticField = 1u << 4;
constexpr uint32_t kStripGraphicsDefault = 1u << 5;

struct MockApi {
    HMODULE mod;
    void (*resetState)(uint32_t) = Symbol<decltype(resetState)>(mod, "MockResetState");
    Il2CppObject* (*marshalNative)(void*, void*) = Symbol<decltype(marshalNative)>(mod, "MockMarshalNativeToManaged");
    void (*setGraphicsCurrent)(void*) = Symbol<decltype(setGraphicsCurrent)>(mod, "MockSetGraphicsCurrent");
    void (*setQualityPipeline)(void*) = Symbol<decltype(setQualityPipeline)>(mod, "MockSetQualityPipeline");
    void (*setGraphicsDefault)(void*) = Symbol<decltype(setGraphicsDefault)>(mod, "MockSetGraphicsDefault");
    void (*setManagerIcall)(void*) = Symbol<decltype(setManagerIcall)>(mod, "MockSetManagerIcall");
    void (*setManagerStaticField)(void*) = Symbol<decltype(setManagerStaticField)>(mod, "MockSetManagerStaticField");
    void* (*getUrpLow)(uint8_t) = Symbol<decltype(getUrpLow)>(mod, "MockGetUrpLowAsset");
    void* (*getUrpHigh)(uint8_t) = Symbol<decltype(getUrpHigh)>(mod, "MockGetUrpHighAsset");
    void* (*getUrpSub)(uint8_t) = Symbol<decltype(getUrpSub)>(mod, "MockGetUrpSubAsset");
    void* (*getLwrp)(uint8_t) = Symbol<decltype(getLwrp)>(mod, "MockGetLwrpAsset");
    void* (*getHdrp)(uint8_t) = Symbol<decltype(getHdrp)>(mod, "MockGetHdrpAsset");
    void* (*getCustom)(uint8_t) = Symbol<decltype(getCustom)>(mod, "MockGetCustomAsset");
    void* (*getDestroyed)() = Symbol<decltype(getDestroyed)>(mod, "MockGetDestroyedAsset");
    void* (*getWrongCam)(uint8_t) = Symbol<decltype(getWrongCam)>(mod, "MockGetWrongCameraObj");
    void* (*getUrpInstance)() = Symbol<decltype(getUrpInstance)>(mod, "MockGetUrpInstance");
    void* (*getHdrpInstance)() = Symbol<decltype(getHdrpInstance)>(mod, "MockGetHdrpInstance");
    void* (*getCustomInstance)() = Symbol<decltype(getCustomInstance)>(mod, "MockGetCustomInstance");
    uint32_t (*classMetadataWalkCalls)() = Symbol<decltype(classMetadataWalkCalls)>(mod, "MockClassMetadataWalkCalls");
};

int RunAbiSuite(HMODULE mod, bool isUnity6000) {
    const auto expectedAbi = isUnity6000 ? Il2CppSrpAbiMode::Marshalled6000 : Il2CppSrpAbiMode::Direct2018To2023;
    const char* dllName = isUnity6000 ? "Unity 6000" : "Direct";
    const uint8_t wantNative = (expectedAbi == Il2CppSrpAbiMode::Marshalled6000) ? 1u : 0u;
    MockApi mock{mod};

    mock.resetState(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { return 3; }

    Il2CppSrpDiscovery disc;
    if (disc.Initialize(api, wantNative ? mock.marshalNative : nullptr, nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
        return 4;
    }
    if (!disc.IsInitialized() || disc.AbiMode() != expectedAbi ||
        disc.Diagnostics().resolvedSourceCount != 5u) {
        return 5;
    }

    // --- 1. Built-In detection (all sources return nullptr) ---
    Il2CppSrpInfo info{};
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { return 10; }
    if (info.kind != Il2CppSrpKind::BuiltIn || !info.changed || info.pipelineGeneration != 1u) {
        return 11;
    }
    // Steady-state Built-in poll reports changed == false and same generation.
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
        info.kind != Il2CppSrpKind::BuiltIn || info.changed || info.pipelineGeneration != 1u) {
        return 12;
    }

    // --- 2. Built-In -> URP -> URP (different quality asset) -> Subclass URP -> LWRP -> HDRP -> Custom SRP swaps ---
    mock.setGraphicsCurrent(mock.getUrpLow(wantNative));
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { return 15; }
    if (info.kind != Il2CppSrpKind::URP || !info.changed || info.pipelineGeneration != 2u ||
        info.isLightweightLegacyUrp || info.isCustomSubclassOfStandardSrp ||
        std::strcmp(info.className, "UniversalRenderPipelineAsset") != 0) {
        return 16;
    }

    // Swap to a DIFFERENT URP quality asset (same kind & class, different native pointer) -> MUST detect swap!
    mock.setGraphicsCurrent(mock.getUrpHigh(wantNative));
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { return 17; }
    if (info.kind != Il2CppSrpKind::URP || !info.changed || info.pipelineGeneration != 3u) {
        return 18;
    }

    // Game subclass of UniversalRenderPipelineAsset -> classified as URP with isCustomSubclassOfStandardSrp=true!
    mock.setGraphicsCurrent(mock.getUrpSub(wantNative));
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { return 19; }
    if (info.kind != Il2CppSrpKind::URP || !info.changed || info.pipelineGeneration != 4u ||
        !info.isCustomSubclassOfStandardSrp || std::strcmp(info.className, "GameUrpAsset") != 0) {
        return 20;
    }

    // Legacy LWRP asset -> classified as URP with isLightweightLegacyUrp=true!
    mock.setGraphicsCurrent(mock.getLwrp(wantNative));
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { return 21; }
    if (info.kind != Il2CppSrpKind::URP || !info.isLightweightLegacyUrp || info.pipelineGeneration != 5u) {
        return 22;
    }

    // HDRP asset
    mock.setGraphicsCurrent(mock.getHdrp(wantNative));
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { return 23; }
    if (info.kind != Il2CppSrpKind::HDRP || !info.changed || info.pipelineGeneration != 6u ||
        std::strcmp(info.className, "HDRenderPipelineAsset") != 0) {
        return 24;
    }

    // Custom SRP asset
    mock.setGraphicsCurrent(mock.getCustom(wantNative));
    if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok) { return 25; }
    if (info.kind != Il2CppSrpKind::CustomSrp || !info.changed || info.pipelineGeneration != 7u ||
        std::strcmp(info.classNamespace, "Studio.CustomRender") != 0 ||
        std::strcmp(info.className, "MyCustomPipelineAsset") != 0) {
        return 26;
    }

    // --- 3. 1,000-frame steady-state 0-allocation polling verification ---
    CheckAllocationProbe();

    const uint32_t walksBeforeSteady = mock.classMetadataWalkCalls();
    g_allocCount.store(0u, std::memory_order_relaxed);
    g_countAllocs.store(true, std::memory_order_release);
    for (int frame = 0; frame < 1000; ++frame) {
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
            info.kind != Il2CppSrpKind::CustomSrp || info.changed || info.pipelineGeneration != 7u) {
            g_countAllocs.store(false, std::memory_order_release);
            return 28;
        }
    }
    g_countAllocs.store(false, std::memory_order_release);
    if (g_allocCount.load(std::memory_order_acquire) != 0u) {
        std::fprintf(stderr, "%s steady-state 1000 polls allocated %llu times\n",
                     dllName, static_cast<unsigned long long>(g_allocCount.load()));
        return 29;
    }
    if (mock.classMetadataWalkCalls() != walksBeforeSteady) {
        std::fprintf(stderr, "%s steady-state 1000 polls performed %u unexpected class-metadata walks\n",
                     dllName, mock.classMetadataWalkCalls() - walksBeforeSteady);
        return 31;
    }
    if (disc.Diagnostics().pipelineSwapCount != 6u) { return 30; }

    // --- 4. Destroyed asset, wrong-type object, and unreadable PAGE_NOACCESS safety ---
    {
        // Wrong type (UnityEngine.Camera returned instead of RenderPipelineAsset) -> InvalidObjectType!
        mock.setGraphicsCurrent(mock.getWrongCam(wantNative));
        if (disc.Poll(&info) != Il2CppSrpDiscoveryStatus::InvalidObjectType ||
            info.kind != Il2CppSrpKind::Unknown) {
            return 35;
        }

        // Destroyed asset (m_CachedPtr == nullptr) -> DestroyedAsset!
        Il2CppSrpDiscovery destroyedDisc;
        if (destroyedDisc.Initialize(api, wantNative ? mock.marshalNative : nullptr,
                                     wantNative ? mock.getDestroyed() : nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
            return 36;
        }
        mock.setGraphicsCurrent(wantNative ? mock.getUrpLow(1u) : mock.getDestroyed());
        if (destroyedDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::DestroyedAsset ||
            info.kind != Il2CppSrpKind::Unknown ||
            destroyedDisc.Diagnostics().destroyedAssetFaults != 1u) {
            return 37;
        }

        // Unreadable PAGE_NOACCESS asset pointer -> SEH ReadFault!
        void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        if (!noAccessPage) { return 38; }
        Il2CppSrpDiscovery faultDisc;
        if (faultDisc.Initialize(api, wantNative ? mock.marshalNative : nullptr,
                                 wantNative ? noAccessPage : nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            return 39;
        }
        mock.setGraphicsCurrent(wantNative ? mock.getUrpLow(1u) : noAccessPage);
        const auto faultSt = faultDisc.Poll(&info);
        VirtualFree(noAccessPage, 0u, MEM_RELEASE);
        if (faultSt != Il2CppSrpDiscoveryStatus::ReadFault ||
            info.kind != Il2CppSrpKind::Unknown ||
            faultDisc.Diagnostics().readFaults != 1u) {
            return 40;
        }
    }

    // --- 5. Unity 6000 without marshal callback falls back to RenderPipelineManager or fails closed ---
    if (expectedAbi == Il2CppSrpAbiMode::Marshalled6000) {
        mock.resetState(0u);
        Il2CppSrpDiscovery noMarshalDisc;
        if (noMarshalDisc.Initialize(api, nullptr, nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
            return 45;
        }
        mock.setGraphicsCurrent(mock.getHdrp(1u));
        // Without RenderPipelineManager instance, fails closed honestly with UnmarshalledNativeAsset.
        if (noMarshalDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset ||
            info.kind != Il2CppSrpKind::Unknown) {
            return 46;
        }
        // With RenderPipelineManager managed instance present, classifies cleanly as HDRP!
        mock.setManagerStaticField(mock.getHdrpInstance());
        if (noMarshalDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
            info.kind != Il2CppSrpKind::HDRP ||
            info.source != Il2CppSrpSource::RenderPipelineManagerStaticField) {
            return 47;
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
            return 48;
        }
        if (qualityOnlyDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::MissingExport ||
            info.kind != Il2CppSrpKind::Unknown) {
            return 49;
        }
        mock.setQualityPipeline(mock.getHdrp(wantNative));
        if (qualityOnlyDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
            info.kind != Il2CppSrpKind::HDRP ||
            info.source != Il2CppSrpSource::QualitySettingsRenderPipeline) {
            return 50;
        }

        // 6b. GraphicsSettings.currentRenderPipeline stripped, BOTH QualitySettings AND GraphicsSettings.defaultRenderPipeline present:
        //     both returning null authoritatively proves BuiltIn!
        mock.resetState(kStripGraphicsCurrent);
        Il2CppSrpDiscovery qDisc;
        if (qDisc.Initialize(api, wantNative ? mock.marshalNative : nullptr, nullptr) != Il2CppSrpDiscoveryStatus::Ok) {
            return 51;
        }
        if (qDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
            info.kind != Il2CppSrpKind::BuiltIn) {
            return 51;
        }
        mock.setQualityPipeline(mock.getHdrp(wantNative));
        if (qDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
            info.kind != Il2CppSrpKind::HDRP ||
            info.source != Il2CppSrpSource::QualitySettingsRenderPipeline) {
            return 51;
        }

        // Strip all GraphicsSettings & QualitySettings & Manager icalls -> falls back to static field s_CurrentPipeline!
        mock.resetState(kStripGraphicsCurrent | kStripQualityAndDefault | kStripManagerIcall);
        Il2CppSrpDiscovery staticFieldDisc;
        if (staticFieldDisc.Initialize(api) != Il2CppSrpDiscoveryStatus::Ok ||
            !staticFieldDisc.Diagnostics().hasRenderPipelineManagerStaticField) {
            return 52;
        }
        mock.setManagerStaticField(mock.getUrpInstance());
        if (staticFieldDisc.Poll(&info) != Il2CppSrpDiscoveryStatus::Ok ||
            info.kind != Il2CppSrpKind::URP ||
            info.source != Il2CppSrpSource::RenderPipelineManagerStaticField) {
            return 53;
        }

        // Also verify PAGE_NOACCESS in managed RenderPipelineManager instance is caught by SEH!
        void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        if (!noAccessPage) { return 54; }
        mock.setManagerStaticField(noAccessPage);
        const auto mgrFault = staticFieldDisc.Poll(&info);
        VirtualFree(noAccessPage, 0u, MEM_RELEASE);
        if (mgrFault != Il2CppSrpDiscoveryStatus::ReadFault) { return 55; }

        // Complete strip (all icalls + static field stripped) -> Initialize fails closed with MissingExport.
        mock.resetState(kStripAll);
        Il2CppSrpDiscovery strippedDisc;
        if (strippedDisc.Initialize(api) != Il2CppSrpDiscoveryStatus::MissingExport ||
            strippedDisc.IsInitialized() || strippedDisc.Diagnostics().resolvedSourceCount != 0u) {
            return 56;
        }
    }
    return 0;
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

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, RunAbiSuite, TestUninitialized);
}

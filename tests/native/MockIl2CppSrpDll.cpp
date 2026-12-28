// Mock IL2CPP GameAssembly DLL for offline Il2CppSrpDiscovery contract tests.
// Supports both Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABIs,
// Built-In / URP / LWRP / Custom-URP-Subclass / HDRP / Custom SRP classification,
// mid-session pipeline swaps, destroyed/unreadable PAGE_NOACCESS assets, and stripped icalls.
#include <cstddef>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_IL2CPP_COUNT_METADATA
#include "MockIl2CppDomain.h"
#include "MockIl2CppIcalls.h"

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripGraphicsCurrent = 1u << 1;
constexpr uint32_t kStripQualityAndDefault = 1u << 2;
constexpr uint32_t kStripManagerIcall = 1u << 3;
constexpr uint32_t kStripManagerStaticField = 1u << 4;
constexpr uint32_t kStripGraphicsDefault = 1u << 5;

MockClass g_rpmClass{"UnityEngine.Rendering", "RenderPipelineManager", &g_systemObjectClass};

MockClass g_urpAssetClass{"UnityEngine.Rendering.Universal", "UniversalRenderPipelineAsset", &g_rpAssetBaseClass};
MockClass g_urpSubAssetClass{"MyGame.Rendering", "GameUrpAsset", &g_urpAssetClass};
MockClass g_lwrpAssetClass{"UnityEngine.Rendering.LWRP", "LightweightRenderPipelineAsset", &g_rpAssetBaseClass};
MockClass g_hdrpAssetClass{"UnityEngine.Rendering.HighDefinition", "HDRenderPipelineAsset", &g_rpAssetBaseClass};
MockClass g_customAssetClass{"Studio.CustomRender", "MyCustomPipelineAsset", &g_rpAssetBaseClass};
MockClass g_wrongCameraClass{"UnityEngine", "Camera", &g_unityObjectClass};

MockClass g_urpInstanceClass{"UnityEngine.Rendering.Universal", "UniversalRenderPipeline", &g_rpBaseClass};
MockClass g_hdrpInstanceClass{"UnityEngine.Rendering.HighDefinition", "HDRenderPipeline", &g_rpBaseClass};
MockClass g_customInstanceClass{"Studio.CustomRender", "MyCustomPipeline", &g_rpBaseClass};

MockField g_currentPipelineField{"s_CurrentPipeline", 0u};

int g_nativeUrpLow = 1;
int g_nativeUrpHigh = 2;
int g_nativeUrpSub = 3;
int g_nativeLwrp = 4;
int g_nativeHdrp = 5;
int g_nativeCustom = 6;
int g_nativeWrongCam = 7;

MockManagedObject g_urpLowAsset{&g_urpAssetClass, nullptr, &g_nativeUrpLow};
MockManagedObject g_urpHighAsset{&g_urpAssetClass, nullptr, &g_nativeUrpHigh};
MockManagedObject g_urpSubAsset{&g_urpSubAssetClass, nullptr, &g_nativeUrpSub};
MockManagedObject g_lwrpAsset{&g_lwrpAssetClass, nullptr, &g_nativeLwrp};
MockManagedObject g_hdrpAsset{&g_hdrpAssetClass, nullptr, &g_nativeHdrp};
MockManagedObject g_customAsset{&g_customAssetClass, nullptr, &g_nativeCustom};
MockManagedObject g_destroyedAsset{&g_urpAssetClass, nullptr, nullptr};
MockManagedObject g_wrongCameraObj{&g_wrongCameraClass, nullptr, &g_nativeWrongCam};

MockManagedObject g_urpInstance{&g_urpInstanceClass, nullptr, nullptr};
MockManagedObject g_hdrpInstance{&g_hdrpInstanceClass, nullptr, nullptr};
MockManagedObject g_customInstance{&g_customInstanceClass, nullptr, nullptr};

uint32_t g_stripFlags = 0u;
void* g_graphicsCurrentRaw = nullptr;
void* g_qualityRaw = nullptr;
void* g_graphicsDefaultRaw = nullptr;
void* g_managerIcallRaw = nullptr;
void* g_managerStaticFieldRaw = nullptr;

MockManagedObject* LookupManagedFromNative(void* nativePtr) noexcept {
    if (nativePtr == &g_nativeUrpLow) return &g_urpLowAsset;
    if (nativePtr == &g_nativeUrpHigh) return &g_urpHighAsset;
    if (nativePtr == &g_nativeUrpSub) return &g_urpSubAsset;
    if (nativePtr == &g_nativeLwrp) return &g_lwrpAsset;
    if (nativePtr == &g_nativeHdrp) return &g_hdrpAsset;
    if (nativePtr == &g_nativeCustom) return &g_customAsset;
    if (nativePtr == &g_nativeWrongCam) return &g_wrongCameraObj;
    return nullptr;
}

void* Icall_GraphicsCurrent() { return g_graphicsCurrentRaw; }
void* Icall_QualityPipeline() { return g_qualityRaw; }
void* Icall_GraphicsDefault() { return g_graphicsDefaultRaw; }
void* Icall_ManagerCurrent() { return g_managerIcallRaw; }

} // namespace

// --- IL2CPP Runtime C-API exports ---
MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (image != &g_coreImage) return nullptr;
    return FindMockClass(ns, name, {&g_unityObjectClass, &g_scriptableObjectClass, &g_wrongCameraClass,
        &g_rpAssetBaseClass, &g_rpBaseClass, &g_rpmClass});
}
MOCK_EXPORT void il2cpp_field_static_get_value(void* field, void* outVal) {
    if (field == &g_currentPipelineField && outVal) {
        *static_cast<void**>(outVal) = g_managerStaticFieldRaw;
    }
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_stripFlags & kStripAll)) return nullptr;

    auto matches = MockIcallMatcher(name);

    if (!(g_stripFlags & kStripGraphicsCurrent)) {
        if (matches("UnityEngine.Rendering.GraphicsSettings::get_INTERNAL_currentRenderPipeline")) {
            return reinterpret_cast<void*>(&Icall_GraphicsCurrent);
        }
    }
    if (!(g_stripFlags & kStripQualityAndDefault)) {
        if (matches("UnityEngine.QualitySettings::get_INTERNAL_renderPipeline")) {
            return reinterpret_cast<void*>(&Icall_QualityPipeline);
        }
        if (!(g_stripFlags & kStripGraphicsDefault) &&
            matches("UnityEngine.Rendering.GraphicsSettings::get_INTERNAL_defaultRenderPipeline")) {
            return reinterpret_cast<void*>(&Icall_GraphicsDefault);
        }
    }
    if (!(g_stripFlags & kStripManagerIcall)) {
        if (std::strcmp(name, "UnityEngine.Rendering.RenderPipelineManager::get_currentPipeline") == 0) {
            return reinterpret_cast<void*>(&Icall_ManagerCurrent);
        }
    }
    return nullptr;
}

// --- Test control exports ---
MOCK_EXPORT void MockResetState(uint32_t stripFlags) {
    g_stripFlags = stripFlags;
    g_rpmClass.field = (stripFlags & (kStripAll | kStripManagerStaticField)) ? nullptr : &g_currentPipelineField;
    g_graphicsCurrentRaw = nullptr;
    g_qualityRaw = nullptr;
    g_graphicsDefaultRaw = nullptr;
    g_managerIcallRaw = nullptr;
    g_managerStaticFieldRaw = nullptr;
    g_classMetadataWalkCalls = 0u;
    g_urpLowAsset.cachedPtr = &g_nativeUrpLow;
    g_urpHighAsset.cachedPtr = &g_nativeUrpHigh;
    g_urpSubAsset.cachedPtr = &g_nativeUrpSub;
    g_lwrpAsset.cachedPtr = &g_nativeLwrp;
    g_hdrpAsset.cachedPtr = &g_nativeHdrp;
    g_customAsset.cachedPtr = &g_nativeCustom;
    g_destroyedAsset.cachedPtr = nullptr;
}

MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativePtr, void* user) {
    // Allow tests to inject an explicit destroyed managed object when testing 6000 marshalling.
    if (user != nullptr) {
        return user;
    }
    return LookupManagedFromNative(nativePtr);
}

MOCK_EXPORT void MockSetGraphicsCurrent(void* rawPtr) { g_graphicsCurrentRaw = rawPtr; }
MOCK_EXPORT void MockSetQualityPipeline(void* rawPtr) { g_qualityRaw = rawPtr; }
MOCK_EXPORT void MockSetGraphicsDefault(void* rawPtr) { g_graphicsDefaultRaw = rawPtr; }
MOCK_EXPORT void MockSetManagerIcall(void* rawPtr) { g_managerIcallRaw = rawPtr; }
MOCK_EXPORT void MockSetManagerStaticField(void* rawPtr) { g_managerStaticFieldRaw = rawPtr; }

MOCK_EXPORT void* MockGetUrpLowAsset(uint8_t wantNative) { return wantNative ? static_cast<void*>(&g_nativeUrpLow) : static_cast<void*>(&g_urpLowAsset); }
MOCK_EXPORT void* MockGetUrpHighAsset(uint8_t wantNative) { return wantNative ? static_cast<void*>(&g_nativeUrpHigh) : static_cast<void*>(&g_urpHighAsset); }
MOCK_EXPORT void* MockGetUrpSubAsset(uint8_t wantNative) { return wantNative ? static_cast<void*>(&g_nativeUrpSub) : static_cast<void*>(&g_urpSubAsset); }
MOCK_EXPORT void* MockGetLwrpAsset(uint8_t wantNative) { return wantNative ? static_cast<void*>(&g_nativeLwrp) : static_cast<void*>(&g_lwrpAsset); }
MOCK_EXPORT void* MockGetHdrpAsset(uint8_t wantNative) { return wantNative ? static_cast<void*>(&g_nativeHdrp) : static_cast<void*>(&g_hdrpAsset); }
MOCK_EXPORT void* MockGetCustomAsset(uint8_t wantNative) { return wantNative ? static_cast<void*>(&g_nativeCustom) : static_cast<void*>(&g_customAsset); }
MOCK_EXPORT void* MockGetDestroyedAsset() { return &g_destroyedAsset; }
MOCK_EXPORT void* MockGetWrongCameraObj(uint8_t wantNative) { return wantNative ? static_cast<void*>(&g_nativeWrongCam) : static_cast<void*>(&g_wrongCameraObj); }
MOCK_EXPORT void* MockGetUrpInstance() { return &g_urpInstance; }
MOCK_EXPORT void* MockGetHdrpInstance() { return &g_hdrpInstance; }
MOCK_EXPORT void* MockGetCustomInstance() { return &g_customInstance; }
MOCK_EXPORT uint32_t MockClassMetadataWalkCalls() { return g_classMetadataWalkCalls; }

#include "../../src/Il2CppCameraDiscovery.h"

#include <cstdio>
#include <cstring>

namespace {

using namespace ugevr::il2cpp;

struct StackControls {
    void (*Reset)() = nullptr;
    void (*ResetCameraList)() = nullptr;
    void* (*GetManagedCamera)(int32_t) = nullptr;
    void* (*GetNativeCamera)(int32_t) = nullptr;
    void* (*GetNonCameraObject)() = nullptr;
    void (*SetMainIndex)(int32_t) = nullptr;
    void (*SetMainRawPointer)(void*) = nullptr;
    void (*SetHideCameraClass)(int32_t) = nullptr;
    void (*AppendExtraCameras)(int32_t) = nullptr;
    void (*AppendRawPointer)(void*) = nullptr;
    int32_t (*GetActiveGcHandles)() = nullptr;
};

template <typename Fn>
bool LoadFn(HMODULE m, const char* name, Fn& out) {
    out = reinterpret_cast<Fn>(GetProcAddress(m, name));
    return out != nullptr;
}

bool LoadControls(HMODULE m, StackControls& c) {
    return LoadFn(m, "MockCamStack_Reset", c.Reset) &&
           LoadFn(m, "MockCamStack_ResetCameraList", c.ResetCameraList) &&
           LoadFn(m, "MockCamStack_GetManagedCamera", c.GetManagedCamera) &&
           LoadFn(m, "MockCamStack_GetNativeCamera", c.GetNativeCamera) &&
           LoadFn(m, "MockCamStack_GetNonCameraObject", c.GetNonCameraObject) &&
           LoadFn(m, "MockCamStack_SetMainIndex", c.SetMainIndex) &&
           LoadFn(m, "MockCamStack_SetMainRawPointer", c.SetMainRawPointer) &&
           LoadFn(m, "MockCamStack_SetHideCameraClass", c.SetHideCameraClass) &&
           LoadFn(m, "MockCamStack_AppendExtraCameras", c.AppendExtraCameras) &&
           LoadFn(m, "MockCamStack_AppendRawPointer", c.AppendRawPointer) &&
           LoadFn(m, "MockCamStack_GetActiveGcHandles", c.GetActiveGcHandles);
}

int TestDirect2021Stack(HMODULE mod) {
    StackControls ctrl{};
    if (!LoadControls(mod, ctrl)) return 10;
    ctrl.Reset();

    Il2CppRuntimeApi runtimeApi;
    if (runtimeApi.Initialize(mod) != Il2CppRuntimeStatus::Ok) return 11;

    Il2CppCameraDiscovery discovery;
    if (discovery.Initialize(runtimeApi) != Il2CppRuntimeStatus::Ok) return 12;
    if (discovery.AbiMode() != Il2CppCameraAbiMode::Direct2018To2023) return 13;
    if (!discovery.SupportsMultiCameraEnumeration()) return 14;

    // Append an unreadable PAGE_NOACCESS pointer to ensure SEH skips corrupt array entries safely.
    void* noAccess = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
    if (!noAccess) return 15;
    ctrl.AppendRawPointer(noAccess);

    Il2CppCameraDiscoverySnapshot snap{};
    if (discovery.Discover(snap) != Il2CppRuntimeStatus::Ok) {
        VirtualFree(noAccess, 0u, MEM_RELEASE);
        return 16;
    }
    VirtualFree(noAccess, 0u, MEM_RELEASE);

    if (!snap.usedGetAllCameras || snap.usedMainCameraFallback) return 17;
    if (snap.reportedCameraCount != 8u) return 18;
    // Skipped: destroyed cam (#5), non-camera Transform (#6), PAGE_NOACCESS (#7) -> 3 skipped, 5 inspected.
    if (snap.skippedInvalidCount != 3u || snap.inspectedCameraCount != 5u) return 19;

    // Even with Camera.main == null, PlayerWorldCam (#2) MUST be selected as WorldPrimary!
    const Il2CppCameraInfo* primary = snap.PrimaryCamera();
    if (!primary) return 20;
    if (primary->managedObject != ctrl.GetManagedCamera(2) ||
        primary->nativePtr != ctrl.GetNativeCamera(2) ||
        primary->role != Il2CppCameraRole::WorldPrimary ||
        std::strcmp(primary->name, "PlayerWorldCam") != 0) {
        return 21;
    }

    // Verify exact role classification of all 5 inspected cameras.
    if (snap.cameras[0].role != Il2CppCameraRole::OffscreenRenderTarget) return 22;
    if (snap.cameras[1].role != Il2CppCameraRole::OrthographicUi) return 23;
    if (snap.cameras[2].role != Il2CppCameraRole::WorldPrimary) return 24;
    if (snap.cameras[3].role != Il2CppCameraRole::ViewmodelOverlay) return 25;
    if (snap.cameras[4].role != Il2CppCameraRole::Inactive) return 26;

    // Steady-state zero-allocation check: reusing snap must preserve BOTH scratchArrayAllocations AND snap.cameras heap capacity!
    ctrl.ResetCameraList();
    const size_t capBefore = snap.cameras.capacity();
    const Il2CppCameraInfo* dataBefore = snap.cameras.data();
    if (capBefore < 5u || !dataBefore) return 27;
    if (discovery.Discover(snap) != Il2CppRuntimeStatus::Ok) return 28;
    if (snap.scratchArrayAllocations != 1u) return 29;
    if (snap.cameras.capacity() != capBefore || snap.cameras.data() != dataBefore) return 30;
    if (discovery.ScratchArrayCapacity() < 8u) return 31;

    // Growth check: adding > 8 cameras grows scratch array once and stays valid.
    ctrl.AppendExtraCameras(6);
    Il2CppCameraDiscoverySnapshot snap3{};
    if (discovery.Discover(snap3) != Il2CppRuntimeStatus::Ok) return 32;
    if (snap3.scratchArrayAllocations != 2u || snap3.reportedCameraCount != 13u) return 33;

    // Misconfigured Camera.main (pointing at offscreen minimap RT #0) must STILL lose to PlayerWorldCam (#2)!
    ctrl.ResetCameraList();
    ctrl.SetMainIndex(0);
    Il2CppCameraDiscoverySnapshot snap4{};
    if (discovery.Discover(snap4) != Il2CppRuntimeStatus::Ok) return 34;
    if (!snap4.PrimaryCamera() || snap4.PrimaryCamera()->managedObject != ctrl.GetManagedCamera(2)) return 35;

    // Reset releases GC handle cleanly with zero leaks.
    discovery.Reset();
    if (ctrl.GetActiveGcHandles() != 0) return 36;
    return 0;
}

int TestUnity6000MarshalledStack(HMODULE mod) {
    StackControls ctrl{};
    if (!LoadControls(mod, ctrl)) return 50;
    ctrl.Reset();
    ctrl.SetMainIndex(2);

    Il2CppRuntimeApi runtimeApi;
    if (runtimeApi.Initialize(mod) != Il2CppRuntimeStatus::Ok) return 51;

    Il2CppCameraDiscovery discovery;
    if (discovery.Initialize(runtimeApi) != Il2CppRuntimeStatus::Ok) return 52;
    if (discovery.AbiMode() != Il2CppCameraAbiMode::Marshalled6000) return 53;

    Il2CppCameraDiscoverySnapshot snap{};
    if (discovery.Discover(snap) != Il2CppRuntimeStatus::Ok) return 54;
    const Il2CppCameraInfo* primary = snap.PrimaryCamera();
    if (!primary ||
        primary->nativePtr != ctrl.GetNativeCamera(2) ||
        !primary->isMainCamera ||
        primary->role != Il2CppCameraRole::WorldPrimary ||
        std::strcmp(primary->name, "PlayerWorldCam") != 0) {
        return 55;
    }
    if (snap.cameras[3].role != Il2CppCameraRole::ViewmodelOverlay) return 56;

    discovery.Reset();
    if (ctrl.GetActiveGcHandles() != 0) return 57;
    return 0;
}

int TestStrippedMainCameraFallback(HMODULE mod) {
    StackControls ctrl{};
    if (!LoadControls(mod, ctrl)) return 80;
    ctrl.Reset();
    ctrl.SetMainIndex(2);

    Il2CppRuntimeApi runtimeApi;
    if (runtimeApi.Initialize(mod) != Il2CppRuntimeStatus::Ok) return 81;

    Il2CppCameraDiscovery discovery;
    if (discovery.Initialize(runtimeApi) != Il2CppRuntimeStatus::Ok) return 82;
    if (discovery.SupportsMultiCameraEnumeration()) return 83;
    if (!discovery.SupportsMainCameraFallback()) return 84;

    Il2CppCameraDiscoverySnapshot snap{};
    if (discovery.Discover(snap) != Il2CppRuntimeStatus::Ok) return 85;
    if (snap.usedGetAllCameras || !snap.usedMainCameraFallback) return 86;
    if (!snap.PrimaryCamera() ||
        snap.PrimaryCamera()->managedObject != ctrl.GetManagedCamera(2) ||
        snap.PrimaryCamera()->name[0] != '\0') { // Object::GetName stripped -> empty name cleanly
        return 87;
    }

    // Wrong-type Camera.main fallback (valid live UnityEngine.Transform, NOT a Camera) MUST be rejected!
    ctrl.SetMainRawPointer(ctrl.GetNonCameraObject());
    if (discovery.Discover(snap) != Il2CppRuntimeStatus::Ok) return 88;
    if (snap.PrimaryCamera() != nullptr || snap.inspectedCameraCount != 0u || snap.skippedInvalidCount != 1u) {
        return 89;
    }

    // Unreadable PAGE_NOACCESS Camera.main fallback MUST be caught by SEH and skipped cleanly!
    void* noAccess = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
    if (!noAccess) return 90;
    ctrl.SetMainRawPointer(noAccess);
    const Il2CppRuntimeStatus noAccessStatus = discovery.Discover(snap);
    VirtualFree(noAccess, 0u, MEM_RELEASE);
    if (noAccessStatus != Il2CppRuntimeStatus::Ok ||
        snap.PrimaryCamera() != nullptr ||
        snap.inspectedCameraCount != 0u ||
        snap.skippedInvalidCount != 1u) {
        return 91;
    }

    // Missing UnityEngine.Camera class metadata MUST fail closed (never inspect unverified managed fallback objects).
    ctrl.Reset();
    ctrl.SetMainIndex(2);
    ctrl.SetHideCameraClass(1);
    Il2CppCameraDiscovery missingClassDiscovery;
    if (missingClassDiscovery.Initialize(runtimeApi) != Il2CppRuntimeStatus::MissingExport ||
        missingClassDiscovery.IsInitialized() ||
        missingClassDiscovery.SupportsMainCameraFallback()) {
        return 92;
    }
    if (missingClassDiscovery.Discover(snap) != Il2CppRuntimeStatus::NotInitialized) {
        return 93;
    }
    return 0;
}

} // namespace

int main() {
    HMODULE mod2021 = LoadLibraryW(L"MockIl2CppCameraStack2021.dll");
    if (!mod2021) return 1;
    const int rc1 = TestDirect2021Stack(mod2021);
    FreeLibrary(mod2021);
    if (rc1 != 0) {
        std::fprintf(stderr, "TestDirect2021Stack failed: %d\n", rc1);
        return rc1;
    }

    HMODULE mod6000 = LoadLibraryW(L"MockIl2CppCameraStack6000.dll");
    if (!mod6000) return 2;
    const int rc2 = TestUnity6000MarshalledStack(mod6000);
    FreeLibrary(mod6000);
    if (rc2 != 0) {
        std::fprintf(stderr, "TestUnity6000MarshalledStack failed: %d\n", rc2);
        return rc2;
    }

    HMODULE modStripped = LoadLibraryW(L"MockIl2CppCameraStackStripped.dll");
    if (!modStripped) return 3;
    const int rc3 = TestStrippedMainCameraFallback(modStripped);
    FreeLibrary(modStripped);
    if (rc3 != 0) {
        std::fprintf(stderr, "TestStrippedMainCameraFallback failed: %d\n", rc3);
        return rc3;
    }

    std::printf("Il2CppCameraDiscoveryContract passed\n");
    return 0;
}

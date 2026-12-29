#include "../../src/Il2CppCameraDiscovery.h"

#include "Il2CppContract.h"
#include <cstdio>
#include <cstring>

namespace {

using namespace ugevr::il2cpp;

struct StackControls {
    HMODULE mod;
    void (*Reset)() = Symbol<decltype(Reset)>(mod, "MockCamStack_Reset");
    void (*ResetCameraList)() = Symbol<decltype(ResetCameraList)>(mod, "MockCamStack_ResetCameraList");
    void* (*GetManagedCamera)(int32_t) = Symbol<decltype(GetManagedCamera)>(mod, "MockCamStack_GetManagedCamera");
    void* (*GetNativeCamera)(int32_t) = Symbol<decltype(GetNativeCamera)>(mod, "MockCamStack_GetNativeCamera");
    void* (*GetNonCameraObject)() = Symbol<decltype(GetNonCameraObject)>(mod, "MockCamStack_GetNonCameraObject");
    void (*SetMainIndex)(int32_t) = Symbol<decltype(SetMainIndex)>(mod, "MockCamStack_SetMainIndex");
    void (*SetMainRawPointer)(void*) = Symbol<decltype(SetMainRawPointer)>(mod, "MockCamStack_SetMainRawPointer");
    void (*SetHideCameraClass)(int32_t) = Symbol<decltype(SetHideCameraClass)>(mod, "MockCamStack_SetHideCameraClass");
    void (*AppendExtraCameras)(int32_t) = Symbol<decltype(AppendExtraCameras)>(mod, "MockCamStack_AppendExtraCameras");
    void (*AppendRawPointer)(void*) = Symbol<decltype(AppendRawPointer)>(mod, "MockCamStack_AppendRawPointer");
    int32_t (*GetActiveGcHandles)() = Symbol<decltype(GetActiveGcHandles)>(mod, "MockCamStack_GetActiveGcHandles");
};

int TestDirect2021Stack(HMODULE mod) {
    StackControls ctrl{mod};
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
    StackControls ctrl{mod};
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

    // Unity 6 get_main_Injected returns a managed scripting wrapper pointer.
    ctrl.SetMainRawPointer(ctrl.GetManagedCamera(2));
    if (discovery.Discover(snap) != Il2CppRuntimeStatus::Ok) return 60;
    primary = snap.PrimaryCamera();
    if (!primary || !primary->isMainCamera || primary->nativePtr != ctrl.GetNativeCamera(2)) return 61;

    // Retail player mode skips injected object names. Without a tag or name
    // bonus, the active perspective view still outranks the HUD and overlay.
    ctrl.SetMainIndex(-1);
    if (discovery.Initialize(runtimeApi, Il2CppCameraDiscovery::kDefaultArrayDataOffset, false) != Il2CppRuntimeStatus::Ok ||
        discovery.Discover(snap) != Il2CppRuntimeStatus::Ok) return 58;
    primary = snap.PrimaryCamera();
    if (!snap.usedGetAllCameras || !primary || primary->isMainCamera || primary->name[0] ||
        primary->managedObject != ctrl.GetManagedCamera(2) || primary->role != Il2CppCameraRole::WorldPrimary)
        return 59;

    discovery.Reset();
    if (ctrl.GetActiveGcHandles() != 0) return 57;
    return 0;
}

int TestStrippedMainCameraFallback(HMODULE mod) {
    StackControls ctrl{mod};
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

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, [](HMODULE mod, bool injected) {
        return injected ? TestUnity6000MarshalledStack(mod) : TestDirect2021Stack(mod);
    }, nullptr, TestStrippedMainCameraFallback);
}

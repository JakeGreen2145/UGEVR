#include "../../src/Il2CppTransformHierarchy.h"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>

namespace {

using namespace ugevr::il2cpp;

struct HierarchyControls {
    void (*Reset)() = nullptr;
    void* (*GetManagedTransform)(int32_t) = nullptr;
    void* (*GetNativeTransform)(int32_t) = nullptr;
    void* (*GetDestroyedTransform)() = nullptr;
    void* (*GetNonTransformCamera)() = nullptr;
};

template <typename Fn>
bool LoadFn(HMODULE mod, const char* name, Fn& out) {
    out = reinterpret_cast<Fn>(GetProcAddress(mod, name));
    return out != nullptr;
}

bool LoadControls(HMODULE mod, HierarchyControls& c) {
    return LoadFn(mod, "MockHierarchy_Reset", c.Reset) &&
           LoadFn(mod, "MockHierarchy_GetManagedTransform", c.GetManagedTransform) &&
           LoadFn(mod, "MockHierarchy_GetNativeTransform", c.GetNativeTransform) &&
           LoadFn(mod, "MockHierarchy_GetDestroyedTransform", c.GetDestroyedTransform) &&
           LoadFn(mod, "MockHierarchy_GetNonTransformCamera", c.GetNonTransformCamera);
}

int VerifyHierarchyBehavior(HMODULE mod, Il2CppHierarchyAbiMode expectedMode, int codeBase) {
    HierarchyControls ctrl{};
    if (!LoadControls(mod, ctrl)) return codeBase + 1;
    ctrl.Reset();

    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) return codeBase + 2;

    Il2CppTransformHierarchy hierarchy;
    if (hierarchy.Initialize(api) != Il2CppRuntimeStatus::Ok) return codeBase + 3;
    if (hierarchy.AbiMode() != expectedMode) return codeBase + 4;
    if (!hierarchy.SupportsHierarchyWalk() || !hierarchy.SupportsWorldPoseWrite() || !hierarchy.SupportsLocalPoseWrite()) {
        return codeBase + 5;
    }

    Il2CppTransformHandle rig{reinterpret_cast<Il2CppObject*>(ctrl.GetManagedTransform(0)), nullptr};
    Il2CppTransformHandle weapon{reinterpret_cast<Il2CppObject*>(ctrl.GetManagedTransform(4)), nullptr};
    Il2CppTransformHandle inactive{reinterpret_cast<Il2CppObject*>(ctrl.GetManagedTransform(5)), nullptr};
    Il2CppTransformHandle cycleA{reinterpret_cast<Il2CppObject*>(ctrl.GetManagedTransform(6)), nullptr};
    Il2CppTransformHandle destroyed{reinterpret_cast<Il2CppObject*>(ctrl.GetDestroyedTransform()), nullptr};
    Il2CppTransformHandle notATransform{reinterpret_cast<Il2CppObject*>(ctrl.GetNonTransformCamera()), nullptr};

    // 1. Canonical path computation.
    std::string path;
    if (hierarchy.BuildCanonicalPath(weapon, &path) != Il2CppRuntimeStatus::Ok ||
        path != "PlayerRig/CameraOffset/RightHand/WeaponSocket") {
        return codeBase + 6;
    }

    // 2. Relative path lookup (exact, case-insensitive, leading/trailing slashes, and ".." rejection).
    Il2CppTransformHandle found{};
    if (hierarchy.FindChildByRelativePath(rig, "CameraOffset/RightHand/WeaponSocket", &found) != Il2CppRuntimeStatus::Ok ||
        found.nativePtr != ctrl.GetNativeTransform(4)) {
        return codeBase + 7;
    }
    if (hierarchy.FindChildByRelativePath(rig, "/cameraoffset/righthand/weaponsocket/", &found, true) != Il2CppRuntimeStatus::Ok ||
        found.nativePtr != ctrl.GetNativeTransform(4)) {
        return codeBase + 8;
    }
    if (hierarchy.FindChildByRelativePath(rig, "CameraOffset/../RightHand", &found) != Il2CppRuntimeStatus::InvalidArgument) {
        return codeBase + 9;
    }
    if (hierarchy.FindChildByRelativePath(rig, "CameraOffset/MissingSocket", &found) != Il2CppRuntimeStatus::NotFound) {
        return codeBase + 10;
    }

    // 3. Descendant BFS lookup + traversal budget bound.
    uint32_t visited = 0u;
    if (hierarchy.FindDescendantByName(rig, "weaponsocket", &found, true, 64u, &visited) != Il2CppRuntimeStatus::Ok ||
        found.nativePtr != ctrl.GetNativeTransform(4) || visited == 0u) {
        return codeBase + 11;
    }
    if (hierarchy.FindDescendantByName(rig, "WeaponSocket", &found, false, 2u, &visited) != Il2CppRuntimeStatus::NotFound ||
        visited != 2u) {
        return codeBase + 12;
    }

    // 3b. Wide tree: the budget bounds child lookups, not only dequeued nodes.
    {
        int32_t (*getWideRootIndex)() = nullptr;
        long (*getChildCallCount)() = nullptr;
        void (*resetChildCallCount)() = nullptr;
        if (!LoadFn(mod, "MockHierarchy_GetWideRootIndex", getWideRootIndex) ||
            !LoadFn(mod, "MockHierarchy_GetChildCallCount", getChildCallCount) ||
            !LoadFn(mod, "MockHierarchy_ResetChildCallCount", resetChildCallCount)) {
            return codeBase + 26;
        }
        Il2CppTransformHandle wideRoot{
            reinterpret_cast<Il2CppObject*>(ctrl.GetManagedTransform(getWideRootIndex())), nullptr};

        resetChildCallCount();
        if (hierarchy.FindDescendantByName(wideRoot, "MissingNode", &found, false, 1u, &visited) != Il2CppRuntimeStatus::NotFound ||
            visited != 1u || getChildCallCount() != 0) {
            return codeBase + 27;
        }

        resetChildCallCount();
        if (hierarchy.FindDescendantByName(wideRoot, "MissingNode", &found, false, 3u, &visited) != Il2CppRuntimeStatus::NotFound ||
            visited > 3u || getChildCallCount() > 3) {
            return codeBase + 28;
        }

        resetChildCallCount();
        if (hierarchy.FindDescendantByName(wideRoot, "WideLeaf", &found, false, 2u, &visited) != Il2CppRuntimeStatus::Ok ||
            visited != 2u || getChildCallCount() > 2) {
            return codeBase + 29;
        }

        // 3c. Queued child destroyed before dequeue must be revalidated and never passed to GetName/get_childCount.
        if (expectedMode == Il2CppHierarchyAbiMode::Direct2018To2023) {
            void (*setInvalidateOnGetChild)(int32_t, int32_t) = nullptr;
            long (*getDestroyedIcallHits)() = nullptr;
            if (!LoadFn(mod, "MockHierarchy_SetInvalidateOnGetChild", setInvalidateOnGetChild) ||
                !LoadFn(mod, "MockHierarchy_GetDestroyedIcallHits", getDestroyedIcallHits)) {
                return codeBase + 30;
            }
            const int32_t firstLeafIdx = getWideRootIndex() + 1;
            setInvalidateOnGetChild(1, firstLeafIdx);
            if (hierarchy.FindDescendantByName(wideRoot, "MissingNode", &found, false, 4u, &visited) != Il2CppRuntimeStatus::NotFound ||
                getDestroyedIcallHits() != 0) {
                return codeBase + 31;
            }
            ctrl.Reset();
        }
    }

    // 4. ReadPose on active WeaponSocket & inactive DebugMount.
    Il2CppTransformPose pose{};
    if (hierarchy.ReadPose(weapon, &pose) != Il2CppRuntimeStatus::Ok) return codeBase + 13;
    if (std::fabs(pose.position.x - 2.5f) > 1e-4f ||
        std::fabs(pose.localPosition.z - 0.3f) > 1e-4f ||
        !pose.hasLocalPose || !pose.hasLossyScale || !pose.hasActiveState ||
        !pose.activeInHierarchy || std::strcmp(pose.name, "WeaponSocket") != 0) {
        return codeBase + 14;
    }

    Il2CppTransformPose inactivePose{};
    if (hierarchy.ReadPose(inactive, &inactivePose) != Il2CppRuntimeStatus::Ok ||
        !inactivePose.hasActiveState || inactivePose.activeInHierarchy) {
        return codeBase + 15;
    }

    // 5. WriteWorldPose + WriteLocalPose + invalid input atomic refusal.
    const Il2CppVec3f newPos{5.0f, 1.7f, -2.25f};
    const Il2CppQuatf newRot{0.0f, 0.70710678f, 0.0f, 0.70710678f};
    if (hierarchy.WriteWorldPose(weapon, newPos, newRot) != Il2CppRuntimeStatus::Ok) return codeBase + 16;
    if (hierarchy.ReadPose(weapon, &pose) != Il2CppRuntimeStatus::Ok ||
        std::fabs(pose.position.x - 5.0f) > 1e-4f ||
        std::fabs(pose.rotation.y - 0.70710678f) > 1e-3f) {
        return codeBase + 17;
    }

    // A stale managed wrapper must never redirect a write onto its replacement.
    const Il2CppTransformHandle stale{weapon.managedObject, ctrl.GetNativeTransform(0)};
    if (hierarchy.WriteLocalPose(stale, newPos, newRot) != Il2CppRuntimeStatus::DestroyedObject ||
        hierarchy.ReadPose(stale, &pose) != Il2CppRuntimeStatus::DestroyedObject ||
        hierarchy.ReadPose(weapon, &pose) != Il2CppRuntimeStatus::Ok ||
        std::fabs(pose.localPosition.z - 0.3f) > 1e-4f) return codeBase + 38;

    // Non-unit quaternion must refuse BEFORE modifying position!
    const Il2CppVec3f bogusPos{99.0f, 99.0f, 99.0f};
    const Il2CppQuatf badQuat{0.0f, 0.0f, 0.0f, 0.0f};
    if (hierarchy.WriteWorldPose(weapon, bogusPos, badQuat) != Il2CppRuntimeStatus::InvalidArgument) return codeBase + 18;
    if (hierarchy.ReadPose(weapon, &pose) != Il2CppRuntimeStatus::Ok ||
        std::fabs(pose.position.x - 5.0f) > 1e-4f) {
        return codeBase + 19;
    }

    // 6. Cyclic parent chain, destroyed Transform, non-Transform Camera, and PAGE_NOACCESS pointer handling.
    if (hierarchy.BuildCanonicalPath(cycleA, &path) != Il2CppRuntimeStatus::InvalidArgument) return codeBase + 20;
    if (hierarchy.FindDescendantByName(cycleA, "MissingNode", &found, false, 32u, &visited) != Il2CppRuntimeStatus::NotFound ||
        visited != 2u) {
        return codeBase + 21;
    }
    if (hierarchy.ReadPose(destroyed, &pose) != Il2CppRuntimeStatus::DestroyedObject) return codeBase + 22;
    if (hierarchy.ReadPose(notATransform, &pose) != Il2CppRuntimeStatus::NotUnityObject) return codeBase + 23;

    void* noAccess = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
    if (!noAccess) return codeBase + 24;
    Il2CppTransformHandle badHandle{reinterpret_cast<Il2CppObject*>(noAccess), nullptr};
    const Il2CppRuntimeStatus badStatus = hierarchy.ReadPose(badHandle, &pose);
    VirtualFree(noAccess, 0u, MEM_RELEASE);
    if (badStatus != Il2CppRuntimeStatus::ReadFault) return codeBase + 25;

    return 0;
}

} // namespace

int main() {
    HMODULE mod2021 = LoadLibraryW(L"MockIl2CppHierarchy2021.dll");
    if (!mod2021) return 1;
    const int rc1 = VerifyHierarchyBehavior(mod2021, Il2CppHierarchyAbiMode::Direct2018To2023, 10);
    FreeLibrary(mod2021);
    if (rc1 != 0) {
        std::fprintf(stderr, "Direct 2021 hierarchy tests failed: %d\n", rc1);
        return rc1;
    }

    HMODULE mod6000 = LoadLibraryW(L"MockIl2CppHierarchy6000.dll");
    if (!mod6000) return 2;
    const int rc2 = VerifyHierarchyBehavior(mod6000, Il2CppHierarchyAbiMode::Marshalled6000, 50);
    FreeLibrary(mod6000);
    if (rc2 != 0) {
        std::fprintf(stderr, "Marshalled 6000 hierarchy tests failed: %d\n", rc2);
        return rc2;
    }

    std::printf("Il2CppTransformHierarchyContract passed\n");
    return 0;
}

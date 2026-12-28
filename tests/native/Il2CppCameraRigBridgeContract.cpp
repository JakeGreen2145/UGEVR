// Native contract tests for Il2CppCameraRigBridge across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs.
#include "../../src/Il2CppCameraRigBridge.h"

#include "AllocationProbe.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <thread>

#include "MockIl2CppRigFlags.h"

namespace {

using namespace ugevr::il2cpp;

struct MockApi {
    HMODULE mod;
    void (*resetState)(uint32_t) = Symbol<decltype(resetState)>(mod, "MockResetState");
    void (*setFlags)(uint32_t) = Symbol<decltype(setFlags)>(mod, "MockSetFlags");
    void (*destroyObject)(void*) = Symbol<decltype(destroyObject)>(mod, "MockDestroyObject");
    void (*replaceNativeTransform)(void*, float, float, float) = Symbol<decltype(replaceNativeTransform)>(mod, "MockReplaceNativeTransform");
    Il2CppObject* (*getRigRoot)() = Symbol<decltype(getRigRoot)>(mod, "MockGetRigRoot");
    Il2CppObject* (*getLeftHand)() = Symbol<decltype(getLeftHand)>(mod, "MockGetLeftHand");
    Il2CppObject* (*getRightHand)() = Symbol<decltype(getRightHand)>(mod, "MockGetRightHand");
    Il2CppObject* (*getExtraMount)(uint32_t) = Symbol<decltype(getExtraMount)>(mod, "MockGetExtraMount");
    Il2CppObject* (*getWrongType)() = Symbol<decltype(getWrongType)>(mod, "MockGetWrongType");
    Il2CppObject* (*getDestroyed)() = Symbol<decltype(getDestroyed)>(mod, "MockGetDestroyed");
    uint32_t (*activeGcHandles)() = Symbol<decltype(activeGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*gcHandleFreeCalls)() = Symbol<decltype(gcHandleFreeCalls)>(mod, "MockGcHandleFreeCalls");
    uint32_t (*totalIcallCalls)() = Symbol<decltype(totalIcallCalls)>(mod, "MockTotalIcallCalls");
    uint32_t (*setPoseCalls)() = Symbol<decltype(setPoseCalls)>(mod, "MockSetPoseCalls");
    uint32_t (*deadIcallCalls)() = Symbol<decltype(deadIcallCalls)>(mod, "MockDeadIcallCalls");
};

bool Near(float a, float b) noexcept { return std::fabs(a - b) <= 1e-3f; }

int RunAbiSuite(HMODULE mod, bool isUnity6000) {
    const auto expectedAbi = isUnity6000 ? Il2CppRigAbiMode::Marshalled6000 : Il2CppRigAbiMode::Direct2018To2023;
    const char* dllName = isUnity6000 ? "Unity 6000" : "Direct";
    MockApi mock{mod};

    mock.resetState(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { return 3; }

    Il2CppCameraRigBridge rig;
    if (rig.Initialize(api) != Il2CppRigStatus::Ok) { return 4; }
    if (!rig.IsInitialized() || rig.AbiMode() != expectedAbi ||
        rig.OwnerThreadId() != GetCurrentThreadId() ||
        !rig.Diagnostics().supportsReversibleWorldWrite ||
        !rig.Diagnostics().supportsReversibleLocalWrite) {
        return 5;
    }

    // --- 1. SEH safety (PAGE_NOACCESS), wrong-type, destroyed, and invalid pose fail-closed ---
    void* noAccess = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
    if (!noAccess) { return 6; }
    Il2CppRigPose pose{};
    if (rig.ReadWorldPose(static_cast<Il2CppObject*>(noAccess), &pose) != Il2CppRigStatus::ReadFault) {
        VirtualFree(noAccess, 0u, MEM_RELEASE);
        return 7;
    }
    VirtualFree(noAccess, 0u, MEM_RELEASE);

    if (rig.ReadWorldPose(mock.getWrongType(), &pose) != Il2CppRigStatus::InvalidObjectType ||
        rig.ReadWorldPose(mock.getDestroyed(), &pose) != Il2CppRigStatus::DestroyedObject ||
        mock.deadIcallCalls() != 0u) {
        return 8;
    }

    const uint32_t icallsBeforeInvalid = mock.totalIcallCalls();
    Il2CppRigPose nanPos{{std::numeric_limits<float>::quiet_NaN(), 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
    Il2CppRigPose zeroQuat{{0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 0.0f}};
    Il2CppRigPose nonUnitQuat{{0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 2.0f}};
    if (rig.WriteWorldPose(mock.getRigRoot(), nanPos) != Il2CppRigStatus::InvalidValue ||
        rig.WriteWorldPose(mock.getRigRoot(), zeroQuat) != Il2CppRigStatus::InvalidValue ||
        rig.WriteLocalPose(mock.getLeftHand(), nonUnitQuat) != Il2CppRigStatus::InvalidValue ||
        mock.totalIcallCalls() != icallsBeforeInvalid) {
        return 9;
    }

    // --- 2. World (HMD rig root) & Local (Left/Right hand mounts) read + reversible write + restore ---
    Il2CppRigPose origRoot{}, origLeft{}, origRight{};
    if (rig.ReadWorldPose(mock.getRigRoot(), &origRoot) != Il2CppRigStatus::Ok ||
        !Near(origRoot.position.x, 1.0f) || !Near(origRoot.position.y, 1.7f) ||
        rig.ReadLocalPose(mock.getLeftHand(), &origLeft) != Il2CppRigStatus::Ok ||
        !Near(origLeft.position.x, -0.3f) ||
        rig.ReadLocalPose(mock.getRightHand(), &origRight) != Il2CppRigStatus::Ok ||
        !Near(origRight.position.x, 0.3f)) {
        return 10;
    }

    const float invSqrt2 = 0.70710678f;
    Il2CppRigPose vrRoot{{2.0f, 1.85f, 3.0f}, {0.0f, invSqrt2, 0.0f, invSqrt2}};
    Il2CppRigPose vrLeft{{-0.25f, -0.2f, 0.45f}, {0.0f, 0.0f, invSqrt2, invSqrt2}};
    Il2CppRigPose vrRight{{0.25f, -0.2f, 0.45f}, {invSqrt2, 0.0f, 0.0f, invSqrt2}};

    if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::Ok ||
        rig.WriteLocalPose(mock.getLeftHand(), vrLeft) != Il2CppRigStatus::Ok ||
        rig.WriteLocalPose(mock.getRightHand(), vrRight) != Il2CppRigStatus::Ok) {
        return 11;
    }
    if (rig.TrackedMountCount() != 3u || mock.activeGcHandles() != 3u) {
        return 12;
    }

    // --- 3. 1,000-frame steady-state 0-heap-alloc & 0-extra-GC-handle reuse ---
    CheckAllocationProbe();

    g_allocCount.store(0u, std::memory_order_relaxed);
    g_countAllocs.store(true, std::memory_order_release);
    for (int frame = 0; frame < 1000; ++frame) {
        Il2CppRigPose curRoot{}, curLeft{};
        Il2CppRigPose nextRoot{{2.0f + static_cast<float>(frame % 5) * 0.01f, 1.85f, 3.0f}, {0.0f, invSqrt2, 0.0f, invSqrt2}};
        Il2CppRigPose nextLeft{{-0.25f, -0.2f, 0.45f + static_cast<float>(frame % 5) * 0.01f}, {0.0f, 0.0f, invSqrt2, invSqrt2}};
        if (rig.ReadWorldPose(mock.getRigRoot(), &curRoot) != Il2CppRigStatus::Ok ||
            rig.ReadLocalPose(mock.getLeftHand(), &curLeft) != Il2CppRigStatus::Ok ||
            rig.WriteWorldPose(mock.getRigRoot(), nextRoot) != Il2CppRigStatus::Ok ||
            rig.WriteLocalPose(mock.getLeftHand(), nextLeft) != Il2CppRigStatus::Ok) {
            g_countAllocs.store(false, std::memory_order_release);
            return 16;
        }
    }
    g_countAllocs.store(false, std::memory_order_release);
    if (g_allocCount.load(std::memory_order_acquire) != 0u ||
        rig.TrackedMountCount() != 3u || mock.activeGcHandles() != 3u) {
        return 17;
    }

    // --- 4. Owner-thread guard regression: wrong thread touches 0 icalls and 0 mounts ---
    {
        const uint32_t icallsBefore = mock.totalIcallCalls();
        const uint32_t gcBefore = mock.activeGcHandles();
        std::atomic<int> wtRc{0};
        std::thread worker([&]() {
            Il2CppRigPose wp{};
            if (rig.ReadWorldPose(mock.getRigRoot(), &wp) != Il2CppRigStatus::WrongThread) { wtRc = 1; return; }
            if (rig.ReadLocalPose(mock.getLeftHand(), &wp) != Il2CppRigStatus::WrongThread) { wtRc = 2; return; }
            if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::WrongThread) { wtRc = 3; return; }
            if (rig.WriteLocalPose(mock.getLeftHand(), vrLeft) != Il2CppRigStatus::WrongThread) { wtRc = 4; return; }
            if (rig.RestoreMount(mock.getRigRoot()) != Il2CppRigStatus::WrongThread) { wtRc = 5; return; }
            if (rig.RestoreAll(nullptr) != Il2CppRigStatus::WrongThread) { wtRc = 6; return; }
            if (rig.Reset() != Il2CppRigStatus::WrongThread) { wtRc = 7; return; }
            if (rig.Initialize(api) != Il2CppRigStatus::WrongThread) { wtRc = 8; return; }
        });
        worker.join();
        if (wtRc.load() != 0 || mock.totalIcallCalls() != icallsBefore || mock.activeGcHandles() != gcBefore) {
            return 20;
        }
    }

    // --- 5. Mid-session destroyed mount skip + rejected restore Reset() retry ---
    mock.destroyObject(mock.getRightHand());
    mock.setFlags(kRejectRestoreWrite);
    if (rig.Reset() != Il2CppRigStatus::WriteVerificationFailed || !rig.IsInitialized() ||
        rig.TrackedMountCount() != 2u) {
        return 25;
    }
    mock.setFlags(0u);
    Il2CppRigRestoreSummary sum{};
    if (rig.RestoreAll(&sum) != Il2CppRigStatus::Ok ||
        sum.restoredCount != 2u || sum.faultCount != 0u ||
        rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
        return 26;
    }

    // Verify original poses restored exactly after 1,000 frames + retry
    Il2CppRigPose afterRoot{}, afterLeft{};
    if (rig.ReadWorldPose(mock.getRigRoot(), &afterRoot) != Il2CppRigStatus::Ok ||
        !Near(afterRoot.position.x, origRoot.position.x) ||
        !Near(afterRoot.position.y, origRoot.position.y) ||
        !Near(afterRoot.rotation.w, origRoot.rotation.w) ||
        rig.ReadLocalPose(mock.getLeftHand(), &afterLeft) != Il2CppRigStatus::Ok ||
        !Near(afterLeft.position.x, origLeft.position.x) ||
        !Near(afterLeft.rotation.w, origLeft.rotation.w)) {
        return 27;
    }

    // --- 6. Partial-write fault rollback (set_rotation faults -> position rolled back, 0 leaked GC handles) ---
    mock.setFlags(kFaultOnSetRotation);
    if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::ReadFault ||
        rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
        return 30;
    }
    mock.setFlags(0u);
    if (rig.ReadWorldPose(mock.getRigRoot(), &afterRoot) != Il2CppRigStatus::Ok ||
        !Near(afterRoot.position.x, origRoot.position.x)) {
        return 31;
    }

    // A setter can mutate before raising a fault. Keep the baseline until
    // a verified restore, even when position rollback alone succeeded.
    for (auto fault : {kFaultAfterPosition, kFaultAfterRotation}) {
        mock.setFlags(fault);
        if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::ReadFault ||
            rig.TrackedMountCount() != 1u || mock.activeGcHandles() != 1u) {
            return 70;
        }
        mock.setFlags(0u);
        if (rig.RestoreMount(mock.getRigRoot()) != Il2CppRigStatus::Ok ||
            rig.ReadWorldPose(mock.getRigRoot(), &afterRoot) != Il2CppRigStatus::Ok ||
            !Near(afterRoot.position.x, origRoot.position.x) || !Near(afterRoot.rotation.w, origRoot.rotation.w) ||
            rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
            return 71;
        }
    }

    // --- 7. Mid-setter destruction (set_position destroys transform -> set_rotation never called on dead target) ---
    mock.setFlags(kDestroyOnSetPosition);
    if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::DestroyedObject ||
        mock.deadIcallCalls() != 0u || rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
        return 32;
    }
    mock.resetState(0u);

    // --- 7b. Replacement native Transform identity mismatch: RestoreAll must skip with 0 setters ---
    {
        if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::Ok ||
            rig.TrackedMountCount() != 1u || mock.activeGcHandles() != 1u) {
            return 330;
        }
        mock.replaceNativeTransform(mock.getRigRoot(), 99.0f, 88.0f, 77.0f);
        const uint32_t settersBefore = mock.setPoseCalls();
        Il2CppRigRestoreSummary replSum{};
        if (rig.RestoreAll(&replSum) != Il2CppRigStatus::Ok ||
            replSum.skippedDestroyedCount != 1u || replSum.restoredCount != 0u ||
            rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u ||
            mock.setPoseCalls() != settersBefore) {
            std::fprintf(stderr, "%s replacement-native restore violated identity guard (setters=%u->%u)\n",
                         dllName, settersBefore, mock.setPoseCalls());
            return 331;
        }
        Il2CppRigPose replPose{};
        if (rig.ReadWorldPose(mock.getRigRoot(), &replPose) != Il2CppRigStatus::Ok ||
            !Near(replPose.position.x, 99.0f) || !Near(replPose.position.y, 88.0f) ||
            !Near(replPose.position.z, 77.0f)) {
            return 332;
        }
        mock.resetState(0u);
    }

    // --- 8. Bounded capacity (32 mounts ok, 33rd fails closed with CapacityReached) ---
    for (uint32_t i = 0u; i < Il2CppCameraRigBridge::kMaxTrackedMounts; ++i) {
        if (rig.WriteWorldPose(mock.getExtraMount(i), vrRoot) != Il2CppRigStatus::Ok) {
            return 35;
        }
    }
    if (rig.WriteWorldPose(mock.getExtraMount(32u), vrRoot) != Il2CppRigStatus::CapacityReached) {
        return 36;
    }
    if (rig.Reset() != Il2CppRigStatus::Ok || rig.IsInitialized() || mock.activeGcHandles() != 0u) {
        return 37;
    }

    // --- 9. Partial strip (local stripped) & full strip fail-closed ---
    mock.resetState(kStripLocal);
    Il2CppCameraRigBridge worldOnly;
    if (worldOnly.Initialize(api) != Il2CppRigStatus::Ok ||
        !worldOnly.Diagnostics().supportsReversibleWorldWrite ||
        worldOnly.Diagnostics().supportsReversibleLocalWrite ||
        worldOnly.WriteLocalPose(mock.getLeftHand(), vrLeft) != Il2CppRigStatus::MissingExport) {
        return 40;
    }
    (void)worldOnly.Reset();

    mock.resetState(kStripAll);
    Il2CppCameraRigBridge stripped;
    if (stripped.Initialize(api) != Il2CppRigStatus::MissingExport || stripped.IsInitialized()) {
        return 41;
    }

    // --- 10. Off-thread destructor custody (0 il2cpp_gchandle_free calls off-thread) ---
    mock.resetState(0u);
    {
        auto* heapRig = new Il2CppCameraRigBridge();
        if (heapRig->Initialize(api) != Il2CppRigStatus::Ok ||
            heapRig->WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::Ok ||
            mock.activeGcHandles() != 1u) {
            delete heapRig;
            return 45;
        }
        const uint32_t freesBefore = mock.gcHandleFreeCalls();
        const uint32_t icallsBefore = mock.totalIcallCalls();
        std::thread dtorThread([heapRig]() { delete heapRig; });
        dtorThread.join();
        if (mock.gcHandleFreeCalls() != freesBefore ||
            mock.totalIcallCalls() != icallsBefore ||
            mock.activeGcHandles() != 1u) {
            return 46;
        }
    }

    // --- 11. Regression: wrapper rebound to replacement native Transform mid-write ---
    // Must fail closed with DestroyedObject and send ZERO set_rotation / rollback writes to replacement.
    mock.resetState(kRebindOnSetPosition);
    {
        Il2CppCameraRigBridge rebindRig;
        if (rebindRig.Initialize(api) != Il2CppRigStatus::Ok) {
            return 47;
        }
        const uint32_t setsBefore = mock.setPoseCalls();
        const Il2CppRigStatus rebindSt = rebindRig.WriteWorldPose(mock.getRigRoot(), vrRoot);
        if (rebindSt != Il2CppRigStatus::DestroyedObject ||
            mock.setPoseCalls() != setsBefore + 1u ||
            rebindRig.TrackedMountCount() != 0u) {
            return 48;
        }
        // Verify replacement Transform pose was never mutated by set_rotation or rollback.
        Il2CppRigPose replPose{};
        if (rebindRig.ReadWorldPose(mock.getRigRoot(), &replPose) != Il2CppRigStatus::Ok ||
            std::fabs(replPose.rotation.w - 1.0f) > 1e-4f ||
            std::fabs(replPose.rotation.x) > 1e-4f ||
            std::fabs(replPose.rotation.y) > 1e-4f ||
            std::fabs(replPose.rotation.z) > 1e-4f) {
            return 49;
        }
        (void)rebindRig.Reset();
    }
    return 0;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, RunAbiSuite);
}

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
    void (*resetState)(uint32_t) = nullptr;
    void (*setFlags)(uint32_t) = nullptr;
    void (*destroyObject)(void*) = nullptr;
    void (*replaceNativeTransform)(void*, float, float, float) = nullptr;
    Il2CppObject* (*getRigRoot)() = nullptr;
    Il2CppObject* (*getLeftHand)() = nullptr;
    Il2CppObject* (*getRightHand)() = nullptr;
    Il2CppObject* (*getExtraMount)(uint32_t) = nullptr;
    Il2CppObject* (*getWrongType)() = nullptr;
    Il2CppObject* (*getDestroyed)() = nullptr;
    uint32_t (*activeGcHandles)() = nullptr;
    uint32_t (*gcHandleFreeCalls)() = nullptr;
    uint32_t (*totalIcallCalls)() = nullptr;
    uint32_t (*setPoseCalls)() = nullptr;
    uint32_t (*deadIcallCalls)() = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetState = reinterpret_cast<decltype(m.resetState)>(load("MockResetState"));
    m.setFlags = reinterpret_cast<decltype(m.setFlags)>(load("MockSetFlags"));
    m.destroyObject = reinterpret_cast<decltype(m.destroyObject)>(load("MockDestroyObject"));
    m.replaceNativeTransform = reinterpret_cast<decltype(m.replaceNativeTransform)>(load("MockReplaceNativeTransform"));
    m.getRigRoot = reinterpret_cast<decltype(m.getRigRoot)>(load("MockGetRigRoot"));
    m.getLeftHand = reinterpret_cast<decltype(m.getLeftHand)>(load("MockGetLeftHand"));
    m.getRightHand = reinterpret_cast<decltype(m.getRightHand)>(load("MockGetRightHand"));
    m.getExtraMount = reinterpret_cast<decltype(m.getExtraMount)>(load("MockGetExtraMount"));
    m.getWrongType = reinterpret_cast<decltype(m.getWrongType)>(load("MockGetWrongType"));
    m.getDestroyed = reinterpret_cast<decltype(m.getDestroyed)>(load("MockGetDestroyed"));
    m.activeGcHandles = reinterpret_cast<decltype(m.activeGcHandles)>(load("MockActiveGcHandles"));
    m.gcHandleFreeCalls = reinterpret_cast<decltype(m.gcHandleFreeCalls)>(load("MockGcHandleFreeCalls"));
    m.totalIcallCalls = reinterpret_cast<decltype(m.totalIcallCalls)>(load("MockTotalIcallCalls"));
    m.setPoseCalls = reinterpret_cast<decltype(m.setPoseCalls)>(load("MockSetPoseCalls"));
    m.deadIcallCalls = reinterpret_cast<decltype(m.deadIcallCalls)>(load("MockDeadIcallCalls"));
    return m.resetState && m.setFlags && m.destroyObject && m.replaceNativeTransform &&
           m.getRigRoot && m.getLeftHand && m.getRightHand && m.getExtraMount &&
           m.getWrongType && m.getDestroyed && m.activeGcHandles && m.gcHandleFreeCalls &&
           m.totalIcallCalls && m.setPoseCalls && m.deadIcallCalls;
}

bool Near(float a, float b) noexcept { return std::fabs(a - b) <= 1e-3f; }

int RunAbiSuite(const char* dllName, Il2CppRigAbiMode expectedAbi) {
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

        Il2CppCameraRigBridge rig;
        if (rig.Initialize(api) != Il2CppRigStatus::Ok) { suiteRc = 4; goto cleanup; }
        if (!rig.IsInitialized() || rig.AbiMode() != expectedAbi ||
            rig.OwnerThreadId() != GetCurrentThreadId() ||
            !rig.Diagnostics().supportsReversibleWorldWrite ||
            !rig.Diagnostics().supportsReversibleLocalWrite) {
            suiteRc = 5; goto cleanup;
        }

        // --- 1. SEH safety (PAGE_NOACCESS), wrong-type, destroyed, and invalid pose fail-closed ---
        void* noAccess = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        if (!noAccess) { suiteRc = 6; goto cleanup; }
        Il2CppRigPose pose{};
        if (rig.ReadWorldPose(static_cast<Il2CppObject*>(noAccess), &pose) != Il2CppRigStatus::ReadFault) {
            VirtualFree(noAccess, 0u, MEM_RELEASE);
            suiteRc = 7; goto cleanup;
        }
        VirtualFree(noAccess, 0u, MEM_RELEASE);

        if (rig.ReadWorldPose(mock.getWrongType(), &pose) != Il2CppRigStatus::InvalidObjectType ||
            rig.ReadWorldPose(mock.getDestroyed(), &pose) != Il2CppRigStatus::DestroyedObject ||
            mock.deadIcallCalls() != 0u) {
            suiteRc = 8; goto cleanup;
        }

        const uint32_t icallsBeforeInvalid = mock.totalIcallCalls();
        Il2CppRigPose nanPos{{std::numeric_limits<float>::quiet_NaN(), 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
        Il2CppRigPose zeroQuat{{0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 0.0f}};
        Il2CppRigPose nonUnitQuat{{0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 2.0f}};
        if (rig.WriteWorldPose(mock.getRigRoot(), nanPos) != Il2CppRigStatus::InvalidValue ||
            rig.WriteWorldPose(mock.getRigRoot(), zeroQuat) != Il2CppRigStatus::InvalidValue ||
            rig.WriteLocalPose(mock.getLeftHand(), nonUnitQuat) != Il2CppRigStatus::InvalidValue ||
            mock.totalIcallCalls() != icallsBeforeInvalid) {
            suiteRc = 9; goto cleanup;
        }

        // --- 2. World (HMD rig root) & Local (Left/Right hand mounts) read + reversible write + restore ---
        Il2CppRigPose origRoot{}, origLeft{}, origRight{};
        if (rig.ReadWorldPose(mock.getRigRoot(), &origRoot) != Il2CppRigStatus::Ok ||
            !Near(origRoot.position.x, 1.0f) || !Near(origRoot.position.y, 1.7f) ||
            rig.ReadLocalPose(mock.getLeftHand(), &origLeft) != Il2CppRigStatus::Ok ||
            !Near(origLeft.position.x, -0.3f) ||
            rig.ReadLocalPose(mock.getRightHand(), &origRight) != Il2CppRigStatus::Ok ||
            !Near(origRight.position.x, 0.3f)) {
            suiteRc = 10; goto cleanup;
        }

        const float invSqrt2 = 0.70710678f;
        Il2CppRigPose vrRoot{{2.0f, 1.85f, 3.0f}, {0.0f, invSqrt2, 0.0f, invSqrt2}};
        Il2CppRigPose vrLeft{{-0.25f, -0.2f, 0.45f}, {0.0f, 0.0f, invSqrt2, invSqrt2}};
        Il2CppRigPose vrRight{{0.25f, -0.2f, 0.45f}, {invSqrt2, 0.0f, 0.0f, invSqrt2}};

        if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::Ok ||
            rig.WriteLocalPose(mock.getLeftHand(), vrLeft) != Il2CppRigStatus::Ok ||
            rig.WriteLocalPose(mock.getRightHand(), vrRight) != Il2CppRigStatus::Ok) {
            suiteRc = 11; goto cleanup;
        }
        if (rig.TrackedMountCount() != 3u || mock.activeGcHandles() != 3u) {
            suiteRc = 12; goto cleanup;
        }

        // --- 3. 1,000-frame steady-state 0-heap-alloc & 0-extra-GC-handle reuse ---
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
        int* probe = new int(17);
        delete probe;
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) == 0u) { suiteRc = 15; goto cleanup; }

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
                suiteRc = 16; goto cleanup;
            }
        }
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) != 0u ||
            rig.TrackedMountCount() != 3u || mock.activeGcHandles() != 3u) {
            suiteRc = 17; goto cleanup;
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
                suiteRc = 20; goto cleanup;
            }
        }

        // --- 5. Mid-session destroyed mount skip + rejected restore Reset() retry ---
        mock.destroyObject(mock.getRightHand());
        mock.setFlags(kRejectRestoreWrite);
        if (rig.Reset() != Il2CppRigStatus::WriteVerificationFailed || !rig.IsInitialized() ||
            rig.TrackedMountCount() != 2u) {
            suiteRc = 25; goto cleanup;
        }
        mock.setFlags(0u);
        Il2CppRigRestoreSummary sum{};
        if (rig.RestoreAll(&sum) != Il2CppRigStatus::Ok ||
            sum.restoredCount != 2u || sum.faultCount != 0u ||
            rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 26; goto cleanup;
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
            suiteRc = 27; goto cleanup;
        }

        // --- 6. Partial-write fault rollback (set_rotation faults -> position rolled back, 0 leaked GC handles) ---
        mock.setFlags(kFaultOnSetRotation);
        if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::ReadFault ||
            rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 30; goto cleanup;
        }
        mock.setFlags(0u);
        if (rig.ReadWorldPose(mock.getRigRoot(), &afterRoot) != Il2CppRigStatus::Ok ||
            !Near(afterRoot.position.x, origRoot.position.x)) {
            suiteRc = 31; goto cleanup;
        }

        // A setter can mutate before raising a fault. Keep the baseline until
        // a verified restore, even when position rollback alone succeeded.
        for (auto fault : {kFaultAfterPosition, kFaultAfterRotation}) {
            mock.setFlags(fault);
            if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::ReadFault ||
                rig.TrackedMountCount() != 1u || mock.activeGcHandles() != 1u) {
                suiteRc = 70; goto cleanup;
            }
            mock.setFlags(0u);
            if (rig.RestoreMount(mock.getRigRoot()) != Il2CppRigStatus::Ok ||
                rig.ReadWorldPose(mock.getRigRoot(), &afterRoot) != Il2CppRigStatus::Ok ||
                !Near(afterRoot.position.x, origRoot.position.x) || !Near(afterRoot.rotation.w, origRoot.rotation.w) ||
                rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
                suiteRc = 71; goto cleanup;
            }
        }

        // --- 7. Mid-setter destruction (set_position destroys transform -> set_rotation never called on dead target) ---
        mock.setFlags(kDestroyOnSetPosition);
        if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::DestroyedObject ||
            mock.deadIcallCalls() != 0u || rig.TrackedMountCount() != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 32; goto cleanup;
        }
        mock.resetState(0u);

        // --- 7b. Replacement native Transform identity mismatch: RestoreAll must skip with 0 setters ---
        {
            if (rig.WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::Ok ||
                rig.TrackedMountCount() != 1u || mock.activeGcHandles() != 1u) {
                suiteRc = 330; goto cleanup;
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
                suiteRc = 331; goto cleanup;
            }
            Il2CppRigPose replPose{};
            if (rig.ReadWorldPose(mock.getRigRoot(), &replPose) != Il2CppRigStatus::Ok ||
                !Near(replPose.position.x, 99.0f) || !Near(replPose.position.y, 88.0f) ||
                !Near(replPose.position.z, 77.0f)) {
                suiteRc = 332; goto cleanup;
            }
            mock.resetState(0u);
        }

        // --- 8. Bounded capacity (32 mounts ok, 33rd fails closed with CapacityReached) ---
        for (uint32_t i = 0u; i < Il2CppCameraRigBridge::kMaxTrackedMounts; ++i) {
            if (rig.WriteWorldPose(mock.getExtraMount(i), vrRoot) != Il2CppRigStatus::Ok) {
                suiteRc = 35; goto cleanup;
            }
        }
        if (rig.WriteWorldPose(mock.getExtraMount(32u), vrRoot) != Il2CppRigStatus::CapacityReached) {
            suiteRc = 36; goto cleanup;
        }
        if (rig.Reset() != Il2CppRigStatus::Ok || rig.IsInitialized() || mock.activeGcHandles() != 0u) {
            suiteRc = 37; goto cleanup;
        }

        // --- 9. Partial strip (local stripped) & full strip fail-closed ---
        mock.resetState(kStripLocal);
        Il2CppCameraRigBridge worldOnly;
        if (worldOnly.Initialize(api) != Il2CppRigStatus::Ok ||
            !worldOnly.Diagnostics().supportsReversibleWorldWrite ||
            worldOnly.Diagnostics().supportsReversibleLocalWrite ||
            worldOnly.WriteLocalPose(mock.getLeftHand(), vrLeft) != Il2CppRigStatus::MissingExport) {
            suiteRc = 40; goto cleanup;
        }
        (void)worldOnly.Reset();

        mock.resetState(kStripAll);
        Il2CppCameraRigBridge stripped;
        if (stripped.Initialize(api) != Il2CppRigStatus::MissingExport || stripped.IsInitialized()) {
            suiteRc = 41; goto cleanup;
        }

        // --- 10. Off-thread destructor custody (0 il2cpp_gchandle_free calls off-thread) ---
        mock.resetState(0u);
        {
            auto* heapRig = new Il2CppCameraRigBridge();
            if (heapRig->Initialize(api) != Il2CppRigStatus::Ok ||
                heapRig->WriteWorldPose(mock.getRigRoot(), vrRoot) != Il2CppRigStatus::Ok ||
                mock.activeGcHandles() != 1u) {
                delete heapRig;
                suiteRc = 45; goto cleanup;
            }
            const uint32_t freesBefore = mock.gcHandleFreeCalls();
            const uint32_t icallsBefore = mock.totalIcallCalls();
            std::thread dtorThread([heapRig]() { delete heapRig; });
            dtorThread.join();
            if (mock.gcHandleFreeCalls() != freesBefore ||
                mock.totalIcallCalls() != icallsBefore ||
                mock.activeGcHandles() != 1u) {
                suiteRc = 46; goto cleanup;
            }
        }

        // --- 11. Regression: wrapper rebound to replacement native Transform mid-write ---
        // Must fail closed with DestroyedObject and send ZERO set_rotation / rollback writes to replacement.
        mock.resetState(kRebindOnSetPosition);
        {
            Il2CppCameraRigBridge rebindRig;
            if (rebindRig.Initialize(api) != Il2CppRigStatus::Ok) {
                suiteRc = 47; goto cleanup;
            }
            const uint32_t setsBefore = mock.setPoseCalls();
            const Il2CppRigStatus rebindSt = rebindRig.WriteWorldPose(mock.getRigRoot(), vrRoot);
            if (rebindSt != Il2CppRigStatus::DestroyedObject ||
                mock.setPoseCalls() != setsBefore + 1u ||
                rebindRig.TrackedMountCount() != 0u) {
                suiteRc = 48; goto cleanup;
            }
            // Verify replacement Transform pose was never mutated by set_rotation or rollback.
            Il2CppRigPose replPose{};
            if (rebindRig.ReadWorldPose(mock.getRigRoot(), &replPose) != Il2CppRigStatus::Ok ||
                std::fabs(replPose.rotation.w - 1.0f) > 1e-4f ||
                std::fabs(replPose.rotation.x) > 1e-4f ||
                std::fabs(replPose.rotation.y) > 1e-4f ||
                std::fabs(replPose.rotation.z) > 1e-4f) {
                suiteRc = 49; goto cleanup;
            }
            (void)rebindRig.Reset();
        }
    }
cleanup:
    FreeLibrary(mod);
    return suiteRc;
}

} // namespace

int main() {
    if (const int rc = RunAbiSuite("MockIl2CppRig2021.dll", Il2CppRigAbiMode::Direct2018To2023)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppRig6000.dll", Il2CppRigAbiMode::Marshalled6000)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppCameraRigBridge contract tests passed (Direct 2018-2023 + Marshalled 6000, 1000-frame 0-alloc)\n");
    return 0;
}

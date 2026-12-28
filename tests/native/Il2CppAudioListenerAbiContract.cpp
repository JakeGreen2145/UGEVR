#include "../../src/Il2CppAudioListenerAbi.h"

#include <cmath>
#include <limits>

#include "Il2CppAbiContract.h"
#include "../../src/Il2CppAbiSupport.h"

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnFindObjects = 1u << 4;
constexpr uint32_t kFaultOnGetPosition = 1u << 5;
constexpr uint32_t kStripIsActiveAndEnabled = 1u << 7;

// Simulate two ABI modules linked into a single executable. A callback holding
// one module's lock may enter another without losing its original ownership.
void TestIndependentAbiLocks() {
    using namespace ugevr::il2cpp;
    AbiStateLock audio{}, other{};
    {
        SrwExclusiveGuard owner(audio);
        Require(!owner.IsReentrant(), "First acquisition rejected");
        {
            SrwExclusiveGuard separate(other);
            Require(!separate.IsReentrant(), "Writer ID leaked across ABI modules");
            SrwSharedGuard read(audio);
            SrwExclusiveGuard write(audio);
            Require(read.IsReentrant() && write.IsReentrant(), "Nested ABI call admitted");
        }
        Require(audio.HeldBy(owner.CallerThreadId()), "Nested release lost outer ownership");
    }
    SrwSharedGuard read(audio);
    Require(!read.IsReentrant(), "Reader rejected after writer release");
}

bool Near(float a, float b, float eps = 1e-3f) {
    return std::fabs(a - b) <= eps;
}

struct MockExports {
    HMODULE mod;
    void (*ResetState)(uint32_t) = Symbol<decltype(ResetState)>(mod, "MockResetState");
    void (*SetFlags)(uint32_t) = Symbol<decltype(SetFlags)>(mod, "MockSetFlags");
    void (*SetReentrancyHook)(void(__cdecl*)()) = Symbol<decltype(SetReentrancyHook)>(mod, "MockSetReentrancyHook");
    void* (*GetActiveListener)() = Symbol<decltype(GetActiveListener)>(mod, "MockGetActiveListener");
    void* (*GetWrongTypeObject)() = Symbol<decltype(GetWrongTypeObject)>(mod, "MockGetWrongTypeObject");
    void (*ReplaceActiveTransformNativePtr)() = Symbol<decltype(ReplaceActiveTransformNativePtr)>(mod, "MockReplaceActiveTransformNativePtr");
    uint32_t (*GetReplacementSetterCalls)() = Symbol<decltype(GetReplacementSetterCalls)>(mod, "MockGetReplacementSetterCalls");
    uint32_t (*GetDisabledSetterCalls)() = Symbol<decltype(GetDisabledSetterCalls)>(mod, "MockGetDisabledSetterCalls");
    uint32_t (*GetActiveSetterCalls)() = Symbol<decltype(GetActiveSetterCalls)>(mod, "MockGetActiveSetterCalls");
    uint32_t (*ActiveGcHandles)() = Symbol<decltype(ActiveGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*FreeGcHandleCalls)() = Symbol<decltype(FreeGcHandleCalls)>(mod, "MockFreeGcHandleCalls");
    uint32_t (*FindObjectsCalls)() = Symbol<decltype(FindObjectsCalls)>(mod, "MockFindObjectsCalls");
    void* (*MarshalNativeToManaged)(void*, void*) = Symbol<decltype(MarshalNativeToManaged)>(mod, "MockMarshalNativeToManaged");
};

int RunSuite(const AbiExports& abi, HMODULE mockMod, bool isUnity6000) {
    MockExports mock{mockMod};
    mock.ResetState(0u);
    {
        UgevrIl2CppAudioInitParams p{sizeof(p), UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION, mockMod};
        p.abiOverride = 9u;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_InvalidValue, "Expected InvalidValue on bad abiOverride");

        p.abiOverride = 0u;
        p.arrayDataOffset = 8u;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_InvalidArgument, "Expected InvalidArgument on bad arrayDataOffset");

        // Dirty buffer zero-on-error when not initialized.
        UgevrIl2CppAudioListenerInfoC dirtyInfo{};
        std::memset(&dirtyInfo, 0xAA, sizeof(dirtyInfo));
        dirtyInfo.structSize = sizeof(dirtyInfo);
        dirtyInfo.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.DiscoverActiveListener(0u, &dirtyInfo) == UgevrIl2CppAudio_NotInitialized, "Expected NotInitialized");
        Require(dirtyInfo.found == 0u && dirtyInfo.isActiveAndEnabled == 0u &&
                dirtyInfo.listenerObject == nullptr && dirtyInfo.transformNativePtr == nullptr &&
                dirtyInfo.worldPose.posX == 0.0f && dirtyInfo.worldPose.rotW == 0.0f,
            "Dirty listener info buffer must be zeroed on error");

        UgevrIl2CppAudioPoseC dirtyPose{};
        std::memset(&dirtyPose, 0xBB, sizeof(dirtyPose));
        Require(abi.ReadListenerPose(mock.GetActiveListener(), &dirtyPose) == UgevrIl2CppAudio_NotInitialized &&
                dirtyPose.posX == 0.0f && dirtyPose.rotW == 0.0f,
            "Dirty pose buffer must be zeroed on error");

        UgevrIl2CppAudioPoseC validPose{ 2.0f, 3.0f, 4.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        std::memset(&dirtyInfo, 0xAA, sizeof(dirtyInfo));
        dirtyInfo.structSize = sizeof(dirtyInfo);
        dirtyInfo.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.SyncActiveListenerPose(&validPose, 0u, &dirtyInfo) == UgevrIl2CppAudio_NotInitialized &&
                dirtyInfo.found == 0u && dirtyInfo.listenerObject == nullptr,
            "Dirty synced info buffer must be zeroed on NotInitialized");
    }

    // Stripped Behaviour.isActiveAndEnabled fails closed (0 pose writes, disabled listener untouched).
    mock.ResetState(kStripIsActiveAndEnabled);
    {
        UgevrIl2CppAudioInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        p.marshalObject = isUnity6000 ? reinterpret_cast<void*>(mock.MarshalNativeToManaged) : nullptr;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_Ok, "Initialize with stripped isActiveAndEnabled failed");

        UgevrIl2CppAudioDiagnosticsC diag{};
        diag.structSize = sizeof(diag);
        diag.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.ReadDiagnostics(&diag) == UgevrIl2CppAudio_Ok &&
                diag.hasIsActiveAndEnabled == 0u && diag.supportsDiscovery == 0u,
            "Stripped isActiveAndEnabled must disable discovery support");

        UgevrIl2CppAudioListenerInfoC info{};
        std::memset(&info, 0xDD, sizeof(info));
        info.structSize = sizeof(info);
        info.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.DiscoverActiveListener(0u, &info) == UgevrIl2CppAudio_MissingCapabilities &&
                info.found == 0u && info.listenerObject == nullptr,
            "DiscoverActiveListener must fail closed & zero buffer when isActiveAndEnabled is stripped");

        UgevrIl2CppAudioPoseC hmdPose{ 5.0f, 6.0f, 7.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        std::memset(&info, 0xDD, sizeof(info));
        info.structSize = sizeof(info);
        info.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.SyncActiveListenerPose(&hmdPose, 0u, &info) == UgevrIl2CppAudio_MissingCapabilities &&
                info.found == 0u && info.listenerObject == nullptr,
            "SyncActiveListenerPose must fail closed when isActiveAndEnabled is stripped");
        Require(mock.GetDisabledSetterCalls() == 0u && mock.GetActiveSetterCalls() == 0u,
            "Stripped isActiveAndEnabled must perform ZERO pose writes");

        Require(abi.Shutdown() == UgevrIl2CppAudio_Ok && mock.ActiveGcHandles() == 0u,
            "Shutdown after stripped isActiveAndEnabled failed");
    }

    // Full lifecycle: Initialize, Discover, SyncActive, Read, Invalid poses, Dirty-buffer zero-on-fault,
    //    WrongThread + concurrent ReadDiagnostics, Reentrancy Busy, 1000-frame 0-alloc, Rejected-restore retryable Shutdown.
    mock.ResetState(0u);
    {
        UgevrIl2CppAudioInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        p.abiOverride = 0u;
        p.arrayDataOffset = 0u;
        p.marshalObject = isUnity6000 ? reinterpret_cast<void*>(mock.MarshalNativeToManaged) : nullptr;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_Ok, "Initialize failed");
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_AlreadyInitialized, "Expected AlreadyInitialized");

        // Invalid NaN/non-unit quaternion rejected before mutation and zeroes outSyncedInfo.
        UgevrIl2CppAudioPoseC nanPose{ std::numeric_limits<float>::quiet_NaN(), 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        UgevrIl2CppAudioPoseC badQuatPose{ 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f };
        UgevrIl2CppAudioListenerInfoC dirtyInfo{};
        std::memset(&dirtyInfo, 0xEE, sizeof(dirtyInfo));
        dirtyInfo.structSize = sizeof(dirtyInfo);
        dirtyInfo.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.SyncActiveListenerPose(&nanPose, 0u, &dirtyInfo) == UgevrIl2CppAudio_InvalidValue &&
                dirtyInfo.found == 0u && dirtyInfo.listenerObject == nullptr,
            "NaN pose must return InvalidValue and zero outSyncedInfo");
        Require(abi.SyncListenerPose(mock.GetActiveListener(), &badQuatPose) == UgevrIl2CppAudio_InvalidValue,
            "Zero-norm quat must return InvalidValue");
        Require(mock.GetActiveSetterCalls() == 0u && mock.GetDisabledSetterCalls() == 0u,
            "Invalid poses must perform 0 setter calls");

        // Discover active listener (skips disabled listener[0], selects active listener[1]).
        UgevrIl2CppAudioListenerInfoC info{};
        info.structSize = sizeof(info);
        info.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.DiscoverActiveListener(0u, &info) == UgevrIl2CppAudio_Ok, "DiscoverActiveListener failed");
        Require(info.found == 1u && info.isActiveAndEnabled == 1u &&
                info.listenerObject == mock.GetActiveListener() &&
                Near(info.worldPose.posX, 1.0f) && Near(info.worldPose.posY, 2.0f) && Near(info.worldPose.posZ, 3.0f),
            "Discovered active listener info mismatch");
        Require(mock.FindObjectsCalls() == 1u, "Expected 1 FindObjectsOfType scan");

        // Sync active listener pose to HMD world pose.
        UgevrIl2CppAudioPoseC hmdPose{ 4.5f, 1.7f, -2.25f, 0.0f, 0.70710678f, 0.0f, 0.70710678f };
        UgevrIl2CppAudioListenerInfoC synced{};
        synced.structSize = sizeof(synced);
        synced.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.SyncActiveListenerPose(&hmdPose, 0u, &synced) == UgevrIl2CppAudio_Ok, "SyncActiveListenerPose failed");
        Require(synced.found == 1u && synced.listenerObject == mock.GetActiveListener() &&
                Near(synced.worldPose.posX, 4.5f) && Near(synced.worldPose.rotY, 0.70710678f),
            "Synced listener info mismatch");
        Require(mock.FindObjectsCalls() == 1u, "Cached active listener must avoid redundant FindObjectsOfType scan");
        Require(mock.GetDisabledSetterCalls() == 0u, "Disabled listener must never be mutated");

        // Read back pose.
        UgevrIl2CppAudioPoseC readPose{};
        Require(abi.ReadListenerPose(mock.GetActiveListener(), &readPose) == UgevrIl2CppAudio_Ok &&
                Near(readPose.posX, 4.5f) && Near(readPose.posY, 1.7f) && Near(readPose.posZ, -2.25f) &&
                Near(readPose.rotY, 0.70710678f) && Near(readPose.rotW, 0.70710678f),
            "ReadListenerPose mismatch");

        // Dirty-buffer zero-on-fault during ReadListenerPose & DiscoverActiveListener.
        mock.SetFlags(kFaultOnGetPosition);
        std::memset(&readPose, 0xCC, sizeof(readPose));
        Require(abi.ReadListenerPose(mock.GetActiveListener(), &readPose) == UgevrIl2CppAudio_ReadFault &&
                readPose.posX == 0.0f && readPose.rotW == 0.0f,
            "Fault must zero dirty pose buffer");
        mock.SetFlags(kFaultOnFindObjects);
        std::memset(&info, 0xCC, sizeof(info));
        info.structSize = sizeof(info);
        info.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.DiscoverActiveListener(1u, &info) == UgevrIl2CppAudio_ReadFault &&
                info.found == 0u && info.listenerObject == nullptr,
            "Fault on FindObjectsOfType must zero dirty listener info buffer");
        mock.SetFlags(0u);

        // Wrong-thread refusal + concurrent ReadDiagnostics.
        void* activeListener = mock.GetActiveListener();
        const auto bgDiag = CheckWorker<UgevrIl2CppAudioDiagnosticsC>(abi, UgevrIl2CppAudio_WrongThread, [&] {
            UgevrIl2CppAudioListenerInfoC i{};
            i.structSize = sizeof(i);
            i.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
            UgevrIl2CppAudioPoseC p2{};
            Require(abi.DiscoverActiveListener(0u, &i) == UgevrIl2CppAudio_WrongThread, "worker DiscoverActiveListener");
            Require(abi.ReadListenerPose(activeListener, &p2) == UgevrIl2CppAudio_WrongThread, "worker ReadListenerPose");
            Require(abi.SyncActiveListenerPose(&hmdPose, 0u, nullptr) == UgevrIl2CppAudio_WrongThread, "worker SyncActiveListenerPose");
        });
        Require(bgDiag.trackedListenerCount == 1u && bgDiag.abiMode == (isUnity6000 ? 2u : 1u) &&
                bgDiag.supportsDiscovery == 1u && bgDiag.supportsReversibleSync == 1u,
            "Concurrent ReadDiagnostics mismatch");

        // Same-thread reentrancy Busy guard on both exclusive & shared exports.
        CheckReentry<UgevrIl2CppAudioDiagnosticsC>(abi, UgevrIl2CppAudio_Busy, mock.SetReentrancyHook,
            [&] { return abi.ReadListenerPose(activeListener, &readPose); }, [&] {
                UgevrIl2CppAudioListenerInfoC info{sizeof(info), UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION};
                UgevrIl2CppAudioPoseC pose{1, 2, 3, 0, 0, 0, 1};
                UgevrIl2CppAudioRestoreSummaryC sum{sizeof(sum), UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION};
                Require(abi.DiscoverActiveListener(0, &info) == UgevrIl2CppAudio_Busy, "reentrant discovery");
                Require(abi.SyncActiveListenerPose(&pose, 0, nullptr) == UgevrIl2CppAudio_Busy, "reentrant sync");
                Require(abi.RestoreAll(&sum) == UgevrIl2CppAudio_Busy, "reentrant listener restore");
            });

        CheckSteadyState([&](int i) {
            UgevrIl2CppAudioPoseC framePose{
                1.0f + 0.001f * static_cast<float>(i), 1.6f, -0.5f,
                0.0f, 0.0f, 0.0f, 1.0f
            };
            UgevrIl2CppAudioListenerInfoC frameInfo{};
            frameInfo.structSize = sizeof(frameInfo);
            frameInfo.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
            UgevrIl2CppAudioPoseC rp{};
            UgevrIl2CppAudioDiagnosticsC d{};
            d.structSize = sizeof(d);
            d.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
            Require(abi.DiscoverActiveListener(0u, &frameInfo) == UgevrIl2CppAudio_Ok && frameInfo.found == 1u,
                "1000-frame DiscoverActiveListener failed");
            Require(abi.SyncActiveListenerPose(&framePose, 0u, &frameInfo) == UgevrIl2CppAudio_Ok && frameInfo.found == 1u,
                "1000-frame SyncActiveListenerPose failed");
            Require(abi.ReadListenerPose(activeListener, &rp) == UgevrIl2CppAudio_Ok,
                "1000-frame ReadListenerPose failed");
            Require(abi.ReadDiagnostics(&d) == UgevrIl2CppAudio_Ok && d.initialized == 1u,
                "1000-frame ReadDiagnostics failed");
        });

        // Rejected-restore retryable quiescing Shutdown!
        mock.SetFlags(kRejectRestoreWriteOnly);
        Require(abi.Shutdown() == UgevrIl2CppAudio_WriteVerificationFailed,
            "Shutdown must fail closed on rejected restore");
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_ShuttingDown, "cannot replace a draining owner");

        // While shuttingDown, Discover/Sync must reject with ShuttingDown while Read/Restore/Shutdown stay callable.
        Require(abi.DiscoverActiveListener(0u, &info) == UgevrIl2CppAudio_ShuttingDown,
            "DiscoverActiveListener must reject with ShuttingDown during quiesce");
        Require(abi.SyncActiveListenerPose(&hmdPose, 0u, &synced) == UgevrIl2CppAudio_ShuttingDown,
            "SyncActiveListenerPose must reject with ShuttingDown during quiesce");
        Require(abi.SyncListenerPose(activeListener, &hmdPose) == UgevrIl2CppAudio_ShuttingDown,
            "SyncListenerPose must reject with ShuttingDown during quiesce");
        Require(abi.ReadListenerPose(activeListener, &readPose) == UgevrIl2CppAudio_Ok,
            "ReadListenerPose must remain callable during quiesce");
        UgevrIl2CppAudioDiagnosticsC quiesceDiag{};
        quiesceDiag.structSize = sizeof(quiesceDiag);
        quiesceDiag.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        Require(abi.ReadDiagnostics(&quiesceDiag) == UgevrIl2CppAudio_Ok &&
                quiesceDiag.shuttingDown == 1u && quiesceDiag.trackedListenerCount == 1u,
            "Quiesce diagnostics mismatch");
        Require(mock.ActiveGcHandles() > 0u, "Retained GC handles must remain alive for retry");

        // Unblock restore and retry Shutdown() -> restores original pose {1,2,3} & frees all GC handles!
        mock.SetFlags(0u);
        Require(abi.Shutdown() == UgevrIl2CppAudio_Ok && mock.ActiveGcHandles() == 0u,
            "Retry Shutdown failed");
        Require(abi.Shutdown() == UgevrIl2CppAudio_Ok, "Idempotent Shutdown failed");
    }

    // Stripped icalls fail-closed.
    mock.ResetState(kStripAll);
    {
        UgevrIl2CppAudioInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_MissingCapabilities, "Stripped icalls must fail closed");
    }
    return 0;
}

void TestUnload(const AbiExports& abi, HMODULE mockMod, HMODULE dll) {
    MockExports mock{mockMod};
    mock.ResetState(0u);

    UgevrIl2CppAudioInitParams p{};
    p.structSize = sizeof(p);
    p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
    p.gameAssemblyModule = mockMod;
    Require(abi.Initialize(&p) == UgevrIl2CppAudio_Ok, "Off-thread unload test init failed");
    UgevrIl2CppAudioPoseC hmdPose{ 2.0f, 3.0f, 4.0f, 0.0f, 0.0f, 0.0f, 1.0f };
    Require(abi.SyncActiveListenerPose(&hmdPose, 0u, nullptr) == UgevrIl2CppAudio_Ok,
        "Off-thread unload test sync failed");
    Require(mock.ActiveGcHandles() > 0u, "Expected active GC handles before off-thread FreeLibrary");

    const uint32_t freesBefore = mock.FreeGcHandleCalls();
    UnloadOffThread(dll);
    Require(mock.FreeGcHandleCalls() == freesBefore,
        "Off-thread FreeLibrary MUST NOT call il2cpp_gchandle_free!");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    TestIndependentAbiLocks();
    return RunAbiContract<UgevrIl2CppAudioInitParams, UgevrIl2CppAudioDiagnosticsC>(argc, argv,
        {UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION, UgevrIl2CppAudio_InvalidArgument,
         UgevrIl2CppAudio_AbiVersionMismatch, UgevrIl2CppAudio_StructSizeMismatch},
        RunSuite, TestUnload);
}

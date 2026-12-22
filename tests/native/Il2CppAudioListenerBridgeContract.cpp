#include "../../src/Il2CppAudioListenerBridge.h"

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <new>
#include <thread>

using namespace ugevr::il2cpp;

// Live operator new / delete heap-allocation counter for 1,000-frame 0-alloc proof.
namespace {
std::atomic<bool> g_countAllocs{false};
std::atomic<size_t> g_allocCount{0u};
} // namespace

void* operator new(std::size_t size) {
    if (g_countAllocs.load(std::memory_order_relaxed)) {
        g_allocCount.fetch_add(1u, std::memory_order_relaxed);
    }
    void* p = std::malloc(size == 0 ? 1u : size);
    if (!p) throw std::bad_alloc();
    return p;
}
void* operator new(std::size_t size, const std::nothrow_t&) noexcept {
    if (g_countAllocs.load(std::memory_order_relaxed)) {
        g_allocCount.fetch_add(1u, std::memory_order_relaxed);
    }
    return std::malloc(size == 0 ? 1u : size);
}
void operator delete(void* p) noexcept { std::free(p); }
void operator delete(void* p, std::size_t) noexcept { std::free(p); }
void operator delete(void* p, const std::nothrow_t&) noexcept { std::free(p); }

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripFindObjectsOnly = 1u << 1;
constexpr uint32_t kRejectAllWrites = 1u << 2;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnFindObjects = 1u << 4;
constexpr uint32_t kFaultOnGetPosition = 1u << 5;
constexpr uint32_t kNoActiveListeners = 1u << 6;
constexpr uint32_t kStripIsActiveAndEnabled = 1u << 7;

void Require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "ASSERT FAILED: %s\n", msg);
        std::exit(1);
    }
}

bool Near(float a, float b) { return std::fabs(a - b) <= 1e-3f; }

struct MockControls {
    HMODULE mod = nullptr;
    void (*ResetState)(uint32_t) = nullptr;
    void (*SetFlags)(uint32_t) = nullptr;
    void* (*GetActiveListener)() = nullptr;
    void* (*GetWrongTypeObject)() = nullptr;
    void (*ReplaceActiveTransformNativePtr)() = nullptr;
    uint32_t (*GetReplacementSetterCalls)() = nullptr;
    uint32_t (*GetDisabledSetterCalls)() = nullptr;
    uint32_t (*GetActiveSetterCalls)() = nullptr;
    float (*GetReplacementPosX)() = nullptr;
    uint32_t (*ActiveGcHandles)() = nullptr;
    uint32_t (*FreeGcHandleCalls)() = nullptr;
    uint32_t (*FindObjectsCalls)() = nullptr;
    Il2CppAudioMarshalObjectFn MarshalNativeToManaged = nullptr;

    void Load(const wchar_t* path) {
        mod = LoadLibraryW(path);
        Require(mod != nullptr, "LoadLibraryW mock audio listener DLL failed");
        ResetState = reinterpret_cast<decltype(ResetState)>(GetProcAddress(mod, "MockResetState"));
        SetFlags = reinterpret_cast<decltype(SetFlags)>(GetProcAddress(mod, "MockSetFlags"));
        GetActiveListener = reinterpret_cast<decltype(GetActiveListener)>(GetProcAddress(mod, "MockGetActiveListener"));
        GetWrongTypeObject = reinterpret_cast<decltype(GetWrongTypeObject)>(GetProcAddress(mod, "MockGetWrongTypeObject"));
        ReplaceActiveTransformNativePtr = reinterpret_cast<decltype(ReplaceActiveTransformNativePtr)>(GetProcAddress(mod, "MockReplaceActiveTransformNativePtr"));
        GetReplacementSetterCalls = reinterpret_cast<decltype(GetReplacementSetterCalls)>(GetProcAddress(mod, "MockGetReplacementSetterCalls"));
        GetDisabledSetterCalls = reinterpret_cast<decltype(GetDisabledSetterCalls)>(GetProcAddress(mod, "MockGetDisabledSetterCalls"));
        GetActiveSetterCalls = reinterpret_cast<decltype(GetActiveSetterCalls)>(GetProcAddress(mod, "MockGetActiveSetterCalls"));
        GetReplacementPosX = reinterpret_cast<decltype(GetReplacementPosX)>(GetProcAddress(mod, "MockGetReplacementPosX"));
        ActiveGcHandles = reinterpret_cast<decltype(ActiveGcHandles)>(GetProcAddress(mod, "MockActiveGcHandles"));
        FreeGcHandleCalls = reinterpret_cast<decltype(FreeGcHandleCalls)>(GetProcAddress(mod, "MockFreeGcHandleCalls"));
        FindObjectsCalls = reinterpret_cast<decltype(FindObjectsCalls)>(GetProcAddress(mod, "MockFindObjectsCalls"));
        MarshalNativeToManaged = reinterpret_cast<decltype(MarshalNativeToManaged)>(GetProcAddress(mod, "MockMarshalNativeToManaged"));
        Require(ResetState && SetFlags && GetActiveListener && GetWrongTypeObject &&
                ReplaceActiveTransformNativePtr && GetReplacementSetterCalls &&
                GetDisabledSetterCalls && GetActiveSetterCalls && GetReplacementPosX &&
                ActiveGcHandles && FreeGcHandleCalls && FindObjectsCalls && MarshalNativeToManaged,
            "Missing mock audio listener export");
    }

    ~MockControls() {
        if (mod) FreeLibrary(mod);
    }
};

void RunSuite(const wchar_t* dllPath, bool isUnity6000) {
    MockControls mock;
    mock.Load(dllPath);

    Il2CppRuntimeApi api;
    Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Il2CppRuntimeApi::Initialize failed");

    // 1. Active AudioListener discovery, HMD pose validation & reversible sync/restore,
    //    owner-thread enforcement, and 1,000-frame live operator new 0-alloc probe.
    mock.ResetState(0u);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api, Il2CppAudioAbiMode::Unknown, isUnity6000 ? mock.MarshalNativeToManaged : nullptr)
                == Il2CppAudioStatus::Ok,
            "Initialize failed");
        const auto& diag = bridge.Diagnostics();
        Require(diag.abiMode == (isUnity6000 ? Il2CppAudioAbiMode::Marshalled6000 : Il2CppAudioAbiMode::Direct2018To2023),
            "ABI mode mismatch");
        Require(diag.supportsDiscovery && diag.supportsReversibleSync,
            "Expected discovery and reversible sync capabilities");

        // Reject NaN position and zero-norm / non-unit quaternion fail-closed before any mutation.
        Il2CppAudioPose badPos{{std::numeric_limits<float>::quiet_NaN(), 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
        Il2CppAudioPose badQuat{{0.0f, 1.7f, 0.0f}, {0.0f, 0.0f, 0.0f, 0.0f}};
        Require(bridge.SyncActiveListenerPose(badPos) == Il2CppAudioStatus::InvalidValue, "NaN pos must reject");
        Require(bridge.SyncActiveListenerPose(badQuat) == Il2CppAudioStatus::InvalidValue, "Zero quat must reject");
        Require(bridge.TrackedListenerCount() == 0u, "Invalid poses must not create tracked entries");

        // Reject wrong-type & PAGE_NOACCESS objects via SEH.
        Il2CppAudioPose dummyPose{};
        auto* wrongObj = static_cast<Il2CppObject*>(mock.GetWrongTypeObject());
        Require(bridge.ReadListenerPose(wrongObj, &dummyPose) == Il2CppAudioStatus::InvalidObjectType,
            "Wrong-type listener must fail");
        void* noAccess = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        Require(noAccess != nullptr, "VirtualAlloc PAGE_NOACCESS failed");
        Require(bridge.ReadListenerPose(static_cast<Il2CppObject*>(noAccess), &dummyPose) == Il2CppAudioStatus::ReadFault,
            "PAGE_NOACCESS listener must return ReadFault");
        VirtualFree(noAccess, 0u, MEM_RELEASE);

        // Discover skips disabled listener [0] and selects active listener [1].
        Il2CppAudioListenerInfo info{};
        Require(bridge.DiscoverActiveListener(&info) == Il2CppAudioStatus::Ok && info.found && info.isActiveAndEnabled,
            "DiscoverActiveListener failed");
        Require(info.listenerObject == static_cast<Il2CppObject*>(mock.GetActiveListener()),
            "Should select active listener, not disabled listener");
        Require(Near(info.worldPose.position.x, 1.0f) && Near(info.worldPose.position.y, 2.0f) &&
                Near(info.worldPose.position.z, 3.0f),
            "Initial listener world pose mismatch");
        Require(mock.FindObjectsCalls() == 1u, "Expected 1 FindObjectsOfType call on initial discovery");

        // Sync HMD world pose onto active AudioListener's Transform.
        Il2CppAudioPose hmdPose{{0.5f, 1.65f, -0.25f}, {0.0f, 0.70710678f, 0.0f, 0.70710678f}};
        Il2CppAudioListenerInfo syncedInfo{};
        Require(bridge.SyncActiveListenerPose(hmdPose, &syncedInfo) == Il2CppAudioStatus::Ok && syncedInfo.found,
            "SyncActiveListenerPose failed");
        Require(bridge.TrackedListenerCount() == 1u, "Expected 1 tracked listener");
        Require(mock.FindObjectsCalls() == 1u, "Cached active listener should avoid rescanning FindObjectsOfType");

        Il2CppAudioPose readPose{};
        Require(bridge.ReadListenerPose(info.listenerObject, &readPose) == Il2CppAudioStatus::Ok &&
                Near(readPose.position.x, 0.5f) && Near(readPose.position.y, 1.65f) && Near(readPose.position.z, -0.25f) &&
                Near(readPose.rotation.y, 0.70710678f) && Near(readPose.rotation.w, 0.70710678f),
            "Synced HMD audio pose readback mismatch");

        // Owner-thread enforcement.
        Il2CppAudioStatus bgDisc = Il2CppAudioStatus::Ok;
        Il2CppAudioStatus bgSync = Il2CppAudioStatus::Ok;
        Il2CppAudioStatus bgRestore = Il2CppAudioStatus::Ok;
        Il2CppAudioStatus bgReset = Il2CppAudioStatus::Ok;
        std::thread bg([&]() {
            Il2CppAudioListenerInfo bi{};
            bgDisc = bridge.DiscoverActiveListener(&bi);
            bgSync = bridge.SyncActiveListenerPose(hmdPose);
            bgRestore = bridge.RestoreAll(nullptr);
            bgReset = bridge.Reset();
        });
        bg.join();
        Require(bgDisc == Il2CppAudioStatus::WrongThread &&
                bgSync == Il2CppAudioStatus::WrongThread &&
                bgRestore == Il2CppAudioStatus::WrongThread &&
                bgReset == Il2CppAudioStatus::WrongThread,
            "Owner-thread enforcement failed");

        // 1,000-frame live operator new 0-alloc probe + 0 redundant FindObjectsOfType calls!
        const uint32_t scansBefore = mock.FindObjectsCalls();
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_seq_cst);
        for (int i = 0; i < 1000; ++i) {
            Il2CppAudioListenerInfo sInfo{};
            Require(bridge.SyncActiveListenerPose(hmdPose, &sInfo) == Il2CppAudioStatus::Ok && sInfo.found,
                "1000-frame SyncActiveListenerPose failed");
        }
        g_countAllocs.store(false, std::memory_order_seq_cst);
        Require(g_allocCount.load(std::memory_order_relaxed) == 0u, "Steady-state performed heap allocations!");
        Require(mock.FindObjectsCalls() == scansBefore, "Steady-state redundantly invoked FindObjectsOfType!");

        // RestoreAll restores original pre-VR world pose (1, 2, 3) / identity quat.
        Il2CppAudioRestoreSummary sum{};
        Require(bridge.RestoreAll(&sum) == Il2CppAudioStatus::Ok &&
                sum.attemptedCount == 1u && sum.restoredCount == 1u &&
                sum.skippedDestroyedOrReplacedCount == 0u && sum.faultCount == 0u,
            "RestoreAll summary mismatch");
        Require(bridge.ReadListenerPose(info.listenerObject, &readPose) == Il2CppAudioStatus::Ok &&
                Near(readPose.position.x, 1.0f) && Near(readPose.position.y, 2.0f) && Near(readPose.position.z, 3.0f) &&
                Near(readPose.rotation.w, 1.0f),
            "Listener pose not restored to pre-VR world pose");

        Require(bridge.Reset() == Il2CppAudioStatus::Ok && !bridge.IsInitialized() && mock.ActiveGcHandles() == 0u,
            "Reset failed or leaked GC handles");
    }

    // 2. Replacement-transform nativePtr guard: swapping the listener's transform nativePtr
    //    must skip with ZERO setter icalls so the replacement transform stays untouched!
    mock.ResetState(0u);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::Ok, "Replacement test init failed");
        Il2CppAudioPose hmdPose{{4.0f, 5.0f, 6.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
        Require(bridge.SyncActiveListenerPose(hmdPose) == Il2CppAudioStatus::Ok, "Replacement sync failed");

        mock.ReplaceActiveTransformNativePtr();

        Il2CppAudioRestoreSummary sum{};
        Require(bridge.RestoreAll(&sum) == Il2CppAudioStatus::Ok &&
                sum.attemptedCount == 1u && sum.restoredCount == 0u &&
                sum.skippedDestroyedOrReplacedCount == 1u,
            "Replacement transform should be skipped");
        Require(mock.GetReplacementSetterCalls() == 0u && Near(mock.GetReplacementPosX(), 9.0f),
            "Replacement transform must NOT be mutated during restore!");
        Require(bridge.Reset() == Il2CppAudioStatus::Ok && mock.ActiveGcHandles() == 0u,
            "Replacement cleanup leaked GC handles");
    }

    // 3. Rejected restore write fails closed on Reset() and preserves entry/GC handles for retry!
    mock.ResetState(0u);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::Ok, "Rejected restore init failed");
        Il2CppAudioPose hmdPose{{4.0f, 5.0f, 6.0f}, {0.0f, 0.70710678f, 0.0f, 0.70710678f}};
        Require(bridge.SyncActiveListenerPose(hmdPose) == Il2CppAudioStatus::Ok, "Rejected restore sync failed");

        mock.SetFlags(kRejectRestoreWriteOnly);
        Require(bridge.Reset() == Il2CppAudioStatus::WriteVerificationFailed,
            "Reset must fail closed on rejected restore");
        Require(bridge.IsInitialized() && bridge.TrackedListenerCount() == 1u,
            "Rejected Reset must preserve initialized state and tracked listener");

        mock.SetFlags(0u);
        Require(bridge.Reset() == Il2CppAudioStatus::Ok && !bridge.IsInitialized() && mock.ActiveGcHandles() == 0u,
            "Retry Reset must succeed cleanly");
    }

    // 4. Rejected initial setter write without mutation does not leak a tracked slot or GC handle.
    mock.ResetState(kRejectAllWrites);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::Ok, "Rejected initial write init failed");
        Il2CppAudioPose hmdPose{{4.0f, 5.0f, 6.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
        Require(bridge.SyncActiveListenerPose(hmdPose) == Il2CppAudioStatus::WriteVerificationFailed,
            "Rejected write must return WriteVerificationFailed");
        Require(bridge.TrackedListenerCount() == 0u, "Rejected unmutated write must not retain tracked slot");
        Require(bridge.Reset() == Il2CppAudioStatus::Ok && mock.ActiveGcHandles() == 0u, "Cleanup failed");
    }

    // 5. No active listeners + stripped icalls fail-closed diagnostics + SEH faults.
    mock.ResetState(kNoActiveListeners);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::Ok, "No-active init failed");
        Il2CppAudioListenerInfo info{};
        Require(bridge.DiscoverActiveListener(&info) == Il2CppAudioStatus::NoActiveListener && !info.found,
            "Expected NoActiveListener when all listeners are disabled");
    }
    mock.ResetState(kStripAll);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::MissingExport, "All-stripped must fail closed");
        Require(!bridge.IsInitialized() && !bridge.Diagnostics().supportsDiscovery &&
                !bridge.Diagnostics().supportsReversibleSync,
            "All-stripped diagnostics mismatch");
    }
    mock.ResetState(kStripFindObjectsOnly);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::Ok, "FindObjects-stripped should still init direct pose sync");
        Require(!bridge.Diagnostics().supportsDiscovery && bridge.Diagnostics().supportsReversibleSync,
            "FindObjects-stripped diagnostics mismatch");
        Il2CppAudioListenerInfo info{};
        Require(bridge.DiscoverActiveListener(&info) == Il2CppAudioStatus::MissingExport,
            "Stripped discovery must return MissingExport");
    }
    // Stripped get_isActiveAndEnabled regression: disabled listener is first in FindObjectsOfType scan;
    // active discovery and SyncActiveListenerPose MUST fail closed with MissingExport and ZERO pose writes!
    mock.ResetState(kStripIsActiveAndEnabled);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::Ok, "isActiveAndEnabled-stripped should still init direct pose sync");
        Require(!bridge.Diagnostics().hasIsActiveAndEnabled &&
                !bridge.Diagnostics().supportsDiscovery &&
                bridge.Diagnostics().supportsReversibleSync,
            "Stripped isActiveAndEnabled must disable active discovery");
        Il2CppAudioListenerInfo info{};
        Require(bridge.DiscoverActiveListener(&info) == Il2CppAudioStatus::MissingExport && !info.found,
            "DiscoverActiveListener must fail closed when isActiveAndEnabled is stripped");
        Il2CppAudioPose hmdPose{{3.0f, 4.0f, 5.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
        Require(bridge.SyncActiveListenerPose(hmdPose) == Il2CppAudioStatus::MissingExport,
            "SyncActiveListenerPose must fail closed when isActiveAndEnabled is stripped");
        Require(mock.GetDisabledSetterCalls() == 0u && mock.GetActiveSetterCalls() == 0u &&
                bridge.TrackedListenerCount() == 0u,
            "Stripped isActiveAndEnabled must perform ZERO pose writes");
    }
    mock.ResetState(kFaultOnFindObjects);
    {
        Il2CppAudioListenerBridge bridge;
        Require(bridge.Initialize(api) == Il2CppAudioStatus::Ok, "SEH init failed");
        Il2CppAudioListenerInfo info{};
        Require(bridge.DiscoverActiveListener(&info) == Il2CppAudioStatus::ReadFault, "Expected ReadFault on FindObjects");
        mock.SetFlags(kFaultOnGetPosition);
        Il2CppAudioPose p{};
        Require(bridge.ReadListenerPose(static_cast<Il2CppObject*>(mock.GetActiveListener()), &p) == Il2CppAudioStatus::ReadFault,
            "Expected ReadFault on get_position");
        Require(bridge.Diagnostics().readFaults >= 2ull, "Expected readFaults >= 2");
    }

    // 6. Off-thread destructor custody: destroying on a non-owner thread must make ZERO il2cpp_gchandle_free calls!
    mock.ResetState(0u);
    {
        auto* heapBridge = new Il2CppAudioListenerBridge();
        Require(heapBridge->Initialize(api) == Il2CppAudioStatus::Ok, "Off-thread dtor init failed");
        Il2CppAudioPose hmdPose{{0.5f, 1.7f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
        Require(heapBridge->SyncActiveListenerPose(hmdPose) == Il2CppAudioStatus::Ok, "Off-thread dtor sync failed");
        const uint32_t freesBefore = mock.FreeGcHandleCalls();
        std::thread offThread([heapBridge]() {
            delete heapBridge;
        });
        offThread.join();
        Require(mock.FreeGcHandleCalls() == freesBefore,
            "Off-thread destructor MUST NOT call il2cpp_gchandle_free!");
    }

    std::printf("Il2CppAudioListenerBridge contract suite passed (%s, 1000-frame 0-alloc)\n",
                isUnity6000 ? "Unity 6000 _Injected" : "Direct 2018-2023");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    if (argc < 3) {
        std::fprintf(stderr, "Usage: Il2CppAudioListenerBridgeContract.exe <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    RunSuite(argv[1], false);
    RunSuite(argv[2], true);
    std::printf("All Il2CppAudioListenerBridge contract tests passed (Direct 2018-2023 + Marshalled 6000)\n");
    return 0;
}

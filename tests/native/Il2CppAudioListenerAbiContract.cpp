#include "../../src/Il2CppAudioListenerAbi.h"

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <new>
#include <thread>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>
#include "../../src/Il2CppAbiSupport.h"

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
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
#endif

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnFindObjects = 1u << 4;
constexpr uint32_t kFaultOnGetPosition = 1u << 5;
constexpr uint32_t kStripIsActiveAndEnabled = 1u << 7;

void Require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "ASSERT FAILED: %s\n", msg);
        std::exit(1);
    }
}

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

struct AbiFunctions {
    uint32_t (__cdecl* GetAbiVersion)() = nullptr;
    int32_t (__cdecl* Initialize)(const UgevrIl2CppAudioInitParams*) = nullptr;
    int32_t (__cdecl* Shutdown)() = nullptr;
    int32_t (__cdecl* ReadDiagnostics)(UgevrIl2CppAudioDiagnosticsC*) = nullptr;
    int32_t (__cdecl* DiscoverActiveListener)(uint8_t, UgevrIl2CppAudioListenerInfoC*) = nullptr;
    int32_t (__cdecl* ReadListenerPose)(void*, UgevrIl2CppAudioPoseC*) = nullptr;
    int32_t (__cdecl* SyncActiveListenerPose)(const UgevrIl2CppAudioPoseC*, uint8_t, UgevrIl2CppAudioListenerInfoC*) = nullptr;
    int32_t (__cdecl* SyncListenerPose)(void*, const UgevrIl2CppAudioPoseC*) = nullptr;
    int32_t (__cdecl* RestoreListener)(void*) = nullptr;
    int32_t (__cdecl* RestoreAll)(UgevrIl2CppAudioRestoreSummaryC*) = nullptr;
};

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
void LoadAbi(HMODULE dll, AbiFunctions& fn) {
    fn.GetAbiVersion = reinterpret_cast<decltype(fn.GetAbiVersion)>(GetProcAddress(dll, "UgevrIl2CppAudio_GetAbiVersion"));
    fn.Initialize = reinterpret_cast<decltype(fn.Initialize)>(GetProcAddress(dll, "UgevrIl2CppAudio_Initialize"));
    fn.Shutdown = reinterpret_cast<decltype(fn.Shutdown)>(GetProcAddress(dll, "UgevrIl2CppAudio_Shutdown"));
    fn.ReadDiagnostics = reinterpret_cast<decltype(fn.ReadDiagnostics)>(GetProcAddress(dll, "UgevrIl2CppAudio_ReadDiagnostics"));
    fn.DiscoverActiveListener = reinterpret_cast<decltype(fn.DiscoverActiveListener)>(GetProcAddress(dll, "UgevrIl2CppAudio_DiscoverActiveListener"));
    fn.ReadListenerPose = reinterpret_cast<decltype(fn.ReadListenerPose)>(GetProcAddress(dll, "UgevrIl2CppAudio_ReadListenerPose"));
    fn.SyncActiveListenerPose = reinterpret_cast<decltype(fn.SyncActiveListenerPose)>(GetProcAddress(dll, "UgevrIl2CppAudio_SyncActiveListenerPose"));
    fn.SyncListenerPose = reinterpret_cast<decltype(fn.SyncListenerPose)>(GetProcAddress(dll, "UgevrIl2CppAudio_SyncListenerPose"));
    fn.RestoreListener = reinterpret_cast<decltype(fn.RestoreListener)>(GetProcAddress(dll, "UgevrIl2CppAudio_RestoreListener"));
    fn.RestoreAll = reinterpret_cast<decltype(fn.RestoreAll)>(GetProcAddress(dll, "UgevrIl2CppAudio_RestoreAll"));
    Require(fn.GetAbiVersion && fn.Initialize && fn.Shutdown && fn.ReadDiagnostics &&
            fn.DiscoverActiveListener && fn.ReadListenerPose && fn.SyncActiveListenerPose &&
            fn.SyncListenerPose && fn.RestoreListener && fn.RestoreAll,
        "Missing expected UgevrIl2CppAudio_* export");
}
#else
void BindStaticAbi(AbiFunctions& fn) {
    fn.GetAbiVersion = &UgevrIl2CppAudio_GetAbiVersion;
    fn.Initialize = &UgevrIl2CppAudio_Initialize;
    fn.Shutdown = &UgevrIl2CppAudio_Shutdown;
    fn.ReadDiagnostics = &UgevrIl2CppAudio_ReadDiagnostics;
    fn.DiscoverActiveListener = &UgevrIl2CppAudio_DiscoverActiveListener;
    fn.ReadListenerPose = &UgevrIl2CppAudio_ReadListenerPose;
    fn.SyncActiveListenerPose = &UgevrIl2CppAudio_SyncActiveListenerPose;
    fn.SyncListenerPose = &UgevrIl2CppAudio_SyncListenerPose;
    fn.RestoreListener = &UgevrIl2CppAudio_RestoreListener;
    fn.RestoreAll = &UgevrIl2CppAudio_RestoreAll;
}
#endif

struct MockControls {
    HMODULE mod = nullptr;
    void (*ResetState)(uint32_t) = nullptr;
    void (*SetFlags)(uint32_t) = nullptr;
    void (*SetReentrancyHook)(void(__cdecl*)()) = nullptr;
    void* (*GetActiveListener)() = nullptr;
    void* (*GetWrongTypeObject)() = nullptr;
    void (*ReplaceActiveTransformNativePtr)() = nullptr;
    uint32_t (*GetReplacementSetterCalls)() = nullptr;
    uint32_t (*GetDisabledSetterCalls)() = nullptr;
    uint32_t (*GetActiveSetterCalls)() = nullptr;
    uint32_t (*ActiveGcHandles)() = nullptr;
    uint32_t (*FreeGcHandleCalls)() = nullptr;
    uint32_t (*FindObjectsCalls)() = nullptr;
    void* (*MarshalNativeToManaged)(void*, void*) = nullptr;

    void Load(const wchar_t* path) {
        mod = LoadLibraryW(path);
        Require(mod != nullptr, "LoadLibraryW mock audio listener DLL failed");
        ResetState = reinterpret_cast<decltype(ResetState)>(GetProcAddress(mod, "MockResetState"));
        SetFlags = reinterpret_cast<decltype(SetFlags)>(GetProcAddress(mod, "MockSetFlags"));
        SetReentrancyHook = reinterpret_cast<decltype(SetReentrancyHook)>(GetProcAddress(mod, "MockSetReentrancyHook"));
        GetActiveListener = reinterpret_cast<decltype(GetActiveListener)>(GetProcAddress(mod, "MockGetActiveListener"));
        GetWrongTypeObject = reinterpret_cast<decltype(GetWrongTypeObject)>(GetProcAddress(mod, "MockGetWrongTypeObject"));
        ReplaceActiveTransformNativePtr = reinterpret_cast<decltype(ReplaceActiveTransformNativePtr)>(GetProcAddress(mod, "MockReplaceActiveTransformNativePtr"));
        GetReplacementSetterCalls = reinterpret_cast<decltype(GetReplacementSetterCalls)>(GetProcAddress(mod, "MockGetReplacementSetterCalls"));
        GetDisabledSetterCalls = reinterpret_cast<decltype(GetDisabledSetterCalls)>(GetProcAddress(mod, "MockGetDisabledSetterCalls"));
        GetActiveSetterCalls = reinterpret_cast<decltype(GetActiveSetterCalls)>(GetProcAddress(mod, "MockGetActiveSetterCalls"));
        ActiveGcHandles = reinterpret_cast<decltype(ActiveGcHandles)>(GetProcAddress(mod, "MockActiveGcHandles"));
        FreeGcHandleCalls = reinterpret_cast<decltype(FreeGcHandleCalls)>(GetProcAddress(mod, "MockFreeGcHandleCalls"));
        FindObjectsCalls = reinterpret_cast<decltype(FindObjectsCalls)>(GetProcAddress(mod, "MockFindObjectsCalls"));
        MarshalNativeToManaged = reinterpret_cast<decltype(MarshalNativeToManaged)>(GetProcAddress(mod, "MockMarshalNativeToManaged"));
        Require(ResetState && SetFlags && SetReentrancyHook && GetActiveListener && GetWrongTypeObject &&
                ReplaceActiveTransformNativePtr && GetReplacementSetterCalls && GetDisabledSetterCalls &&
                GetActiveSetterCalls && ActiveGcHandles && FreeGcHandleCalls && FindObjectsCalls &&
                MarshalNativeToManaged,
            "Missing mock control export");
    }

    ~MockControls() {
        if (mod) FreeLibrary(mod);
    }
};

AbiFunctions g_reenterAbi{};
bool g_reenterFired = false;
bool g_reenterSawBusyDiag = false;
bool g_reenterSawBusyShutdown = false;
bool g_reenterSawBusyDiscover = false;
bool g_reenterSawBusySync = false;
bool g_reenterSawBusyRestore = false;

void __cdecl ReentrancyHook() {
    g_reenterFired = true;
    UgevrIl2CppAudioDiagnosticsC diag{};
    diag.structSize = sizeof(diag);
    diag.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
    g_reenterSawBusyDiag = (g_reenterAbi.ReadDiagnostics(&diag) == UgevrIl2CppAudio_Busy);
    g_reenterSawBusyShutdown = (g_reenterAbi.Shutdown() == UgevrIl2CppAudio_Busy);

    UgevrIl2CppAudioListenerInfoC info{};
    info.structSize = sizeof(info);
    info.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
    g_reenterSawBusyDiscover = (g_reenterAbi.DiscoverActiveListener(0u, &info) == UgevrIl2CppAudio_Busy);

    UgevrIl2CppAudioPoseC pose{ 1.0f, 2.0f, 3.0f, 0.0f, 0.0f, 0.0f, 1.0f };
    g_reenterSawBusySync = (g_reenterAbi.SyncActiveListenerPose(&pose, 0u, nullptr) == UgevrIl2CppAudio_Busy);

    UgevrIl2CppAudioRestoreSummaryC sum{};
    sum.structSize = sizeof(sum);
    sum.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
    g_reenterSawBusyRestore = (g_reenterAbi.RestoreAll(&sum) == UgevrIl2CppAudio_Busy);
}

void RunSuite(const AbiFunctions& abi, const wchar_t* mockDllPath, bool isUnity6000) {
    MockControls mock;
    mock.Load(mockDllPath);

    Require(abi.GetAbiVersion() == UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION, "ABI version mismatch");

    // 1. ABI/size mismatch + dirty-buffer zero-on-error before Initialize.
    mock.ResetState(0u);
    {
        UgevrIl2CppAudioInitParams p{};
        Require(abi.Initialize(nullptr) == UgevrIl2CppAudio_InvalidArgument, "Missing ABI header");
        p.structSize = 0u; // Version takes precedence when both header fields are invalid.
        p.abiVersion = 99u;
        p.gameAssemblyModule = mock.mod;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_AbiVersionMismatch, "Expected AbiVersionMismatch");

        p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        p.structSize = 16u;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_StructSizeMismatch, "Expected StructSizeMismatch");

        p.structSize = sizeof(p);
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

    // 2. Stripped Behaviour.isActiveAndEnabled fails closed (0 pose writes, disabled listener untouched).
    mock.ResetState(kStripIsActiveAndEnabled);
    {
        UgevrIl2CppAudioInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        p.gameAssemblyModule = mock.mod;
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

    // 3. Full lifecycle: Initialize, Discover, SyncActive, Read, Invalid poses, Dirty-buffer zero-on-fault,
    //    WrongThread + concurrent ReadDiagnostics, Reentrancy Busy, 1000-frame 0-alloc, Rejected-restore retryable Shutdown.
    mock.ResetState(0u);
    {
        UgevrIl2CppAudioInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        p.gameAssemblyModule = mock.mod;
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
        int32_t wtDisc = UgevrIl2CppAudio_Ok;
        int32_t wtRead = UgevrIl2CppAudio_Ok;
        int32_t wtSync = UgevrIl2CppAudio_Ok;
        int32_t wtShut = UgevrIl2CppAudio_Ok;
        int32_t bgDiagSt = UgevrIl2CppAudio_Busy;
        UgevrIl2CppAudioDiagnosticsC bgDiag{};
        bgDiag.structSize = sizeof(bgDiag);
        bgDiag.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        void* activeListener = mock.GetActiveListener();
        std::thread bg([&]() {
            UgevrIl2CppAudioListenerInfoC i{};
            i.structSize = sizeof(i);
            i.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
            UgevrIl2CppAudioPoseC p2{};
            wtDisc = abi.DiscoverActiveListener(0u, &i);
            wtRead = abi.ReadListenerPose(activeListener, &p2);
            wtSync = abi.SyncActiveListenerPose(&hmdPose, 0u, nullptr);
            wtShut = abi.Shutdown();
            bgDiagSt = abi.ReadDiagnostics(&bgDiag);
        });
        bg.join();
        Require(wtDisc == UgevrIl2CppAudio_WrongThread &&
                wtRead == UgevrIl2CppAudio_WrongThread &&
                wtSync == UgevrIl2CppAudio_WrongThread &&
                wtShut == UgevrIl2CppAudio_WrongThread,
            "Wrong-thread refusal failed");
        Require(bgDiagSt == UgevrIl2CppAudio_Ok && bgDiag.initialized == 1u &&
                bgDiag.trackedListenerCount == 1u && bgDiag.abiMode == (isUnity6000 ? 2u : 1u) &&
                bgDiag.supportsDiscovery == 1u && bgDiag.supportsReversibleSync == 1u,
            "Concurrent ReadDiagnostics mismatch");

        // Same-thread reentrancy Busy guard on both exclusive & shared exports.
        g_reenterAbi = abi;
        g_reenterFired = false;
        g_reenterSawBusyDiag = false;
        g_reenterSawBusyShutdown = false;
        g_reenterSawBusyDiscover = false;
        g_reenterSawBusySync = false;
        g_reenterSawBusyRestore = false;
        mock.SetReentrancyHook(&ReentrancyHook);
        Require(abi.ReadListenerPose(activeListener, &readPose) == UgevrIl2CppAudio_Ok,
            "ReadListenerPose with reentrancy hook failed");
        mock.SetReentrancyHook(nullptr);
        Require(g_reenterFired && g_reenterSawBusyDiag && g_reenterSawBusyShutdown &&
                g_reenterSawBusyDiscover && g_reenterSawBusySync && g_reenterSawBusyRestore,
            "Same-thread reentrancy Busy checks failed");

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        // 1,000-frame live operator new 0-alloc probe across Discover + SyncActive + Read + ReadDiagnostics.
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_seq_cst);
        for (int i = 0; i < 1000; ++i) {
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
        }
        g_countAllocs.store(false, std::memory_order_seq_cst);
        Require(g_allocCount.load(std::memory_order_relaxed) == 0u,
            "Steady-state C-ABI calls performed heap allocations!");
#endif

        // Rejected-restore retryable quiescing Shutdown!
        mock.SetFlags(kRejectRestoreWriteOnly);
        Require(abi.Shutdown() == UgevrIl2CppAudio_WriteVerificationFailed,
            "Shutdown must fail closed on rejected restore");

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

    // 4. Stripped icalls fail-closed.
    mock.ResetState(kStripAll);
    {
        UgevrIl2CppAudioInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
        p.gameAssemblyModule = mock.mod;
        Require(abi.Initialize(&p) == UgevrIl2CppAudio_MissingCapabilities, "Stripped icalls must fail closed");
    }
}

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
void TestOffThreadDllUnloadCustody(const wchar_t* abiDllPath, const wchar_t* mockDllPath) {
    MockControls mock;
    mock.Load(mockDllPath);
    mock.ResetState(0u);

    HMODULE dll = LoadLibraryW(abiDllPath);
    Require(dll != nullptr, "LoadLibraryW UgevrIl2CppAudioListener.dll failed");
    AbiFunctions abi{};
    LoadAbi(dll, abi);

    UgevrIl2CppAudioInitParams p{};
    p.structSize = sizeof(p);
    p.abiVersion = UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
    p.gameAssemblyModule = mock.mod;
    Require(abi.Initialize(&p) == UgevrIl2CppAudio_Ok, "Off-thread unload test init failed");
    UgevrIl2CppAudioPoseC hmdPose{ 2.0f, 3.0f, 4.0f, 0.0f, 0.0f, 0.0f, 1.0f };
    Require(abi.SyncActiveListenerPose(&hmdPose, 0u, nullptr) == UgevrIl2CppAudio_Ok,
        "Off-thread unload test sync failed");
    Require(mock.ActiveGcHandles() > 0u, "Expected active GC handles before off-thread FreeLibrary");

    const uint32_t freesBefore = mock.FreeGcHandleCalls();
    std::thread bg([dll]() {
        FreeLibrary(dll);
    });
    bg.join();
    Require(mock.FreeGcHandleCalls() == freesBefore,
        "Off-thread FreeLibrary MUST NOT call il2cpp_gchandle_free!");
}
#endif

} // namespace

int wmain(int argc, wchar_t** argv) {
    TestIndependentAbiLocks();
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    if (argc < 3) {
        std::fprintf(stderr, "Usage: Il2CppAudioListenerAbiZeroAlloc.exe <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    AbiFunctions abi{};
    BindStaticAbi(abi);
    RunSuite(abi, argv[1], false);
    RunSuite(abi, argv[2], true);
    std::printf("Il2CppAudioListenerAbi 1000-frame 0-alloc probe passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#else
    if (argc < 4) {
        std::fprintf(stderr, "Usage: Il2CppAudioListenerAbiContract.exe <UgevrIl2CppAudioListener.dll> <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    {
        HMODULE dll = LoadLibraryW(argv[1]);
        Require(dll != nullptr, "LoadLibraryW UgevrIl2CppAudioListener.dll failed");
        AbiFunctions abi{};
        LoadAbi(dll, abi);
        RunSuite(abi, argv[2], false);
        RunSuite(abi, argv[3], true);
        FreeLibrary(dll);
    }
    TestOffThreadDllUnloadCustody(argv[1], argv[2]);
    std::printf("Il2CppAudioListenerAbi dynamic-DLL contract tests passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#endif
    return 0;
}

#include "../../src/Il2CppDepthTextureDiscovery.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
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
constexpr uint32_t kStripGlobalTexturesOnly = 1u << 1;
constexpr uint32_t kRejectSetDepthMode = 1u << 2;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnGetDepthMode = 1u << 4;
constexpr uint32_t kFaultOnGetGlobalTexture = 1u << 5;
constexpr uint32_t kNoBoundGlobalTextures = 1u << 6;

void Require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "ASSERT FAILED: %s\n", msg);
        std::exit(1);
    }
}

struct MockControls {
    HMODULE mod = nullptr;
    void (*ResetState)(uint32_t) = nullptr;
    void (*SetFlags)(uint32_t) = nullptr;
    void* (*GetMainCamera)() = nullptr;
    void* (*GetOverlayCamera)() = nullptr;
    void* (*GetWrongTypeObject)() = nullptr;
    void* (*GetExtraCamera)(size_t) = nullptr;
    void (*DestroyMainCamera)() = nullptr;
    void (*ReplaceMainCameraNativePtr)() = nullptr;
    int32_t (*GetReplacementCameraMode)() = nullptr;
    uint32_t (*GetReplacementSetterCalls)() = nullptr;
    uint32_t (*ActiveGcHandles)() = nullptr;
    uint32_t (*FreeGcHandleCalls)() = nullptr;
    uint32_t (*StringNewCalls)() = nullptr;
    uint32_t (*PropertyToIdCalls)() = nullptr;
    Il2CppDepthMarshalObjectFn MarshalNativeToManaged = nullptr;

    void Load(const wchar_t* path) {
        mod = LoadLibraryW(path);
        Require(mod != nullptr, "LoadLibraryW mock depth DLL failed");
        ResetState = reinterpret_cast<void(*)(uint32_t)>(GetProcAddress(mod, "MockResetState"));
        SetFlags = reinterpret_cast<void(*)(uint32_t)>(GetProcAddress(mod, "MockSetFlags"));
        GetMainCamera = reinterpret_cast<void*(*)()>(GetProcAddress(mod, "MockGetMainCamera"));
        GetOverlayCamera = reinterpret_cast<void*(*)()>(GetProcAddress(mod, "MockGetOverlayCamera"));
        GetWrongTypeObject = reinterpret_cast<void*(*)()>(GetProcAddress(mod, "MockGetWrongTypeObject"));
        GetExtraCamera = reinterpret_cast<void*(*)(size_t)>(GetProcAddress(mod, "MockGetExtraCamera"));
        DestroyMainCamera = reinterpret_cast<void(*)()>(GetProcAddress(mod, "MockDestroyMainCamera"));
        ReplaceMainCameraNativePtr = reinterpret_cast<void(*)()>(GetProcAddress(mod, "MockReplaceMainCameraNativePtr"));
        GetReplacementCameraMode = reinterpret_cast<int32_t(*)()>(GetProcAddress(mod, "MockGetReplacementCameraMode"));
        GetReplacementSetterCalls = reinterpret_cast<uint32_t(*)()>(GetProcAddress(mod, "MockGetReplacementSetterCalls"));
        ActiveGcHandles = reinterpret_cast<uint32_t(*)()>(GetProcAddress(mod, "MockActiveGcHandles"));
        FreeGcHandleCalls = reinterpret_cast<uint32_t(*)()>(GetProcAddress(mod, "MockFreeGcHandleCalls"));
        StringNewCalls = reinterpret_cast<uint32_t(*)()>(GetProcAddress(mod, "MockStringNewCalls"));
        PropertyToIdCalls = reinterpret_cast<uint32_t(*)()>(GetProcAddress(mod, "MockPropertyToIdCalls"));
        MarshalNativeToManaged = reinterpret_cast<Il2CppDepthMarshalObjectFn>(GetProcAddress(mod, "MockMarshalNativeToManaged"));
        Require(ResetState && SetFlags && GetMainCamera && GetOverlayCamera && GetWrongTypeObject &&
                GetExtraCamera && DestroyMainCamera && ReplaceMainCameraNativePtr &&
                GetReplacementCameraMode && GetReplacementSetterCalls && ActiveGcHandles &&
                FreeGcHandleCalls && StringNewCalls && PropertyToIdCalls && MarshalNativeToManaged,
            "Missing mock export");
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

    // 1. Reversible depthTextureMode configure/restore + global depth & motion textures + 1,000-frame 0-alloc probe.
    mock.ResetState(0u);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api, Il2CppDepthAbiMode::Unknown, isUnity6000 ? mock.MarshalNativeToManaged : nullptr)
                == Il2CppDepthStatus::Ok,
            "Initialize failed");
        const auto& diag = disc.Diagnostics();
        Require(diag.abiMode == (isUnity6000 ? Il2CppDepthAbiMode::Marshalled6000 : Il2CppDepthAbiMode::Direct2018To2023),
            "Unexpected ABI mode");
        Require(diag.supportsDepthModeControl && diag.supportsGlobalTextureQuery,
            "Expected both depth mode control and global texture query support");
        Require(diag.depthPropertyId == 401 && diag.motionVectorsPropertyId == 402, "PropertyToID mismatch");
        Require(mock.PropertyToIdCalls() == 2u, "Expected exactly 2 PropertyToID calls at init");
        Require(mock.StringNewCalls() == (isUnity6000 ? 0u : 2u), "Unexpected il2cpp_string_new count at init");

        auto* mainCam = static_cast<Il2CppObject*>(mock.GetMainCamera());
        auto* overlayCam = static_cast<Il2CppObject*>(mock.GetOverlayCamera());
        auto* wrongObj = static_cast<Il2CppObject*>(mock.GetWrongTypeObject());

        // Reject invalid bitmask fail-closed before any mutation.
        Require(disc.ConfigureDepthTextureMode(mainCam, 0x8u) == Il2CppDepthStatus::InvalidValue,
            "Invalid bitmask must be rejected");
        Require(disc.TrackedCameraCount() == 0u && mock.ActiveGcHandles() == 0u,
            "Invalid bitmask must not allocate tracked entry");

        // Reject wrong-type object & PAGE_NOACCESS pointer via SEH.
        uint32_t mode = 99u;
        Require(disc.ReadDepthTextureMode(wrongObj, &mode) == Il2CppDepthStatus::InvalidObjectType,
            "Wrong-type camera must fail");
        void* noAccess = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        Require(noAccess != nullptr, "VirtualAlloc PAGE_NOACCESS failed");
        Require(disc.ReadDepthTextureMode(static_cast<Il2CppObject*>(noAccess), &mode) == Il2CppDepthStatus::ReadFault,
            "PAGE_NOACCESS camera must return ReadFault");
        VirtualFree(noAccess, 0u, MEM_RELEASE);

        // Read initial modes: main=0, overlay=Depth(1)
        Require(disc.ReadDepthTextureMode(mainCam, &mode) == Il2CppDepthStatus::Ok && mode == Il2CppDepthMode_None,
            "Main camera initial mode mismatch");
        Require(disc.ReadDepthTextureMode(overlayCam, &mode) == Il2CppDepthStatus::Ok && mode == Il2CppDepthMode_Depth,
            "Overlay camera initial mode mismatch");

        // OR Depth | MotionVectors onto both cameras.
        Require(disc.ConfigureDepthTextureMode(mainCam, Il2CppDepthMode_Depth | Il2CppDepthMode_MotionVectors) == Il2CppDepthStatus::Ok,
            "Configure mainCam failed");
        Require(disc.ConfigureDepthTextureMode(overlayCam, Il2CppDepthMode_MotionVectors) == Il2CppDepthStatus::Ok,
            "Configure overlayCam failed");
        Require(disc.TrackedCameraCount() == 2u && mock.ActiveGcHandles() == 2u, "Expected 2 tracked cameras");

        Require(disc.ReadDepthTextureMode(mainCam, &mode) == Il2CppDepthStatus::Ok &&
                mode == (Il2CppDepthMode_Depth | Il2CppDepthMode_MotionVectors),
            "Main cam configured mode mismatch");
        Require(disc.ReadDepthTextureMode(overlayCam, &mode) == Il2CppDepthStatus::Ok &&
                mode == (Il2CppDepthMode_Depth | Il2CppDepthMode_MotionVectors),
            "Overlay cam OR-ed mode mismatch");

        // Query global depth & motion textures.
        Il2CppGlobalDepthMotionSnapshot snap{};
        Require(disc.QueryGlobalTextures(&snap) == Il2CppDepthStatus::Ok, "QueryGlobalTextures failed");
        Require(snap.depthTexture.available &&
                snap.depthTexture.nativeGpuTexturePtr == reinterpret_cast<void*>(0xDEADBEEF0001ull) &&
                snap.depthTexture.width == 1920 && snap.depthTexture.height == 1080,
            "Depth texture info mismatch");
        Require(snap.motionVectorsTexture.available &&
                snap.motionVectorsTexture.nativeGpuTexturePtr == reinterpret_cast<void*>(0xDEADBEEF0002ull) &&
                snap.motionVectorsTexture.width == 1920 && snap.motionVectorsTexture.height == 1080,
            "Motion vectors texture info mismatch");

        // Unbound global textures return Ok with available=false.
        mock.SetFlags(kNoBoundGlobalTextures);
        Require(disc.QueryGlobalTextures(&snap) == Il2CppDepthStatus::Ok &&
                !snap.depthTexture.available && !snap.motionVectorsTexture.available,
            "Unbound global textures must report available=false");
        mock.SetFlags(0u);

        // Owner-thread enforcement: background thread must fail closed with WrongThread.
        Il2CppDepthStatus bgRead = Il2CppDepthStatus::Ok;
        Il2CppDepthStatus bgCfg = Il2CppDepthStatus::Ok;
        Il2CppDepthStatus bgQuery = Il2CppDepthStatus::Ok;
        Il2CppDepthStatus bgRestore = Il2CppDepthStatus::Ok;
        Il2CppDepthStatus bgReset = Il2CppDepthStatus::Ok;
        std::thread bg([&]() {
            uint32_t m = 0u;
            Il2CppGlobalDepthMotionSnapshot s{};
            bgRead = disc.ReadDepthTextureMode(mainCam, &m);
            bgCfg = disc.ConfigureDepthTextureMode(mainCam, Il2CppDepthMode_Depth);
            bgQuery = disc.QueryGlobalTextures(&s);
            bgRestore = disc.RestoreAll(nullptr);
            bgReset = disc.Reset();
        });
        bg.join();
        Require(bgRead == Il2CppDepthStatus::WrongThread &&
                bgCfg == Il2CppDepthStatus::WrongThread &&
                bgQuery == Il2CppDepthStatus::WrongThread &&
                bgRestore == Il2CppDepthStatus::WrongThread &&
                bgReset == Il2CppDepthStatus::WrongThread,
            "Owner-thread enforcement failed");

        // 1,000-frame live operator new 0-alloc probe across Read + Configure + QueryGlobalTextures.
        const uint32_t strBefore = mock.StringNewCalls();
        const uint32_t propBefore = mock.PropertyToIdCalls();
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_seq_cst);
        for (int i = 0; i < 1000; ++i) {
            uint32_t m = 0u;
            Il2CppGlobalDepthMotionSnapshot s{};
            Require(disc.ReadDepthTextureMode(mainCam, &m) == Il2CppDepthStatus::Ok, "1000-frame Read failed");
            Require(disc.ConfigureDepthTextureMode(mainCam, Il2CppDepthMode_Depth | Il2CppDepthMode_MotionVectors)
                    == Il2CppDepthStatus::Ok,
                "1000-frame Configure failed");
            Require(disc.QueryGlobalTextures(&s) == Il2CppDepthStatus::Ok &&
                    s.depthTexture.available && s.motionVectorsTexture.available,
                "1000-frame QueryGlobalTextures failed");
        }
        g_countAllocs.store(false, std::memory_order_seq_cst);
        Require(g_allocCount.load(std::memory_order_relaxed) == 0u, "Steady-state performed heap allocations!");
        Require(mock.StringNewCalls() == strBefore && mock.PropertyToIdCalls() == propBefore,
            "Steady-state invoked PropertyToID or il2cpp_string_new!");

        // RestoreAll restores original modes (main=0, overlay=1) and frees all GC handles.
        Il2CppDepthRestoreSummary sum{};
        Require(disc.RestoreAll(&sum) == Il2CppDepthStatus::Ok, "RestoreAll failed");
        Require(sum.attemptedCount == 2u && sum.restoredCount == 2u &&
                sum.skippedDestroyedOrReplacedCount == 0u && sum.faultCount == 0u,
            "RestoreAll summary mismatch");
        Require(disc.TrackedCameraCount() == 0u && mock.ActiveGcHandles() == 0u, "GC handles leaked after RestoreAll");
        Require(disc.ReadDepthTextureMode(mainCam, &mode) == Il2CppDepthStatus::Ok && mode == Il2CppDepthMode_None,
            "Main cam not restored to None");
        Require(disc.ReadDepthTextureMode(overlayCam, &mode) == Il2CppDepthStatus::Ok && mode == Il2CppDepthMode_Depth,
            "Overlay cam not restored to Depth");

        Require(disc.Reset() == Il2CppDepthStatus::Ok && !disc.IsInitialized(), "Reset failed");
    }

    // 2. Replacement-camera nativePtr guard: swapping m_CachedPtr to a replacement native camera
    //    must skip with ZERO setter icalls so the replacement camera's mode stays completely untouched!
    mock.ResetState(0u);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api) == Il2CppDepthStatus::Ok, "Replacement test init failed");
        auto* mainCam = static_cast<Il2CppObject*>(mock.GetMainCamera());
        Require(disc.ConfigureDepthTextureMode(mainCam, Il2CppDepthMode_Depth) == Il2CppDepthStatus::Ok,
            "Replacement test configure failed");
        mock.ReplaceMainCameraNativePtr();

        Il2CppDepthRestoreSummary sum{};
        Require(disc.RestoreAll(&sum) == Il2CppDepthStatus::Ok, "Replacement RestoreAll failed");
        Require(sum.attemptedCount == 1u && sum.restoredCount == 0u && sum.skippedDestroyedOrReplacedCount == 1u,
            "Replacement camera should be skipped");
        Require(mock.GetReplacementSetterCalls() == 0u && mock.GetReplacementCameraMode() == 2,
            "Replacement camera must NOT be mutated by restore!");
        Require(mock.ActiveGcHandles() == 0u, "GC handle leaked after replacement skip");
    }

    // 3. Rejected restore write fails closed on Reset() and preserves entry/GC handle for retry!
    mock.ResetState(0u);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api) == Il2CppDepthStatus::Ok, "Rejected restore init failed");
        auto* mainCam = static_cast<Il2CppObject*>(mock.GetMainCamera());
        Require(disc.ConfigureDepthTextureMode(mainCam, Il2CppDepthMode_Depth) == Il2CppDepthStatus::Ok,
            "Rejected restore configure failed");

        mock.SetFlags(kRejectRestoreWriteOnly);
        Require(disc.Reset() == Il2CppDepthStatus::WriteVerificationFailed,
            "Reset must fail closed on rejected restore");
        Require(disc.IsInitialized() && disc.TrackedCameraCount() == 1u && mock.ActiveGcHandles() == 1u,
            "Rejected Reset must preserve initialized state and GC handle for retry");

        mock.SetFlags(0u);
        Require(disc.Reset() == Il2CppDepthStatus::Ok && !disc.IsInitialized() && mock.ActiveGcHandles() == 0u,
            "Retry Reset must succeed cleanly");
    }

    // 4. Rejected initial setter write without mutation does not leak a tracked slot or GC handle.
    mock.ResetState(kRejectSetDepthMode);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api) == Il2CppDepthStatus::Ok, "Rejected setter init failed");
        auto* mainCam = static_cast<Il2CppObject*>(mock.GetMainCamera());
        Require(disc.ConfigureDepthTextureMode(mainCam, Il2CppDepthMode_Depth) == Il2CppDepthStatus::WriteVerificationFailed,
            "Rejected setter must return WriteVerificationFailed");
        Require(disc.TrackedCameraCount() == 0u && mock.ActiveGcHandles() == 0u,
            "Rejected unmutated setter must not retain tracked slot or GC handle");
    }

    // 5. Stripped icalls fail-closed diagnostics (all stripped vs global textures stripped).
    mock.ResetState(kStripAll);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api) == Il2CppDepthStatus::MissingExport, "All-stripped must fail closed");
        Require(!disc.IsInitialized() && !disc.Diagnostics().supportsDepthModeControl &&
                !disc.Diagnostics().supportsGlobalTextureQuery,
            "All-stripped diagnostics mismatch");
    }
    mock.ResetState(kStripGlobalTexturesOnly);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api) == Il2CppDepthStatus::Ok, "Partial-stripped should init depth mode control");
        Require(disc.Diagnostics().supportsDepthModeControl && !disc.Diagnostics().supportsGlobalTextureQuery,
            "Partial-stripped diagnostics mismatch");
        Il2CppGlobalDepthMotionSnapshot snap{};
        Require(disc.QueryGlobalTextures(&snap) == Il2CppDepthStatus::MissingExport,
            "Stripped global texture query must fail closed with MissingExport");
    }

    // 6. SEH fault simulation on get_depthTextureMode & GetGlobalTexture.
    mock.ResetState(0u);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api) == Il2CppDepthStatus::Ok, "SEH test init failed");
        auto* mainCam = static_cast<Il2CppObject*>(mock.GetMainCamera());
        mock.SetFlags(kFaultOnGetDepthMode);
        uint32_t m = 0u;
        Require(disc.ReadDepthTextureMode(mainCam, &m) == Il2CppDepthStatus::ReadFault, "Expected ReadFault on mode");
        mock.SetFlags(kFaultOnGetGlobalTexture);
        Il2CppGlobalDepthMotionSnapshot snap{};
        Require(disc.QueryGlobalTextures(&snap) == Il2CppDepthStatus::ReadFault, "Expected ReadFault on global tex");
        Require(disc.Diagnostics().readFaults >= 2ull, "Expected readFaults >= 2");
        mock.SetFlags(0u);
    }

    // 7. Off-thread destructor custody: destroying on a non-owner thread must make ZERO il2cpp_gchandle_free calls!
    mock.ResetState(0u);
    {
        auto* heapDisc = new Il2CppDepthTextureDiscovery();
        Require(heapDisc->Initialize(api) == Il2CppDepthStatus::Ok, "Off-thread dtor init failed");
        auto* mainCam = static_cast<Il2CppObject*>(mock.GetMainCamera());
        Require(heapDisc->ConfigureDepthTextureMode(mainCam, Il2CppDepthMode_Depth) == Il2CppDepthStatus::Ok,
            "Off-thread dtor configure failed");
        const uint32_t freesBefore = mock.FreeGcHandleCalls();
        std::thread offThread([heapDisc]() {
            delete heapDisc;
        });
        offThread.join();
        Require(mock.FreeGcHandleCalls() == freesBefore,
            "Off-thread destructor MUST NOT call il2cpp_gchandle_free!");
    }

    // 8. Capacity bound enforcement (kMaxTrackedCameras = 32).
    mock.ResetState(0u);
    {
        Il2CppDepthTextureDiscovery disc;
        Require(disc.Initialize(api) == Il2CppDepthStatus::Ok, "Capacity test init failed");
        for (size_t i = 0u; i < Il2CppDepthTextureDiscovery::kMaxTrackedCameras; ++i) {
            auto* c = static_cast<Il2CppObject*>(mock.GetExtraCamera(i));
            Require(disc.ConfigureDepthTextureMode(c, Il2CppDepthMode_Depth) == Il2CppDepthStatus::Ok,
                "Fill capacity failed");
        }
        auto* extra = static_cast<Il2CppObject*>(mock.GetExtraCamera(Il2CppDepthTextureDiscovery::kMaxTrackedCameras));
        Require(disc.ConfigureDepthTextureMode(extra, Il2CppDepthMode_Depth) == Il2CppDepthStatus::CapacityReached,
            "Expected CapacityReached at limit");
        Require(disc.Reset() == Il2CppDepthStatus::Ok && mock.ActiveGcHandles() == 0u,
            "Capacity test cleanup failed");
    }

    std::printf("Il2CppDepthTextureDiscovery contract suite passed (%s, 1000-frame 0-alloc)\n",
                isUnity6000 ? "Unity 6000 _Injected" : "Direct 2018-2023");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    if (argc < 3) {
        std::fprintf(stderr, "Usage: Il2CppDepthTextureDiscoveryContract.exe <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    RunSuite(argv[1], false);
    RunSuite(argv[2], true);
    std::printf("All Il2CppDepthTextureDiscovery contract tests passed (Direct 2018-2023 + Marshalled 6000)\n");
    return 0;
}

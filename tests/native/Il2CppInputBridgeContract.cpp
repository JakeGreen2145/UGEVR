// Native contract tests for Il2CppInputBridge across Unity 2018-2023 direct
// (Il2CppString*) and Unity 6000 _Injected (ManagedSpanWrapper*) ABIs.
#include "../../src/Il2CppInputBridge.h"

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <new>
#include <thread>

namespace {

std::atomic<bool> g_trackAllocations{false};
std::atomic<uint64_t> g_allocationCount{0u};

} // namespace

void* operator new(std::size_t size) {
    if (g_trackAllocations.load(std::memory_order_relaxed)) {
        g_allocationCount.fetch_add(1u, std::memory_order_relaxed);
    }
    void* p = std::malloc(size ? size : 1u);
    if (!p) throw std::bad_alloc();
    return p;
}

void operator delete(void* p) noexcept { std::free(p); }
void operator delete(void* p, std::size_t) noexcept { std::free(p); }

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripAxisRaw = 1u << 1;
constexpr uint32_t kStripAllAxis = 1u << 2;
constexpr uint32_t kStripMousePos = 1u << 3;
constexpr uint32_t kFaultOnGetKey = 1u << 4;
constexpr uint32_t kReturnNanAxis = 1u << 5;

struct MockApi {
    void (*resetState)(uint32_t) = nullptr;
    void (*setFlags)(uint32_t) = nullptr;
    void (*setAxes)(float, float) = nullptr;
    uint32_t (*stringAllocCalls)() = nullptr;
    uint32_t (*activeGcHandles)() = nullptr;
    uint32_t (*resetAxesCalls)() = nullptr;
    uint32_t (*totalIcallCalls)() = nullptr;
    uint32_t (*gcHandleFreeCalls)() = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetState = reinterpret_cast<decltype(m.resetState)>(load("MockResetState"));
    m.setFlags = reinterpret_cast<decltype(m.setFlags)>(load("MockSetFlags"));
    m.setAxes = reinterpret_cast<decltype(m.setAxes)>(load("MockSetAxes"));
    m.stringAllocCalls = reinterpret_cast<decltype(m.stringAllocCalls)>(load("MockStringAllocCalls"));
    m.activeGcHandles = reinterpret_cast<decltype(m.activeGcHandles)>(load("MockActiveGcHandles"));
    m.resetAxesCalls = reinterpret_cast<decltype(m.resetAxesCalls)>(load("MockResetAxesCalls"));
    m.totalIcallCalls = reinterpret_cast<decltype(m.totalIcallCalls)>(load("MockTotalIcallCalls"));
    m.gcHandleFreeCalls = reinterpret_cast<decltype(m.gcHandleFreeCalls)>(load("MockGcHandleFreeCalls"));
    return m.resetState && m.setFlags && m.setAxes &&
           m.stringAllocCalls && m.activeGcHandles && m.resetAxesCalls &&
           m.totalIcallCalls && m.gcHandleFreeCalls;
}

int RunAbiSuite(const char* dllName, Il2CppInputAbiMode expectedAbi) {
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

        Il2CppInputBridge input;
        if (input.Initialize(api) != Il2CppInputStatus::Ok) { suiteRc = 4; goto cleanup; }
        if (!input.IsInitialized() || input.AbiMode() != expectedAbi ||
            !input.Diagnostics().hasGetAxisRaw || !input.Diagnostics().hasGetKeyInt ||
            !input.Diagnostics().hasGetMouseButton || !input.Diagnostics().hasGetMousePosition ||
            !input.Diagnostics().hasResetInputAxes || !input.Diagnostics().hasGetJoystickNames) {
            suiteRc = 5; goto cleanup;
        }

        // --- 1. Axis, Key, MouseButton, MousePosition, JoystickCount, and ResetInputAxes ---
        float h = 0.0f, v = 0.0f;
        if (input.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::Ok || std::fabs(h - 0.75f) > 1e-4f) {
            suiteRc = 10; goto cleanup;
        }
        if (input.GetAxisRaw("Vertical", &v) != Il2CppInputStatus::Ok || std::fabs(v - (-0.5f)) > 1e-4f) {
            suiteRc = 11; goto cleanup;
        }
        const uint32_t expectedManagedStrings =
            (expectedAbi == Il2CppInputAbiMode::Marshalled6000) ? 0u : 2u;
        if (input.Diagnostics().cachedAxisCount != 2u ||
            input.Diagnostics().ownerThreadId != GetCurrentThreadId() ||
            mock.stringAllocCalls() != expectedManagedStrings ||
            mock.activeGcHandles() != expectedManagedStrings) {
            suiteRc = 12; goto cleanup;
        }

        bool space = false, esc = true, leftMouse = false, rightMouse = true;
        if (input.GetKeyInt(32, &space) != Il2CppInputStatus::Ok || !space) { suiteRc = 13; goto cleanup; }
        if (input.GetKeyInt(27, &esc) != Il2CppInputStatus::Ok || esc) { suiteRc = 14; goto cleanup; }
        if (input.GetKeyInt(-1, &space) != Il2CppInputStatus::InvalidArgument ||
            input.GetKeyInt(999, &space) != Il2CppInputStatus::InvalidArgument) {
            suiteRc = 15; goto cleanup;
        }
        if (input.GetMouseButton(0, &leftMouse) != Il2CppInputStatus::Ok || !leftMouse) { suiteRc = 16; goto cleanup; }
        if (input.GetMouseButton(1, &rightMouse) != Il2CppInputStatus::Ok || rightMouse) { suiteRc = 17; goto cleanup; }
        if (input.GetMouseButton(-1, &leftMouse) != Il2CppInputStatus::InvalidArgument ||
            input.GetMouseButton(7, &leftMouse) != Il2CppInputStatus::InvalidArgument) {
            suiteRc = 18; goto cleanup;
        }

        Il2CppInputVec3 mousePos{};
        if (input.GetMousePosition(&mousePos) != Il2CppInputStatus::Ok ||
            std::fabs(mousePos.x - 960.0f) > 1e-3f || std::fabs(mousePos.y - 540.0f) > 1e-3f) {
            suiteRc = 19; goto cleanup;
        }

        uint32_t joyCount = 0u;
        if (input.ProbeJoystickCount(&joyCount) != Il2CppInputStatus::Ok || joyCount != 2u) {
            suiteRc = 20; goto cleanup;
        }

        // --- 1b. Owner-thread guard regression: wrong thread touches neither cache nor icalls ---
        {
            const uint32_t cachedBefore = input.Diagnostics().cachedAxisCount;
            const uint32_t strAllocsBeforeThread = mock.stringAllocCalls();
            const uint32_t gcBeforeThread = mock.activeGcHandles();
            const uint32_t icallsBeforeThread = mock.totalIcallCalls();
            std::atomic<int> wrongThreadRc{0};
            std::thread worker([&]() {
                float wf = 1.0f;
                bool wb = true;
                Il2CppInputVec3 wp{1.0f, 2.0f, 3.0f};
                uint32_t wj = 9u;
                if (input.GetAxisRaw("CrossThreadAxis", &wf) != Il2CppInputStatus::WrongThread) { wrongThreadRc = 1; return; }
                if (input.GetAxisRaw("Horizontal", &wf) != Il2CppInputStatus::WrongThread) { wrongThreadRc = 2; return; }
                if (input.GetKeyInt(32, &wb) != Il2CppInputStatus::WrongThread) { wrongThreadRc = 3; return; }
                if (input.GetMouseButton(0, &wb) != Il2CppInputStatus::WrongThread) { wrongThreadRc = 4; return; }
                if (input.GetMousePosition(&wp) != Il2CppInputStatus::WrongThread) { wrongThreadRc = 5; return; }
                if (input.ResetInputAxes() != Il2CppInputStatus::WrongThread) { wrongThreadRc = 6; return; }
                if (input.ProbeJoystickCount(&wj) != Il2CppInputStatus::WrongThread) { wrongThreadRc = 7; return; }
                if (input.ClearAxisCache() != Il2CppInputStatus::WrongThread) { wrongThreadRc = 8; return; }
                if (input.Reset() != Il2CppInputStatus::WrongThread) { wrongThreadRc = 9; return; }
                if (input.Initialize(api) != Il2CppInputStatus::WrongThread) { wrongThreadRc = 10; return; }
            });
            worker.join();
            if (wrongThreadRc.load() != 0 ||
                !input.IsInitialized() ||
                input.Diagnostics().cachedAxisCount != cachedBefore ||
                mock.stringAllocCalls() != strAllocsBeforeThread ||
                mock.activeGcHandles() != gcBeforeThread ||
                mock.totalIcallCalls() != icallsBeforeThread) {
                std::fprintf(stderr, "%s wrong-thread guard failed (rc=%d, icalls=%u->%u)\n",
                             dllName, wrongThreadRc.load(), icallsBeforeThread, mock.totalIcallCalls());
                suiteRc = 205; goto cleanup;
            }
        }

        // --- 2. 1,000-frame steady-state 0-heap-alloc AND 0-IL2CPP-string-alloc reuse ---
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(11);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { suiteRc = 21; goto cleanup; }

        const uint32_t strAllocsBefore = mock.stringAllocCalls();
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        for (int frame = 0; frame < 1000; ++frame) {
            mock.setAxes(static_cast<float>(frame % 10) * 0.1f, -0.25f);
            float fh = 0.0f, fv = 0.0f;
            bool k = false, mb = false;
            Il2CppInputVec3 mp{};
            if (input.GetAxisRaw("Horizontal", &fh) != Il2CppInputStatus::Ok ||
                input.GetAxisRaw("Vertical", &fv) != Il2CppInputStatus::Ok ||
                input.GetKeyInt(32, &k) != Il2CppInputStatus::Ok ||
                input.GetMouseButton(0, &mb) != Il2CppInputStatus::Ok ||
                input.GetMousePosition(&mp) != Il2CppInputStatus::Ok) {
                g_trackAllocations.store(false, std::memory_order_release);
                suiteRc = 22; goto cleanup;
            }
        }
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "%s 1000-frame steady-state allocated %llu times\n",
                         dllName, static_cast<unsigned long long>(g_allocationCount.load()));
            suiteRc = 23; goto cleanup;
        }
        if (mock.stringAllocCalls() != strAllocsBefore ||
            input.Diagnostics().axisCacheHits != 2000u) {
            suiteRc = 24; goto cleanup;
        }

        // --- 3. ResetInputAxes clears Unity input state ---
        if (input.ResetInputAxes() != Il2CppInputStatus::Ok || mock.resetAxesCalls() != 1u) {
            suiteRc = 25; goto cleanup;
        }
        if (input.GetKeyInt(32, &space) != Il2CppInputStatus::Ok || space) { suiteRc = 26; goto cleanup; }

        // --- 4. SEH fault & NaN rejection safety ---
        mock.setFlags(kFaultOnGetKey);
        if (input.GetKeyInt(32, &space) != Il2CppInputStatus::Fault ||
            input.Diagnostics().sehFaults != 1u) {
            suiteRc = 30; goto cleanup;
        }
        mock.setFlags(kReturnNanAxis);
        if (input.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::InvalidValue) {
            suiteRc = 31; goto cleanup;
        }
        mock.setFlags(0u);

        // --- 5. Bounded axis cache capacity & clean Reset() GC-handle release ---
        if (input.ClearAxisCache() != Il2CppInputStatus::Ok ||
            input.Diagnostics().cachedAxisCount != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 35; goto cleanup;
        }
        for (size_t i = 0u; i < Il2CppInputBridge::kMaxCachedAxisNames; ++i) {
            char name[32]{};
            std::snprintf(name, sizeof(name), "Axis_%zu", i);
            float val = 0.0f;
            if (input.GetAxisRaw(name, &val) != Il2CppInputStatus::Ok) { suiteRc = 36; goto cleanup; }
        }
        float overflowVal = 0.0f;
        if (input.GetAxisRaw("OverflowAxis", &overflowVal) != Il2CppInputStatus::CacheFull) {
            suiteRc = 37; goto cleanup;
        }
        if (input.GetAxisRaw("", &overflowVal) != Il2CppInputStatus::InvalidArgument ||
            input.GetAxisRaw(nullptr, &overflowVal) != Il2CppInputStatus::InvalidArgument) {
            suiteRc = 38; goto cleanup;
        }
        if (input.Reset() != Il2CppInputStatus::Ok ||
            input.IsInitialized() || mock.activeGcHandles() != 0u) {
            suiteRc = 39; goto cleanup;
        }

        // --- 6. Stripped icalls: GetAxisRaw -> GetAxis fallback, partial strip, full strip ---
        mock.resetState(kStripAxisRaw | kStripMousePos);
        Il2CppInputBridge partial;
        if (partial.Initialize(api) != Il2CppInputStatus::Ok ||
            partial.Diagnostics().hasGetAxisRaw || !partial.Diagnostics().hasGetAxis ||
            partial.Diagnostics().hasGetMousePosition) {
            suiteRc = 45; goto cleanup;
        }
        if (partial.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::Ok || std::fabs(h - 0.75f) > 1e-4f) {
            suiteRc = 46; goto cleanup;
        }
        if (partial.GetMousePosition(&mousePos) != Il2CppInputStatus::MissingExport) {
            suiteRc = 47; goto cleanup;
        }
        partial.Reset();
        if (mock.activeGcHandles() != 0u) { suiteRc = 48; goto cleanup; }

        mock.resetState(kStripAllAxis);
        Il2CppInputBridge noAxis;
        if (noAxis.Initialize(api) != Il2CppInputStatus::Ok) { suiteRc = 49; goto cleanup; }
        if (noAxis.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::MissingExport) {
            suiteRc = 50; goto cleanup;
        }

        mock.resetState(kStripAll);
        Il2CppInputBridge stripped;
        if (stripped.Initialize(api) != Il2CppInputStatus::MissingExport ||
            stripped.IsInitialized() || stripped.Diagnostics().resolvedIcallCount != 0u) {
            suiteRc = 51; goto cleanup;
        }

        // --- 7. Wrong-thread destructor detaches cached GC handles (0 FreeGcHandle calls off-thread) ---
        mock.resetState(0u);
        {
            auto* offThreadBridge = new Il2CppInputBridge();
            if (offThreadBridge->Initialize(api) != Il2CppInputStatus::Ok ||
                offThreadBridge->GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::Ok) {
                delete offThreadBridge;
                suiteRc = 52; goto cleanup;
            }
            const uint32_t expectedHeldGc = (expectedAbi == Il2CppInputAbiMode::Marshalled6000) ? 0u : 1u;
            const uint32_t freeCallsBeforeDtor = mock.gcHandleFreeCalls();
            if (mock.activeGcHandles() != expectedHeldGc) {
                delete offThreadBridge;
                suiteRc = 53; goto cleanup;
            }
            std::thread dtorThread([offThreadBridge]() {
                delete offThreadBridge;
            });
            dtorThread.join();
            if (mock.gcHandleFreeCalls() != freeCallsBeforeDtor ||
                mock.activeGcHandles() != expectedHeldGc) {
                std::fprintf(stderr, "%s off-thread dtor freed GC handles (%u->%u, active=%u)\n",
                             dllName, freeCallsBeforeDtor, mock.gcHandleFreeCalls(), mock.activeGcHandles());
                suiteRc = 54; goto cleanup;
            }
        }
    }
cleanup:
    FreeLibrary(mod);
    return suiteRc;
}

int TestUninitialized() {
    Il2CppInputBridge input;
    Il2CppRuntimeApi uninitApi;
    if (input.Initialize(uninitApi) != Il2CppInputStatus::NotInitialized) return 100;
    float f = 0.0f;
    bool b = false;
    Il2CppInputVec3 v{};
    if (input.GetAxisRaw("Horizontal", &f) != Il2CppInputStatus::NotInitialized) return 101;
    if (input.GetKeyInt(32, &b) != Il2CppInputStatus::NotInitialized) return 102;
    if (input.GetMousePosition(&v) != Il2CppInputStatus::NotInitialized) return 103;
    if (input.ResetInputAxes() != Il2CppInputStatus::NotInitialized) return 104;
    return 0;
}

} // namespace

int main() {
    if (const int rc = TestUninitialized()) {
        std::fprintf(stderr, "TestUninitialized failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppInput2021.dll", Il2CppInputAbiMode::Direct2018To2023)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppInput6000.dll", Il2CppInputAbiMode::Marshalled6000)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppInputBridge contract tests passed (Direct 2018-2023 + Marshalled 6000, 1000-frame 0-alloc)\n");
    return 0;
}

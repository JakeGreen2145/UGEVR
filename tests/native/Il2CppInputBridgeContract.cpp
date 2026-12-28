#include "MockIl2CppCanvasInputFlags.h"
// Native contract tests for Il2CppInputBridge across Unity 2018-2023 direct
// (Il2CppString*) and Unity 6000 _Injected (ManagedSpanWrapper*) ABIs.
#include "../../src/Il2CppInputBridge.h"

#include "AllocationProbe.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <thread>

namespace {

using namespace ugevr::il2cpp;

struct MockApi {
    HMODULE mod;
    void (*resetState)(uint32_t) = Symbol<decltype(resetState)>(mod, "MockResetState");
    void (*setFlags)(uint32_t) = Symbol<decltype(setFlags)>(mod, "MockSetFlags");
    void (*setAxes)(float, float) = Symbol<decltype(setAxes)>(mod, "MockSetAxes");
    uint32_t (*stringAllocCalls)() = Symbol<decltype(stringAllocCalls)>(mod, "MockStringAllocCalls");
    uint32_t (*activeGcHandles)() = Symbol<decltype(activeGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*resetAxesCalls)() = Symbol<decltype(resetAxesCalls)>(mod, "MockResetAxesCalls");
    uint32_t (*totalIcallCalls)() = Symbol<decltype(totalIcallCalls)>(mod, "MockTotalIcallCalls");
    uint32_t (*gcHandleFreeCalls)() = Symbol<decltype(gcHandleFreeCalls)>(mod, "MockGcHandleFreeCalls");
};

int RunAbiSuite(HMODULE mod, bool isUnity6000) {
    const auto expectedAbi = isUnity6000 ? Il2CppInputAbiMode::Marshalled6000 : Il2CppInputAbiMode::Direct2018To2023;
    const char* dllName = isUnity6000 ? "Unity 6000" : "Direct";
    MockApi mock{mod};

    mock.resetState(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { return 3; }

    Il2CppInputBridge input;
    if (input.Initialize(api) != Il2CppInputStatus::Ok) { return 4; }
    if (!input.IsInitialized() || input.AbiMode() != expectedAbi ||
        !input.Diagnostics().hasGetAxisRaw || !input.Diagnostics().hasGetKeyInt ||
        !input.Diagnostics().hasGetMouseButton || !input.Diagnostics().hasGetMousePosition ||
        !input.Diagnostics().hasResetInputAxes || !input.Diagnostics().hasGetJoystickNames) {
        return 5;
    }

    // --- 1. Axis, Key, MouseButton, MousePosition, JoystickCount, and ResetInputAxes ---
    float h = 0.0f, v = 0.0f;
    if (input.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::Ok || std::fabs(h - 0.75f) > 1e-4f) {
        return 10;
    }
    if (input.GetAxisRaw("Vertical", &v) != Il2CppInputStatus::Ok || std::fabs(v - (-0.5f)) > 1e-4f) {
        return 11;
    }
    const uint32_t expectedManagedStrings =
        (expectedAbi == Il2CppInputAbiMode::Marshalled6000) ? 0u : 2u;
    if (input.Diagnostics().cachedAxisCount != 2u ||
        input.Diagnostics().ownerThreadId != GetCurrentThreadId() ||
        mock.stringAllocCalls() != expectedManagedStrings ||
        mock.activeGcHandles() != expectedManagedStrings) {
        return 12;
    }

    bool space = false, esc = true, leftMouse = false, rightMouse = true;
    if (input.GetKeyInt(32, &space) != Il2CppInputStatus::Ok || !space) { return 13; }
    if (input.GetKeyInt(27, &esc) != Il2CppInputStatus::Ok || esc) { return 14; }
    if (input.GetKeyInt(-1, &space) != Il2CppInputStatus::InvalidArgument ||
        input.GetKeyInt(999, &space) != Il2CppInputStatus::InvalidArgument) {
        return 15;
    }
    if (input.GetMouseButton(0, &leftMouse) != Il2CppInputStatus::Ok || !leftMouse) { return 16; }
    if (input.GetMouseButton(1, &rightMouse) != Il2CppInputStatus::Ok || rightMouse) { return 17; }
    if (input.GetMouseButton(-1, &leftMouse) != Il2CppInputStatus::InvalidArgument ||
        input.GetMouseButton(7, &leftMouse) != Il2CppInputStatus::InvalidArgument) {
        return 18;
    }

    Il2CppInputVec3 mousePos{};
    if (input.GetMousePosition(&mousePos) != Il2CppInputStatus::Ok ||
        std::fabs(mousePos.x - 960.0f) > 1e-3f || std::fabs(mousePos.y - 540.0f) > 1e-3f) {
        return 19;
    }

    uint32_t joyCount = 0u;
    if (input.ProbeJoystickCount(&joyCount) != Il2CppInputStatus::Ok || joyCount != 2u) {
        return 20;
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
            return 205;
        }
    }

    // --- 2. 1,000-frame steady-state 0-heap-alloc AND 0-IL2CPP-string-alloc reuse ---
    CheckAllocationProbe();

    const uint32_t strAllocsBefore = mock.stringAllocCalls();
    g_allocCount.store(0u, std::memory_order_relaxed);
    g_countAllocs.store(true, std::memory_order_release);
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
            g_countAllocs.store(false, std::memory_order_release);
            return 22;
        }
    }
    g_countAllocs.store(false, std::memory_order_release);
    if (g_allocCount.load(std::memory_order_acquire) != 0u) {
        std::fprintf(stderr, "%s 1000-frame steady-state allocated %llu times\n",
                     dllName, static_cast<unsigned long long>(g_allocCount.load()));
        return 23;
    }
    if (mock.stringAllocCalls() != strAllocsBefore ||
        input.Diagnostics().axisCacheHits != 2000u) {
        return 24;
    }

    // --- 3. ResetInputAxes clears Unity input state ---
    if (input.ResetInputAxes() != Il2CppInputStatus::Ok || mock.resetAxesCalls() != 1u) {
        return 25;
    }
    if (input.GetKeyInt(32, &space) != Il2CppInputStatus::Ok || space) { return 26; }

    // --- 4. SEH fault & NaN rejection safety ---
    mock.setFlags(kFaultOnGetKey);
    if (input.GetKeyInt(32, &space) != Il2CppInputStatus::Fault ||
        input.Diagnostics().sehFaults != 1u) {
        return 30;
    }
    mock.setFlags(kReturnNanAxis);
    if (input.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::InvalidValue) {
        return 31;
    }
    mock.setFlags(0u);

    // --- 5. Bounded axis cache capacity & clean Reset() GC-handle release ---
    if (input.ClearAxisCache() != Il2CppInputStatus::Ok ||
        input.Diagnostics().cachedAxisCount != 0u || mock.activeGcHandles() != 0u) {
        return 35;
    }
    for (size_t i = 0u; i < Il2CppInputBridge::kMaxCachedAxisNames; ++i) {
        char name[32]{};
        std::snprintf(name, sizeof(name), "Axis_%zu", i);
        float val = 0.0f;
        if (input.GetAxisRaw(name, &val) != Il2CppInputStatus::Ok) { return 36; }
    }
    float overflowVal = 0.0f;
    if (input.GetAxisRaw("OverflowAxis", &overflowVal) != Il2CppInputStatus::CacheFull) {
        return 37;
    }
    if (input.GetAxisRaw("", &overflowVal) != Il2CppInputStatus::InvalidArgument ||
        input.GetAxisRaw(nullptr, &overflowVal) != Il2CppInputStatus::InvalidArgument) {
        return 38;
    }
    if (input.Reset() != Il2CppInputStatus::Ok ||
        input.IsInitialized() || mock.activeGcHandles() != 0u) {
        return 39;
    }

    // --- 6. Stripped icalls: GetAxisRaw -> GetAxis fallback, partial strip, full strip ---
    mock.resetState(kStripAxisRaw | kStripMousePos);
    Il2CppInputBridge partial;
    if (partial.Initialize(api) != Il2CppInputStatus::Ok ||
        partial.Diagnostics().hasGetAxisRaw || !partial.Diagnostics().hasGetAxis ||
        partial.Diagnostics().hasGetMousePosition) {
        return 45;
    }
    if (partial.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::Ok || std::fabs(h - 0.75f) > 1e-4f) {
        return 46;
    }
    if (partial.GetMousePosition(&mousePos) != Il2CppInputStatus::MissingExport) {
        return 47;
    }
    partial.Reset();
    if (mock.activeGcHandles() != 0u) { return 48; }

    mock.resetState(kStripAllAxis);
    Il2CppInputBridge noAxis;
    if (noAxis.Initialize(api) != Il2CppInputStatus::Ok) { return 49; }
    if (noAxis.GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::MissingExport) {
        return 50;
    }

    mock.resetState(kStripAll);
    Il2CppInputBridge stripped;
    if (stripped.Initialize(api) != Il2CppInputStatus::MissingExport ||
        stripped.IsInitialized() || stripped.Diagnostics().resolvedIcallCount != 0u) {
        return 51;
    }

    // --- 7. Wrong-thread destructor detaches cached GC handles (0 FreeGcHandle calls off-thread) ---
    mock.resetState(0u);
    {
        auto* offThreadBridge = new Il2CppInputBridge();
        if (offThreadBridge->Initialize(api) != Il2CppInputStatus::Ok ||
            offThreadBridge->GetAxisRaw("Horizontal", &h) != Il2CppInputStatus::Ok) {
            delete offThreadBridge;
            return 52;
        }
        const uint32_t expectedHeldGc = (expectedAbi == Il2CppInputAbiMode::Marshalled6000) ? 0u : 1u;
        const uint32_t freeCallsBeforeDtor = mock.gcHandleFreeCalls();
        if (mock.activeGcHandles() != expectedHeldGc) {
            delete offThreadBridge;
            return 53;
        }
        std::thread dtorThread([offThreadBridge]() {
            delete offThreadBridge;
        });
        dtorThread.join();
        if (mock.gcHandleFreeCalls() != freeCallsBeforeDtor ||
            mock.activeGcHandles() != expectedHeldGc) {
            std::fprintf(stderr, "%s off-thread dtor freed GC handles (%u->%u, active=%u)\n",
                         dllName, freeCallsBeforeDtor, mock.gcHandleFreeCalls(), mock.activeGcHandles());
            return 54;
        }
    }
    return 0;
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

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, RunAbiSuite, TestUninitialized);
}

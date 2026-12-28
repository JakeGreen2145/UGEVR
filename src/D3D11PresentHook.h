#pragma once

#include <atomic>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>

// Fail-closed D3D11 IDXGISwapChain::Present (vtable slot 8) hook.
//
// Invariants:
// 1. Always forward to origPresent(swapChain, syncInterval, flags) — NEVER skip
//    Present and NEVER substitute DXGI_PRESENT_TEST (Unity 6000.3 waits with
//    INFINITE timeout on DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT).
// 2. Only override pacing / fire PostPresentHandoff when active, non-reentrant,
//    on the exact Unity render thread, for a swapchain owned by the active
//    VR ID3D11Device, and matching the verified companion swapchain/window.
// 3. Only force SyncInterval=0 / ALLOW_TEARING when managed RuntimePacing owns
//    desktop pacing (`pacingOverrideEnabled_`). Only add DXGI_PRESENT_ALLOW_TEARING
//    (0x200) when syncInterval == 0, (flags & DXGI_PRESENT_TEST) == 0,
//    IDXGISwapChain1::GetDesc1 succeeds with a flip-model SwapEffect and
//    DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING (0x800), and GetFullscreenState succeeds
//    with fullscreen == FALSE.
// 4. Fire PostPresentHandoff strictly AFTER a SUCCEEDED origPresent returns, at
//    most once per non-prefetched submit, and never on DXGI_PRESENT_TEST or
//    failed Present calls.
// 5. Patching is minimal (single vtable slot via VirtualProtect + atomic CAS),
//    dummy discovery only patches pinned MEM_IMAGE vtables (never heap vtables),
//    reversible on drain/disable, and preserves downstream/upstream hook chains.

namespace ugevr {

enum PresentHookStatus : int {
    PresentHookInstallFailed = -2,
    PresentHookDisabled = -1,
    PresentHookInactive = 0,
    PresentHookActive = 1
};

class D3D11PresentHook {
public:
    using PresentFn = HRESULT (STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT);
    using PostPresentHandoffFn = void (*)();

    static constexpr size_t kPresentVtableIndex = 8;
    static constexpr size_t kMaxSlots = 8;
    static constexpr size_t kPrologueSnapshotBytes = 16;
    static constexpr UINT kDxgiPresentTest = 0x00000001u;
    static constexpr UINT kDxgiPresentAllowTearing = 0x00000200u;
    static constexpr UINT kDxgiSwapChainFlagAllowTearing = 0x00000800u;

    struct Metrics {
        uint64_t presentCalls{};
        uint64_t pacedPresentCalls{};
        uint64_t allowTearingPresentCalls{};
        uint64_t postPresentHandoffCalls{};
    };

    static void MarkProcessTerminating() noexcept {
        processTerminating_.store(true, std::memory_order_release);
    }

    static bool IsProcessTerminating() noexcept {
        return processTerminating_.load(std::memory_order_acquire);
    }

    static D3D11PresentHook& Instance() {
        static D3D11PresentHook instance;
        return instance;
    }

    ~D3D11PresentHook() {
        // Never acquire locks, change page protections, or call FreeLibrary under the
        // Windows loader lock during process termination (DLL_PROCESS_DETACH with
        // lpvReserved != nullptr): other threads may have been terminated while holding
        // heap/DXGI/mutex state, which causes STATUS_HEAP_CORRUPTION (0xC0000374) or deadlocks.
        if (IsProcessTerminating()) {
            pendingPostPresentHandoff_.store(false, std::memory_order_release);
            pacingOverrideEnabled_.store(false, std::memory_order_release);
            active_.store(false, std::memory_order_release);
            return;
        }
        Uninstall();
    }

    void SetPostPresentHandoffCallback(PostPresentHandoffFn fn) {
        handoffFn_.store(fn, std::memory_order_release);
    }

    int SetEnabled(bool enabled) {
        std::lock_guard<std::mutex> lock(hookMutex_);
        enabled_.store(enabled, std::memory_order_release);
        if (!enabled) {
            pendingPostPresentHandoff_.store(false, std::memory_order_release);
            pacingOverrideEnabled_.store(false, std::memory_order_release);
            active_.store(false, std::memory_order_release);
            targetDevice_.store(nullptr, std::memory_order_release);
            targetThread_.store(0, std::memory_order_release);
            targetSwapChain_.store(nullptr, std::memory_order_release);
            companionWindow_.store(nullptr, std::memory_order_release);
            companionWindowExplicit_.store(false, std::memory_order_release);
            UninstallLocked();
            installFailed_.store(false, std::memory_order_release);
            return PresentHookDisabled;
        }
        installFailed_.store(false, std::memory_order_release);
        return installedCount_ > 0 && active_.load(std::memory_order_acquire)
            ? PresentHookActive
            : PresentHookInactive;
    }

    int SetPacingOverrideEnabled(bool enabled) {
        if (!enabled_.load(std::memory_order_acquire)) {
            pacingOverrideEnabled_.store(false, std::memory_order_release);
            return 0;
        }
        pacingOverrideEnabled_.store(enabled, std::memory_order_release);
        return enabled ? 1 : 0;
    }

    bool IsPacingOverrideEnabled() const {
        return enabled_.load(std::memory_order_acquire) &&
            pacingOverrideEnabled_.load(std::memory_order_acquire);
    }

    bool IsSelfPinnedForExternalChain() const {
        return selfPinned_.load(std::memory_order_acquire);
    }

    uint64_t GetDummyDiscoveryCount() const {
        return dummyDiscoveryCount_.load(std::memory_order_acquire);
    }

    void SetTargetSwapChain(IDXGISwapChain* swapChain) {
        targetSwapChain_.store(static_cast<void*>(swapChain), std::memory_order_release);
    }

    void SetCompanionWindow(HWND hwnd) {
        companionWindow_.store(hwnd, std::memory_order_release);
        companionWindowExplicit_.store(hwnd != nullptr, std::memory_order_release);
    }

    int GetStatus() const {
        if (!enabled_.load(std::memory_order_acquire)) return PresentHookDisabled;
        if (installFailed_.load(std::memory_order_acquire)) return PresentHookInstallFailed;
        return active_.load(std::memory_order_acquire) && installedAtomic_.load(std::memory_order_acquire)
            ? PresentHookActive
            : PresentHookInactive;
    }

    void ClearPendingHandoff() {
        pendingPostPresentHandoff_.store(false, std::memory_order_release);
    }

    void QueuePostPresentHandoff() {
        if (!enabled_.load(std::memory_order_acquire) ||
            !active_.load(std::memory_order_acquire) ||
            !installedAtomic_.load(std::memory_order_acquire)) {
            return;
        }
        pendingPostPresentHandoff_.store(true, std::memory_order_release);
    }

    bool NeedsInstall(bool autoDiscover) const {
        return autoDiscover &&
            enabled_.load(std::memory_order_acquire) &&
            !installedAtomic_.load(std::memory_order_acquire) &&
            !installFailed_.load(std::memory_order_acquire);
    }

    void ActivateIfInstalled(ID3D11Device* device, DWORD threadId) {
        if (!device || !threadId || !enabled_.load(std::memory_order_acquire)) return;
        targetDevice_.store(static_cast<void*>(device), std::memory_order_release);
        targetThread_.store(threadId, std::memory_order_release);
        EnsureCompanionWindowResolved();
        if (installedAtomic_.load(std::memory_order_acquire)) {
            active_.store(true, std::memory_order_release);
        }
    }

    // Called outside stateMutex on the Unity render thread when a valid D3D11
    // device is known. Fast path is lock-free when already installed.
    bool EnsureInstalledAndActive(ID3D11Device* device, DWORD threadId, bool autoDiscover) {
        if (!device || !threadId || !enabled_.load(std::memory_order_acquire)) return false;
        targetDevice_.store(static_cast<void*>(device), std::memory_order_release);
        targetThread_.store(threadId, std::memory_order_release);
        EnsureCompanionWindowResolved();
        if (installedAtomic_.load(std::memory_order_acquire)) {
            active_.store(true, std::memory_order_release);
            return true;
        }
        if (!autoDiscover) {
            // A test or external caller may install explicitly on a swapchain.
            active_.store(installedAtomic_.load(std::memory_order_acquire), std::memory_order_release);
            return installedAtomic_.load(std::memory_order_acquire);
        }
        if (installFailed_.load(std::memory_order_acquire)) return false;

        std::lock_guard<std::mutex> lock(hookMutex_);
        if (!enabled_.load(std::memory_order_acquire)) return false;
        if (installedCount_ > 0) {
            active_.store(true, std::memory_order_release);
            return true;
        }
        if (installFailed_.load(std::memory_order_acquire)) return false;
        bool ok = ReclaimDiscoveredSlotsLocked();
        if (!ok) {
            ok = DiscoverAndInstallLocked();
        }
        if (!ok) {
            installFailed_.store(true, std::memory_order_release);
            active_.store(false, std::memory_order_release);
            return false;
        }
        active_.store(true, std::memory_order_release);
        return true;
    }

    bool InstallOnSwapChain(IDXGISwapChain* swapChain) {
        if (!swapChain) return false;
        void** vtable = *reinterpret_cast<void***>(swapChain);
        if (!vtable) return false;
        std::lock_guard<std::mutex> lock(hookMutex_);
        if (!enabled_.load(std::memory_order_acquire)) return false;
        const bool ok = PatchVtableLocked(vtable, false, false);
        if (ok) {
            targetSwapChain_.store(static_cast<void*>(swapChain), std::memory_order_release);
            installFailed_.store(false, std::memory_order_release);
            if (targetDevice_.load(std::memory_order_acquire) != nullptr &&
                targetThread_.load(std::memory_order_acquire) != 0) {
                active_.store(true, std::memory_order_release);
            }
        }
        return ok;
    }

    bool InstallImageBackedVtable(void** vtable) {
        if (!vtable) return false;
        std::lock_guard<std::mutex> lock(hookMutex_);
        if (!enabled_.load(std::memory_order_acquire)) return false;
        return PatchVtableLocked(vtable, true, false);
    }

    bool InstallViaDummySwapChain() {
        std::lock_guard<std::mutex> lock(hookMutex_);
        if (!enabled_.load(std::memory_order_acquire)) return false;
        bool ok = ReclaimDiscoveredSlotsLocked();
        if (!ok) {
            ok = DiscoverAndInstallLocked();
        }
        if (!ok) installFailed_.store(true, std::memory_order_release);
        else installFailed_.store(false, std::memory_order_release);
        return ok;
    }

    void OnDrain() {
        pendingPostPresentHandoff_.store(false, std::memory_order_release);
        pacingOverrideEnabled_.store(false, std::memory_order_release);
        active_.store(false, std::memory_order_release);
        targetDevice_.store(nullptr, std::memory_order_release);
        targetThread_.store(0, std::memory_order_release);
        targetSwapChain_.store(nullptr, std::memory_order_release);
        companionWindow_.store(nullptr, std::memory_order_release);
        companionWindowExplicit_.store(false, std::memory_order_release);
        std::lock_guard<std::mutex> lock(hookMutex_);
        UninstallLocked();
        installFailed_.store(false, std::memory_order_release);
    }

    void Uninstall() {
        pendingPostPresentHandoff_.store(false, std::memory_order_release);
        active_.store(false, std::memory_order_release);
        if (IsProcessTerminating()) return;
        std::lock_guard<std::mutex> lock(hookMutex_);
        UninstallLocked();
    }

    Metrics ReadMetrics() const {
        Metrics m{};
        m.presentCalls = presentCalls_.load(std::memory_order_relaxed);
        m.pacedPresentCalls = pacedPresentCalls_.load(std::memory_order_relaxed);
        m.allowTearingPresentCalls = allowTearingPresentCalls_.load(std::memory_order_relaxed);
        m.postPresentHandoffCalls = postPresentHandoffCalls_.load(std::memory_order_relaxed);
        return m;
    }

    void ResetMetrics() {
        presentCalls_.store(0, std::memory_order_relaxed);
        pacedPresentCalls_.store(0, std::memory_order_relaxed);
        allowTearingPresentCalls_.store(0, std::memory_order_relaxed);
        postPresentHandoffCalls_.store(0, std::memory_order_relaxed);
    }

    static bool SwapChainSupportsWindowedTearing(IDXGISwapChain* swapChain) {
        if (!swapChain) return false;
        IDXGISwapChain1* swapChain1 = nullptr;
        if (FAILED(swapChain->QueryInterface(__uuidof(IDXGISwapChain1), reinterpret_cast<void**>(&swapChain1))) ||
            !swapChain1) {
            return false;
        }
        DXGI_SWAP_CHAIN_DESC1 desc1{};
        const HRESULT descHr = swapChain1->GetDesc1(&desc1);
        swapChain1->Release();
        if (FAILED(descHr)) return false;

        const bool isFlipModel =
            desc1.SwapEffect == DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL ||
            desc1.SwapEffect == DXGI_SWAP_EFFECT_FLIP_DISCARD;
        if (!isFlipModel || (desc1.Flags & kDxgiSwapChainFlagAllowTearing) == 0) {
            return false;
        }

        BOOL fullscreen = TRUE;
        if (FAILED(swapChain->GetFullscreenState(&fullscreen, nullptr))) {
            return false;
        }
        return fullscreen == FALSE;
    }

private:
    struct VtableSlot {
        void** slotAddr = nullptr;
        void* allocationBase = nullptr;
        HMODULE pinnedModule = nullptr;
        std::atomic<PresentFn> origPresent{nullptr};
        PresentFn detourFn = nullptr;
        uint8_t cleanPrologue[kPrologueSnapshotBytes]{};
        bool prologueCaptured = false;
        bool patched = false;
        bool chainedExternally = false;
        bool imageBacked = false;
        bool discovered = false;
    };

    D3D11PresentHook() {
        slots_[0].detourFn = &DetourPresent<0>;
        slots_[1].detourFn = &DetourPresent<1>;
        slots_[2].detourFn = &DetourPresent<2>;
        slots_[3].detourFn = &DetourPresent<3>;
        slots_[4].detourFn = &DetourPresent<4>;
        slots_[5].detourFn = &DetourPresent<5>;
        slots_[6].detourFn = &DetourPresent<6>;
        slots_[7].detourFn = &DetourPresent<7>;
        for (size_t i = 0; i < kMaxSlots; ++i) {
            CapturePrologue(slots_[i]);
        }
    }

    D3D11PresentHook(const D3D11PresentHook&) = delete;
    D3D11PresentHook& operator=(const D3D11PresentHook&) = delete;

    static int& ReentrancyDepth() {
        static thread_local int depth = 0;
        return depth;
    }

    template <size_t Index>
    static HRESULT STDMETHODCALLTYPE DetourPresent(IDXGISwapChain* swapChain, UINT syncInterval, UINT flags) {
        return Instance().HandlePresent(Index, swapChain, syncInterval, flags);
    }

    HRESULT HandlePresent(size_t slotIndex, IDXGISwapChain* swapChain, UINT syncInterval, UINT flags) {
        const PresentFn orig = slots_[slotIndex].origPresent.load(std::memory_order_acquire);
        if (!orig) return E_FAIL;

        presentCalls_.fetch_add(1, std::memory_order_relaxed);

        // Lock-free fast-path rejection when inactive, disabled, wrong thread, or re-entrant.
        int& depth = ReentrancyDepth();
        if (depth > 0 ||
            !enabled_.load(std::memory_order_acquire) ||
            !active_.load(std::memory_order_acquire) ||
            targetThread_.load(std::memory_order_acquire) != GetCurrentThreadId()) {
            return orig(swapChain, syncInterval, flags);
        }

        void* expectedDevice = targetDevice_.load(std::memory_order_acquire);
        if (!expectedDevice || !swapChain) {
            return orig(swapChain, syncInterval, flags);
        }

        // Verify this swapchain belongs to our active VR D3D11 device.
        ID3D11Device* scDevice = nullptr;
        const HRESULT devHr = swapChain->GetDevice(__uuidof(ID3D11Device), reinterpret_cast<void**>(&scDevice));
        const bool deviceMatches = SUCCEEDED(devHr) && scDevice != nullptr && static_cast<void*>(scDevice) == expectedDevice;
        if (scDevice) scDevice->Release();
        if (!deviceMatches) {
            return orig(swapChain, syncInterval, flags);
        }

        // Verify companion swapchain identity so auxiliary same-device swapchains
        // cannot be paced or prematurely consume PostPresentHandoff.
        if (!MatchesCompanionSwapChain(swapChain)) {
            return orig(swapChain, syncInterval, flags);
        }

        // Active, matching render thread, matching VR D3D11 device, verified companion swapchain, non-reentrant.
        struct ReentrancyGuard {
            int& ref;
            explicit ReentrancyGuard(int& value) : ref(value) { ++ref; }
            ~ReentrancyGuard() { --ref; }
        } guard(depth);

        const bool pace = pacingOverrideEnabled_.load(std::memory_order_acquire);
        const UINT effectiveSyncInterval = pace ? 0 : syncInterval;
        UINT effectiveFlags = flags;
        bool addedAllowTearing = false;
        const bool isPresentTest = (effectiveFlags & kDxgiPresentTest) != 0;

        if (pace && effectiveSyncInterval == 0 && !isPresentTest && (effectiveFlags & kDxgiPresentAllowTearing) == 0) {
            if (SwapChainSupportsWindowedTearing(swapChain)) {
                effectiveFlags |= kDxgiPresentAllowTearing;
                addedAllowTearing = true;
            }
        }

        if (pace) {
            pacedPresentCalls_.fetch_add(1, std::memory_order_relaxed);
            if ((effectiveFlags & kDxgiPresentAllowTearing) != 0) {
                allowTearingPresentCalls_.fetch_add(1, std::memory_order_relaxed);
            }
        }

        // CRITICAL ANTI-DEADLOCK INVARIANT: Always invoke origPresent.
        HRESULT hr = orig(swapChain, effectiveSyncInterval, effectiveFlags);
        if (hr == DXGI_ERROR_INVALID_CALL && addedAllowTearing) {
            // Fail-closed retry without ALLOW_TEARING if DXGI rejected tearing
            // (e.g., transient fullscreen-optimization promotion).
            hr = orig(swapChain, effectiveSyncInterval, flags);
        }

        // Invoke PostPresentHandoff strictly AFTER a successful origPresent returns,
        // never on DXGI_PRESENT_TEST or failed Present (e.g., WAS_STILL_DRAWING / DEVICE_REMOVED).
        if (SUCCEEDED(hr) && !isPresentTest && pendingPostPresentHandoff_.exchange(false, std::memory_order_acq_rel)) {
            if (PostPresentHandoffFn cb = handoffFn_.load(std::memory_order_acquire)) {
                postPresentHandoffCalls_.fetch_add(1, std::memory_order_relaxed);
                cb();
            }
        }
        return hr;
    }

    struct CompanionWindowSearch {
        DWORD pid;
        HWND unityWindow;
        int unityCount;
        HWND fallbackWindow;
        int fallbackCount;
        using GetWindowThreadProcessIdFn = DWORD (WINAPI*)(HWND, LPDWORD);
        using GetClassNameWFn = int (WINAPI*)(HWND, LPWSTR, int);
        using IsWindowVisibleFn = BOOL (WINAPI*)(HWND);
        using GetWindowFn = HWND (WINAPI*)(HWND, UINT);
        GetWindowThreadProcessIdFn getWindowThreadProcessId;
        GetClassNameWFn getClassNameW;
        IsWindowVisibleFn isWindowVisible;
        GetWindowFn getWindow;
    };

    static BOOL CALLBACK EnumCompanionWindowProc(HWND hwnd, LPARAM lParam) {
        auto* ctx = reinterpret_cast<CompanionWindowSearch*>(lParam);
        if (!ctx) return FALSE;
        DWORD winPid = 0;
        ctx->getWindowThreadProcessId(hwnd, &winPid);
        if (winPid != ctx->pid) return TRUE;
        wchar_t className[64]{};
        const int len = ctx->getClassNameW(hwnd, className, 64);
        if (len > 0 && wcscmp(className, L"UnityWndClass") == 0) {
            ++ctx->unityCount;
            if (ctx->unityCount == 1) ctx->unityWindow = hwnd;
            else ctx->unityWindow = nullptr;
            return TRUE;
        }
        if (ctx->isWindowVisible(hwnd) && ctx->getWindow(hwnd, GW_OWNER) == nullptr) {
            if (len <= 0 || _wcsicmp(className, L"STATIC") != 0) {
                ++ctx->fallbackCount;
                if (ctx->fallbackCount == 1) ctx->fallbackWindow = hwnd;
                else ctx->fallbackWindow = nullptr;
            }
        }
        return TRUE;
    }

    static HWND ResolveCompanionWindow() {
        HMODULE user32 = GetModuleHandleW(L"user32.dll");
        if (!user32) return nullptr;
        using EnumWindowsFn = BOOL (WINAPI*)(WNDENUMPROC, LPARAM);
        auto enumWindows = reinterpret_cast<EnumWindowsFn>(GetProcAddress(user32, "EnumWindows"));
        auto getWinPid = reinterpret_cast<CompanionWindowSearch::GetWindowThreadProcessIdFn>(
            GetProcAddress(user32, "GetWindowThreadProcessId"));
        auto getClassNameW = reinterpret_cast<CompanionWindowSearch::GetClassNameWFn>(
            GetProcAddress(user32, "GetClassNameW"));
        auto isWindowVisible = reinterpret_cast<CompanionWindowSearch::IsWindowVisibleFn>(
            GetProcAddress(user32, "IsWindowVisible"));
        auto getWindow = reinterpret_cast<CompanionWindowSearch::GetWindowFn>(
            GetProcAddress(user32, "GetWindow"));
        if (!enumWindows || !getWinPid || !getClassNameW || !isWindowVisible || !getWindow) {
            return nullptr;
        }
        CompanionWindowSearch search{
            GetCurrentProcessId(), nullptr, 0, nullptr, 0, getWinPid, getClassNameW, isWindowVisible, getWindow
        };
        enumWindows(&EnumCompanionWindowProc, reinterpret_cast<LPARAM>(&search));
        // Fail closed on multi-window ambiguity so an auxiliary swapchain can never
        // be misidentified as Unity's companion window.
        if (search.unityCount == 1) return search.unityWindow;
        if (search.unityCount > 1) return nullptr;
        return search.fallbackCount == 1 ? search.fallbackWindow : nullptr;
    }

    static bool IsLiveWindow(HWND hwnd) {
        if (!hwnd) return false;
        HMODULE user32 = GetModuleHandleW(L"user32.dll");
        if (!user32) return true;
        using IsWindowFn = BOOL (WINAPI*)(HWND);
        auto isWindow = reinterpret_cast<IsWindowFn>(GetProcAddress(user32, "IsWindow"));
        return !isWindow || isWindow(hwnd) != FALSE;
    }

    void EnsureCompanionWindowResolved() {
        if (targetSwapChain_.load(std::memory_order_acquire) != nullptr) return;
        if (companionWindowExplicit_.load(std::memory_order_acquire)) return;
        HWND resolved = ResolveCompanionWindow();
        companionWindow_.store(resolved, std::memory_order_release);
    }

    bool MatchesCompanionSwapChain(IDXGISwapChain* swapChain) {
        void* expectedSwapChain = targetSwapChain_.load(std::memory_order_acquire);
        if (expectedSwapChain) {
            return static_cast<void*>(swapChain) == expectedSwapChain;
        }
        DXGI_SWAP_CHAIN_DESC scDesc{};
        if (FAILED(swapChain->GetDesc(&scDesc)) || !scDesc.OutputWindow) {
            return false;
        }
        if (companionWindowExplicit_.load(std::memory_order_acquire)) {
            HWND explicitHwnd = companionWindow_.load(std::memory_order_acquire);
            return explicitHwnd != nullptr && scDesc.OutputWindow == explicitHwnd;
        }
        // Always revalidate automatic companion-window discovery so a newly opened
        // secondary window triggers multi-window ambiguity fail-closed immediately.
        HWND resolved = ResolveCompanionWindow();
        companionWindow_.store(resolved, std::memory_order_release);
        return resolved != nullptr && scDesc.OutputWindow == resolved;
    }

    static bool QueryVtableMemory(void* address, MEMORY_BASIC_INFORMATION* mbi) {
        if (!address || !mbi) return false;
        if (VirtualQuery(address, mbi, sizeof(*mbi)) != sizeof(*mbi)) return false;
        if (mbi->State != MEM_COMMIT) return false;
        const DWORD protect = mbi->Protect & 0xFFu;
        return protect != PAGE_NOACCESS && (mbi->Protect & PAGE_GUARD) == 0;
    }

    static void CapturePrologue(VtableSlot& slot) {
        if (!slot.detourFn) return;
        void* fnAddr = reinterpret_cast<void*>(slot.detourFn);
        MEMORY_BASIC_INFORMATION mbi{};
        if (!QueryVtableMemory(fnAddr, &mbi)) return;
        const auto regionEnd = reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize;
        if (reinterpret_cast<uintptr_t>(fnAddr) + kPrologueSnapshotBytes > regionEnd) return;
        std::memcpy(slot.cleanPrologue, fnAddr, kPrologueSnapshotBytes);
        slot.prologueCaptured = true;
    }

    static bool IsDetourPrologueModified(const VtableSlot& slot) {
        if (!slot.prologueCaptured || !slot.detourFn) return false;
        void* fnAddr = reinterpret_cast<void*>(slot.detourFn);
        MEMORY_BASIC_INFORMATION mbi{};
        if (!QueryVtableMemory(fnAddr, &mbi)) return true;
        const auto regionEnd = reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize;
        if (reinterpret_cast<uintptr_t>(fnAddr) + kPrologueSnapshotBytes > regionEnd) return true;
        return std::memcmp(slot.cleanPrologue, fnAddr, kPrologueSnapshotBytes) != 0;
    }

    bool PatchVtableLocked(void** vtable, bool requireImageBacked, bool fromDiscovery) {
        if (!vtable) return false;
        void** vtableSlot = &vtable[kPresentVtableIndex];
        MEMORY_BASIC_INFORMATION mbi{};
        if (!QueryVtableMemory(vtableSlot, &mbi)) return false;
        const bool isImage = (mbi.Type == MEM_IMAGE);
        if (requireImageBacked && !isImage) {
            // Never patch a per-instance heap/private vtable from a temporary dummy swapchain.
            return false;
        }

        // Check if this vtable slot already has an assigned hook slot.
        VtableSlot* targetSlot = nullptr;
        for (size_t i = 0; i < kMaxSlots; ++i) {
            if (slots_[i].slotAddr == vtableSlot) {
                targetSlot = &slots_[i];
                break;
            }
        }
        if (!targetSlot) {
            for (size_t i = 0; i < kMaxSlots; ++i) {
                if (slots_[i].slotAddr == nullptr) {
                    targetSlot = &slots_[i];
                    break;
                }
            }
        }
        if (!targetSlot) return false;

        if (targetSlot->patched) {
            if (fromDiscovery) targetSlot->discovered = true;
            return true;
        }

        HMODULE pinnedMod = nullptr;
        if (isImage) {
            if (!GetModuleHandleExW(
                    GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                    reinterpret_cast<LPCWSTR>(vtableSlot),
                    &pinnedMod)) {
                if (requireImageBacked) return false;
                pinnedMod = nullptr;
            }
        }
        struct PinGuard {
            HMODULE mod;
            ~PinGuard() { if (mod) FreeLibrary(mod); }
        } pinGuard{pinnedMod};

        // If a third-party hook chained on top of our detour (via vtable replacement
        // or inline detour) prior to an earlier Uninstall(), inspect the current slot
        // before touching it so we never create a recursive cycle.
        if (targetSlot->chainedExternally) {
            void* cur = *vtableSlot;
            if (cur == reinterpret_cast<void*>(targetSlot->detourFn)) {
                targetSlot->chainedExternally = false;
                targetSlot->patched = true;
                targetSlot->allocationBase = mbi.AllocationBase;
                targetSlot->imageBacked = isImage;
                if (fromDiscovery) targetSlot->discovered = true;
                if (!targetSlot->pinnedModule) { targetSlot->pinnedModule = pinGuard.mod; pinGuard.mod = nullptr; }
                RecountInstalledLocked();
                return true;
            }
            if (cur == reinterpret_cast<void*>(targetSlot->origPresent.load(std::memory_order_acquire))) {
                targetSlot->chainedExternally = false;
            } else {
                targetSlot->patched = true;
                targetSlot->allocationBase = mbi.AllocationBase;
                targetSlot->imageBacked = isImage;
                if (fromDiscovery) targetSlot->discovered = true;
                if (!targetSlot->pinnedModule) { targetSlot->pinnedModule = pinGuard.mod; pinGuard.mod = nullptr; }
                RecountInstalledLocked();
                return true;
            }
        }

        void* current = *vtableSlot;
        if (!current) return false;

        // Never double-hook if the vtable entry already points to one of our detours.
        for (size_t i = 0; i < kMaxSlots; ++i) {
            if (current == reinterpret_cast<void*>(slots_[i].detourFn)) {
                slots_[i].patched = true;
                if (!slots_[i].slotAddr) slots_[i].slotAddr = vtableSlot;
                slots_[i].allocationBase = mbi.AllocationBase;
                slots_[i].imageBacked = isImage;
                if (fromDiscovery) slots_[i].discovered = true;
                if (!slots_[i].pinnedModule) { slots_[i].pinnedModule = pinGuard.mod; pinGuard.mod = nullptr; }
                RecountInstalledLocked();
                return true;
            }
        }

        // Guarantee the bridge module stays resident before publishing any detour
        // into a swapchain vtable so no uninstall failure or external hook chain
        // can ever leave a dangling code pointer.
        if (!PinSelfModuleLocked()) {
            return false;
        }

        // Publish original pointer BEFORE making the detour reachable in the vtable.
        targetSlot->origPresent.store(reinterpret_cast<PresentFn>(current), std::memory_order_release);
        targetSlot->slotAddr = vtableSlot;
        targetSlot->allocationBase = mbi.AllocationBase;
        targetSlot->imageBacked = isImage;

        DWORD oldProtect = 0;
        if (!VirtualProtect(vtableSlot, sizeof(void*), PAGE_READWRITE, &oldProtect)) {
            return false;
        }
        void* prev = InterlockedCompareExchangePointer(
            vtableSlot,
            reinterpret_cast<void*>(targetSlot->detourFn),
            current);
        DWORD restoreProtect = 0;
        VirtualProtect(vtableSlot, sizeof(void*), oldProtect, &restoreProtect);

        if (prev != current) {
            return false;
        }
        targetSlot->patched = true;
        if (fromDiscovery) targetSlot->discovered = true;
        if (!targetSlot->pinnedModule) { targetSlot->pinnedModule = pinGuard.mod; pinGuard.mod = nullptr; }
        RecountInstalledLocked();
        return true;
    }

    bool ReclaimDiscoveredSlotsLocked() {
        bool reclaimedAny = false;
        for (size_t i = 0; i < kMaxSlots; ++i) {
            VtableSlot& slot = slots_[i];
            if (!slot.discovered || !slot.slotAddr) continue;
            if (slot.patched) {
                reclaimedAny = true;
                continue;
            }
            MEMORY_BASIC_INFORMATION mbi{};
            if (!QueryVtableMemory(slot.slotAddr, &mbi) ||
                (slot.allocationBase && mbi.AllocationBase != slot.allocationBase) ||
                (slot.imageBacked && mbi.Type != MEM_IMAGE)) {
                continue;
            }
            void** vtable = slot.slotAddr - kPresentVtableIndex;
            if (PatchVtableLocked(vtable, slot.imageBacked, true)) {
                reclaimedAny = true;
            }
        }
        return reclaimedAny;
    }

    bool PinSelfModuleLocked() {
        if (selfPinned_.load(std::memory_order_acquire)) return true;
        HMODULE selfMod = nullptr;
        if (GetModuleHandleExW(
                GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                reinterpret_cast<LPCWSTR>(&D3D11PresentHook::DetourPresent<0>),
                &selfMod)) {
            selfPinned_.store(true, std::memory_order_release);
            return true;
        }
        return false;
    }

    void UninstallLocked() {
        for (size_t i = 0; i < kMaxSlots; ++i) {
            VtableSlot& slot = slots_[i];
            if (!slot.patched || !slot.slotAddr) {
                if (!slot.patched && slot.pinnedModule) {
                    FreeLibrary(slot.pinnedModule);
                    slot.pinnedModule = nullptr;
                }
                continue;
            }
            const PresentFn orig = slot.origPresent.load(std::memory_order_acquire);
            if (!orig) {
                slot.patched = false;
                if (slot.pinnedModule) { FreeLibrary(slot.pinnedModule); slot.pinnedModule = nullptr; }
                continue;
            }
            // If a third-party overlay (such as Steam Overlay) inline-patched our
            // detour entry point, restoring the vtable back to origPresent would
            // detach its hook chain and let a later swapchain creation hook
            // origPresent into a recursive cycle with our detour. Keep our detour
            // in the vtable in inactive passthrough mode and keep our DLL pinned.
            if (IsDetourPrologueModified(slot)) {
                slot.patched = false;
                slot.chainedExternally = true;
                PinSelfModuleLocked();
                if (slot.pinnedModule) { FreeLibrary(slot.pinnedModule); slot.pinnedModule = nullptr; }
                continue;
            }
            MEMORY_BASIC_INFORMATION mbi{};
            if (!QueryVtableMemory(slot.slotAddr, &mbi) ||
                (slot.allocationBase && mbi.AllocationBase != slot.allocationBase) ||
                (slot.imageBacked && mbi.Type != MEM_IMAGE)) {
                slot.patched = false;
                slot.chainedExternally = true;
                PinSelfModuleLocked();
                if (slot.pinnedModule) { FreeLibrary(slot.pinnedModule); slot.pinnedModule = nullptr; }
                continue;
            }
            DWORD oldProtect = 0;
            if (!VirtualProtect(slot.slotAddr, sizeof(void*), PAGE_READWRITE, &oldProtect)) {
                slot.patched = false;
                slot.chainedExternally = true;
                PinSelfModuleLocked();
                if (slot.pinnedModule) { FreeLibrary(slot.pinnedModule); slot.pinnedModule = nullptr; }
                continue;
            }
            void* prev = InterlockedCompareExchangePointer(
                slot.slotAddr,
                reinterpret_cast<void*>(orig),
                reinterpret_cast<void*>(slot.detourFn));
            DWORD restoreProtect = 0;
            VirtualProtect(slot.slotAddr, sizeof(void*), oldProtect, &restoreProtect);

            slot.patched = false;
            // If another hook chained on top of us, prev != detourFn and the CAS
            // safely left their hook intact; pin our bridge DLL so their retained
            // jump target can never become unmapped.
            slot.chainedExternally = (prev != reinterpret_cast<void*>(slot.detourFn));
            if (slot.chainedExternally) {
                PinSelfModuleLocked();
            }
            if (slot.pinnedModule) {
                FreeLibrary(slot.pinnedModule);
                slot.pinnedModule = nullptr;
            }
        }
        RecountInstalledLocked();
    }

    void RecountInstalledLocked() {
        size_t count = 0;
        for (size_t i = 0; i < kMaxSlots; ++i) {
            if (slots_[i].patched) ++count;
        }
        installedCount_ = count;
        installedAtomic_.store(installedCount_ > 0, std::memory_order_release);
    }

    // Discovers IDXGISwapChain's vtable(s) using a short-lived hidden dummy
    // window and an isolated temporary D3D11 WARP (or hardware fallback) device.
    // Never touches the game's ID3D11Device or IDXGIFactory.
    bool DiscoverAndInstallLocked() {
        using CreateWindowExWFn = HWND (WINAPI*)(
            DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int, HWND, HMENU, HINSTANCE, LPVOID);
        using DestroyWindowFn = BOOL (WINAPI*)(HWND);
        using CreateDeviceAndSwapChainFn = HRESULT (WINAPI*)(
            IDXGIAdapter*, D3D_DRIVER_TYPE, HMODULE, UINT, const D3D_FEATURE_LEVEL*, UINT, UINT,
            const DXGI_SWAP_CHAIN_DESC*, IDXGISwapChain**, ID3D11Device**, D3D_FEATURE_LEVEL*, ID3D11DeviceContext**);

        HMODULE user32 = GetModuleHandleW(L"user32.dll");
        HMODULE d3d11 = GetModuleHandleW(L"d3d11.dll");
        if (!user32 || !d3d11) return false;

        auto createWindowExW = reinterpret_cast<CreateWindowExWFn>(GetProcAddress(user32, "CreateWindowExW"));
        auto destroyWindow = reinterpret_cast<DestroyWindowFn>(GetProcAddress(user32, "DestroyWindow"));
        auto createDeviceAndSwapChain = reinterpret_cast<CreateDeviceAndSwapChainFn>(
            GetProcAddress(d3d11, "D3D11CreateDeviceAndSwapChain"));
        if (!createWindowExW || !destroyWindow || !createDeviceAndSwapChain) return false;

        HWND hwnd = createWindowExW(0, L"STATIC", L"", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, nullptr, nullptr);
        if (!hwnd) return false;
        struct WindowGuard {
            HWND handle;
            DestroyWindowFn destroy;
            ~WindowGuard() { if (handle && destroy) destroy(handle); }
        } windowGuard{hwnd, destroyWindow};

        DXGI_SWAP_CHAIN_DESC desc{};
        desc.BufferCount = 1;
        desc.BufferDesc.Width = 2;
        desc.BufferDesc.Height = 2;
        desc.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.OutputWindow = hwnd;
        desc.SampleDesc.Count = 1;
        desc.Windowed = TRUE;
        desc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;

        IDXGISwapChain* dummySwapChain = nullptr;
        ID3D11Device* dummyDevice = nullptr;
        ID3D11DeviceContext* dummyContext = nullptr;

        HRESULT hr = createDeviceAndSwapChain(
            nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION,
            &desc, &dummySwapChain, &dummyDevice, nullptr, &dummyContext);
        if (FAILED(hr) || !dummySwapChain || !dummyDevice) {
            if (dummySwapChain) { dummySwapChain->Release(); dummySwapChain = nullptr; }
            if (dummyContext) { dummyContext->Release(); dummyContext = nullptr; }
            if (dummyDevice) { dummyDevice->Release(); dummyDevice = nullptr; }
            hr = createDeviceAndSwapChain(
                nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION,
                &desc, &dummySwapChain, &dummyDevice, nullptr, &dummyContext);
        }
        if (FAILED(hr) || !dummySwapChain || !dummyDevice) {
            if (dummySwapChain) dummySwapChain->Release();
            if (dummyContext) dummyContext->Release();
            if (dummyDevice) dummyDevice->Release();
            return false;
        }

        void** bltVtable = *reinterpret_cast<void***>(dummySwapChain);
        // Release the blt swapchain before creating a flip swapchain on the same
        // dummy HWND so DXGI never rejects two live swapchains on one window.
        dummySwapChain->Release();
        dummySwapChain = nullptr;

        // Discover the flip-model swapchain vtable BEFORE patching any vtable so
        // overlay CreateSwapChain hooks never observe our detour in dxgi's vtable
        // while creating the second dummy swapchain.
        void** flipVtable = nullptr;
        IDXGIDevice* dxgiDevice = nullptr;
        if (SUCCEEDED(dummyDevice->QueryInterface(__uuidof(IDXGIDevice), reinterpret_cast<void**>(&dxgiDevice))) && dxgiDevice) {
            IDXGIAdapter* adapter = nullptr;
            if (SUCCEEDED(dxgiDevice->GetAdapter(&adapter)) && adapter) {
                IDXGIFactory2* factory2 = nullptr;
                if (SUCCEEDED(adapter->GetParent(__uuidof(IDXGIFactory2), reinterpret_cast<void**>(&factory2))) && factory2) {
                    DXGI_SWAP_CHAIN_DESC1 desc1{};
                    desc1.Width = 2;
                    desc1.Height = 2;
                    desc1.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
                    desc1.SampleDesc.Count = 1;
                    desc1.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
                    desc1.BufferCount = 2;
                    desc1.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
                    IDXGISwapChain1* dummyFlip = nullptr;
                    if (SUCCEEDED(factory2->CreateSwapChainForHwnd(dummyDevice, hwnd, &desc1, nullptr, nullptr, &dummyFlip)) &&
                        dummyFlip) {
                        flipVtable = *reinterpret_cast<void***>(dummyFlip);
                        dummyFlip->Release();
                    }
                    factory2->Release();
                }
                adapter->Release();
            }
            dxgiDevice->Release();
        }

        dummyDiscoveryCount_.fetch_add(1, std::memory_order_acq_rel);
        bool hookedAny = PatchVtableLocked(bltVtable, true, true);
        if (flipVtable && flipVtable != bltVtable) {
            hookedAny = PatchVtableLocked(flipVtable, true, true) || hookedAny;
        }

        if (dummyContext) dummyContext->Release();
        dummyDevice->Release();
        return hookedAny;
    }

    static inline std::atomic<bool> processTerminating_{false};

    mutable std::mutex hookMutex_;
    VtableSlot slots_[kMaxSlots]{};
    size_t installedCount_{0};

    std::atomic<bool> enabled_{true};
    std::atomic<bool> pacingOverrideEnabled_{false};
    std::atomic<bool> active_{false};
    std::atomic<bool> installedAtomic_{false};
    std::atomic<bool> installFailed_{false};
    std::atomic<bool> selfPinned_{false};
    std::atomic<bool> pendingPostPresentHandoff_{false};
    std::atomic<void*> targetDevice_{nullptr};
    std::atomic<DWORD> targetThread_{0};
    std::atomic<void*> targetSwapChain_{nullptr};
    std::atomic<HWND> companionWindow_{nullptr};
    std::atomic<bool> companionWindowExplicit_{false};
    std::atomic<PostPresentHandoffFn> handoffFn_{nullptr};

    std::atomic<uint64_t> presentCalls_{0};
    std::atomic<uint64_t> pacedPresentCalls_{0};
    std::atomic<uint64_t> allowTearingPresentCalls_{0};
    std::atomic<uint64_t> postPresentHandoffCalls_{0};
    std::atomic<uint64_t> dummyDiscoveryCount_{0};
};

} // namespace ugevr

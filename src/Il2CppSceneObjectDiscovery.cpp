#include "Il2CppSceneObjectDiscovery.h"
#include "Il2CppBridgeSupport.h"

#include <cstring>

namespace ugevr::il2cpp {
namespace {

constexpr uint64_t kFnvOffsetBasis = 14695981039346656037ull;
constexpr uint64_t kFnvPrime = 1099511628211ull;

inline uint64_t HashMixInt32(uint64_t hash, int32_t value) noexcept {
    const uint32_t u = static_cast<uint32_t>(value);
    for (int shift = 0; shift < 32; shift += 8) {
        hash ^= static_cast<uint64_t>((u >> shift) & 0xFFu);
        hash *= kFnvPrime;
    }
    return hash;
}

bool SehReadDirectSceneString(
    const Il2CppRuntimeExports& exports,
    Il2CppString* (*fn)(int32_t),
    int32_t handle,
    char* outBuf,
    size_t outBufCap) noexcept {
    if (outBufCap == 0u) return true;
    outBuf[0] = '\0';
    __try {
        Il2CppString* str = fn(handle);
        if (!str) return true;
        const wchar_t* chars = exports.string_chars(str);
        const int32_t len = exports.string_length(str);
        if (!chars || len <= 0) return true;
        const size_t maxCopy = (static_cast<size_t>(len) < (outBufCap - 1u))
            ? static_cast<size_t>(len)
            : (outBufCap - 1u);
        for (size_t i = 0u; i < maxCopy; ++i) {
            const wchar_t ch = chars[i];
            outBuf[i] = (ch >= 0x20 && ch <= 0x7E) ? static_cast<char>(ch) : '?';
        }
        outBuf[maxCopy] = '\0';
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        outBuf[0] = '\0';
        return false;
    }
}

bool SehReadInjectedSceneString(
    void (*fn)(int32_t, Il2CppSceneManagedSpanWrapper*),
    int32_t handle,
    char* outBuf,
    size_t outBufCap) noexcept {
    if (outBufCap == 0u) return true;
    outBuf[0] = '\0';
    __try {
        Il2CppSceneManagedSpanWrapper span{};
        fn(handle, &span);
        if (!span.begin || span.length <= 0) return true;
        const auto* chars = static_cast<const wchar_t*>(span.begin);
        const size_t maxCopy = (static_cast<size_t>(span.length) < (outBufCap - 1u))
            ? static_cast<size_t>(span.length)
            : (outBufCap - 1u);
        for (size_t i = 0u; i < maxCopy; ++i) {
            const wchar_t ch = chars[i];
            outBuf[i] = (ch >= 0x20 && ch <= 0x7E) ? static_cast<char>(ch) : '?';
        }
        outBuf[maxCopy] = '\0';
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        outBuf[0] = '\0';
        return false;
    }
}

} // namespace

const char* Il2CppSceneObjectDiscovery::StatusName(Il2CppSceneStatus status) noexcept {
    switch (status) {
    case Il2CppSceneStatus::Ok: return "Ok";
    case Il2CppSceneStatus::NotInitialized: return "NotInitialized";
    case Il2CppSceneStatus::WrongThread: return "WrongThread";
    case Il2CppSceneStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppSceneStatus::InvalidValue: return "InvalidValue";
    case Il2CppSceneStatus::MissingExport: return "MissingExport";
    case Il2CppSceneStatus::Fault: return "Fault";
    default: return "Unknown";
    }
}

bool Il2CppSceneObjectDiscovery::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

Il2CppSceneStatus Il2CppSceneObjectDiscovery::Reset() noexcept {
    if (initialized_ && !IsOwnerThread()) {
        return Il2CppSceneStatus::WrongThread;
    }
    api_ = nullptr;
    initialized_ = false;
    ownerThreadId_ = 0u;
    hasStringsCapability_ = false;
    diagnostics_ = {};
    getActiveScene_ = nullptr;
    getSceneCount_ = nullptr;
    getSceneAt_ = nullptr;
    getNameDirect_ = nullptr;
    getPathDirect_ = nullptr;
    getNameInjected_ = nullptr;
    getPathInjected_ = nullptr;
    getIsLoaded_ = nullptr;
    getRootCount_ = nullptr;
    hasPolled_ = false;
    lastActiveHandle_ = 0;
    lastSceneCount_ = 0;
    lastLoadedHash_ = 0ull;
    cachedSnapshot_ = {};
    return Il2CppSceneStatus::Ok;
}

Il2CppSceneStatus Il2CppSceneObjectDiscovery::Initialize(Il2CppRuntimeApi& runtimeApi) noexcept {
    if (initialized_ && !IsOwnerThread()) {
        return Il2CppSceneStatus::WrongThread;
    }
    (void)Reset();

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppSceneStatus::NotInitialized;
    }

    auto resolver = runtimeApi.Exports().resolve_icall;
    diagnostics_.hasResolveIcallExport = (resolver != nullptr);
    hasStringsCapability_ = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::Strings);

    if (!resolver) {
        return Il2CppSceneStatus::MissingExport;
    }

    // SceneManager core icalls (identical signatures across Unity 2018-2023 and Unity 6000).
    IcallProbe probe(resolver);
    const auto name = probe.Probe("UnityEngine.SceneManagement.Scene::GetNameInternal");
    const auto path = probe.Probe("UnityEngine.SceneManagement.Scene::GetPathInternal");
    diagnostics_.abiMode = probe.Select(Il2CppSceneAbiMode::Direct2018To2023);
    UnityIcalls calls(resolver, diagnostics_.abiMode);
    diagnostics_.hasGetName = calls.BindVariant(getNameDirect_, getNameInjected_, name);
    diagnostics_.hasGetPath = calls.BindVariant(getPathDirect_, getPathInjected_, path);
    diagnostics_.hasGetActiveScene = calls.BindExact(getActiveScene_, "UnityEngine.SceneManagement.SceneManager::GetActiveScene_Injected");
    diagnostics_.hasGetSceneCount = calls.BindExact(getSceneCount_, "UnityEngine.SceneManagement.SceneManager::get_sceneCount");
    diagnostics_.hasGetSceneAt = calls.BindExact(getSceneAt_, "UnityEngine.SceneManagement.SceneManager::GetSceneAt_Injected");
    diagnostics_.hasGetIsLoaded = calls.BindExact(getIsLoaded_, "UnityEngine.SceneManagement.Scene::GetIsLoadedInternal");
    diagnostics_.hasGetRootCount = calls.BindExact(getRootCount_, "UnityEngine.SceneManagement.Scene::GetRootCountInternal");
    diagnostics_.resolvedIcallCount = calls.count;

    if (!diagnostics_.hasGetActiveScene && !diagnostics_.hasGetSceneCount) {
        diagnostics_.abiMode = Il2CppSceneAbiMode::Unknown;
        return Il2CppSceneStatus::MissingExport;
    }

    api_ = &runtimeApi;
    initialized_ = true;
    ownerThreadId_ = GetCurrentThreadId();
    diagnostics_.initialized = true;
    diagnostics_.ownerThreadId = ownerThreadId_;
    return Il2CppSceneStatus::Ok;
}

bool Il2CppSceneObjectDiscovery::ReadSceneText(
    int32_t sceneHandle,
    GetSceneStringDirectFn directFn,
    GetSceneStringInjectedFn injectedFn,
    char* outBuf,
    size_t outBufCap) noexcept {
    if (outBufCap > 0u) outBuf[0] = '\0';
    if (sceneHandle == 0) return true;

    if (diagnostics_.abiMode == Il2CppSceneAbiMode::Marshalled6000) {
        if (!injectedFn) return true;
        if (!SehReadInjectedSceneString(injectedFn, sceneHandle, outBuf, outBufCap)) {
            ++diagnostics_.sehFaults;
            return false;
        }
        return true;
    }

    if (!directFn || !hasStringsCapability_ || !api_) return true;
    if (!SehReadDirectSceneString(api_->Exports(), directFn, sceneHandle, outBuf, outBufCap)) {
        ++diagnostics_.sehFaults;
        return false;
    }
    return true;
}

Il2CppSceneStatus Il2CppSceneObjectDiscovery::Poll(Il2CppSceneSnapshot* outSnapshot) noexcept {
    if (!outSnapshot) return Il2CppSceneStatus::InvalidArgument;
    auto fail = [outSnapshot](Il2CppSceneStatus status) noexcept -> Il2CppSceneStatus {
        *outSnapshot = {};
        return status;
    };
    if (!initialized_ || !api_) return fail(Il2CppSceneStatus::NotInitialized);
    if (!IsOwnerThread()) return fail(Il2CppSceneStatus::WrongThread);

    int32_t activeHandle = 0;
    if (getActiveScene_) {
        Il2CppSceneHandle h{};
        if (!SehReadInjected(&h, getActiveScene_)) {
            ++diagnostics_.sehFaults;
            return fail(Il2CppSceneStatus::Fault);
        }
        activeHandle = h.handle;
    }

    int32_t sceneCount = 0;
    if (getSceneCount_) {
        if (!SehRead(&sceneCount, getSceneCount_)) {
            ++diagnostics_.sehFaults;
            return fail(Il2CppSceneStatus::Fault);
        }
        if (sceneCount < 0) {
            return fail(Il2CppSceneStatus::InvalidValue);
        }
    }

    bool activeLoaded = false;
    if (activeHandle != 0 && getIsLoaded_) {
        uint8_t loaded = 0u;
        if (!SehRead(&loaded, getIsLoaded_, activeHandle)) {
            ++diagnostics_.sehFaults;
            return fail(Il2CppSceneStatus::Fault);
        }
        activeLoaded = (loaded != 0u);
    }

    // Compute deterministic FNV-1a signature across activeSceneHandle, activeLoaded,
    // sceneCount, and bounded loaded scene handles + loaded flags so even same-frame
    // additive swaps or async load completions are detected with 0 allocs and 0 string calls.
    uint64_t loadedHash = kFnvOffsetBasis;
    loadedHash = HashMixInt32(loadedHash, activeHandle);
    loadedHash = HashMixInt32(loadedHash, activeLoaded ? 1 : 0);
    loadedHash = HashMixInt32(loadedHash, sceneCount);

    int32_t handles[kMaxEnumeratedScenes];
    bool entryLoaded[kMaxEnumeratedScenes];
    uint32_t enumCount = 0u;
    bool truncated = false;

    if (getSceneAt_ && sceneCount > 0) {
        if (static_cast<size_t>(sceneCount) > kMaxEnumeratedScenes) {
            enumCount = static_cast<uint32_t>(kMaxEnumeratedScenes);
            truncated = true;
        } else {
            enumCount = static_cast<uint32_t>(sceneCount);
        }
        for (uint32_t i = 0u; i < enumCount; ++i) {
            Il2CppSceneHandle sh{};
            if (!SehReadInjected(&sh, getSceneAt_, static_cast<int32_t>(i))) {
                ++diagnostics_.sehFaults;
                return fail(Il2CppSceneStatus::Fault);
            }
            handles[i] = sh.handle;
            bool isLoaded = false;
            if (sh.handle != 0 && getIsLoaded_) {
                if (sh.handle == activeHandle) {
                    isLoaded = activeLoaded;
                } else {
                    uint8_t loaded = 0u;
                    if (!SehRead(&loaded, getIsLoaded_, sh.handle)) {
                        ++diagnostics_.sehFaults;
                        return fail(Il2CppSceneStatus::Fault);
                    }
                    isLoaded = (loaded != 0u);
                }
            }
            entryLoaded[i] = isLoaded;
            loadedHash = HashMixInt32(loadedHash, sh.handle);
            loadedHash = HashMixInt32(loadedHash, isLoaded ? 1 : 0);
        }
    }

    ++diagnostics_.totalPolls;

    const bool changed = !hasPolled_ ||
                         activeHandle != lastActiveHandle_ ||
                         sceneCount != lastSceneCount_ ||
                         loadedHash != lastLoadedHash_;

    if (!changed) {
        // Steady-state fast path: zero managed string reads, zero heap allocations,
        // single copy from cachedSnapshot_ (no redundant pre-zero of ~2.6 KB output).
        *outSnapshot = cachedSnapshot_;
        outSnapshot->changed = false;
        return Il2CppSceneStatus::Ok;
    }

    // Refresh full scene snapshot only when a transition (or initial baseline poll) occurred.
    Il2CppSceneSnapshot fresh{};
    fresh.activeSceneHandle = activeHandle;
    fresh.activeSceneLoaded = activeLoaded;
    fresh.sceneCount = sceneCount;
    fresh.loadedScenesHash = loadedHash;
    fresh.enumeratedCount = enumCount;
    fresh.truncated = truncated;

    if (activeHandle != 0) {
        if (getRootCount_) {
            int32_t roots = 0;
            if (!SehRead(&roots, getRootCount_, activeHandle)) {
                ++diagnostics_.sehFaults;
                return fail(Il2CppSceneStatus::Fault);
            }
            if (roots < 0) return fail(Il2CppSceneStatus::InvalidValue);
            fresh.activeSceneRootCount = roots;
        }
        if (!ReadSceneText(activeHandle, getNameDirect_, getNameInjected_,
                           fresh.activeSceneName, sizeof(fresh.activeSceneName)) ||
            !ReadSceneText(activeHandle, getPathDirect_, getPathInjected_,
                           fresh.activeScenePath, sizeof(fresh.activeScenePath))) {
            return fail(Il2CppSceneStatus::Fault);
        }
    }

    static_assert(sizeof(Il2CppSceneEntry::name) == sizeof(Il2CppSceneSnapshot::activeSceneName),
                  "Il2CppSceneEntry::name must match activeSceneName size");
    for (uint32_t i = 0u; i < enumCount; ++i) {
        Il2CppSceneEntry& dst = fresh.scenes[i];
        dst.handle = handles[i];
        dst.isLoaded = entryLoaded[i];
        if (dst.handle != 0) {
            if (dst.handle == activeHandle) {
                dst.rootCount = fresh.activeSceneRootCount;
                std::memcpy(dst.name, fresh.activeSceneName, sizeof(dst.name));
            } else {
                if (getRootCount_) {
                    int32_t roots = 0;
                    if (!SehRead(&roots, getRootCount_, dst.handle)) {
                        ++diagnostics_.sehFaults;
                        return fail(Il2CppSceneStatus::Fault);
                    }
                    if (roots < 0) return fail(Il2CppSceneStatus::InvalidValue);
                    dst.rootCount = roots;
                }
                if (!ReadSceneText(dst.handle, getNameDirect_, getNameInjected_,
                                   dst.name, sizeof(dst.name))) {
                    return fail(Il2CppSceneStatus::Fault);
                }
            }
        }
    }

    ++diagnostics_.currentGeneration;
    if (hasPolled_) {
        ++diagnostics_.transitionCount;
    }
    fresh.sceneGeneration = diagnostics_.currentGeneration;
    fresh.changed = true;

    hasPolled_ = true;
    lastActiveHandle_ = activeHandle;
    lastSceneCount_ = sceneCount;
    lastLoadedHash_ = loadedHash;
    cachedSnapshot_ = fresh;
    *outSnapshot = fresh;
    return Il2CppSceneStatus::Ok;
}

} // namespace ugevr::il2cpp

#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppSceneAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppSceneStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    WrongThread = 2,
    InvalidArgument = 3,
    InvalidValue = 4,
    MissingExport = 5,
    Fault = 6,
};

// Matches UnityEngine.SceneManagement.Scene value-type ABI across Unity 2018-6000.
struct Il2CppSceneHandle {
    int32_t handle = 0;
};
static_assert(sizeof(Il2CppSceneHandle) == 4u, "Il2CppSceneHandle must match UnityEngine.SceneManagement.Scene");

// Matches Unity 6000 Bindings::ManagedSpanWrapper ABI for out-string parameters.
struct Il2CppSceneManagedSpanWrapper {
    const void* begin = nullptr;
    int32_t length = 0;
    int32_t padding = 0;
};
static_assert(sizeof(Il2CppSceneManagedSpanWrapper) == 16u, "Il2CppSceneManagedSpanWrapper must be 16 bytes on x64");

struct Il2CppSceneEntry {
    int32_t handle = 0;
    bool isLoaded = false;
    int32_t rootCount = 0;
    char name[64]{};
};

struct Il2CppSceneSnapshot {
    static constexpr size_t kMaxEnumeratedScenes = 32u;

    uint32_t sceneGeneration = 0u;
    bool changed = false;
    int32_t activeSceneHandle = 0;
    bool activeSceneLoaded = false;
    int32_t activeSceneRootCount = 0;
    int32_t sceneCount = 0;
    uint64_t loadedScenesHash = 0ull;
    char activeSceneName[64]{};
    char activeScenePath[128]{};
    uint32_t enumeratedCount = 0u;
    bool truncated = false;
    Il2CppSceneEntry scenes[kMaxEnumeratedScenes]{};
};

struct Il2CppSceneDiagnostics {
    Il2CppSceneAbiMode abiMode = Il2CppSceneAbiMode::Unknown;
    bool initialized = false;
    uint32_t ownerThreadId = 0u;
    bool hasResolveIcallExport = false;
    bool hasGetActiveScene = false;
    bool hasGetSceneCount = false;
    bool hasGetSceneAt = false;
    bool hasGetName = false;
    bool hasGetPath = false;
    bool hasGetIsLoaded = false;
    bool hasGetRootCount = false;
    uint32_t resolvedIcallCount = 0u;
    uint32_t currentGeneration = 0u;
    uint64_t totalPolls = 0ull;
    uint64_t transitionCount = 0ull;
    uint64_t sehFaults = 0ull;
};

// Native IL2CPP UnityEngine.SceneManagement.SceneManager / Scene transition detector.
// Composes Il2CppRuntimeApi + il2cpp_resolve_icall across Unity 2018-2023 direct and
// Unity 6000 _Injected ABIs, tracking active scene handle, scene count, and a loaded-scene
// FNV-1a handle hash to emit monotonic sceneGeneration + changed flags with SEH fault
// protection, owner-thread enforcement, fail-closed stripped-icall diagnostics, and
// zero steady-state heap or managed-string allocations.
class Il2CppSceneObjectDiscovery final {
public:
    static constexpr size_t kMaxEnumeratedScenes = Il2CppSceneSnapshot::kMaxEnumeratedScenes;

    Il2CppSceneObjectDiscovery() = default;
    ~Il2CppSceneObjectDiscovery() noexcept = default;
    Il2CppSceneObjectDiscovery(const Il2CppSceneObjectDiscovery&) = delete;
    Il2CppSceneObjectDiscovery& operator=(const Il2CppSceneObjectDiscovery&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // Fails closed with WrongThread if already initialized on another thread, or with
    // MissingExport if neither GetActiveScene_Injected nor get_sceneCount can be resolved.
    Il2CppSceneStatus Initialize(Il2CppRuntimeApi& runtimeApi) noexcept;

    // Resets all resolved state and cached scene metadata.
    // Fails closed with WrongThread if called from a non-owner thread while initialized.
    Il2CppSceneStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    uint32_t OwnerThreadId() const noexcept { return ownerThreadId_; }
    Il2CppSceneAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    uint32_t CurrentGeneration() const noexcept { return diagnostics_.currentGeneration; }
    const Il2CppSceneDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Polls Unity's active scene and loaded scene list with zero steady-state heap or
    // managed-string allocations. Increments sceneGeneration and sets outSnapshot->changed
    // whenever activeSceneHandle, sceneCount, or the loaded-scene handle set changes
    // (including same-frame additive swaps).
    Il2CppSceneStatus Poll(Il2CppSceneSnapshot* outSnapshot) noexcept;

    static const char* StatusName(Il2CppSceneStatus status) noexcept;

private:
    using ResolveIcallFn = void* (*)(const char*);
    using GetActiveSceneFn = void (*)(Il2CppSceneHandle*);
    using GetSceneCountFn = int32_t (*)();
    using GetSceneAtFn = void (*)(int32_t, Il2CppSceneHandle*);
    using GetSceneStringDirectFn = Il2CppString* (*)(int32_t);
    using GetSceneStringInjectedFn = void (*)(int32_t, Il2CppSceneManagedSpanWrapper*);
    using GetIsLoadedFn = uint8_t (*)(int32_t);
    using GetRootCountFn = int32_t (*)(int32_t);

    bool IsOwnerThread() const noexcept;
    bool ReadSceneText(
        int32_t sceneHandle,
        GetSceneStringDirectFn directFn,
        GetSceneStringInjectedFn injectedFn,
        char* outBuf,
        size_t outBufCap) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    bool initialized_ = false;
    uint32_t ownerThreadId_ = 0u;
    bool hasStringsCapability_ = false;
    Il2CppSceneDiagnostics diagnostics_{};

    GetActiveSceneFn getActiveScene_ = nullptr;
    GetSceneCountFn getSceneCount_ = nullptr;
    GetSceneAtFn getSceneAt_ = nullptr;
    GetSceneStringDirectFn getNameDirect_ = nullptr;
    GetSceneStringDirectFn getPathDirect_ = nullptr;
    GetSceneStringInjectedFn getNameInjected_ = nullptr;
    GetSceneStringInjectedFn getPathInjected_ = nullptr;
    GetIsLoadedFn getIsLoaded_ = nullptr;
    GetRootCountFn getRootCount_ = nullptr;

    bool hasPolled_ = false;
    int32_t lastActiveHandle_ = 0;
    int32_t lastSceneCount_ = 0;
    uint64_t lastLoadedHash_ = 0ull;
    Il2CppSceneSnapshot cachedSnapshot_{};
};

} // namespace ugevr::il2cpp

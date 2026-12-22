#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppInputAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppInputStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    InvalidArgument = 2,
    InvalidValue = 3,
    MissingExport = 4,
    CacheFull = 5,
    AllocationFailed = 6,
    Fault = 7,
    WrongThread = 8,
};

struct Il2CppInputVec3 {
    float x = 0.0f;
    float y = 0.0f;
    float z = 0.0f;
};
static_assert(sizeof(Il2CppInputVec3) == 12u, "Il2CppInputVec3 must match UnityEngine.Vector3");

// Matches Unity 6000 Bindings::ManagedSpanWrapper ABI for string parameters.
struct Il2CppManagedSpanWrapper {
    const void* begin = nullptr;
    int32_t length = 0;
    int32_t padding = 0;
};
static_assert(sizeof(Il2CppManagedSpanWrapper) == 16u, "Il2CppManagedSpanWrapper must be 16 bytes on x64");

struct Il2CppInputDiagnostics {
    Il2CppInputAbiMode abiMode = Il2CppInputAbiMode::Unknown;
    bool initialized = false;
    bool hasResolveIcallExport = false;
    bool hasStringNewExport = false;
    bool hasGcHandles = false;
    bool hasGetAxisRaw = false;
    bool hasGetAxis = false;
    bool hasGetKeyInt = false;
    bool hasGetMouseButton = false;
    bool hasGetMousePosition = false;
    bool hasResetInputAxes = false;
    bool hasGetJoystickNames = false;
    uint32_t resolvedIcallCount = 0u;
    uint32_t ownerThreadId = 0u;
    uint32_t cachedAxisCount = 0u;
    uint64_t axisCacheHits = 0ull;
    uint64_t axisCacheMisses = 0ull;
    uint64_t sehFaults = 0ull;
};

    // Native IL2CPP legacy UnityEngine.Input icall bridge for stripped IL2CPP Unity builds.
    // Composes Il2CppRuntimeApi + il2cpp_resolve_icall across Unity 2018-2023 direct
    // (Il2CppString* retained via strong GC handle) and Unity 6000 _Injected
    // (ManagedSpanWrapper* backed by stable inline UTF-16 storage, zero GC handles) ABIs
    // with owner-thread enforcement, SEH fault protection, fail-closed diagnostics, and
    // zero steady-state heap allocations.
class Il2CppInputBridge final {
public:
    static constexpr size_t kMaxCachedAxisNames = 32u;
    static constexpr size_t kMaxAxisNameLen = 63u;
    static constexpr int32_t kMaxKeyCode = 512;
    static constexpr int32_t kMaxMouseButton = 6;

    Il2CppInputBridge() = default;
    ~Il2CppInputBridge() noexcept;
    Il2CppInputBridge(const Il2CppInputBridge&) = delete;
    Il2CppInputBridge& operator=(const Il2CppInputBridge&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // Fails closed with MissingExport if all UnityEngine.Input icalls are stripped,
    // while retaining Diagnostics() for callers.
    Il2CppInputStatus Initialize(Il2CppRuntimeApi& runtimeApi) noexcept;

    // Deterministically frees all cached axis entries and GC handles without unbinding icalls.
    // Fails closed with WrongThread if called from a non-owner thread while initialized.
    Il2CppInputStatus ClearAxisCache() noexcept;

    // Frees all cached axis entries and resets all resolved state.
    // Fails closed with WrongThread if called from a non-owner thread while initialized.
    Il2CppInputStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    uint32_t OwnerThreadId() const noexcept { return ownerThreadId_; }
    Il2CppInputAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    const Il2CppInputDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Reads UnityEngine.Input.GetAxisRaw(axisName) (falling back to GetAxis if GetAxisRaw
    // is stripped). Caches and pins the managed string in a bounded inline table on first
    // use for zero steady-state allocations.
    Il2CppInputStatus GetAxisRaw(const char* axisName, float* outValue) noexcept;

    // Reads UnityEngine.Input.GetKeyInt(keyCode). Valid range: [0, kMaxKeyCode].
    Il2CppInputStatus GetKeyInt(int32_t keyCode, bool* outPressed) noexcept;

    // Reads UnityEngine.Input.GetMouseButton(button). Valid range: [0, kMaxMouseButton].
    Il2CppInputStatus GetMouseButton(int32_t button, bool* outPressed) noexcept;

    // Reads UnityEngine.Input.mousePosition via get_mousePosition_Injected / INTERNAL_get_mousePosition.
    Il2CppInputStatus GetMousePosition(Il2CppInputVec3* outPosition) noexcept;

    // Calls UnityEngine.Input.ResetInputAxes().
    Il2CppInputStatus ResetInputAxes() noexcept;

    // On-demand probe for connected joystick count via Input.GetJoystickNames() + il2cpp_array_length.
    // Not intended for steady-state per-frame polling (Unity allocates a managed string[] per call).
    Il2CppInputStatus ProbeJoystickCount(uint32_t* outCount) noexcept;

    static const char* StatusName(Il2CppInputStatus status) noexcept;

private:
    struct CachedAxisEntry {
        bool occupied = false;
        char asciiName[64]{};
        wchar_t utf16Name[64]{};
        int32_t length = 0;
        uint32_t nameHash = 0u;
        Il2CppManagedSpanWrapper span{};
        Il2CppGcHandle gcHandle = 0u;
    };

    using ResolveIcallFn = void* (*)(const char*);
    using StringNewFn = Il2CppString* (*)(const char*);
    using ArrayLengthFn = uint32_t (*)(void*);
    using GetAxisDirectFn = float (*)(Il2CppString*);
    using GetAxisInjectedFn = float (*)(const Il2CppManagedSpanWrapper*);
    using GetBoolByIntFn = uint8_t (*)(int32_t);
    using GetVec3OutFn = void (*)(Il2CppInputVec3*);
    using VoidNoArgsFn = void (*)();
    using GetPtrNoArgsFn = void* (*)();

    bool IsOwnerThread() const noexcept;
    Il2CppInputStatus GetOrCacheAxis(const char* axisName, CachedAxisEntry** outEntry) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    bool initialized_ = false;
    uint32_t ownerThreadId_ = 0u;
    Il2CppInputDiagnostics diagnostics_{};

    StringNewFn stringNew_ = nullptr;
    ArrayLengthFn arrayLength_ = nullptr;

    GetAxisDirectFn getAxisRawDirect_ = nullptr;
    GetAxisDirectFn getAxisDirect_ = nullptr;
    GetAxisDirectFn activeAxisDirect_ = nullptr;
    GetAxisInjectedFn getAxisRawInjected_ = nullptr;
    GetAxisInjectedFn getAxisInjected_ = nullptr;
    GetAxisInjectedFn activeAxisInjected_ = nullptr;
    GetBoolByIntFn getKeyInt_ = nullptr;
    GetBoolByIntFn getMouseButton_ = nullptr;
    GetVec3OutFn getMousePosition_ = nullptr;
    VoidNoArgsFn resetInputAxes_ = nullptr;
    GetPtrNoArgsFn getJoystickNames_ = nullptr;

    CachedAxisEntry axisCache_[kMaxCachedAxisNames]{};
};

} // namespace ugevr::il2cpp

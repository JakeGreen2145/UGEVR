#include "Il2CppInputBridge.h"
#include "Il2CppBridgeSupport.h"

#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

bool SehCallJoystickCount(void* (*getNames)(), decltype(Il2CppRuntimeExports::array_length) arrayLen, uint32_t* outCount) noexcept {
    __try {
        void* arr = getNames();
        if (!arr) {
            *outCount = 0u;
            return true;
        }
        *outCount = arrayLen(static_cast<Il2CppArray*>(arr));
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outCount = 0u;
        return false;
    }
}

} // namespace

const char* Il2CppInputBridge::StatusName(Il2CppInputStatus status) noexcept {
    switch (status) {
    case Il2CppInputStatus::Ok: return "Ok";
    case Il2CppInputStatus::NotInitialized: return "NotInitialized";
    case Il2CppInputStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppInputStatus::InvalidValue: return "InvalidValue";
    case Il2CppInputStatus::MissingExport: return "MissingExport";
    case Il2CppInputStatus::CacheFull: return "CacheFull";
    case Il2CppInputStatus::AllocationFailed: return "AllocationFailed";
    case Il2CppInputStatus::Fault: return "Fault";
    case Il2CppInputStatus::WrongThread: return "WrongThread";
    default: return "Unknown";
    }
}

bool Il2CppInputBridge::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

Il2CppInputBridge::~Il2CppInputBridge() noexcept {
    // Deterministically release all cached GC handles when destroyed on the owner thread.
    // If destroyed on a non-owner thread while initialized, detach any live GC handles
    // without calling il2cpp_gchandle_free off-thread.
    if (Reset() != Il2CppInputStatus::Ok) {
        for (size_t i = 0u; i < diagnostics_.cachedAxisCount && i < kMaxCachedAxisNames; ++i) {
            axisCache_[i].gcHandle = 0u;
            axisCache_[i].occupied = false;
        }
        api_ = nullptr;
        initialized_ = false;
        ownerThreadId_ = 0u;
    }
}

Il2CppInputStatus Il2CppInputBridge::ClearAxisCache() noexcept {
    if (initialized_ && !IsOwnerThread()) {
        return Il2CppInputStatus::WrongThread;
    }
    const size_t count = diagnostics_.cachedAxisCount < kMaxCachedAxisNames
        ? static_cast<size_t>(diagnostics_.cachedAxisCount)
        : kMaxCachedAxisNames;
    for (size_t i = 0u; i < count; ++i) {
        if (axisCache_[i].occupied) {
            if (axisCache_[i].gcHandle != 0u) {
                if (api_) {
                    (void)api_->FreeGcHandle(axisCache_[i].gcHandle);
                }
                axisCache_[i].gcHandle = 0u;
            }
            axisCache_[i].asciiName[0] = '\0';
            axisCache_[i].utf16Name[0] = L'\0';
            axisCache_[i].length = 0;
            axisCache_[i].nameHash = 0u;
            axisCache_[i].span = {};
            axisCache_[i].occupied = false;
        }
    }
    diagnostics_.cachedAxisCount = 0u;
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::Reset() noexcept {
    if (initialized_ && !IsOwnerThread()) {
        return Il2CppInputStatus::WrongThread;
    }
    (void)ClearAxisCache();
    api_ = nullptr;
    initialized_ = false;
    ownerThreadId_ = 0u;
    diagnostics_ = {};
    stringNew_ = nullptr;
    arrayLength_ = nullptr;
    activeAxisDirect_ = nullptr;
    activeAxisInjected_ = nullptr;
    getKeyInt_ = nullptr;
    getMouseButton_ = nullptr;
    getMousePosition_ = nullptr;
    resetInputAxes_ = nullptr;
    getJoystickNames_ = nullptr;
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::Initialize(Il2CppRuntimeApi& runtimeApi) noexcept {
    if (initialized_ && !IsOwnerThread()) {
        return Il2CppInputStatus::WrongThread;
    }
    (void)Reset();

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppInputStatus::NotInitialized;
    }

    auto resolver = runtimeApi.Exports().resolve_icall;
    diagnostics_.hasResolveIcallExport = (resolver != nullptr);
    stringNew_ = runtimeApi.Exports().string_new;
    arrayLength_ = runtimeApi.Exports().array_length;
    diagnostics_.hasStringNewExport = (stringNew_ != nullptr);
    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    if (!resolver) {
        stringNew_ = nullptr;
        arrayLength_ = nullptr;
        return Il2CppInputStatus::MissingExport;
    }

    IcallProbe probe(resolver);
    const auto raw = probe.Probe("UnityEngine.Input::GetAxisRaw");
    const auto axis = probe.Probe("UnityEngine.Input::GetAxis");
    diagnostics_.abiMode = probe.Select(Il2CppInputAbiMode::Direct2018To2023);
    UnityIcalls calls(resolver, diagnostics_.abiMode);
    GetAxisDirectFn rawDirect;
    GetAxisInjectedFn rawInjected;
    diagnostics_.hasGetAxisRaw = calls.BindVariant(rawDirect, rawInjected, raw);
    diagnostics_.hasGetAxis = calls.BindVariant(activeAxisDirect_, activeAxisInjected_, axis);
    if (diagnostics_.hasGetAxisRaw) {
        activeAxisDirect_ = rawDirect;
        activeAxisInjected_ = rawInjected;
    }

    // These static signatures are independent of the axis string convention.
    diagnostics_.hasGetKeyInt = calls.BindExact(getKeyInt_, "UnityEngine.Input::GetKeyInt", "UnityEngine.Input::GetKeyInt_Injected");
    diagnostics_.hasGetMouseButton = calls.BindExact(getMouseButton_, "UnityEngine.Input::GetMouseButton", "UnityEngine.Input::GetMouseButton_Injected");
    diagnostics_.hasGetMousePosition = calls.BindExact(getMousePosition_, "UnityEngine.Input::get_mousePosition_Injected", "UnityEngine.Input::INTERNAL_get_mousePosition");
    diagnostics_.hasResetInputAxes = calls.BindExact(resetInputAxes_, "UnityEngine.Input::ResetInputAxes");
    diagnostics_.hasGetJoystickNames = calls.BindExact(getJoystickNames_, "UnityEngine.Input::GetJoystickNames");
    diagnostics_.resolvedIcallCount = calls.count;
    if (!calls.count) {
        diagnostics_.abiMode = Il2CppInputAbiMode::Unknown;
        stringNew_ = nullptr;
        arrayLength_ = nullptr;
        return Il2CppInputStatus::MissingExport;
    }

    api_ = &runtimeApi;
    initialized_ = true;
    ownerThreadId_ = GetCurrentThreadId();
    diagnostics_.initialized = true;
    diagnostics_.ownerThreadId = ownerThreadId_;
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::GetOrCacheAxis(
    const char* axisName,
    CachedAxisEntry** outEntry) noexcept {
    *outEntry = nullptr;
    if (!axisName || axisName[0] == '\0') {
        return Il2CppInputStatus::InvalidArgument;
    }

    size_t len = 0u;
    uint32_t hash = 2166136261u;
    while (len <= kMaxAxisNameLen && axisName[len] != '\0') {
        const unsigned char ch = static_cast<unsigned char>(axisName[len]);
        if (ch < 0x20u || ch > 0x7Eu) {
            return Il2CppInputStatus::InvalidArgument;
        }
        hash ^= static_cast<uint32_t>(ch);
        hash *= 16777619u;
        ++len;
    }
    if (len == 0u || len > kMaxAxisNameLen) {
        return Il2CppInputStatus::InvalidArgument;
    }

    const size_t activeCount = static_cast<size_t>(diagnostics_.cachedAxisCount);
    const int32_t lenI32 = static_cast<int32_t>(len);
    for (size_t i = 0u; i < activeCount; ++i) {
        CachedAxisEntry& entry = axisCache_[i];
        if (entry.length == lenI32 &&
            entry.nameHash == hash &&
            std::memcmp(entry.asciiName, axisName, len) == 0) {
            ++diagnostics_.axisCacheHits;
            *outEntry = &entry;
            return Il2CppInputStatus::Ok;
        }
    }

    if (activeCount >= kMaxCachedAxisNames) {
        return Il2CppInputStatus::CacheFull;
    }

    CachedAxisEntry& slot = axisCache_[activeCount];
    if (diagnostics_.abiMode == Il2CppInputAbiMode::Direct2018To2023) {
        if (!stringNew_ || !diagnostics_.hasGcHandles) {
            return Il2CppInputStatus::MissingExport;
        }
        Il2CppString* managedStr = nullptr;
        if (!SehRead(&managedStr, stringNew_, axisName)) {
            ++diagnostics_.sehFaults;
            return Il2CppInputStatus::Fault;
        }
        if (!managedStr) {
            return Il2CppInputStatus::AllocationFailed;
        }
        Il2CppGcHandle gcHandle = 0u;
        if (api_->CreateGcHandle(
                reinterpret_cast<Il2CppObject*>(managedStr),
                Il2CppGcHandleKind::Strong,
                &gcHandle) != Il2CppRuntimeStatus::Ok ||
            gcHandle == 0u) {
            return Il2CppInputStatus::AllocationFailed;
        }
        slot.gcHandle = gcHandle;
        slot.utf16Name[0] = L'\0';
        slot.span = {};
    } else {
        // On Unity 6000 Marshalled6000, ManagedSpanWrapper consumes the stable inline native
        // UTF-16 buffer stored in slot.utf16Name directly (avoiding unpinned managed string
        // interior pointers and requiring zero managed string / GC handle allocations).
        for (size_t i = 0u; i < len; ++i) {
            slot.utf16Name[i] = static_cast<wchar_t>(static_cast<unsigned char>(axisName[i]));
        }
        slot.utf16Name[len] = L'\0';
        slot.span.begin = slot.utf16Name;
        slot.span.length = lenI32;
        slot.span.padding = 0;
    }

    std::memcpy(slot.asciiName, axisName, len);
    slot.asciiName[len] = '\0';
    slot.length = lenI32;
    slot.nameHash = hash;
    slot.occupied = true;

    ++diagnostics_.axisCacheMisses;
    ++diagnostics_.cachedAxisCount;
    *outEntry = &slot;
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::GetAxisRaw(const char* axisName, float* outValue) noexcept {
    if (!outValue) return Il2CppInputStatus::InvalidArgument;
    *outValue = 0.0f;
    if (!initialized_ || !api_) return Il2CppInputStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppInputStatus::WrongThread;

    if (diagnostics_.abiMode == Il2CppInputAbiMode::Marshalled6000) {
        if (!activeAxisInjected_) return Il2CppInputStatus::MissingExport;

        CachedAxisEntry* entry = nullptr;
        const Il2CppInputStatus cacheSt = GetOrCacheAxis(axisName, &entry);
        if (cacheSt != Il2CppInputStatus::Ok) return cacheSt;

        float value = 0.0f;
        if (!SehRead(&value, activeAxisInjected_, &entry->span)) {
            ++diagnostics_.sehFaults;
            return Il2CppInputStatus::Fault;
        }
        if (!std::isfinite(value)) return Il2CppInputStatus::InvalidValue;
        *outValue = value;
        return Il2CppInputStatus::Ok;
    }

    if (!activeAxisDirect_) return Il2CppInputStatus::MissingExport;

    CachedAxisEntry* entry = nullptr;
    const Il2CppInputStatus cacheSt = GetOrCacheAxis(axisName, &entry);
    if (cacheSt != Il2CppInputStatus::Ok) return cacheSt;

    Il2CppObject* targetObj = nullptr;
    if (entry->gcHandle == 0u ||
        api_->GetGcHandleTarget(entry->gcHandle, &targetObj) != Il2CppRuntimeStatus::Ok ||
        !targetObj) {
        return Il2CppInputStatus::AllocationFailed;
    }
    auto* strObj = reinterpret_cast<Il2CppString*>(targetObj);

    float value = 0.0f;
    if (!SehRead(&value, activeAxisDirect_, strObj)) {
        ++diagnostics_.sehFaults;
        return Il2CppInputStatus::Fault;
    }
    if (!std::isfinite(value)) return Il2CppInputStatus::InvalidValue;
    *outValue = value;
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::GetKeyInt(int32_t keyCode, bool* outPressed) noexcept {
    if (!outPressed) return Il2CppInputStatus::InvalidArgument;
    *outPressed = false;
    if (!initialized_) return Il2CppInputStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppInputStatus::WrongThread;
    if (keyCode < 0 || keyCode > kMaxKeyCode) return Il2CppInputStatus::InvalidArgument;
    if (!getKeyInt_) return Il2CppInputStatus::MissingExport;

    uint8_t raw = 0u;
    if (!SehRead(&raw, getKeyInt_, keyCode)) {
        ++diagnostics_.sehFaults;
        return Il2CppInputStatus::Fault;
    }
    *outPressed = (raw != 0u);
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::GetMouseButton(int32_t button, bool* outPressed) noexcept {
    if (!outPressed) return Il2CppInputStatus::InvalidArgument;
    *outPressed = false;
    if (!initialized_) return Il2CppInputStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppInputStatus::WrongThread;
    if (button < 0 || button > kMaxMouseButton) return Il2CppInputStatus::InvalidArgument;
    if (!getMouseButton_) return Il2CppInputStatus::MissingExport;

    uint8_t raw = 0u;
    if (!SehRead(&raw, getMouseButton_, button)) {
        ++diagnostics_.sehFaults;
        return Il2CppInputStatus::Fault;
    }
    *outPressed = (raw != 0u);
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::GetMousePosition(Il2CppInputVec3* outPosition) noexcept {
    if (!outPosition) return Il2CppInputStatus::InvalidArgument;
    *outPosition = {};
    if (!initialized_) return Il2CppInputStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppInputStatus::WrongThread;
    if (!getMousePosition_) return Il2CppInputStatus::MissingExport;

    Il2CppInputVec3 pos{};
    if (!SehReadInjected(&pos, getMousePosition_)) {
        ++diagnostics_.sehFaults;
        return Il2CppInputStatus::Fault;
    }
    if (!std::isfinite(pos.x) || !std::isfinite(pos.y) || !std::isfinite(pos.z)) {
        return Il2CppInputStatus::InvalidValue;
    }
    *outPosition = pos;
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::ResetInputAxes() noexcept {
    if (!initialized_) return Il2CppInputStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppInputStatus::WrongThread;
    if (!resetInputAxes_) return Il2CppInputStatus::MissingExport;

    if (!SehInvoke(resetInputAxes_)) {
        ++diagnostics_.sehFaults;
        return Il2CppInputStatus::Fault;
    }
    return Il2CppInputStatus::Ok;
}

Il2CppInputStatus Il2CppInputBridge::ProbeJoystickCount(uint32_t* outCount) noexcept {
    if (!outCount) return Il2CppInputStatus::InvalidArgument;
    *outCount = 0u;
    if (!initialized_) return Il2CppInputStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppInputStatus::WrongThread;
    if (!getJoystickNames_ || !arrayLength_) return Il2CppInputStatus::MissingExport;

    uint32_t count = 0u;
    if (!SehCallJoystickCount(getJoystickNames_, arrayLength_, &count)) {
        ++diagnostics_.sehFaults;
        return Il2CppInputStatus::Fault;
    }
    *outCount = count;
    return Il2CppInputStatus::Ok;
}

} // namespace ugevr::il2cpp

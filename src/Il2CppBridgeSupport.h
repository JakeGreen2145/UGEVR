#pragma once

#include "Il2CppRuntimeApi.h"
#include <cstring>

namespace ugevr::il2cpp {

template <typename FnPtr>
FnPtr ResolveSingle(void* (*resolver)(const char*), const char* name) noexcept {
    if (!resolver || !name) return nullptr;
    void* fn = resolver(name);
    return fn ? reinterpret_cast<FnPtr>(fn) : nullptr;
}

// Static primitive calls have the same signature in both Unity ABIs.
// Unity 6000 may still expose individual methods without the injected suffix.
template<class Mode>
class StaticIcalls {
    void* (*resolve)(const char*);
    Mode requested;

public:
    Mode selected;
    uint32_t count = 0;

    StaticIcalls(void* (*resolver)(const char*), Mode mode) noexcept
        : resolve(resolver), requested(mode), selected(mode) {}

    template<class Fn, size_t N>
    bool Bind(Fn& target, const char (&name)[N]) noexcept {
        target = nullptr;
        if (requested != Mode::Direct2018To2023) {
            constexpr char suffix[] = "_Injected";
            char injected[N - 1 + sizeof(suffix)];
            std::memcpy(injected, name, N - 1);
            std::memcpy(injected + N - 1, suffix, sizeof(suffix));
            target = ResolveSingle<Fn>(resolve, injected);
            if (target) selected = Mode::Marshalled6000;
        }
        if (!target) target = ResolveSingle<Fn>(resolve, name);
        if (!target) return false;
        if (selected == Mode::Unknown) selected = Mode::Direct2018To2023;
        ++count;
        return true;
    }
};

inline int SehFilter(unsigned long code) noexcept {
    return (code == EXCEPTION_ACCESS_VIOLATION ||
            code == EXCEPTION_IN_PAGE_ERROR ||
            code == EXCEPTION_DATATYPE_MISALIGNMENT)
        ? EXCEPTION_EXECUTE_HANDLER
        : EXCEPTION_CONTINUE_SEARCH;
}

// Keep the SEH boundary around exactly one typed engine call. Direct calls
// return the value. Injected calls write the final argument and can fault
// after a partial write, so clear their output again on failure.
template <typename T, typename... Params, typename... Args>
bool SehRead(T* output, T (*fn)(Params...), Args... args) noexcept {
    *output = {};
    __try {
        *output = fn(args...);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *output = {};
        return false;
    }
}

template <typename T>
bool ReadOptional(T (*getter)(), T& value, bool& present) noexcept {
    present = getter != nullptr;
    return !present || SehRead(&value, getter);
}

template <typename... Params, typename... Args>
bool SehInvoke(void (*fn)(Params...), Args... args) noexcept {
    __try {
        fn(args...);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
}

template <typename T, typename... Params, typename... Args>
bool SehReadInjected(T* output, void (*fn)(Params...), Args... args) noexcept {
    *output = {};
    if (SehInvoke(fn, args..., output)) return true;
    *output = {};
    return false;
}

// Audio and depth pin managed wrappers across eye renders. Check both the
// managed type and the native identity before modifying or restoring state.
template <typename Status, bool checkClass>
Status ValidateTrackedObject(Il2CppRuntimeApi* api, uint64_t& readFaults, Il2CppObject* object,
                             Il2CppClass* requiredClass, void* expected, void** output) noexcept {
    if (output) *output = nullptr;
    if (!object) return Status::InvalidArgument;
    if (!api || (checkClass && !requiredClass)) return Status::MissingExport;
    void* native = nullptr;
    const auto status = api->TryReadCachedNativePtr(object, &native);
    if (status == Il2CppRuntimeStatus::NotUnityObject) return Status::InvalidObjectType;
    if (status == Il2CppRuntimeStatus::ReadFault) {
        ++readFaults;
        return Status::ReadFault;
    }
    if (status != Il2CppRuntimeStatus::Ok || !native) return Status::DestroyedObject;
    if constexpr (checkClass) {
        const auto getClass = api->Exports().object_get_class;
        if (!getClass) return Status::MissingExport;
        Il2CppClass* actual = nullptr;
        if (!SehRead(&actual, getClass, object)) {
            ++readFaults;
            return Status::ReadFault;
        }
        if (!actual) return Status::InvalidObjectType;
        bool matches = false;
        if (api->IsSubclassOf(actual, requiredClass, &matches) != Il2CppRuntimeStatus::Ok)
            return Status::MissingExport;
        if (!matches) return Status::InvalidObjectType;
    }
    if (expected && expected != native) return Status::DestroyedObject;
    if (output) *output = native;
    return Status::Ok;
}

template <typename Entry, size_t capacity>
int32_t FindTracked(const Entry (&entries)[capacity], size_t used, void* Entry::*identity,
                    void* native, int32_t* freeIndex) noexcept {
    int32_t free = -1;
    for (size_t i = 0; i < used; ++i) {
        if (entries[i].occupied) {
            if (entries[i].*identity == native) return static_cast<int32_t>(i);
        } else if (free < 0) free = static_cast<int32_t>(i);
    }
    if (free < 0 && used < capacity) free = static_cast<int32_t>(used);
    if (freeIndex) *freeIndex = free;
    return -1;
}

enum class SubclassCheckResult : uint8_t {
    Match = 0,
    Mismatch = 1,
    ReadFault = 2,
};

// Call under SEH. Some runtimes only expose parent traversal, which can fault.
inline bool IsSubclass(
    const Il2CppRuntimeExports& exports,
    Il2CppClass* cls,
    Il2CppClass* targetClass) noexcept {
    if (!cls || !targetClass) return false;
    if (cls == targetClass) return true;
    if (exports.class_is_subclass_of) {
        return exports.class_is_subclass_of(cls, targetClass, false);
    }
    if (!exports.class_get_parent) return false;
    Il2CppClass* current = exports.class_get_parent(cls);
    for (int depth = 0; current && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
        if (current == targetClass) return true;
        Il2CppClass* next = exports.class_get_parent(current);
        if (next == current) break;
        current = next;
    }
    return false;
}

inline SubclassCheckResult SafeCheckSubclass(
    const Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass* targetClass) noexcept {
    if (!obj || !targetClass || !exports.object_get_class) {
        return SubclassCheckResult::Mismatch;
    }
    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        return IsSubclass(exports, cls, targetClass)
            ? SubclassCheckResult::Match
            : SubclassCheckResult::Mismatch;
    } __except (SehFilter(GetExceptionCode())) {
        return SubclassCheckResult::ReadFault;
    }
}

} // namespace ugevr::il2cpp

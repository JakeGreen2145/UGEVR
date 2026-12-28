#pragma once

#include "Il2CppRuntimeApi.h"

namespace ugevr::il2cpp {

template <typename FnPtr>
FnPtr ResolveSingle(void* (*resolver)(const char*), const char* name) noexcept {
    if (!resolver || !name) return nullptr;
    void* fn = resolver(name);
    return fn ? reinterpret_cast<FnPtr>(fn) : nullptr;
}

inline int SehFilter(unsigned long code) noexcept {
    return (code == EXCEPTION_ACCESS_VIOLATION ||
            code == EXCEPTION_IN_PAGE_ERROR ||
            code == EXCEPTION_DATATYPE_MISALIGNMENT)
        ? EXCEPTION_EXECUTE_HANDLER
        : EXCEPTION_CONTINUE_SEARCH;
}

inline bool SehReadObjectClass(
    Il2CppClass* (*getClassFn)(Il2CppObject*),
    Il2CppObject* obj,
    Il2CppClass** outClass) noexcept {
    *outClass = nullptr;
    __try {
        *outClass = getClassFn(obj);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outClass = nullptr;
        return false;
    }
}

inline bool SehGetPtr(void* (*fn)(void*), void* target, void** outPtr) noexcept {
    *outPtr = nullptr;
    __try {
        *outPtr = fn(target);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outPtr = nullptr;
        return false;
    }
}

inline bool SehMarshalObject(
    Il2CppObject* (*fn)(void*, void*),
    void* nativePtr,
    void* user,
    Il2CppObject** outObj) noexcept {
    *outObj = nullptr;
    __try {
        *outObj = fn(nativePtr, user);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outObj = nullptr;
        return false;
    }
}

template <typename T>
bool SehGetScalar(T (*fn)(), T* outVal) noexcept {
    *outVal = {};
    __try {
        *outVal = fn();
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outVal = {};
        return false;
    }
}

template <typename T>
bool SehSetScalar(void (*fn)(T), T val) noexcept {
    __try {
        fn(val);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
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

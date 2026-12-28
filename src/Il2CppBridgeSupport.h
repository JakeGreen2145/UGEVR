#pragma once

#include "Il2CppRuntimeApi.h"
#include <cstring>

namespace ugevr::il2cpp {

using IcallResolver = decltype(Il2CppRuntimeExports::resolve_icall);

template <typename FnPtr>
FnPtr ResolveSingle(IcallResolver resolver, const char* name) noexcept {
    return resolver && name ? reinterpret_cast<FnPtr>(resolver(name)) : nullptr;
}

template<size_t N>
void* ResolveInjected(IcallResolver resolve, const char (&name)[N]) noexcept {
    constexpr char suffix[] = "_Injected";
    char injected[N - 1 + sizeof(suffix)];
    std::memcpy(injected, name, N - 1);
    std::memcpy(injected + N - 1, suffix, sizeof(suffix));
    return resolve(injected);
}

// Select one ABI for the entire group before casting any receiver or string
// parameter. Aliases of one operation contribute at most one hit per ABI.
struct IcallCandidates {
    void* direct = nullptr;
    void* injected = nullptr;
};

enum class IcallPreference { MostMatches, PreferDirect, PreferInjected, RequireMajority };

class IcallProbe {
    IcallResolver resolve;
    uint32_t direct = 0, injected = 0;

public:
    explicit IcallProbe(IcallResolver resolver) noexcept : resolve(resolver) {}

    template<size_t... N>
    IcallCandidates Probe(const char (&...names)[N]) noexcept {
        IcallCandidates result;
        auto probe = [&](const auto& name) {
            if (!result.direct) result.direct = resolve(name);
            if (!result.injected) result.injected = ResolveInjected(resolve, name);
        };
        (probe(names), ...);
        direct += result.direct != nullptr;
        injected += result.injected != nullptr;
        return result;
    }

    template<class Mode>
    Mode Select(Mode fallback, IcallPreference preference = IcallPreference::MostMatches) const noexcept {
        if ((!direct && !injected) || (direct == injected && preference == IcallPreference::RequireMajority))
            return fallback;
        if (preference == IcallPreference::PreferDirect && direct) return Mode::Direct2018To2023;
        if (preference == IcallPreference::PreferInjected && injected) return Mode::Marshalled6000;
        return injected > direct ? Mode::Marshalled6000 : Mode::Direct2018To2023;
    }
};

class UnityIcalls {
    IcallResolver resolve;
    bool injected;

    template<class Fn>
    bool Assign(Fn& target, void* address) noexcept {
        target = reinterpret_cast<Fn>(address);
        if (target) ++count;
        return target != nullptr;
    }

public:
    uint32_t count = 0;

    template<class Mode>
    UnityIcalls(IcallResolver resolver, Mode mode) noexcept
        : resolve(resolver), injected(mode == Mode::Marshalled6000) {}

    template<class Fn>
    bool Bind(Fn& target, IcallCandidates candidates) noexcept {
        return Assign(target, injected ? candidates.injected : candidates.direct);
    }

    template<class Direct, class Injected>
    bool BindVariant(Direct& direct, Injected& marshalled, IcallCandidates candidates) noexcept {
        direct = nullptr;
        marshalled = nullptr;
        return injected ? Assign(marshalled, candidates.injected) : Assign(direct, candidates.direct);
    }

    template<class Fn, size_t N>
    bool Bind(Fn& target, const char (&name)[N], const char* directAlias = nullptr) noexcept {
        void* address = injected ? ResolveInjected(resolve, name) : resolve(name);
        if (!address && !injected && directAlias) address = resolve(directAlias);
        return Assign(target, address);
    }

    template<class Fn>
    bool BindExact(Fn& target, const char* name, const char* alias = nullptr) noexcept {
        void* address = resolve(name);
        if (!address && alias) address = resolve(alias);
        return Assign(target, address);
    }

    // Struct-valued transform methods use out parameters on both Unity ABIs.
    template<class GetVector, class SetVector, class GetQuat, class SetQuat>
    void WorldPose(GetVector& pos, SetVector& setPos, GetQuat& rot, SetQuat& setRot) noexcept {
        Assign(pos, resolve("UnityEngine.Transform::get_position_Injected"));
        Assign(setPos, resolve("UnityEngine.Transform::set_position_Injected"));
        Assign(rot, resolve("UnityEngine.Transform::get_rotation_Injected"));
        Assign(setRot, resolve("UnityEngine.Transform::set_rotation_Injected"));
    }

    template<class GetVector, class SetVector, class GetQuat, class SetQuat>
    void LocalPose(GetVector& pos, SetVector& setPos, GetQuat& rot, SetQuat& setRot) noexcept {
        Assign(pos, resolve("UnityEngine.Transform::get_localPosition_Injected"));
        Assign(setPos, resolve("UnityEngine.Transform::set_localPosition_Injected"));
        Assign(rot, resolve("UnityEngine.Transform::get_localRotation_Injected"));
        Assign(setRot, resolve("UnityEngine.Transform::set_localRotation_Injected"));
    }
};

// Static primitive calls have the same signature in both Unity ABIs.
// Unity 6000 may still expose individual methods without the injected suffix.
template<class Mode>
class StaticIcalls {
    IcallResolver resolve;
    Mode requested;

public:
    Mode selected;
    uint32_t count = 0;

    StaticIcalls(IcallResolver resolver, Mode mode) noexcept
        : resolve(resolver), requested(mode), selected(mode) {}

    template<class Fn, size_t N>
    bool Bind(Fn& target, const char (&name)[N]) noexcept {
        target = nullptr;
        if (requested != Mode::Direct2018To2023) {
            target = reinterpret_cast<Fn>(ResolveInjected(resolve, name));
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

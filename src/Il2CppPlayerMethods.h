#pragma once
#include "Il2CppRuntimeApi.h"
#include <cstdlib>
#include <cstring>
#include <cmath>

namespace ugevr::il2cpp {
inline std::string Setting(const char* key, const char* fallback) {
    char value[192]{};
    auto n = GetEnvironmentVariableA(key, value, sizeof(value));
    return n && n < sizeof(value) ? value : fallback;
}

inline float Number(const char* key, float fallback, float low, float high) {
    auto value = Setting(key, "");
    char* end{};
    float result = std::strtof(value.c_str(), &end);
    return !value.empty() && !*end && std::isfinite(result) && result >= low && result <= high ? result : fallback;
}

// Use managed wrappers for object references on both Unity ABIs. In
// particular, a Unity 6 native pointer cannot be passed to runtime_invoke.
struct Methods {
    using Object = Il2CppObject;
    using Method = const MethodInfo*;
    Il2CppRuntimeApi& api;
    template<class T> T Export(const char* name) const {
        return reinterpret_cast<T>(GetProcAddress(api.Module(), name));
    }
    void* (*unbox)(Object*) = Export<decltype(unbox)>("il2cpp_object_unbox");
    Method (*next)(Il2CppClass*, void**) = Export<decltype(next)>("il2cpp_class_get_methods");
    const char* (*name)(Method) = Export<decltype(name)>("il2cpp_method_get_name");
    uint32_t (*count)(Method) = Export<decltype(count)>("il2cpp_method_get_param_count");
    const Il2CppType* (*param)(Method, uint32_t) = Export<decltype(param)>("il2cpp_method_get_param");
    Il2CppClass* (*klass)(const Il2CppType*) = Export<decltype(klass)>("il2cpp_class_from_type");

    Method Find(const char* type, const char* method, int args = 0, const char* first = nullptr,
                const char* last = nullptr) const {
        auto c = api.FindUnityClass(type);
        if (!c) return nullptr;
        if (first) {
            auto get = api.Exports().class_get_name;
            if (!next || !name || !count || !param || !klass || !get) return nullptr;
            void* iterator{};
            while (auto m = next(c, &iterator)) {
                if (count(m) != static_cast<uint32_t>(args) || strcmp(name(m), method)) continue;
                auto argument = klass(param(m, 0));
                if (!argument || strcmp(get(argument), first)) continue;
                if (last) {
                    auto tail = klass(param(m,static_cast<uint32_t>(args-1)));
                    if (!tail || strcmp(get(tail),last)) continue;
                }
                return m;
            }
            return nullptr;
        }
        Method result{};
        api.FindMethod(c, method, args, &result);
        return result;
    }
    Object* Type(const char* type) const {
        auto c = api.FindUnityClass(type);
        const auto& e = api.Exports();
        if (!c || !e.class_get_type || !e.type_get_object) return nullptr;
        auto t = e.class_get_type(c);
        return t ? e.type_get_object(t) : nullptr;
    }
    bool Call(Method m, Object* self = nullptr, void** args = nullptr, Object** result = nullptr) const {
        return m && api.InvokeMethod(m, self, args, result) == Il2CppRuntimeStatus::Ok;
    }
    Object* Get(Method m, Object* self = nullptr, void* arg = nullptr) const {
        Object* result{};
        return Call(m, self, &arg, &result) ? result : nullptr;
    }
    bool Set(Method m, Object* self, void* arg) const { return Call(m, self, &arg); }
    template<class T> bool Read(Method m, Object* self, T& value) const {
        auto result = Get(m, self);
        auto data = result && unbox ? unbox(result) : nullptr;
        if (!data) return false;
        std::memcpy(&value, data, sizeof(value));
        return true;
    }
};
} // namespace ugevr::il2cpp

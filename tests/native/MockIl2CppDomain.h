#pragma once

#include <cstddef>
#include <cstring>

// Each test DLL owns a domain. The fixture supplies class lookup, object
// storage and icalls. Canvas fixtures also advertise UnityEngine.UIModule.
#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockClass { const char* ns; const char* name; MockClass* parent; };
struct MockField { const char* name; size_t offset; };
struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };
struct MockDomain { int id; };

struct MockManagedObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr;
};
static_assert(offsetof(MockManagedObject, cachedPtr) == 16u, "m_CachedPtr must be at offset 16");

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
#ifdef MOCK_IL2CPP_UI_MODULE
MockImage g_uiImage{"UnityEngine.UIModule.dll"};
MockAssembly g_uiAssembly{&g_uiImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly, &g_uiAssembly};
#else
const MockAssembly* g_assemblies[] = {&g_coreAssembly};
#endif

MockClass g_systemObjectClass{"System", "Object", nullptr};
MockClass g_unityObjectClass{"UnityEngine", "Object", &g_systemObjectClass};
MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};

} // namespace

MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }

MOCK_EXPORT const void** il2cpp_domain_get_assemblies(const void* domain, size_t* size) {
    if (!domain || !size) return nullptr;
    *size = sizeof(g_assemblies) / sizeof(g_assemblies[0]);
    return reinterpret_cast<const void**>(g_assemblies);
}

MOCK_EXPORT const void* il2cpp_assembly_get_image(const void* assembly) {
    return assembly ? static_cast<const MockAssembly*>(assembly)->image : nullptr;
}

MOCK_EXPORT const char* il2cpp_image_get_name(const void* image) {
    return image ? static_cast<const MockImage*>(image)->name : nullptr;
}

MOCK_EXPORT const char* il2cpp_class_get_name(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->name : nullptr;
}

MOCK_EXPORT const char* il2cpp_class_get_namespace(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->ns : nullptr;
}

MOCK_EXPORT void* il2cpp_class_get_parent(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->parent : nullptr;
}

MOCK_EXPORT bool il2cpp_class_is_subclass_of(void* klass, void* baseClass, bool) {
    for (auto* c = static_cast<MockClass*>(klass); c; c = c->parent) {
        if (c == baseClass) return true;
    }
    return false;
}

MOCK_EXPORT void* il2cpp_class_get_field_from_name(void* klass, const char* name) {
    return klass == &g_unityObjectClass && name && std::strcmp(name, "m_CachedPtr") == 0
        ? &g_cachedPtrField : nullptr;
}

MOCK_EXPORT size_t il2cpp_field_get_offset(void* field) {
    return field ? static_cast<MockField*>(field)->offset : 0u;
}

MOCK_EXPORT void* il2cpp_object_get_class(void* object) {
    return object ? static_cast<MockManagedObject*>(object)->klass : nullptr;
}

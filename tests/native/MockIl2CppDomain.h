#pragma once

#include "MockIl2CppAssemblies.h"
#include <initializer_list>

namespace {

struct MockField { const char* name; size_t offset; };
struct MockClass { const char* ns; const char* name; MockClass* parent; MockField* field = nullptr; };

struct MockManagedObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr;
};
static_assert(offsetof(MockManagedObject, cachedPtr) == 2 * sizeof(void*), "m_CachedPtr follows the object header");

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};
MockClass g_systemObjectClass{"System", "Object", nullptr};
MockClass g_unityObjectClass{"UnityEngine", "Object", &g_systemObjectClass, &g_cachedPtrField};
MockClass g_scriptableObjectClass{"UnityEngine", "ScriptableObject", &g_unityObjectClass};
MockClass g_componentClass{"UnityEngine", "Component", &g_unityObjectClass};
MockClass g_behaviourClass{"UnityEngine", "Behaviour", &g_componentClass};
MockClass g_cameraClass{"UnityEngine", "Camera", &g_behaviourClass};
MockClass g_transformClass{"UnityEngine", "Transform", &g_componentClass};
MockClass g_textureClass{"UnityEngine", "Texture", &g_unityObjectClass};
MockClass g_renderTextureClass{"UnityEngine", "RenderTexture", &g_textureClass};
MockClass g_rpAssetBaseClass{"UnityEngine.Rendering", "RenderPipelineAsset", &g_scriptableObjectClass};
MockClass g_rpBaseClass{"UnityEngine.Rendering", "RenderPipeline", &g_systemObjectClass};
MockClass g_gameObjectClass{"UnityEngine", "GameObject", &g_unityObjectClass};

// The class hierarchy is shared. Each fixture exposes just its own types.
inline MockClass* FindMockClass(const char* ns, const char* name, std::initializer_list<MockClass*> classes) {
    if (!ns || !name) return nullptr;
    for (auto* cls : classes) {
        if (cls && !std::strcmp(ns, cls->ns) && !std::strcmp(name, cls->name)) return cls;
    }
    return nullptr;
}

#ifdef MOCK_IL2CPP_COUNT_METADATA
unsigned g_classMetadataWalkCalls = 0;
#endif

inline MockClass* ReadMockClass(void* klass) {
#ifdef MOCK_IL2CPP_COUNT_METADATA
    ++g_classMetadataWalkCalls;
#endif
    return static_cast<MockClass*>(klass);
}

} // namespace

#ifndef MOCK_IL2CPP_PARENT_ONLY
MOCK_EXPORT const char* il2cpp_class_get_name(void* klass) {
    return klass ? ReadMockClass(klass)->name : nullptr;
}

MOCK_EXPORT const char* il2cpp_class_get_namespace(void* klass) {
    return klass ? ReadMockClass(klass)->ns : nullptr;
}

MOCK_EXPORT bool il2cpp_class_is_subclass_of(void* klass, void* baseClass, bool) {
    for (auto* c = static_cast<MockClass*>(klass); c; c = c->parent) {
        if (c == baseClass) return true;
    }
    return false;
}

#endif

MOCK_EXPORT void* il2cpp_class_get_parent(void* klass) {
    return klass ? ReadMockClass(klass)->parent : nullptr;
}

MOCK_EXPORT void* il2cpp_class_get_field_from_name(void* klass, const char* name) {
    auto* field = klass ? static_cast<MockClass*>(klass)->field : nullptr;
    return field && name && !std::strcmp(name, field->name) ? field : nullptr;
}

MOCK_EXPORT size_t il2cpp_field_get_offset(void* field) {
    return field ? static_cast<MockField*>(field)->offset : 0u;
}

MOCK_EXPORT void* il2cpp_object_get_class(void* object) {
    return object ? static_cast<MockManagedObject*>(object)->klass : nullptr;
}

// Mock IL2CPP GameAssembly DLL for offline Il2CppAudioListenerBridge contract tests.
// Supports Unity 2018-2023 direct and Unity 6000 _Injected ABIs, bounded FindObjectsOfType scan,
// active/disabled AudioListener selection, reversible HMD world pose sync/restore, replacement
// transform nativePtr swap, rejected restore writes, stripped icalls, SEH fault simulation,
// and GC handle / FindObjectsOfType call counting.
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockDomain { int id; };
struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };
struct MockField { const char* name; size_t offset; };
struct MockType { const char* name; };
struct MockClass {
    const char* ns;
    const char* name;
    MockClass* parent;
    MockField* field;
    MockType type;
};

struct MockVec3 { float x, y, z; };
struct MockQuat { float x, y, z, w; };

struct MockUnityObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr;
};

struct MockNativeTransform {
    int32_t id;
    MockVec3 pos;
    MockQuat rot;
    uint32_t setterCalls;
};

struct MockNativeListener {
    int32_t id;
    uint8_t isActiveAndEnabled;
    MockUnityObject* transformManaged;
    MockNativeTransform* transformNative;
};

struct alignas(8) MockIl2CppArray {
    MockClass* klass;
    void* monitor;
    void* bounds;
    uint64_t maxLength;
    MockUnityObject* items[36];
};
static_assert(offsetof(MockIl2CppArray, items) == 32u, "MockIl2CppArray items offset must be 32");

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripFindObjectsOnly = 1u << 1;
constexpr uint32_t kRejectAllWrites = 1u << 2;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnFindObjects = 1u << 4;
constexpr uint32_t kFaultOnGetPosition = 1u << 5;
constexpr uint32_t kNoActiveListeners = 1u << 6;
constexpr uint32_t kStripIsActiveAndEnabled = 1u << 7;

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockImage g_audioImage{"UnityEngine.AudioModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
MockAssembly g_audioAssembly{&g_audioImage};
const MockAssembly* g_assemblies[] = { &g_coreAssembly, &g_audioAssembly };

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockUnityObject, cachedPtr)};
MockClass g_objectClass{"UnityEngine", "Object", nullptr, &g_cachedPtrField, {"UnityEngine.Object"}};
MockClass g_componentClass{"UnityEngine", "Component", &g_objectClass, nullptr, {"UnityEngine.Component"}};
MockClass g_behaviourClass{"UnityEngine", "Behaviour", &g_componentClass, nullptr, {"UnityEngine.Behaviour"}};
MockClass g_audioListenerClass{"UnityEngine", "AudioListener", &g_behaviourClass, nullptr, {"UnityEngine.AudioListener"}};
MockClass g_transformClass{"UnityEngine", "Transform", &g_componentClass, nullptr, {"UnityEngine.Transform"}};
MockClass g_reflectionTypeClass{"System", "RuntimeType", nullptr, nullptr, {"System.RuntimeType"}};

MockUnityObject g_listenerReflectionTypeObj{&g_reflectionTypeClass, nullptr, nullptr};

MockNativeTransform g_nativeXfDisabled{1, {0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, 0u};
MockNativeTransform g_nativeXfActive{2, {1.0f, 2.0f, 3.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, 0u};
MockNativeTransform g_nativeXfReplacement{3, {9.0f, 8.0f, 7.0f}, {0.0f, 0.70710678f, 0.0f, 0.70710678f}, 0u};

MockUnityObject g_xfDisabledObj{&g_transformClass, nullptr, &g_nativeXfDisabled};
MockUnityObject g_xfActiveObj{&g_transformClass, nullptr, &g_nativeXfActive};
MockUnityObject g_xfReplacementObj{&g_transformClass, nullptr, &g_nativeXfReplacement};

MockNativeListener g_nativeListenerDisabled{10, 0u, &g_xfDisabledObj, &g_nativeXfDisabled};
MockNativeListener g_nativeListenerActive{11, 1u, &g_xfActiveObj, &g_nativeXfActive};

MockUnityObject g_listenerDisabledObj{&g_audioListenerClass, nullptr, &g_nativeListenerDisabled};
MockUnityObject g_listenerActiveObj{&g_audioListenerClass, nullptr, &g_nativeListenerActive};
MockUnityObject g_wrongTypeObj{&g_transformClass, nullptr, &g_nativeXfActive};

MockIl2CppArray g_findResultArray{};

constexpr size_t kMaxGcSlots = 128u;
MockUnityObject* g_gcSlots[kMaxGcSlots]{};
std::atomic<uint32_t> g_activeGcHandles{0u};
std::atomic<uint32_t> g_freeGcHandleCalls{0u};
std::atomic<uint32_t> g_findObjectsCalls{0u};
uint32_t g_flags = 0u;
using MockReentrancyHookFn = void(__cdecl*)();
MockReentrancyHookFn g_reentrancyHook = nullptr;

MockNativeListener* ResolveListenerNative(void* arg) noexcept {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeListener*>(arg);
#else
    auto* obj = static_cast<MockUnityObject*>(arg);
    return static_cast<MockNativeListener*>(obj->cachedPtr);
#endif
}

MockNativeTransform* ResolveTransformNative(void* arg) noexcept {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeTransform*>(arg);
#else
    auto* obj = static_cast<MockUnityObject*>(arg);
    return static_cast<MockNativeTransform*>(obj->cachedPtr);
#endif
}

MockIl2CppArray* Icall_FindObjectsOfType(MockUnityObject* typeObj, uint8_t) {
    g_findObjectsCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_flags & kFaultOnFindObjects) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    if (typeObj != &g_listenerReflectionTypeObj) return nullptr;
    if (g_flags & kNoActiveListeners) {
        g_findResultArray.maxLength = 1u;
        g_findResultArray.items[0] = &g_listenerDisabledObj;
        return &g_findResultArray;
    }
    g_findResultArray.maxLength = 2u;
    g_findResultArray.items[0] = &g_listenerDisabledObj;
    g_findResultArray.items[1] = &g_listenerActiveObj;
    return &g_findResultArray;
}

uint8_t Icall_Behaviour_GetIsActiveAndEnabled(void* arg) {
    auto* l = ResolveListenerNative(arg);
    return l ? l->isActiveAndEnabled : 0u;
}

void* Icall_Component_GetTransform(void* arg) {
    auto* l = ResolveListenerNative(arg);
    if (!l) return nullptr;
#ifdef MOCK_UNITY_6000
    return l->transformNative;
#else
    return l->transformManaged;
#endif
}

void Icall_Transform_GetPosition(void* arg, MockVec3* outVec) {
    if (g_reentrancyHook != nullptr) {
        g_reentrancyHook();
    }
    if (g_flags & kFaultOnGetPosition) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    auto* xf = ResolveTransformNative(arg);
    if (xf && outVec) *outVec = xf->pos;
}

void Icall_Transform_SetPosition(void* arg, const MockVec3* vec) {
    auto* xf = ResolveTransformNative(arg);
    if (!xf || !vec) return;
    xf->setterCalls++;
    if (g_flags & kRejectAllWrites) return;
    if ((g_flags & kRejectRestoreWriteOnly) && vec->x == 1.0f && vec->y == 2.0f && vec->z == 3.0f) return;
    xf->pos = *vec;
}

void Icall_Transform_GetRotation(void* arg, MockQuat* outQuat) {
    auto* xf = ResolveTransformNative(arg);
    if (xf && outQuat) *outQuat = xf->rot;
}

void Icall_Transform_SetRotation(void* arg, const MockQuat* quat) {
    auto* xf = ResolveTransformNative(arg);
    if (!xf || !quat) return;
    xf->setterCalls++;
    if (g_flags & kRejectAllWrites) return;
    if ((g_flags & kRejectRestoreWriteOnly) && quat->w == 1.0f && quat->x == 0.0f && quat->y == 0.0f && quat->z == 0.0f) return;
    xf->rot = *quat;
}

} // namespace

// --- Minimal IL2CPP runtime exports ---
MOCK_EXPORT MockDomain* il2cpp_domain_get() { return &g_domain; }
MOCK_EXPORT const MockAssembly** il2cpp_domain_get_assemblies(const MockDomain*, size_t* size) {
    if (size) *size = 2u;
    return g_assemblies;
}
MOCK_EXPORT const MockImage* il2cpp_assembly_get_image(const MockAssembly* a) { return a ? a->image : nullptr; }
MOCK_EXPORT const char* il2cpp_image_get_name(const MockImage* img) { return img ? img->name : nullptr; }
MOCK_EXPORT MockClass* il2cpp_class_from_name(const MockImage*, const char* ns, const char* name) {
    if (!ns || !name || std::strcmp(ns, "UnityEngine") != 0) return nullptr;
    if (std::strcmp(name, "Object") == 0) return &g_objectClass;
    if (std::strcmp(name, "Transform") == 0) return &g_transformClass;
    if (std::strcmp(name, "AudioListener") == 0) return &g_audioListenerClass;
    return nullptr;
}
MOCK_EXPORT const char* il2cpp_class_get_name(MockClass* c) { return c ? c->name : nullptr; }
MOCK_EXPORT const char* il2cpp_class_get_namespace(MockClass* c) { return c ? c->ns : nullptr; }
MOCK_EXPORT MockClass* il2cpp_class_get_parent(MockClass* c) { return c ? c->parent : nullptr; }
MOCK_EXPORT bool il2cpp_class_is_subclass_of(MockClass* cand, MockClass* base, bool) {
    for (MockClass* cur = cand; cur != nullptr; cur = cur->parent) {
        if (cur == base) return true;
    }
    return false;
}
MOCK_EXPORT MockField* il2cpp_class_get_field_from_name(MockClass* c, const char* name) {
    if (c == &g_objectClass && name && std::strcmp(name, "m_CachedPtr") == 0) return &g_cachedPtrField;
    return nullptr;
}
MOCK_EXPORT size_t il2cpp_field_get_offset(MockField* f) { return f ? f->offset : 0u; }
MOCK_EXPORT MockClass* il2cpp_object_get_class(MockUnityObject* o) { return o ? o->klass : nullptr; }
MOCK_EXPORT const MockType* il2cpp_class_get_type(MockClass* c) { return c ? &c->type : nullptr; }
MOCK_EXPORT MockUnityObject* il2cpp_type_get_object(const MockType* t) {
    if (t == &g_audioListenerClass.type) return &g_listenerReflectionTypeObj;
    return nullptr;
}
MOCK_EXPORT uint32_t il2cpp_array_length(const MockIl2CppArray* arr) {
    return arr ? static_cast<uint32_t>(arr->maxLength) : 0u;
}

MOCK_EXPORT uint32_t il2cpp_gchandle_new(MockUnityObject* obj, bool) {
    for (size_t i = 0u; i < kMaxGcSlots; ++i) {
        if (g_gcSlots[i] == nullptr) {
            g_gcSlots[i] = obj;
            g_activeGcHandles.fetch_add(1u, std::memory_order_relaxed);
            return static_cast<uint32_t>(i + 1u);
        }
    }
    return 0u;
}
MOCK_EXPORT MockUnityObject* il2cpp_gchandle_get_target(uint32_t h) {
    if (h == 0u || h > kMaxGcSlots) return nullptr;
    return g_gcSlots[h - 1u];
}
MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    g_freeGcHandleCalls.fetch_add(1u, std::memory_order_relaxed);
    if (h == 0u || h > kMaxGcSlots) return;
    if (g_gcSlots[h - 1u] != nullptr) {
        g_gcSlots[h - 1u] = nullptr;
        g_activeGcHandles.fetch_sub(1u, std::memory_order_relaxed);
    }
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kStripAll)) return nullptr;

    if (!(g_flags & kStripFindObjectsOnly)) {
        if (std::strcmp(name, "UnityEngine.Object::FindObjectsOfType(System.Type,System.Boolean)") == 0)
            return reinterpret_cast<void*>(&Icall_FindObjectsOfType);
    }
    if (std::strcmp(name, "UnityEngine.Transform::get_position_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Transform_GetPosition);
    if (std::strcmp(name, "UnityEngine.Transform::set_position_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Transform_SetPosition);
    if (std::strcmp(name, "UnityEngine.Transform::get_rotation_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Transform_GetRotation);
    if (std::strcmp(name, "UnityEngine.Transform::set_rotation_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Transform_SetRotation);

#ifdef MOCK_UNITY_6000
    if (std::strcmp(name, "UnityEngine.Component::get_transform_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Component_GetTransform);
    if (!(g_flags & kStripIsActiveAndEnabled) &&
        std::strcmp(name, "UnityEngine.Behaviour::get_isActiveAndEnabled_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Behaviour_GetIsActiveAndEnabled);
#else
    if (std::strcmp(name, "UnityEngine.Component::get_transform") == 0)
        return reinterpret_cast<void*>(&Icall_Component_GetTransform);
    if (!(g_flags & kStripIsActiveAndEnabled) &&
        std::strcmp(name, "UnityEngine.Behaviour::get_isActiveAndEnabled") == 0)
        return reinterpret_cast<void*>(&Icall_Behaviour_GetIsActiveAndEnabled);
#endif
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    std::memset(g_gcSlots, 0, sizeof(g_gcSlots));
    g_activeGcHandles.store(0u, std::memory_order_relaxed);
    g_freeGcHandleCalls.store(0u, std::memory_order_relaxed);
    g_findObjectsCalls.store(0u, std::memory_order_relaxed);

    g_nativeXfDisabled = { 1, {0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, 0u };
    g_nativeXfActive = { 2, {1.0f, 2.0f, 3.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, 0u };
    g_nativeXfReplacement = { 3, {9.0f, 8.0f, 7.0f}, {0.0f, 0.70710678f, 0.0f, 0.70710678f}, 0u };

    g_xfDisabledObj = { &g_transformClass, nullptr, &g_nativeXfDisabled };
    g_xfActiveObj = { &g_transformClass, nullptr, &g_nativeXfActive };
    g_xfReplacementObj = { &g_transformClass, nullptr, &g_nativeXfReplacement };

    g_nativeListenerDisabled = { 10, 0u, &g_xfDisabledObj, &g_nativeXfDisabled };
    g_nativeListenerActive = { 11, 1u, &g_xfActiveObj, &g_nativeXfActive };

    g_listenerDisabledObj = { &g_audioListenerClass, nullptr, &g_nativeListenerDisabled };
    g_listenerActiveObj = { &g_audioListenerClass, nullptr, &g_nativeListenerActive };
    g_wrongTypeObj = { &g_transformClass, nullptr, &g_nativeXfActive };
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockSetReentrancyHook(MockReentrancyHookFn fn) { g_reentrancyHook = fn; }
MOCK_EXPORT void* MockGetActiveListener() { return &g_listenerActiveObj; }
MOCK_EXPORT void* MockGetWrongTypeObject() { return &g_wrongTypeObj; }
MOCK_EXPORT void MockReplaceActiveTransformNativePtr() {
    g_xfActiveObj.cachedPtr = &g_nativeXfReplacement;
    g_nativeListenerActive.transformNative = &g_nativeXfReplacement;
}
MOCK_EXPORT uint32_t MockGetReplacementSetterCalls() { return g_nativeXfReplacement.setterCalls; }
MOCK_EXPORT uint32_t MockGetDisabledSetterCalls() { return g_nativeXfDisabled.setterCalls; }
MOCK_EXPORT uint32_t MockGetActiveSetterCalls() { return g_nativeXfActive.setterCalls; }
MOCK_EXPORT float MockGetReplacementPosX() { return g_nativeXfReplacement.pos.x; }
MOCK_EXPORT uint32_t MockActiveGcHandles() { return g_activeGcHandles.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockFreeGcHandleCalls() { return g_freeGcHandleCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockFindObjectsCalls() { return g_findObjectsCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativePtr, void*) {
    if (nativePtr == &g_nativeXfActive) return &g_xfActiveObj;
    if (nativePtr == &g_nativeXfDisabled) return &g_xfDisabledObj;
    if (nativePtr == &g_nativeXfReplacement) return &g_xfReplacementObj;
    return nullptr;
}

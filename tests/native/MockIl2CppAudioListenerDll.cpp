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

#define MOCK_IL2CPP_AUDIO_MODULE
#include "MockIl2CppDomain.h"
#include "MockIl2CppIcalls.h"
#define MOCK_HANDLE_CAPACITY 128u
#define MOCK_REUSE_FIRST_HANDLE
#include "MockIl2CppHandles.h"

namespace {

struct MockVec3 { float x, y, z; };
struct MockQuat { float x, y, z, w; };

struct MockNativeTransform {
    int32_t id;
    MockVec3 pos;
    MockQuat rot;
    uint32_t setterCalls;
};

struct MockNativeListener {
    int32_t id;
    uint8_t isActiveAndEnabled;
    MockManagedObject* transformManaged;
    MockNativeTransform* transformNative;
};

struct alignas(8) MockIl2CppArray {
    MockClass* klass;
    void* monitor;
    void* bounds;
    uint64_t maxLength;
    MockManagedObject* items[36];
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

MockClass g_audioListenerClass{"UnityEngine", "AudioListener", &g_behaviourClass};
MockClass g_reflectionTypeClass{"System", "RuntimeType", &g_systemObjectClass};

MockManagedObject g_listenerReflectionTypeObj{&g_reflectionTypeClass, nullptr, nullptr};

MockNativeTransform g_nativeXfDisabled{1, {0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, 0u};
MockNativeTransform g_nativeXfActive{2, {1.0f, 2.0f, 3.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, 0u};
MockNativeTransform g_nativeXfReplacement{3, {9.0f, 8.0f, 7.0f}, {0.0f, 0.70710678f, 0.0f, 0.70710678f}, 0u};

MockManagedObject g_xfDisabledObj{&g_transformClass, nullptr, &g_nativeXfDisabled};
MockManagedObject g_xfActiveObj{&g_transformClass, nullptr, &g_nativeXfActive};
MockManagedObject g_xfReplacementObj{&g_transformClass, nullptr, &g_nativeXfReplacement};

MockNativeListener g_nativeListenerDisabled{10, 0u, &g_xfDisabledObj, &g_nativeXfDisabled};
MockNativeListener g_nativeListenerActive{11, 1u, &g_xfActiveObj, &g_nativeXfActive};

MockManagedObject g_listenerDisabledObj{&g_audioListenerClass, nullptr, &g_nativeListenerDisabled};
MockManagedObject g_listenerActiveObj{&g_audioListenerClass, nullptr, &g_nativeListenerActive};
MockManagedObject g_wrongTypeObj{&g_transformClass, nullptr, &g_nativeXfActive};

MockIl2CppArray g_findResultArray{};

std::atomic<uint32_t> g_findObjectsCalls{0u};
uint32_t g_flags = 0u;
using MockReentrancyHookFn = void(__cdecl*)();
MockReentrancyHookFn g_reentrancyHook = nullptr;

MockNativeListener* ResolveListenerNative(void* arg) noexcept {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeListener*>(arg);
#else
    auto* obj = static_cast<MockManagedObject*>(arg);
    return static_cast<MockNativeListener*>(obj->cachedPtr);
#endif
}

MockNativeTransform* ResolveTransformNative(void* arg) noexcept {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeTransform*>(arg);
#else
    auto* obj = static_cast<MockManagedObject*>(arg);
    return static_cast<MockNativeTransform*>(obj->cachedPtr);
#endif
}

MockIl2CppArray* Icall_FindObjectsOfType(MockManagedObject* typeObj, uint8_t) {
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
MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (image == &g_audioImage) return FindMockClass(ns, name, {&g_audioListenerClass});
    if (image != &g_coreImage) return nullptr;
    return FindMockClass(ns, name, {&g_unityObjectClass, &g_transformClass});
}

MOCK_EXPORT const void* il2cpp_class_get_type(MockClass* cls) { return cls; }
MOCK_EXPORT MockManagedObject* il2cpp_type_get_object(const void* type) {
    return type == &g_audioListenerClass ? &g_listenerReflectionTypeObj : nullptr;
}
MOCK_EXPORT uint32_t il2cpp_array_length(const MockIl2CppArray* arr) {
    return arr ? static_cast<uint32_t>(arr->maxLength) : 0u;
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

    const auto matches = MockIcallMatcher(name);
    if (matches("UnityEngine.Component::get_transform"))
        return reinterpret_cast<void*>(&Icall_Component_GetTransform);
    if (!(g_flags & kStripIsActiveAndEnabled) &&
        matches("UnityEngine.Behaviour::get_isActiveAndEnabled"))
        return reinterpret_cast<void*>(&Icall_Behaviour_GetIsActiveAndEnabled);
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    std::memset(g_gcHandles, 0, sizeof(g_gcHandles));
    g_activeGcHandles.store(0u, std::memory_order_relaxed);
    g_gcHandleFreeCalls.store(0u, std::memory_order_relaxed);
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
MOCK_EXPORT uint32_t MockFreeGcHandleCalls() { return MockGcHandleFreeCalls(); }
MOCK_EXPORT uint32_t MockFindObjectsCalls() { return g_findObjectsCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativePtr, void*) {
    if (nativePtr == &g_nativeXfActive) return &g_xfActiveObj;
    if (nativePtr == &g_nativeXfDisabled) return &g_xfDisabledObj;
    if (nativePtr == &g_nativeXfReplacement) return &g_xfReplacementObj;
    return nullptr;
}

// Mock IL2CPP GameAssembly DLL for offline Il2CppCameraRigBridge contract tests.
// Supports Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABIs across
// HMD rig root + Left/Right hand mounts, mid-write/mid-restore destruction,
// rejected restore writes, SEH faults, stripped icalls, and GC-handle tracking.
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include "MockIl2CppDomain.h"

#include "MockIl2CppHandles.h"

#include "MockIl2CppRigFlags.h"
#include "MockIl2CppIcalls.h"

namespace {

struct MockVec3 { float x, y, z; };
struct MockQuat { float x, y, z, w; };

struct MockNativeTransform {
    MockManagedObject* managedSelf;
    MockVec3 worldPos;
    MockQuat worldRot;
    MockVec3 localPos;
    MockQuat localRot;
};

constexpr size_t kMaxExtraMounts = 36u;
MockNativeTransform g_rigRootNative{};
MockNativeTransform g_leftHandNative{};
MockNativeTransform g_rightHandNative{};
MockNativeTransform g_replacementNative{};
MockNativeTransform g_extraNative[kMaxExtraMounts]{};

MockManagedObject g_rigRootObj{&g_transformClass, nullptr, &g_rigRootNative};
MockManagedObject g_leftHandObj{&g_transformClass, nullptr, &g_leftHandNative};
MockManagedObject g_rightHandObj{&g_transformClass, nullptr, &g_rightHandNative};
MockManagedObject g_extraObj[kMaxExtraMounts]{};
MockManagedObject g_wrongTypeObj{&g_cameraClass, nullptr, &g_rigRootNative};
MockManagedObject g_destroyedObj{&g_transformClass, nullptr, nullptr};

std::atomic<uint32_t> g_totalIcallCalls{0u};
std::atomic<uint32_t> g_setPoseCalls{0u};
std::atomic<uint32_t> g_deadIcallCalls{0u};

uint32_t g_flags = 0u;
using ReentrancyHookFn = void(__cdecl*)();
ReentrancyHookFn g_reentrancyHook = nullptr;

MockNativeTransform* UnwrapTransform(void* self) noexcept {
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    auto* t = static_cast<MockNativeTransform*>(self);
    if (!t->managedSelf || !t->managedSelf->cachedPtr) {
        g_deadIcallCalls.fetch_add(1u, std::memory_order_relaxed);
        return nullptr;
    }
    return t;
#else
    auto* obj = static_cast<MockManagedObject*>(self);
    if (!obj->cachedPtr) {
        g_deadIcallCalls.fetch_add(1u, std::memory_order_relaxed);
        return nullptr;
    }
    return static_cast<MockNativeTransform*>(obj->cachedPtr);
#endif
}

void* Icall_GetParent(void*) { return nullptr; }
int32_t Icall_GetChildCount(void*) { return 0; }

template<bool Local>
void Icall_GetPosition(void* s, MockVec3* o) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if constexpr (!Local) { if (g_reentrancyHook) g_reentrancyHook(); }
    if (auto* t = UnwrapTransform(s)) { if (o) *o = (Local ? t->localPos : t->worldPos); }
}
template<bool Local>
void Icall_SetPosition(void* s, const MockVec3* v) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    g_setPoseCalls.fetch_add(1u, std::memory_order_relaxed);
    auto* t = UnwrapTransform(s);
    if (!t || !v) return;
    if (g_flags & kDestroyOnSetPosition) {
        if (t->managedSelf) t->managedSelf->cachedPtr = nullptr;
        return;
    }
    if (g_flags & kRebindOnSetPosition) {
        if (t->managedSelf) {
            g_replacementNative.managedSelf = t->managedSelf;
            t->managedSelf->cachedPtr = &g_replacementNative;
        }
        return;
    }
    if (g_flags & kRejectRestoreWrite) return;
    (Local ? t->localPos : t->worldPos) = *v;
    if (g_flags & kFaultAfterPosition) RaiseException(EXCEPTION_ACCESS_VIOLATION, 0, 0, nullptr);
}
template<bool Local>
void Icall_GetRotation(void* s, MockQuat* o) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (auto* t = UnwrapTransform(s)) { if (o) *o = (Local ? t->localRot : t->worldRot); }
}
template<bool Local>
void Icall_SetRotation(void* s, const MockQuat* q) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    g_setPoseCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_flags & kFaultOnSetRotation) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    auto* t = UnwrapTransform(s);
    if (!t || !q) return;
    if (g_flags & kRejectRestoreWrite) return;
    (Local ? t->localRot : t->worldRot) = *q;
    if (g_flags & kFaultAfterRotation) RaiseException(EXCEPTION_ACCESS_VIOLATION, 0, 0, nullptr);
}
} // namespace

MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (image != &g_coreImage) return nullptr;
    return FindMockClass(ns, name, {&g_unityObjectClass, &g_componentClass, &g_cameraClass, &g_transformClass});
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (g_reentrancyHook) g_reentrancyHook();
    if (!name || (g_flags & kStripAll)) return nullptr;
    const auto matches = MockIcallMatcher(name);
    if (matches("UnityEngine.Transform::GetParent")) return reinterpret_cast<void*>(&Icall_GetParent);
    if (matches("UnityEngine.Transform::get_childCount")) return reinterpret_cast<void*>(&Icall_GetChildCount);
    if (std::strcmp(name, "UnityEngine.Transform::get_position_Injected") == 0) return reinterpret_cast<void*>(&Icall_GetPosition<false>);
    if (std::strcmp(name, "UnityEngine.Transform::set_position_Injected") == 0) return reinterpret_cast<void*>(&Icall_SetPosition<false>);
    if (std::strcmp(name, "UnityEngine.Transform::get_rotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_GetRotation<false>);
    if (std::strcmp(name, "UnityEngine.Transform::set_rotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_SetRotation<false>);
    if (!(g_flags & kStripLocal)) {
        if (std::strcmp(name, "UnityEngine.Transform::get_localPosition_Injected") == 0) return reinterpret_cast<void*>(&Icall_GetPosition<true>);
        if (std::strcmp(name, "UnityEngine.Transform::set_localPosition_Injected") == 0) return reinterpret_cast<void*>(&Icall_SetPosition<true>);
        if (std::strcmp(name, "UnityEngine.Transform::get_localRotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_GetRotation<true>);
        if (std::strcmp(name, "UnityEngine.Transform::set_localRotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_SetRotation<true>);
    }
    return nullptr;
}

MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    g_totalIcallCalls.store(0u, std::memory_order_relaxed);
    g_setPoseCalls.store(0u, std::memory_order_relaxed);
    g_deadIcallCalls.store(0u, std::memory_order_relaxed);
    g_gcHandleFreeCalls.store(0u, std::memory_order_relaxed);

    g_rigRootNative = {&g_rigRootObj, {1.0f, 1.7f, 2.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, {0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
    g_rigRootObj.cachedPtr = &g_rigRootNative;

    g_leftHandNative = {&g_leftHandObj, {0.7f, 1.2f, 2.3f}, {0.0f, 0.0f, 0.0f, 1.0f}, {-0.3f, -0.5f, 0.3f}, {0.0f, 0.0f, 0.0f, 1.0f}};
    g_leftHandObj.cachedPtr = &g_leftHandNative;

    g_rightHandNative = {&g_rightHandObj, {1.3f, 1.2f, 2.3f}, {0.0f, 0.0f, 0.0f, 1.0f}, {0.3f, -0.5f, 0.3f}, {0.0f, 0.0f, 0.0f, 1.0f}};
    g_rightHandObj.cachedPtr = &g_rightHandNative;

    for (size_t i = 0u; i < kMaxExtraMounts; ++i) {
        g_extraNative[i] = {&g_extraObj[i], {static_cast<float>(i), 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, {0.0f, 0.0f, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}};
        g_extraObj[i] = {&g_transformClass, nullptr, &g_extraNative[i]};
    }
    g_wrongTypeObj.cachedPtr = &g_rigRootNative;
    g_destroyedObj.cachedPtr = nullptr;
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockSetReentrancyHook(ReentrancyHookFn hook) { g_reentrancyHook = hook; }
MOCK_EXPORT void MockDestroyObject(void* obj) {
    if (obj) static_cast<MockManagedObject*>(obj)->cachedPtr = nullptr;
}
MOCK_EXPORT void MockReplaceNativeTransform(void* obj, float x, float y, float z) {
    if (!obj) return;
    auto* m = static_cast<MockManagedObject*>(obj);
    g_replacementNative = {m, {x, y, z}, {0.0f, 0.0f, 0.0f, 1.0f}, {x, y, z}, {0.0f, 0.0f, 0.0f, 1.0f}};
    m->cachedPtr = &g_replacementNative;
}
MOCK_EXPORT void* MockGetRigRoot() { return &g_rigRootObj; }
MOCK_EXPORT void* MockGetLeftHand() { return &g_leftHandObj; }
MOCK_EXPORT void* MockGetRightHand() { return &g_rightHandObj; }
MOCK_EXPORT void* MockGetExtraMount(uint32_t idx) { return (idx < kMaxExtraMounts) ? &g_extraObj[idx] : nullptr; }
MOCK_EXPORT void* MockGetWrongType() { return &g_wrongTypeObj; }
MOCK_EXPORT void* MockGetDestroyed() { return &g_destroyedObj; }
MOCK_EXPORT uint32_t MockTotalIcallCalls() { return g_totalIcallCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockSetPoseCalls() { return g_setPoseCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockDeadIcallCalls() { return g_deadIcallCalls.load(std::memory_order_relaxed); }

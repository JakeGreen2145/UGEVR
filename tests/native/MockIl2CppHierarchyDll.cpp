#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include "../../src/Il2CppTransformHierarchy.h"

#include <cstdint>
#include <cstring>
#include <vector>

// Omit the subclass export so production must walk the parent chain.
#define MOCK_IL2CPP_PARENT_ONLY
#include "MockIl2CppDomain.h"
#include "MockIl2CppIcalls.h"

#include "MockIl2CppStrings.h"

namespace {

using ugevr::il2cpp::Il2CppQuatf;
using ugevr::il2cpp::Il2CppVec3f;

struct MockNativeGameObject {
    uint8_t activeInHierarchy = 1u;
};

struct MockNativeTransform {
    MockNativeTransform* parentNative = nullptr;
    MockManagedObject* parentManaged = nullptr;
    std::vector<MockNativeTransform*> childrenNative;
    std::vector<MockManagedObject*> childrenManaged;
    MockNativeGameObject gameObjectNative{};
    MockManagedObject gameObjectManaged{};
    Il2CppVec3f pos{};
    Il2CppQuatf rot{0.0f, 0.0f, 0.0f, 1.0f};
    Il2CppVec3f localPos{};
    Il2CppQuatf localRot{0.0f, 0.0f, 0.0f, 1.0f};
    Il2CppVec3f lossyScale{1.0f, 1.0f, 1.0f};
    MockIl2CppString name{};
};

// Indices:
// 0: PlayerRig
// 1: CameraOffset
// 2: MainCamera
// 3: RightHand
// 4: WeaponSocket
// 5: InactiveDebugMount (activeInHierarchy = 0)
// 6: CycleA (parent = CycleB)
// 7: CycleB (parent = CycleA)
// 8: WideRoot with kWideLeafCount leaf children at 9..(9 + kWideLeafCount - 1)
constexpr int kWideRootIndex = 8;
constexpr int kWideLeafCount = 32;
constexpr int kTransformCount = kWideRootIndex + 1 + kWideLeafCount;
MockNativeTransform gNativeTransforms[kTransformCount]{};
MockManagedObject gManagedTransforms[kTransformCount]{};
long gGetChildCalls = 0;
MockManagedObject gDestroyedTransform{};
MockManagedObject gNotATransformCamera{};
int gCameraNativeDummy = 0x4444;

void LinkChild(int parentIdx, int childIdx) {
    gNativeTransforms[childIdx].parentNative = &gNativeTransforms[parentIdx];
    gNativeTransforms[childIdx].parentManaged = &gManagedTransforms[parentIdx];
    gNativeTransforms[parentIdx].childrenNative.push_back(&gNativeTransforms[childIdx]);
    gNativeTransforms[parentIdx].childrenManaged.push_back(&gManagedTransforms[childIdx]);
}

void ResetHierarchy() {
    gGetChildCalls = 0;
    for (int i = 0; i < kTransformCount; ++i) {
        gNativeTransforms[i] = {};
        gNativeTransforms[i].rot = {0.0f, 0.0f, 0.0f, 1.0f};
        gNativeTransforms[i].localRot = {0.0f, 0.0f, 0.0f, 1.0f};
        gNativeTransforms[i].lossyScale = {1.0f, 1.0f, 1.0f};
        gNativeTransforms[i].gameObjectNative.activeInHierarchy = 1u;
        gNativeTransforms[i].gameObjectManaged = {&g_gameObjectClass, nullptr, &gNativeTransforms[i].gameObjectNative};
        gManagedTransforms[i] = {&g_transformClass, nullptr, &gNativeTransforms[i]};
    }

    InitString(gNativeTransforms[0].name, L"PlayerRig", &g_systemObjectClass);
    InitString(gNativeTransforms[1].name, L"CameraOffset", &g_systemObjectClass);
    InitString(gNativeTransforms[2].name, L"MainCamera", &g_systemObjectClass);
    InitString(gNativeTransforms[3].name, L"RightHand", &g_systemObjectClass);
    InitString(gNativeTransforms[4].name, L"WeaponSocket", &g_systemObjectClass);
    InitString(gNativeTransforms[5].name, L"InactiveDebugMount", &g_systemObjectClass);
    InitString(gNativeTransforms[6].name, L"CycleA", &g_systemObjectClass);
    InitString(gNativeTransforms[7].name, L"CycleB", &g_systemObjectClass);

    gNativeTransforms[4].pos = {2.5f, 1.4f, -1.0f};
    gNativeTransforms[4].localPos = {0.1f, -0.05f, 0.3f};
    gNativeTransforms[4].lossyScale = {1.0f, 1.0f, 1.0f};
    gNativeTransforms[5].gameObjectNative.activeInHierarchy = 0u;

    LinkChild(0, 1);
    LinkChild(1, 2);
    LinkChild(1, 3);
    LinkChild(3, 4);
    LinkChild(0, 5);

    // Cyclic pair for cycle-protection tests
    LinkChild(6, 7);
    LinkChild(7, 6);

    // Wide tree for traversal-budget tests
    InitString(gNativeTransforms[kWideRootIndex].name, L"WideRoot", &g_systemObjectClass);
    for (int i = 0; i < kWideLeafCount; ++i) {
        const int idx = kWideRootIndex + 1 + i;
        InitString(gNativeTransforms[idx].name, L"WideLeaf", &g_systemObjectClass);
        LinkChild(kWideRootIndex, idx);
    }

    gDestroyedTransform = {&g_transformClass, nullptr, nullptr};
    gNotATransformCamera = {&g_cameraClass, nullptr, &gCameraNativeDummy};
}

int32_t gInvalidateTriggerChildIdx = -1;
int32_t gInvalidateTargetNodeIdx = -1;
long gDestroyedIcallHits = 0;

MockNativeTransform* ResolveTransform(void* arg) {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return reinterpret_cast<MockNativeTransform*>(arg);
#else
    return reinterpret_cast<MockNativeTransform*>(reinterpret_cast<MockManagedObject*>(arg)->cachedPtr);
#endif
}

MockNativeGameObject* ResolveGameObject(void* arg) {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return reinterpret_cast<MockNativeGameObject*>(arg);
#else
    return reinterpret_cast<MockNativeGameObject*>(reinterpret_cast<MockManagedObject*>(arg)->cachedPtr);
#endif
}

void* __cdecl IcallGetParent(void* self) {
    auto* t = ResolveTransform(self);
#ifdef MOCK_UNITY_6000
    return t ? t->parentNative : nullptr;
#else
    return t ? t->parentManaged : nullptr;
#endif
}

int32_t __cdecl IcallGetChildCount(void* self) {
    auto* t = ResolveTransform(self);
    if (!t && self) ++gDestroyedIcallHits;
    return t ? static_cast<int32_t>(t->childrenNative.size()) : 0;
}

void* __cdecl IcallGetChild(void* self, int32_t idx) {
    ++gGetChildCalls;
    if (gInvalidateTriggerChildIdx >= 0 && idx == gInvalidateTriggerChildIdx) {
        if (gInvalidateTargetNodeIdx >= 0 &&
            static_cast<size_t>(gInvalidateTargetNodeIdx) < (sizeof(gManagedTransforms) / sizeof(gManagedTransforms[0]))) {
            gManagedTransforms[gInvalidateTargetNodeIdx].cachedPtr = nullptr;
        }
        gInvalidateTriggerChildIdx = -1;
    }
    auto* t = ResolveTransform(self);
    if (!t || idx < 0 || static_cast<size_t>(idx) >= t->childrenNative.size()) return nullptr;
#ifdef MOCK_UNITY_6000
    return t->childrenNative[static_cast<size_t>(idx)];
#else
    return t->childrenManaged[static_cast<size_t>(idx)];
#endif
}

void* __cdecl IcallGetGameObject(void* self) {
    auto* t = ResolveTransform(self);
    if (!t) return nullptr;
#ifdef MOCK_UNITY_6000
    return &t->gameObjectNative;
#else
    return &t->gameObjectManaged;
#endif
}

uint8_t __cdecl IcallGetActiveInHierarchy(void* go) {
    auto* g = ResolveGameObject(go);
    return g ? g->activeInHierarchy : 0u;
}

void* __cdecl IcallGetName(void* self) {
    auto* t = ResolveTransform(self);
    if (!t && self) ++gDestroyedIcallHits;
    return t ? &t->name : nullptr;
}

void __cdecl IcallGetPos(void* self, Il2CppVec3f* out) { *out = ResolveTransform(self)->pos; }
void __cdecl IcallSetPos(void* self, const Il2CppVec3f* val) { ResolveTransform(self)->pos = *val; }
void __cdecl IcallGetRot(void* self, Il2CppQuatf* out) { *out = ResolveTransform(self)->rot; }
void __cdecl IcallSetRot(void* self, const Il2CppQuatf* val) { ResolveTransform(self)->rot = *val; }
void __cdecl IcallGetLocalPos(void* self, Il2CppVec3f* out) { *out = ResolveTransform(self)->localPos; }
void __cdecl IcallSetLocalPos(void* self, const Il2CppVec3f* val) { ResolveTransform(self)->localPos = *val; }
void __cdecl IcallGetLocalRot(void* self, Il2CppQuatf* out) { *out = ResolveTransform(self)->localRot; }
void __cdecl IcallSetLocalRot(void* self, const Il2CppQuatf* val) { ResolveTransform(self)->localRot = *val; }
void __cdecl IcallGetLossyScale(void* self, Il2CppVec3f* out) { *out = ResolveTransform(self)->lossyScale; }

} // namespace

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) ResetHierarchy();
    return TRUE;
}

MOCK_EXPORT void __cdecl MockHierarchy_Reset() { ResetHierarchy(); }
MOCK_EXPORT void* __cdecl MockHierarchy_GetManagedTransform(int32_t idx) { return &gManagedTransforms[idx]; }
MOCK_EXPORT void* __cdecl MockHierarchy_GetNativeTransform(int32_t idx) { return &gNativeTransforms[idx]; }
MOCK_EXPORT void* __cdecl MockHierarchy_GetDestroyedTransform() { return &gDestroyedTransform; }
MOCK_EXPORT void* __cdecl MockHierarchy_GetNonTransformCamera() { return &gNotATransformCamera; }
MOCK_EXPORT int32_t __cdecl MockHierarchy_GetWideRootIndex() { return kWideRootIndex; }
MOCK_EXPORT long __cdecl MockHierarchy_GetChildCallCount() { return gGetChildCalls; }
MOCK_EXPORT void __cdecl MockHierarchy_ResetChildCallCount() { gGetChildCalls = 0; }
MOCK_EXPORT void __cdecl MockHierarchy_SetInvalidateOnGetChild(int32_t triggerChildIdx, int32_t targetNodeIdx) {
    gInvalidateTriggerChildIdx = triggerChildIdx;
    gInvalidateTargetNodeIdx = targetNodeIdx;
    gDestroyedIcallHits = 0;
}
MOCK_EXPORT long __cdecl MockHierarchy_GetDestroyedIcallHits() { return gDestroyedIcallHits; }

MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (image != &g_coreImage) return nullptr;
    return FindMockClass(ns, name, {&g_unityObjectClass, &g_componentClass, &g_transformClass,
        &g_gameObjectClass, &g_cameraClass});
}

MOCK_EXPORT void* __cdecl il2cpp_resolve_icall(const char* name) {
    if (!name) return nullptr;
    const auto matches = MockIcallMatcher(name);
    if (matches("UnityEngine.Transform::GetParent")) return reinterpret_cast<void*>(&IcallGetParent);
    if (matches("UnityEngine.Transform::get_childCount")) return reinterpret_cast<void*>(&IcallGetChildCount);
    if (matches("UnityEngine.Transform::GetChild")) return reinterpret_cast<void*>(&IcallGetChild);
    if (matches("UnityEngine.Component::get_gameObject")) return reinterpret_cast<void*>(&IcallGetGameObject);
    if (matches("UnityEngine.GameObject::get_activeInHierarchy")) return reinterpret_cast<void*>(&IcallGetActiveInHierarchy);
    if (matches("UnityEngine.Object::GetName")) return reinterpret_cast<void*>(&IcallGetName);
    if (std::strcmp(name, "UnityEngine.Transform::get_position_Injected") == 0) return reinterpret_cast<void*>(&IcallGetPos);
    if (std::strcmp(name, "UnityEngine.Transform::set_position_Injected") == 0) return reinterpret_cast<void*>(&IcallSetPos);
    if (std::strcmp(name, "UnityEngine.Transform::get_rotation_Injected") == 0) return reinterpret_cast<void*>(&IcallGetRot);
    if (std::strcmp(name, "UnityEngine.Transform::set_rotation_Injected") == 0) return reinterpret_cast<void*>(&IcallSetRot);
    if (std::strcmp(name, "UnityEngine.Transform::get_localPosition_Injected") == 0) return reinterpret_cast<void*>(&IcallGetLocalPos);
    if (std::strcmp(name, "UnityEngine.Transform::set_localPosition_Injected") == 0) return reinterpret_cast<void*>(&IcallSetLocalPos);
    if (std::strcmp(name, "UnityEngine.Transform::get_localRotation_Injected") == 0) return reinterpret_cast<void*>(&IcallGetLocalRot);
    if (std::strcmp(name, "UnityEngine.Transform::set_localRotation_Injected") == 0) return reinterpret_cast<void*>(&IcallSetLocalRot);
    if (std::strcmp(name, "UnityEngine.Transform::get_lossyScale_Injected") == 0) return reinterpret_cast<void*>(&IcallGetLossyScale);
    return nullptr;
}

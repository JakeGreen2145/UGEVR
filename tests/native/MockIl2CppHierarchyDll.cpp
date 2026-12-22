#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include "../../src/Il2CppTransformHierarchy.h"

#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

using ugevr::il2cpp::Il2CppQuatf;
using ugevr::il2cpp::Il2CppVec3f;

struct MockField {
    const char* name;
    size_t offset;
    size_t size;
};

struct MockClass {
    const char* ns;
    const char* name;
    MockClass* parent;
    const MockField* fields;
    size_t fieldCount;
};

struct MockImage {
    const char* name;
    MockClass* const* classes;
    size_t classCount;
};

struct MockAssembly {
    const MockImage* image;
};

struct MockDomain {
    int marker = 0x7788;
};

struct alignas(8) MockObjectHeader {
    MockClass* klass = nullptr;
    void* monitor = nullptr;
};
static_assert(sizeof(MockObjectHeader) == 16u);

struct alignas(8) MockString {
    MockObjectHeader header{};
    int32_t length = 0;
    wchar_t chars[64]{};
};

struct MockNativeGameObject {
    uint8_t activeInHierarchy = 1u;
};

struct alignas(8) MockManagedObject {
    MockObjectHeader header{};
    void* cachedPtr = nullptr; // +0x10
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
    MockString name{};
};

MockDomain gDomain{};
MockClass gSystemObjectClass{"System", "Object", nullptr, nullptr, 0u};
MockField gUnityObjectFields[] = {{"m_CachedPtr", 0x10u, sizeof(void*)}};
MockClass gUnityObjectClass{"UnityEngine", "Object", &gSystemObjectClass, gUnityObjectFields, 1u};
MockClass gComponentClass{"UnityEngine", "Component", &gUnityObjectClass, nullptr, 0u};
MockClass gTransformClass{"UnityEngine", "Transform", &gComponentClass, nullptr, 0u};
MockClass gGameObjectClass{"UnityEngine", "GameObject", &gUnityObjectClass, nullptr, 0u};
MockClass gCameraClass{"UnityEngine", "Camera", &gComponentClass, nullptr, 0u};

MockClass* const gCoreClasses[] = {
    &gUnityObjectClass, &gComponentClass, &gTransformClass, &gGameObjectClass, &gCameraClass
};
MockImage gCoreImage{"UnityEngine.CoreModule.dll", gCoreClasses, 5u};
MockAssembly gCoreAssembly{&gCoreImage};
const MockAssembly* gAssemblies[] = {&gCoreAssembly};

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

void SetWide(MockString& s, const wchar_t* text) {
    s.header.klass = &gSystemObjectClass;
    size_t len = std::wcslen(text);
    if (len > 63u) len = 63u;
    s.length = static_cast<int32_t>(len);
    std::memcpy(s.chars, text, len * sizeof(wchar_t));
    s.chars[len] = L'\0';
}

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
        gNativeTransforms[i].gameObjectManaged = {{&gGameObjectClass, nullptr}, &gNativeTransforms[i].gameObjectNative};
        gManagedTransforms[i] = {{&gTransformClass, nullptr}, &gNativeTransforms[i]};
    }

    SetWide(gNativeTransforms[0].name, L"PlayerRig");
    SetWide(gNativeTransforms[1].name, L"CameraOffset");
    SetWide(gNativeTransforms[2].name, L"MainCamera");
    SetWide(gNativeTransforms[3].name, L"RightHand");
    SetWide(gNativeTransforms[4].name, L"WeaponSocket");
    SetWide(gNativeTransforms[5].name, L"InactiveDebugMount");
    SetWide(gNativeTransforms[6].name, L"CycleA");
    SetWide(gNativeTransforms[7].name, L"CycleB");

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
    SetWide(gNativeTransforms[kWideRootIndex].name, L"WideRoot");
    for (int i = 0; i < kWideLeafCount; ++i) {
        const int idx = kWideRootIndex + 1 + i;
        SetWide(gNativeTransforms[idx].name, L"WideLeaf");
        LinkChild(kWideRootIndex, idx);
    }

    gDestroyedTransform = {{&gTransformClass, nullptr}, nullptr};
    gNotATransformCamera = {{&gCameraClass, nullptr}, &gCameraNativeDummy};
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

MOCK_EXPORT void* __cdecl il2cpp_domain_get() { return &gDomain; }
MOCK_EXPORT const MockAssembly** __cdecl il2cpp_domain_get_assemblies(const void*, size_t* size) {
    *size = 1u;
    return gAssemblies;
}
MOCK_EXPORT const MockImage* __cdecl il2cpp_assembly_get_image(const MockAssembly* a) { return a ? a->image : nullptr; }
MOCK_EXPORT const char* __cdecl il2cpp_image_get_name(const MockImage* img) { return img ? img->name : nullptr; }
MOCK_EXPORT MockClass* __cdecl il2cpp_class_from_name(const MockImage* img, const char* ns, const char* name) {
    if (!img || !name) return nullptr;
    const char* expectNs = ns ? ns : "";
    for (size_t i = 0u; i < img->classCount; ++i) {
        if (std::strcmp(img->classes[i]->ns, expectNs) == 0 && std::strcmp(img->classes[i]->name, name) == 0) {
            return img->classes[i];
        }
    }
    return nullptr;
}
MOCK_EXPORT MockClass* __cdecl il2cpp_class_get_parent(MockClass* c) { return c ? c->parent : nullptr; }
MOCK_EXPORT MockField* __cdecl il2cpp_class_get_field_from_name(MockClass* c, const char* name) {
    if (!c || !name) return nullptr;
    for (size_t i = 0u; i < c->fieldCount; ++i) {
        if (std::strcmp(c->fields[i].name, name) == 0) return const_cast<MockField*>(&c->fields[i]);
    }
    return nullptr;
}
MOCK_EXPORT size_t __cdecl il2cpp_field_get_offset(MockField* f) { return f ? f->offset : 0u; }
MOCK_EXPORT MockClass* __cdecl il2cpp_object_get_class(void* obj) {
    return obj ? reinterpret_cast<MockObjectHeader*>(obj)->klass : nullptr;
}
MOCK_EXPORT const wchar_t* __cdecl il2cpp_string_chars(void* s) {
    return s ? reinterpret_cast<const MockString*>(s)->chars : nullptr;
}
MOCK_EXPORT int32_t __cdecl il2cpp_string_length(void* s) {
    return s ? reinterpret_cast<const MockString*>(s)->length : 0;
}

MOCK_EXPORT void* __cdecl il2cpp_resolve_icall(const char* name) {
    if (!name) return nullptr;
    const std::string key(name);
#ifdef MOCK_UNITY_6000
    if (key == "UnityEngine.Transform::GetParent_Injected") return reinterpret_cast<void*>(&IcallGetParent);
    if (key == "UnityEngine.Transform::get_childCount_Injected") return reinterpret_cast<void*>(&IcallGetChildCount);
    if (key == "UnityEngine.Transform::GetChild_Injected") return reinterpret_cast<void*>(&IcallGetChild);
    if (key == "UnityEngine.Component::get_gameObject_Injected") return reinterpret_cast<void*>(&IcallGetGameObject);
    if (key == "UnityEngine.GameObject::get_activeInHierarchy_Injected") return reinterpret_cast<void*>(&IcallGetActiveInHierarchy);
    if (key == "UnityEngine.Object::GetName_Injected") return reinterpret_cast<void*>(&IcallGetName);
#else
    if (key == "UnityEngine.Transform::GetParent") return reinterpret_cast<void*>(&IcallGetParent);
    if (key == "UnityEngine.Transform::get_childCount") return reinterpret_cast<void*>(&IcallGetChildCount);
    if (key == "UnityEngine.Transform::GetChild") return reinterpret_cast<void*>(&IcallGetChild);
    if (key == "UnityEngine.Component::get_gameObject") return reinterpret_cast<void*>(&IcallGetGameObject);
    if (key == "UnityEngine.GameObject::get_activeInHierarchy") return reinterpret_cast<void*>(&IcallGetActiveInHierarchy);
    if (key == "UnityEngine.Object::GetName") return reinterpret_cast<void*>(&IcallGetName);
#endif
    if (key == "UnityEngine.Transform::get_position_Injected") return reinterpret_cast<void*>(&IcallGetPos);
    if (key == "UnityEngine.Transform::set_position_Injected") return reinterpret_cast<void*>(&IcallSetPos);
    if (key == "UnityEngine.Transform::get_rotation_Injected") return reinterpret_cast<void*>(&IcallGetRot);
    if (key == "UnityEngine.Transform::set_rotation_Injected") return reinterpret_cast<void*>(&IcallSetRot);
    if (key == "UnityEngine.Transform::get_localPosition_Injected") return reinterpret_cast<void*>(&IcallGetLocalPos);
    if (key == "UnityEngine.Transform::set_localPosition_Injected") return reinterpret_cast<void*>(&IcallSetLocalPos);
    if (key == "UnityEngine.Transform::get_localRotation_Injected") return reinterpret_cast<void*>(&IcallGetLocalRot);
    if (key == "UnityEngine.Transform::set_localRotation_Injected") return reinterpret_cast<void*>(&IcallSetLocalRot);
    if (key == "UnityEngine.Transform::get_lossyScale_Injected") return reinterpret_cast<void*>(&IcallGetLossyScale);
    return nullptr;
}

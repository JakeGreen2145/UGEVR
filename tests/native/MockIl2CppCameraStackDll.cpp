#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include <cstdint>
#include <cstring>
#include <unordered_map>
#include <vector>

// Omit the subclass export so production must walk the parent chain.
#define MOCK_IL2CPP_PARENT_ONLY
#include "MockIl2CppDomain.h"
#include "MockIl2CppIcalls.h"

#include "MockIl2CppStrings.h"

namespace {

struct alignas(8) MockObjectHeader {
    MockClass* klass = nullptr;
    void* monitor = nullptr;
};
static_assert(sizeof(MockObjectHeader) == 2 * sizeof(void*));

struct MockNativeCamera {
    float depth = 0.0f;
    float fov = 60.0f;
    float nearClip = 0.1f;
    float farClip = 1000.0f;
    int32_t clearFlags = 1;
    int32_t cullingMask = -1;
    void* targetTexture = nullptr;
    uint8_t activeAndEnabled = 1u;
    uint8_t orthographic = 0u;
    MockIl2CppString name{};
};

struct alignas(8) MockIl2CppArray {
    MockObjectHeader header{};
    void* bounds = nullptr;
    uintptr_t maxLength = 0u;
    void* elements[256]{};
};
static_assert(offsetof(MockIl2CppArray, elements) == 4 * sizeof(void*));

int gDummyRtMarker = 0x9999;
int gDummyTransformNative = 0x7777;

MockNativeCamera gNativeCams[16]{};
MockManagedObject gManagedCams[16]{};
MockManagedObject gNotACamera{};
std::vector<void*> gActiveCameraList;
void* gMainCameraSlot = nullptr; // managed ptr in 2018-2023, native ptr in 6000 mode

std::vector<MockIl2CppArray*> gAllocatedArrays;
uint32_t gNextGcHandle = 1u;
std::unordered_map<uint32_t, void*> gGcHandles;
bool gHideCameraClass = false;

MockNativeCamera* ResolveNativeCam(void* arg) {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return reinterpret_cast<MockNativeCamera*>(arg);
#else
    auto* managed = reinterpret_cast<MockManagedObject*>(arg);
    return reinterpret_cast<MockNativeCamera*>(managed->cachedPtr);
#endif
}

void ResetCameraList() {
    gActiveCameraList = {
        &gManagedCams[0],
        &gManagedCams[1],
        &gManagedCams[2],
        &gManagedCams[3],
        &gManagedCams[4],
        &gManagedCams[5],
        &gNotACamera
    };
    gMainCameraSlot = nullptr;
}

void ResetScene() {
    for (auto* a : gAllocatedArrays) delete a;
    gAllocatedArrays.clear();
    gGcHandles.clear();
    gNextGcHandle = 1u;
    gHideCameraClass = false;
    gActiveCameraList.clear();

    gNotACamera.klass = &g_transformClass;
    gNotACamera.cachedPtr = &gDummyTransformNative;

    // 0: Offscreen minimap camera (depth -5, targetTexture != null)
    gNativeCams[0] = {-5.0f, 60.0f, 0.1f, 500.0f, 2, -1, &gDummyRtMarker, 1u, 0u, {}};
    InitString(gNativeCams[0].name, L"MinimapCamera", &g_systemObjectClass);
    gManagedCams[0] = {&g_cameraClass, nullptr, &gNativeCams[0]};

    // 1: Orthographic HUD overlay (depth 100, orthographic = true)
    gNativeCams[1] = {100.0f, 60.0f, 0.1f, 100.0f, 3, 32, nullptr, 1u, 1u, {}};
    InitString(gNativeCams[1].name, L"HudCanvasCam", &g_systemObjectClass);
    gManagedCams[1] = {&g_cameraClass, nullptr, &gNativeCams[1]};

    // 2: Untagged gameplay world camera (depth 0, Skybox, perspective, farClip 2000)
    gNativeCams[2] = {0.0f, 75.0f, 0.05f, 2000.0f, 1, -1, nullptr, 1u, 0u, {}};
    InitString(gNativeCams[2].name, L"PlayerWorldCam", &g_systemObjectClass);
    gManagedCams[2] = {&g_cameraClass, nullptr, &gNativeCams[2]};

    // 3: First-person viewmodel overlay (depth 1, Depth clear, farClip 10)
    gNativeCams[3] = {1.0f, 65.0f, 0.01f, 10.0f, 3, 256, nullptr, 1u, 0u, {}};
    InitString(gNativeCams[3].name, L"ViewmodelCam", &g_systemObjectClass);
    gManagedCams[3] = {&g_cameraClass, nullptr, &gNativeCams[3]};

    // 4: Disabled cutscene camera
    gNativeCams[4] = {0.0f, 50.0f, 0.1f, 1000.0f, 1, -1, nullptr, 0u, 0u, {}};
    InitString(gNativeCams[4].name, L"CutsceneCam", &g_systemObjectClass);
    gManagedCams[4] = {&g_cameraClass, nullptr, &gNativeCams[4]};

    // 5: Destroyed camera (m_CachedPtr == nullptr)
    gNativeCams[5] = {};
    gManagedCams[5] = {&g_cameraClass, nullptr, nullptr};

    // Default stack: includes all 6 + non-camera Transform entry; Camera.main is NULL!
    ResetCameraList();
}

int32_t __cdecl IcallGetAllCamerasCount() {
    return static_cast<int32_t>(gActiveCameraList.size());
}

int32_t __cdecl IcallGetAllCamerasImpl(MockIl2CppArray* arr) {
    if (!arr) return 0;
    const size_t n = (gActiveCameraList.size() < arr->maxLength) ? gActiveCameraList.size() : static_cast<size_t>(arr->maxLength);
    for (size_t i = 0u; i < n; ++i) {
        arr->elements[i] = gActiveCameraList[i];
    }
    return static_cast<int32_t>(n);
}

void* __cdecl IcallGetMain() { return gMainCameraSlot; }
float __cdecl IcallGetDepth(void* c) { return ResolveNativeCam(c)->depth; }
uint8_t __cdecl IcallGetOrtho(void* c) { return ResolveNativeCam(c)->orthographic; }
int32_t __cdecl IcallGetClearFlags(void* c) { return ResolveNativeCam(c)->clearFlags; }
int32_t __cdecl IcallGetCullingMask(void* c) { return ResolveNativeCam(c)->cullingMask; }
void* __cdecl IcallGetTargetTexture(void* c) { return ResolveNativeCam(c)->targetTexture; }
float __cdecl IcallGetFov(void* c) { return ResolveNativeCam(c)->fov; }
float __cdecl IcallGetNear(void* c) { return ResolveNativeCam(c)->nearClip; }
float __cdecl IcallGetFar(void* c) { return ResolveNativeCam(c)->farClip; }
uint8_t __cdecl IcallGetActive(void* c) { return ResolveNativeCam(c)->activeAndEnabled; }
void* __cdecl IcallGetName(void* c) { return &ResolveNativeCam(c)->name; }

} // namespace

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) ResetScene();
    return TRUE;
}

// --- Mock Control Exports ---
MOCK_EXPORT void __cdecl MockCamStack_Reset() { ResetScene(); }
MOCK_EXPORT void __cdecl MockCamStack_ResetCameraList() { ResetCameraList(); }
MOCK_EXPORT void* __cdecl MockCamStack_GetManagedCamera(int32_t idx) { return &gManagedCams[idx]; }
MOCK_EXPORT void* __cdecl MockCamStack_GetNativeCamera(int32_t idx) { return &gNativeCams[idx]; }
MOCK_EXPORT void* __cdecl MockCamStack_GetNonCameraObject() { return &gNotACamera; }
MOCK_EXPORT void __cdecl MockCamStack_SetMainRawPointer(void* raw) { gMainCameraSlot = raw; }
MOCK_EXPORT void __cdecl MockCamStack_SetHideCameraClass(int32_t hide) { gHideCameraClass = (hide != 0); }
MOCK_EXPORT void __cdecl MockCamStack_SetMainIndex(int32_t idx) {
    if (idx < 0) {
        gMainCameraSlot = nullptr;
    } else {
#ifdef MOCK_UNITY_6000
        gMainCameraSlot = &gNativeCams[idx];
#else
        gMainCameraSlot = &gManagedCams[idx];
#endif
    }
}
MOCK_EXPORT void __cdecl MockCamStack_AppendExtraCameras(int32_t count) {
    for (int32_t i = 0; i < count; ++i) {
        gActiveCameraList.push_back(&gManagedCams[2]);
    }
}
MOCK_EXPORT void __cdecl MockCamStack_AppendRawPointer(void* raw) {
    gActiveCameraList.push_back(raw);
}
MOCK_EXPORT int32_t __cdecl MockCamStack_GetActiveGcHandles() {
    return static_cast<int32_t>(gGcHandles.size());
}

// --- IL2CPP C API Exports ---
MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (image != &g_coreImage) return nullptr;
    return FindMockClass(ns, name, {&g_unityObjectClass, &g_componentClass, &g_transformClass,
        &g_behaviourClass, gHideCameraClass ? nullptr : &g_cameraClass});
}

MOCK_EXPORT MockIl2CppArray* __cdecl il2cpp_array_new(MockClass*, uintptr_t length) {
    if (length > 256u) return nullptr;
    auto* arr = new MockIl2CppArray();
    arr->header.klass = &g_systemObjectClass;
    arr->maxLength = length;
    gAllocatedArrays.push_back(arr);
    return arr;
}
MOCK_EXPORT uint32_t __cdecl il2cpp_array_length(MockIl2CppArray* arr) {
    return arr ? static_cast<uint32_t>(arr->maxLength) : 0u;
}
MOCK_EXPORT uint32_t __cdecl il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0u;
    const uint32_t h = gNextGcHandle++;
    gGcHandles[h] = obj;
    return h;
}
MOCK_EXPORT void* __cdecl il2cpp_gchandle_get_target(uint32_t h) {
    auto it = gGcHandles.find(h);
    return it != gGcHandles.end() ? it->second : nullptr;
}
MOCK_EXPORT void __cdecl il2cpp_gchandle_free(uint32_t h) {
    gGcHandles.erase(h);
}
MOCK_EXPORT void* __cdecl il2cpp_resolve_icall(const char* name) {
    if (!name) return nullptr;
#ifndef MOCK_STRIPPED_ENUM
    if (std::strcmp(name, "UnityEngine.Camera::GetAllCamerasCount") == 0) return reinterpret_cast<void*>(&IcallGetAllCamerasCount);
    if (std::strcmp(name, "UnityEngine.Camera::GetAllCamerasImpl") == 0) return reinterpret_cast<void*>(&IcallGetAllCamerasImpl);
#endif
    const auto matches = MockIcallMatcher(name);
    if (matches("UnityEngine.Camera::get_main")) return reinterpret_cast<void*>(&IcallGetMain);
    if (matches("UnityEngine.Camera::get_depth")) return reinterpret_cast<void*>(&IcallGetDepth);
    if (matches("UnityEngine.Camera::get_orthographic")) return reinterpret_cast<void*>(&IcallGetOrtho);
    if (matches("UnityEngine.Camera::get_clearFlags")) return reinterpret_cast<void*>(&IcallGetClearFlags);
    if (matches("UnityEngine.Camera::get_cullingMask")) return reinterpret_cast<void*>(&IcallGetCullingMask);
    if (matches("UnityEngine.Camera::get_targetTexture")) return reinterpret_cast<void*>(&IcallGetTargetTexture);
    if (matches("UnityEngine.Camera::get_fieldOfView")) return reinterpret_cast<void*>(&IcallGetFov);
    if (matches("UnityEngine.Camera::get_nearClipPlane")) return reinterpret_cast<void*>(&IcallGetNear);
    if (matches("UnityEngine.Camera::get_farClipPlane")) return reinterpret_cast<void*>(&IcallGetFar);
    if (matches("UnityEngine.Behaviour::get_isActiveAndEnabled")) return reinterpret_cast<void*>(&IcallGetActive);
#ifndef MOCK_STRIPPED_ENUM
    if (matches("UnityEngine.Object::GetName")) return reinterpret_cast<void*>(&IcallGetName);
#endif
    return nullptr;
}

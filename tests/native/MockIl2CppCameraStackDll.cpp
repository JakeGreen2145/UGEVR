#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include <cstdint>
#include <cstring>
#include <string>
#include <unordered_map>
#include <vector>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockClass;
struct MockField;
struct MockImage;
struct MockAssembly;
struct MockDomain;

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
    int marker = 0x55AA;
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
    MockString name{};
};

struct alignas(8) MockManagedCamera {
    MockObjectHeader header{};
    void* cachedPtr = nullptr; // +0x10
};

struct alignas(8) MockManagedTransform {
    MockObjectHeader header{};
    void* cachedPtr = nullptr;
};

struct alignas(8) MockIl2CppArray {
    MockObjectHeader header{};
    void* bounds = nullptr;
    uintptr_t maxLength = 0u;
    void* elements[256]{};
};
static_assert(offsetof(MockIl2CppArray, elements) == 0x20u);

MockDomain gDomain{};
MockClass gSystemObjectClass{"System", "Object", nullptr, nullptr, 0u};
MockField gUnityObjectFields[] = {{"m_CachedPtr", 0x10u, sizeof(void*)}};
MockClass gUnityObjectClass{"UnityEngine", "Object", &gSystemObjectClass, gUnityObjectFields, 1u};
MockClass gComponentClass{"UnityEngine", "Component", &gUnityObjectClass, nullptr, 0u};
MockClass gBehaviourClass{"UnityEngine", "Behaviour", &gComponentClass, nullptr, 0u};
MockClass gCameraClass{"UnityEngine", "Camera", &gBehaviourClass, nullptr, 0u};
MockClass gTransformClass{"UnityEngine", "Transform", &gComponentClass, nullptr, 0u};

MockClass* const gCoreClasses[] = {
    &gUnityObjectClass, &gComponentClass, &gBehaviourClass, &gCameraClass, &gTransformClass
};
MockImage gCoreImage{"UnityEngine.CoreModule.dll", gCoreClasses, 5u};
MockAssembly gCoreAssembly{&gCoreImage};
const MockAssembly* gAssemblies[] = {&gCoreAssembly};

int gDummyRtMarker = 0x9999;
int gDummyTransformNative = 0x7777;

MockNativeCamera gNativeCams[16]{};
MockManagedCamera gManagedCams[16]{};
MockManagedTransform gNotACamera{};
std::vector<void*> gActiveCameraList;
void* gMainCameraSlot = nullptr; // managed ptr in 2018-2023, native ptr in 6000 mode

std::vector<MockIl2CppArray*> gAllocatedArrays;
uint32_t gNextGcHandle = 1u;
std::unordered_map<uint32_t, void*> gGcHandles;
bool gHideCameraClass = false;

void SetWide(MockString& s, const wchar_t* text) {
    s.header.klass = &gSystemObjectClass;
    size_t len = std::wcslen(text);
    if (len > 63u) len = 63u;
    s.length = static_cast<int32_t>(len);
    std::memcpy(s.chars, text, len * sizeof(wchar_t));
    s.chars[len] = L'\0';
}

MockNativeCamera* ResolveNativeCam(void* arg) {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return reinterpret_cast<MockNativeCamera*>(arg);
#else
    auto* managed = reinterpret_cast<MockManagedCamera*>(arg);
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

    gNotACamera.header.klass = &gTransformClass;
    gNotACamera.cachedPtr = &gDummyTransformNative;

    // 0: Offscreen minimap camera (depth -5, targetTexture != null)
    gNativeCams[0] = {-5.0f, 60.0f, 0.1f, 500.0f, 2, -1, &gDummyRtMarker, 1u, 0u, {}};
    SetWide(gNativeCams[0].name, L"MinimapCamera");
    gManagedCams[0] = {{&gCameraClass, nullptr}, &gNativeCams[0]};

    // 1: Orthographic HUD overlay (depth 100, orthographic = true)
    gNativeCams[1] = {100.0f, 60.0f, 0.1f, 100.0f, 3, 32, nullptr, 1u, 1u, {}};
    SetWide(gNativeCams[1].name, L"HudCanvasCam");
    gManagedCams[1] = {{&gCameraClass, nullptr}, &gNativeCams[1]};

    // 2: Untagged gameplay world camera (depth 0, Skybox, perspective, farClip 2000)
    gNativeCams[2] = {0.0f, 75.0f, 0.05f, 2000.0f, 1, -1, nullptr, 1u, 0u, {}};
    SetWide(gNativeCams[2].name, L"PlayerWorldCam");
    gManagedCams[2] = {{&gCameraClass, nullptr}, &gNativeCams[2]};

    // 3: First-person viewmodel overlay (depth 1, Depth clear, farClip 10)
    gNativeCams[3] = {1.0f, 65.0f, 0.01f, 10.0f, 3, 256, nullptr, 1u, 0u, {}};
    SetWide(gNativeCams[3].name, L"ViewmodelCam");
    gManagedCams[3] = {{&gCameraClass, nullptr}, &gNativeCams[3]};

    // 4: Disabled cutscene camera
    gNativeCams[4] = {0.0f, 50.0f, 0.1f, 1000.0f, 1, -1, nullptr, 0u, 0u, {}};
    SetWide(gNativeCams[4].name, L"CutsceneCam");
    gManagedCams[4] = {{&gCameraClass, nullptr}, &gNativeCams[4]};

    // 5: Destroyed camera (m_CachedPtr == nullptr)
    gNativeCams[5] = {};
    gManagedCams[5] = {{&gCameraClass, nullptr}, nullptr};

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
MOCK_EXPORT void* __cdecl il2cpp_domain_get() { return &gDomain; }
MOCK_EXPORT const MockAssembly** __cdecl il2cpp_domain_get_assemblies(const void*, size_t* size) {
    *size = 1u;
    return gAssemblies;
}
MOCK_EXPORT const MockImage* __cdecl il2cpp_assembly_get_image(const MockAssembly* a) { return a ? a->image : nullptr; }
MOCK_EXPORT const char* __cdecl il2cpp_image_get_name(const MockImage* img) { return img ? img->name : nullptr; }
MOCK_EXPORT MockClass* __cdecl il2cpp_class_from_name(const MockImage* img, const char* ns, const char* name) {
    if (!img || !name) return nullptr;
    if (gHideCameraClass && std::strcmp(name, "Camera") == 0) return nullptr;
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
MOCK_EXPORT MockIl2CppArray* __cdecl il2cpp_array_new(MockClass*, uintptr_t length) {
    if (length > 256u) return nullptr;
    auto* arr = new MockIl2CppArray();
    arr->header.klass = &gSystemObjectClass;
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
MOCK_EXPORT const wchar_t* __cdecl il2cpp_string_chars(void* s) {
    return s ? reinterpret_cast<const MockString*>(s)->chars : nullptr;
}
MOCK_EXPORT int32_t __cdecl il2cpp_string_length(void* s) {
    return s ? reinterpret_cast<const MockString*>(s)->length : 0;
}

MOCK_EXPORT void* __cdecl il2cpp_resolve_icall(const char* name) {
    if (!name) return nullptr;
    const std::string key(name);
#ifndef MOCK_STRIPPED_ENUM
    if (key == "UnityEngine.Camera::GetAllCamerasCount") return reinterpret_cast<void*>(&IcallGetAllCamerasCount);
    if (key == "UnityEngine.Camera::GetAllCamerasImpl") return reinterpret_cast<void*>(&IcallGetAllCamerasImpl);
#endif
#ifdef MOCK_UNITY_6000
    if (key == "UnityEngine.Camera::get_main_Injected") return reinterpret_cast<void*>(&IcallGetMain);
    if (key == "UnityEngine.Camera::get_depth_Injected") return reinterpret_cast<void*>(&IcallGetDepth);
    if (key == "UnityEngine.Camera::get_orthographic_Injected") return reinterpret_cast<void*>(&IcallGetOrtho);
    if (key == "UnityEngine.Camera::get_clearFlags_Injected") return reinterpret_cast<void*>(&IcallGetClearFlags);
    if (key == "UnityEngine.Camera::get_cullingMask_Injected") return reinterpret_cast<void*>(&IcallGetCullingMask);
    if (key == "UnityEngine.Camera::get_targetTexture_Injected") return reinterpret_cast<void*>(&IcallGetTargetTexture);
    if (key == "UnityEngine.Camera::get_fieldOfView_Injected") return reinterpret_cast<void*>(&IcallGetFov);
    if (key == "UnityEngine.Camera::get_nearClipPlane_Injected") return reinterpret_cast<void*>(&IcallGetNear);
    if (key == "UnityEngine.Camera::get_farClipPlane_Injected") return reinterpret_cast<void*>(&IcallGetFar);
    if (key == "UnityEngine.Behaviour::get_isActiveAndEnabled_Injected") return reinterpret_cast<void*>(&IcallGetActive);
    if (key == "UnityEngine.Object::GetName_Injected") return reinterpret_cast<void*>(&IcallGetName);
#else
    if (key == "UnityEngine.Camera::get_main") return reinterpret_cast<void*>(&IcallGetMain);
    if (key == "UnityEngine.Camera::get_depth") return reinterpret_cast<void*>(&IcallGetDepth);
    if (key == "UnityEngine.Camera::get_orthographic") return reinterpret_cast<void*>(&IcallGetOrtho);
    if (key == "UnityEngine.Camera::get_clearFlags") return reinterpret_cast<void*>(&IcallGetClearFlags);
    if (key == "UnityEngine.Camera::get_cullingMask") return reinterpret_cast<void*>(&IcallGetCullingMask);
    if (key == "UnityEngine.Camera::get_targetTexture") return reinterpret_cast<void*>(&IcallGetTargetTexture);
    if (key == "UnityEngine.Camera::get_fieldOfView") return reinterpret_cast<void*>(&IcallGetFov);
    if (key == "UnityEngine.Camera::get_nearClipPlane") return reinterpret_cast<void*>(&IcallGetNear);
    if (key == "UnityEngine.Camera::get_farClipPlane") return reinterpret_cast<void*>(&IcallGetFar);
    if (key == "UnityEngine.Behaviour::get_isActiveAndEnabled") return reinterpret_cast<void*>(&IcallGetActive);
#ifndef MOCK_STRIPPED_ENUM
    if (key == "UnityEngine.Object::GetName") return reinterpret_cast<void*>(&IcallGetName);
#endif
#endif
    return nullptr;
}

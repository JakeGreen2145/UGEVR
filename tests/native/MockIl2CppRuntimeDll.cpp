#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include <array>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <unordered_map>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockClass;
struct MockField;
struct MockMethod;
struct MockImage;
struct MockAssembly;
struct MockDomain;

struct MockField {
    const char* name = nullptr;
    size_t offset = 0u;
    size_t size = 0u;
    bool isStatic = false;
    void* staticStorage = nullptr;
};

struct MockMethod {
    const char* name = nullptr;
    int argCount = 0;
    int id = 0;
};

struct MockClass {
    const char* ns = "";
    const char* name = "";
    MockClass* parent = nullptr;
    const MockField* fields = nullptr;
    size_t fieldCount = 0u;
    const MockMethod* methods = nullptr;
    size_t methodCount = 0u;
};

struct MockImage {
    const char* name = "";
    MockClass* const* classes = nullptr;
    size_t classCount = 0u;
};

struct MockAssembly {
    const MockImage* image = nullptr;
};

struct MockDomain {
    int marker = 0x11223344;
};

struct alignas(8) MockObjectHeader {
    MockClass* klass = nullptr;
    void* monitor = nullptr;
};
static_assert(sizeof(MockObjectHeader) == 16u);

struct alignas(8) MockCameraObject {
    MockObjectHeader header{};
    void* slot10 = nullptr; // default m_CachedPtr at offset 0x10
    void* slot18 = nullptr; // optional custom m_CachedPtr at offset 0x18
    float fieldOfView = 60.0f;
    int32_t depth = 0;
    uint8_t enabled = 1;
    uint8_t pad[3]{};
};

struct alignas(8) MockPlainObject {
    MockObjectHeader header{};
    void* decoyPtr = reinterpret_cast<void*>(static_cast<uintptr_t>(0xDEADBEEFu));
    int32_t configValue = 42;
};

struct MockExceptionObject {
    MockObjectHeader header{};
    const char* message = "";
};

struct MockStringObject {
    MockObjectHeader header{};
    int32_t length = 0;
    wchar_t chars[32]{};
};

struct MockThreadObject {
    DWORD tid = 0u;
};

MockDomain gDomain{};
int32_t gStaticFrameCounter = 1234;
int gNativeCameraSentinel = 0x5151;

MockClass gSystemObjectClass{"System", "Object", nullptr, nullptr, 0u, nullptr, 0u};
MockClass gSystemExceptionClass{"System", "InvalidOperationException", &gSystemObjectClass, nullptr, 0u, nullptr, 0u};

MockField gUnityObjectFields[] = {
    {"m_CachedPtr", 0x10u, sizeof(void*), false, nullptr},
};
MockMethod gUnityObjectMethods[] = {
    {"GetInstanceID", 0, 1},
};
MockClass gUnityObjectClass{
    "UnityEngine", "Object", &gSystemObjectClass,
    gUnityObjectFields, 1u, gUnityObjectMethods, 1u};

MockClass gComponentClass{
    "UnityEngine", "Component", &gUnityObjectClass,
    nullptr, 0u, nullptr, 0u};

MockField gBehaviourFields[] = {
    {"m_Enabled", offsetof(MockCameraObject, enabled), sizeof(uint8_t), false, nullptr},
};
MockMethod gBehaviourMethods[] = {
    {"get_enabled", 0, 2},
};
MockClass gBehaviourClass{
    "UnityEngine", "Behaviour", &gComponentClass,
    gBehaviourFields, 1u, gBehaviourMethods, 1u};

MockField gCameraFields[] = {
    {"m_FieldOfView", offsetof(MockCameraObject, fieldOfView), sizeof(float), false, nullptr},
    {"m_Depth", offsetof(MockCameraObject, depth), sizeof(int32_t), false, nullptr},
    {"s_FrameCounter", 0u, sizeof(int32_t), true, &gStaticFrameCounter},
};
MockMethod gCameraMethods[] = {
    {"get_main", 0, 3},
    {"ThrowSimulated", 0, 4},
    {"SetFov", 1, 5},
};
MockClass gCameraClass{
    "UnityEngine", "Camera", &gBehaviourClass,
    gCameraFields, 3u, gCameraMethods, 3u};

MockClass gRenderTextureClass{
    "UnityEngine", "RenderTexture", &gUnityObjectClass,
    nullptr, 0u, nullptr, 0u};

MockField gPlainFields[] = {
    {"configValue", offsetof(MockPlainObject, configValue), sizeof(int32_t), false, nullptr},
};
MockClass gPlainClass{
    "Game.Config", "PlainData", &gSystemObjectClass,
    gPlainFields, 1u, nullptr, 0u};

MockClass* const gCoreClasses[] = {
    &gUnityObjectClass,
    &gComponentClass,
    &gBehaviourClass,
    &gCameraClass,
    &gRenderTextureClass,
};
MockClass* const gGameClasses[] = {
    &gPlainClass,
};

MockImage gCoreImage{"UnityEngine.CoreModule.dll", gCoreClasses, 5u};
MockImage gGameImage{"Assembly-CSharp.dll", gGameClasses, 1u};

MockAssembly gCoreAssembly{&gCoreImage};
MockAssembly gGameAssembly{&gGameImage};
const MockAssembly* gAssemblies[] = {&gCoreAssembly, &gGameAssembly};

MockCameraObject gLiveCamera{};
MockCameraObject gDestroyedCamera{};
MockPlainObject gPlainObject{};
MockExceptionObject gSimulatedException{};
MockStringObject gSampleString{};

MockThreadObject gCurrentThreadObj{};
bool gThreadAttached = false;
int gThreadAttachCount = 0;
int gThreadDetachCount = 0;

struct GcHandleEntry {
    void* target = nullptr;
    bool weak = false;
};
uint32_t gNextGcHandle = 1u;
std::unordered_map<uint32_t, GcHandleEntry> gGcHandles;

void InitDefaults() {
    gUnityObjectFields[0].offset = 0x10u;
    gStaticFrameCounter = 1234;

    gLiveCamera = {};
    gLiveCamera.header.klass = &gCameraClass;
    gLiveCamera.slot10 = &gNativeCameraSentinel;
    gLiveCamera.slot18 = nullptr;
    gLiveCamera.fieldOfView = 75.5f;
    gLiveCamera.depth = 7;
    gLiveCamera.enabled = 1u;

    gDestroyedCamera = {};
    gDestroyedCamera.header.klass = &gCameraClass;
    gDestroyedCamera.slot10 = nullptr;
    gDestroyedCamera.slot18 = nullptr;
    gDestroyedCamera.fieldOfView = 60.0f;
    gDestroyedCamera.depth = -1;
    gDestroyedCamera.enabled = 0u;

    gPlainObject = {};
    gPlainObject.header.klass = &gPlainClass;
    gPlainObject.decoyPtr = reinterpret_cast<void*>(static_cast<uintptr_t>(0xDEADBEEFu));
    gPlainObject.configValue = 42;

    gSimulatedException = {};
    gSimulatedException.header.klass = &gSystemExceptionClass;
    gSimulatedException.message = "System.InvalidOperationException: Camera stripped in build";

    gSampleString = {};
    gSampleString.header.klass = &gSystemObjectClass;
    const wchar_t* text = L"UGEVR-IL2CPP";
    gSampleString.length = 12;
    std::memcpy(gSampleString.chars, text, 13 * sizeof(wchar_t));

    gThreadAttached = false;
    gThreadAttachCount = 0;
    gThreadDetachCount = 0;
    gNextGcHandle = 1u;
    gGcHandles.clear();
}

} // namespace

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        InitDefaults();
    }
    return TRUE;
}

// --- Mock Control Exports ---
MOCK_EXPORT void __cdecl MockRuntime_Reset() {
    InitDefaults();
}

MOCK_EXPORT void __cdecl MockRuntime_SetCachedPtrOffset(size_t offset) {
    gUnityObjectFields[0].offset = offset;
    gLiveCamera.slot10 = (offset == 0x10u) ? &gNativeCameraSentinel : nullptr;
    gLiveCamera.slot18 = (offset == 0x18u) ? &gNativeCameraSentinel : nullptr;
}

MOCK_EXPORT void* __cdecl MockRuntime_GetLiveCamera() { return &gLiveCamera; }
MOCK_EXPORT void* __cdecl MockRuntime_GetDestroyedCamera() { return &gDestroyedCamera; }
MOCK_EXPORT void* __cdecl MockRuntime_GetPlainObject() { return &gPlainObject; }
MOCK_EXPORT void* __cdecl MockRuntime_GetNativeCameraSentinel() { return &gNativeCameraSentinel; }
MOCK_EXPORT void* __cdecl MockRuntime_GetSampleString() { return &gSampleString; }
MOCK_EXPORT float __cdecl MockRuntime_GetCameraFov() { return gLiveCamera.fieldOfView; }
MOCK_EXPORT int32_t __cdecl MockRuntime_GetStaticFrameCounter() { return gStaticFrameCounter; }
MOCK_EXPORT void __cdecl MockRuntime_SetThreadAlreadyAttached(int32_t attached) {
    gThreadAttached = (attached != 0);
    gCurrentThreadObj.tid = GetCurrentThreadId();
}
MOCK_EXPORT int32_t __cdecl MockRuntime_GetThreadAttachCount() { return gThreadAttachCount; }
MOCK_EXPORT int32_t __cdecl MockRuntime_GetThreadDetachCount() { return gThreadDetachCount; }
MOCK_EXPORT int32_t __cdecl MockRuntime_GetActiveGcHandleCount() { return static_cast<int32_t>(gGcHandles.size()); }
MOCK_EXPORT void __cdecl MockRuntime_SimulateGcCollectWeakRefs() {
    for (auto& kv : gGcHandles) {
        if (kv.second.weak) {
            kv.second.target = nullptr;
        }
    }
}

// --- IL2CPP C API Exports ---
MOCK_EXPORT void* __cdecl il2cpp_domain_get() {
    return &gDomain;
}

MOCK_EXPORT const MockAssembly** __cdecl il2cpp_domain_get_assemblies(const void* domain, size_t* size) {
    if (!domain || !size) return nullptr;
    *size = 2u;
    return gAssemblies;
}

MOCK_EXPORT const MockImage* __cdecl il2cpp_assembly_get_image(const MockAssembly* assembly) {
    return assembly ? assembly->image : nullptr;
}

MOCK_EXPORT const char* __cdecl il2cpp_image_get_name(const MockImage* image) {
    return image ? image->name : nullptr;
}

MOCK_EXPORT MockClass* __cdecl il2cpp_class_from_name(const MockImage* image, const char* ns, const char* name) {
    if (!image || !name) return nullptr;
    const char* expectedNs = ns ? ns : "";
    for (size_t i = 0u; i < image->classCount; ++i) {
        MockClass* c = image->classes[i];
        if (std::strcmp(c->ns, expectedNs) == 0 && std::strcmp(c->name, name) == 0) {
            return c;
        }
    }
    return nullptr;
}

MOCK_EXPORT const char* __cdecl il2cpp_class_get_name(MockClass* klass) {
    return klass ? klass->name : nullptr;
}

MOCK_EXPORT const char* __cdecl il2cpp_class_get_namespace(MockClass* klass) {
    return klass ? klass->ns : nullptr;
}

MOCK_EXPORT MockClass* __cdecl il2cpp_class_get_parent(MockClass* klass) {
    return klass ? klass->parent : nullptr;
}

#ifndef MOCK_STRIPPED_EXPORTS
MOCK_EXPORT bool __cdecl il2cpp_class_is_subclass_of(MockClass* klass, MockClass* base, bool) {
    for (MockClass* cur = klass; cur; cur = cur->parent) {
        if (cur == base) return true;
    }
    return false;
}
#endif

MOCK_EXPORT MockField* __cdecl il2cpp_class_get_field_from_name(MockClass* klass, const char* name) {
    if (!klass || !name) return nullptr;
    // Deliberately only checks declared fields on klass (not parent), matching older Unity IL2CPP behavior
    // so Il2CppRuntimeApi::FindField parent-walking is verified.
    for (size_t i = 0u; i < klass->fieldCount; ++i) {
        if (std::strcmp(klass->fields[i].name, name) == 0) {
            return const_cast<MockField*>(&klass->fields[i]);
        }
    }
    return nullptr;
}

MOCK_EXPORT const MockMethod* __cdecl il2cpp_class_get_method_from_name(MockClass* klass, const char* name, int argCount) {
    if (!klass || !name) return nullptr;
    for (size_t i = 0u; i < klass->methodCount; ++i) {
        if (std::strcmp(klass->methods[i].name, name) == 0 &&
            (argCount == -1 || klass->methods[i].argCount == argCount)) {
            return &klass->methods[i];
        }
    }
    return nullptr;
}

MOCK_EXPORT size_t __cdecl il2cpp_field_get_offset(MockField* field) {
    return field ? field->offset : 0u;
}

MOCK_EXPORT void __cdecl il2cpp_field_get_value(void* obj, MockField* field, void* outValue) {
    if (!obj || !field || !outValue || field->isStatic) return;
    std::memcpy(outValue, reinterpret_cast<const uint8_t*>(obj) + field->offset, field->size);
}

MOCK_EXPORT void __cdecl il2cpp_field_set_value(void* obj, MockField* field, void* inValue) {
    if (!obj || !field || !inValue || field->isStatic) return;
    std::memcpy(reinterpret_cast<uint8_t*>(obj) + field->offset, inValue, field->size);
}

MOCK_EXPORT void __cdecl il2cpp_field_static_get_value(MockField* field, void* outValue) {
    if (!field || !outValue || !field->isStatic || !field->staticStorage) return;
    std::memcpy(outValue, field->staticStorage, field->size);
}

MOCK_EXPORT void __cdecl il2cpp_field_static_set_value(MockField* field, void* inValue) {
    if (!field || !inValue || !field->isStatic || !field->staticStorage) return;
    std::memcpy(field->staticStorage, inValue, field->size);
}

MOCK_EXPORT MockClass* __cdecl il2cpp_object_get_class(void* obj) {
    if (!obj) return nullptr;
    return reinterpret_cast<MockObjectHeader*>(obj)->klass;
}

MOCK_EXPORT void* __cdecl il2cpp_runtime_invoke(const MockMethod* method, void* instance, void** params, void** exc) {
    if (exc) *exc = nullptr;
    if (!method) return nullptr;
    switch (method->id) {
        case 3: // Camera.get_main
            return &gLiveCamera;
        case 4: // Camera.ThrowSimulated
            if (exc) *exc = &gSimulatedException;
            return nullptr;
        case 5: // Camera.SetFov(float)
            if (instance && params && params[0]) {
                auto* cam = reinterpret_cast<MockCameraObject*>(instance);
                cam->fieldOfView = *reinterpret_cast<float*>(params[0]);
            }
            return nullptr;
        default:
            return instance;
    }
}

MOCK_EXPORT void* __cdecl il2cpp_thread_current() {
    return gThreadAttached ? &gCurrentThreadObj : nullptr;
}

MOCK_EXPORT void* __cdecl il2cpp_thread_attach(void* domain) {
    if (!domain) return nullptr;
    ++gThreadAttachCount;
    gThreadAttached = true;
    gCurrentThreadObj.tid = GetCurrentThreadId();
    return &gCurrentThreadObj;
}

MOCK_EXPORT void __cdecl il2cpp_thread_detach(void* thread) {
    if (!thread) return;
    ++gThreadDetachCount;
    gThreadAttached = false;
}

MOCK_EXPORT uint32_t __cdecl il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0u;
    const uint32_t handle = gNextGcHandle++;
    gGcHandles[handle] = {obj, false};
    return handle;
}

#ifndef MOCK_STRIPPED_EXPORTS
MOCK_EXPORT uint32_t __cdecl il2cpp_gchandle_new_weakref(void* obj, bool) {
    if (!obj) return 0u;
    const uint32_t handle = gNextGcHandle++;
    gGcHandles[handle] = {obj, true};
    return handle;
}
#endif

MOCK_EXPORT void* __cdecl il2cpp_gchandle_get_target(uint32_t handle) {
    auto it = gGcHandles.find(handle);
    return it != gGcHandles.end() ? it->second.target : nullptr;
}

MOCK_EXPORT void __cdecl il2cpp_gchandle_free(uint32_t handle) {
    gGcHandles.erase(handle);
}

#ifndef MOCK_STRIPPED_EXPORTS
MOCK_EXPORT void __cdecl il2cpp_format_exception(const void* ex, char* message, int messageSize) {
    if (!ex || !message || messageSize <= 0) return;
    const auto* mockEx = reinterpret_cast<const MockExceptionObject*>(ex);
    std::snprintf(message, static_cast<size_t>(messageSize), "%s", mockEx->message);
}

MOCK_EXPORT const wchar_t* __cdecl il2cpp_string_chars(void* str) {
    if (!str) return nullptr;
    return reinterpret_cast<const MockStringObject*>(str)->chars;
}

MOCK_EXPORT int32_t __cdecl il2cpp_string_length(void* str) {
    if (!str) return -1;
    return reinterpret_cast<const MockStringObject*>(str)->length;
}
#endif

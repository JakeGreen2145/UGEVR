#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "../../src/Il2CppIcallBridge.h"

#include <cstdint>
#include <cstring>
#include <string>

namespace {

struct FakeString {
    int32_t length;
    uint16_t chars[64];
};

struct FakeTransform {
    Il2CppVec3 position;
    Il2CppQuat rotation;
    Il2CppVec3 localPosition;
    Il2CppQuat localRotation;
};

struct FakeRenderTexture {
    uint8_t created;
    int32_t width;
    int32_t height;
    void* nativePtr;
};

struct FakeCamera {
    void* transform;
    void* gameObject;
    uint8_t enabled;
    uint8_t activeAndEnabled;
    void* targetTexture;
    Il2CppMat4 projection;
    Il2CppMat4 worldToCamera;
    Il2CppMat4 culling;
    Il2CppRect rect;
    float fov;
    float nearClip;
    float farClip;
    int32_t cullingMask;
    int32_t renderCount;
};

FakeString g_versionString{};
FakeTransform g_transform{{1.0f, 2.0f, 3.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, {0.5f, 0.25f, -0.5f}, {0.0f, 0.0f, 0.0f, 1.0f}};
FakeRenderTexture g_rt{1, 1920, 1080, reinterpret_cast<void*>(0x12345678ULL)};
FakeRenderTexture g_rtRight{0, 1920, 1080, reinterpret_cast<void*>(0x87654321ULL)};
int g_gameObjectMarker = 0xCAFE;
FakeCamera g_camera{};
using RenderCallback = void (__cdecl*)();
RenderCallback g_onRender = nullptr;
bool g_useAlternateTextureNames = false;
bool g_stripCameraRender = false;
bool g_unity6000Mode = false;

void ResetObjects() {
    g_transform = {{1.0f, 2.0f, 3.0f}, {0.0f, 0.0f, 0.0f, 1.0f}, {0.5f, 0.25f, -0.5f}, {0.0f, 0.0f, 0.0f, 1.0f}};
    g_rt = {1, 1920, 1080, reinterpret_cast<void*>(0x12345678ULL)};
    g_rtRight = {0, 1920, 1080, reinterpret_cast<void*>(0x87654321ULL)};
    g_camera = {};
    g_camera.transform = &g_transform;
    g_camera.gameObject = &g_gameObjectMarker;
    g_camera.enabled = 1;
    g_camera.activeAndEnabled = 1;
    g_camera.targetTexture = nullptr;
    for (int i = 0; i < 16; ++i) {
        g_camera.projection.m[i] = (i % 5 == 0) ? 1.0f : 0.0f;
        g_camera.worldToCamera.m[i] = (i % 5 == 0) ? 1.0f : 0.0f;
        g_camera.culling.m[i] = (i % 5 == 0) ? 1.0f : 0.0f;
    }
    g_camera.rect = {0.0f, 0.0f, 1.0f, 1.0f};
    g_camera.fov = 60.0f;
    g_camera.nearClip = 0.05f;
    g_camera.farClip = 1000.0f;
    g_camera.cullingMask = -1;
    g_camera.renderCount = 0;
}

void* __cdecl IcallGetUnityVersion() { return &g_versionString; }
void* __cdecl IcallComponentGetTransform(void* self) { return static_cast<FakeCamera*>(self)->transform; }
void* __cdecl IcallComponentGetGameObject(void* self) { return static_cast<FakeCamera*>(self)->gameObject; }
uint8_t __cdecl IcallBehaviourGetEnabled(void* self) { return static_cast<FakeCamera*>(self)->enabled; }
void __cdecl IcallBehaviourSetEnabled(void* self, uint8_t value) { static_cast<FakeCamera*>(self)->enabled = value; }
uint8_t __cdecl IcallBehaviourGetIsActiveAndEnabled(void* self) { return static_cast<FakeCamera*>(self)->activeAndEnabled; }
void* __cdecl IcallCameraGetMain() { return &g_camera; }
void* __cdecl IcallCameraGetTargetTexture(void* self) { return static_cast<FakeCamera*>(self)->targetTexture; }
void __cdecl IcallCameraSetTargetTexture(void* self, void* value) { static_cast<FakeCamera*>(self)->targetTexture = value; }
void __cdecl IcallCameraGetProj(void* self, Il2CppMat4* out) { *out = static_cast<FakeCamera*>(self)->projection; }
void __cdecl IcallCameraSetProj(void* self, const Il2CppMat4* val) { static_cast<FakeCamera*>(self)->projection = *val; }
void __cdecl IcallCameraResetProj(void* self) {
    auto* cam = static_cast<FakeCamera*>(self);
    for (int i = 0; i < 16; ++i) cam->projection.m[i] = (i % 5 == 0) ? 1.0f : 0.0f;
}
void __cdecl IcallCameraGetView(void* self, Il2CppMat4* out) { *out = static_cast<FakeCamera*>(self)->worldToCamera; }
void __cdecl IcallCameraSetView(void* self, const Il2CppMat4* val) { static_cast<FakeCamera*>(self)->worldToCamera = *val; }
void __cdecl IcallCameraResetView(void* self) {
    auto* cam = static_cast<FakeCamera*>(self);
    for (int i = 0; i < 16; ++i) cam->worldToCamera.m[i] = (i % 5 == 0) ? 1.0f : 0.0f;
}
void __cdecl IcallCameraGetCull(void* self, Il2CppMat4* out) { *out = static_cast<FakeCamera*>(self)->culling; }
void __cdecl IcallCameraSetCull(void* self, const Il2CppMat4* val) { static_cast<FakeCamera*>(self)->culling = *val; }
void __cdecl IcallCameraResetCull(void* self) {
    auto* cam = static_cast<FakeCamera*>(self);
    for (int i = 0; i < 16; ++i) cam->culling.m[i] = (i % 5 == 0) ? 1.0f : 0.0f;
}
void __cdecl IcallCameraGetRect(void* self, Il2CppRect* out) { *out = static_cast<FakeCamera*>(self)->rect; }
void __cdecl IcallCameraSetRect(void* self, const Il2CppRect* val) { static_cast<FakeCamera*>(self)->rect = *val; }
float __cdecl IcallCameraGetFov(void* self) { return static_cast<FakeCamera*>(self)->fov; }
void __cdecl IcallCameraSetFov(void* self, float value) { static_cast<FakeCamera*>(self)->fov = value; }
float __cdecl IcallCameraGetNear(void* self) { return static_cast<FakeCamera*>(self)->nearClip; }
float __cdecl IcallCameraGetFar(void* self) { return static_cast<FakeCamera*>(self)->farClip; }
int32_t __cdecl IcallCameraGetMask(void* self) { return static_cast<FakeCamera*>(self)->cullingMask; }
void __cdecl IcallCameraSetMask(void* self, int32_t value) { static_cast<FakeCamera*>(self)->cullingMask = value; }
void __cdecl IcallCameraRender(void* self) {
    ++static_cast<FakeCamera*>(self)->renderCount;
    if (g_onRender) g_onRender();
}

void __cdecl IcallTransformGetPos(void* self, Il2CppVec3* out) { *out = static_cast<FakeTransform*>(self)->position; }
void __cdecl IcallTransformSetPos(void* self, const Il2CppVec3* val) { static_cast<FakeTransform*>(self)->position = *val; }
void __cdecl IcallTransformGetRot(void* self, Il2CppQuat* out) { *out = static_cast<FakeTransform*>(self)->rotation; }
void __cdecl IcallTransformSetRot(void* self, const Il2CppQuat* val) { static_cast<FakeTransform*>(self)->rotation = *val; }
void __cdecl IcallTransformGetLocalPos(void* self, Il2CppVec3* out) { *out = static_cast<FakeTransform*>(self)->localPosition; }
void __cdecl IcallTransformSetLocalPos(void* self, const Il2CppVec3* val) { static_cast<FakeTransform*>(self)->localPosition = *val; }
void __cdecl IcallTransformGetLocalRot(void* self, Il2CppQuat* out) { *out = static_cast<FakeTransform*>(self)->localRotation; }
void __cdecl IcallTransformSetLocalRot(void* self, const Il2CppQuat* val) { static_cast<FakeTransform*>(self)->localRotation = *val; }

uint8_t __cdecl IcallRtCreate(void* self) {
    auto* rt = static_cast<FakeRenderTexture*>(self);
    rt->created = 1;
    return 1;
}
void __cdecl IcallRtRelease(void* self) { static_cast<FakeRenderTexture*>(self)->created = 0; }
uint8_t __cdecl IcallRtIsCreated(void* self) { return static_cast<FakeRenderTexture*>(self)->created; }
void* __cdecl IcallTexGetNativePtr(void* self) { return static_cast<FakeRenderTexture*>(self)->nativePtr; }
int32_t __cdecl IcallTexGetWidth(void* self) { return static_cast<FakeRenderTexture*>(self)->width; }
int32_t __cdecl IcallTexGetHeight(void* self) { return static_cast<FakeRenderTexture*>(self)->height; }

} // namespace

extern "C" __declspec(dllexport) void __cdecl FakeGameAssemblySetRenderCallback(RenderCallback callback) {
    g_onRender = callback;
}

extern "C" __declspec(dllexport) void __cdecl FakeGameAssemblyConfigure(
    const char* version,
    uint32_t flags) {
    ResetObjects();
    g_useAlternateTextureNames = (flags & 1u) != 0;
    g_stripCameraRender = (flags & 2u) != 0;
    g_unity6000Mode = (flags & 4u) != 0;
    const size_t len = version ? std::strlen(version) : 0;
    g_versionString.length = static_cast<int32_t>(len < 63 ? len : 63);
    for (int32_t i = 0; i < g_versionString.length; ++i) {
        g_versionString.chars[i] = static_cast<uint16_t>(static_cast<unsigned char>(version[i]));
    }
    g_versionString.chars[g_versionString.length] = 0;
}

extern "C" __declspec(dllexport) void* __cdecl FakeGameAssemblyGetCamera() { return &g_camera; }
extern "C" __declspec(dllexport) void* __cdecl FakeGameAssemblyGetTransform() { return &g_transform; }
extern "C" __declspec(dllexport) void* __cdecl FakeGameAssemblyGetRenderTexture() { return &g_rt; }
extern "C" __declspec(dllexport) void* __cdecl FakeGameAssemblyGetRightRenderTexture() { return &g_rtRight; }
extern "C" __declspec(dllexport) void* __cdecl FakeGameAssemblyGetCameraTargetTexture() { return g_camera.targetTexture; }
extern "C" __declspec(dllexport) int32_t __cdecl FakeGameAssemblyGetRenderCount() { return g_camera.renderCount; }

extern "C" __declspec(dllexport) const uint16_t* __cdecl il2cpp_string_chars(const void* str) {
    if (!str) return nullptr;
    return static_cast<const FakeString*>(str)->chars;
}

extern "C" __declspec(dllexport) int32_t __cdecl il2cpp_string_length(const void* str) {
    if (!str) return 0;
    return static_cast<const FakeString*>(str)->length;
}

extern "C" __declspec(dllexport) void* __cdecl il2cpp_resolve_icall(const char* name) {
    if (!name) return nullptr;
    const std::string key(name);

    if (!g_unity6000Mode) {
        if (key == "UnityEngine.Application::get_unityVersion") return reinterpret_cast<void*>(&IcallGetUnityVersion);
        if (key == "UnityEngine.Component::get_transform") return reinterpret_cast<void*>(&IcallComponentGetTransform);
        if (key == "UnityEngine.Component::get_gameObject") return reinterpret_cast<void*>(&IcallComponentGetGameObject);
        if (key == "UnityEngine.Behaviour::get_enabled") return reinterpret_cast<void*>(&IcallBehaviourGetEnabled);
        if (key == "UnityEngine.Behaviour::set_enabled") return reinterpret_cast<void*>(&IcallBehaviourSetEnabled);
        if (key == "UnityEngine.Behaviour::get_isActiveAndEnabled") return reinterpret_cast<void*>(&IcallBehaviourGetIsActiveAndEnabled);
        if (key == "UnityEngine.Camera::get_main") return reinterpret_cast<void*>(&IcallCameraGetMain);
        if (key == "UnityEngine.Camera::get_targetTexture") return reinterpret_cast<void*>(&IcallCameraGetTargetTexture);
        if (key == "UnityEngine.Camera::set_targetTexture") return reinterpret_cast<void*>(&IcallCameraSetTargetTexture);
        if (key == "UnityEngine.Camera::ResetProjectionMatrix") return reinterpret_cast<void*>(&IcallCameraResetProj);
        if (key == "UnityEngine.Camera::ResetWorldToCameraMatrix") return reinterpret_cast<void*>(&IcallCameraResetView);
        if (key == "UnityEngine.Camera::ResetCullingMatrix") return reinterpret_cast<void*>(&IcallCameraResetCull);
        if (key == "UnityEngine.Camera::get_fieldOfView") return reinterpret_cast<void*>(&IcallCameraGetFov);
        if (key == "UnityEngine.Camera::set_fieldOfView") return reinterpret_cast<void*>(&IcallCameraSetFov);
        if (key == "UnityEngine.Camera::get_nearClipPlane") return reinterpret_cast<void*>(&IcallCameraGetNear);
        if (key == "UnityEngine.Camera::get_farClipPlane") return reinterpret_cast<void*>(&IcallCameraGetFar);
        if (key == "UnityEngine.Camera::get_cullingMask") return reinterpret_cast<void*>(&IcallCameraGetMask);
        if (key == "UnityEngine.Camera::set_cullingMask") return reinterpret_cast<void*>(&IcallCameraSetMask);
        if (!g_stripCameraRender && key == "UnityEngine.Camera::Render") return reinterpret_cast<void*>(&IcallCameraRender);
        if (key == "UnityEngine.RenderTexture::Create") return reinterpret_cast<void*>(&IcallRtCreate);
        if (key == "UnityEngine.RenderTexture::Release") return reinterpret_cast<void*>(&IcallRtRelease);
        if (key == "UnityEngine.RenderTexture::IsCreated") return reinterpret_cast<void*>(&IcallRtIsCreated);
        if (!g_useAlternateTextureNames) {
            if (key == "UnityEngine.Texture::GetNativeTexturePtr") return reinterpret_cast<void*>(&IcallTexGetNativePtr);
            if (key == "UnityEngine.RenderTexture::get_width") return reinterpret_cast<void*>(&IcallTexGetWidth);
            if (key == "UnityEngine.RenderTexture::get_height") return reinterpret_cast<void*>(&IcallTexGetHeight);
        } else {
            if (key == "UnityEngine.RenderTexture::GetNativeTexturePtr") return reinterpret_cast<void*>(&IcallTexGetNativePtr);
            if (key == "UnityEngine.Texture::GetDataWidth") return reinterpret_cast<void*>(&IcallTexGetWidth);
            if (key == "UnityEngine.Texture::GetDataHeight") return reinterpret_cast<void*>(&IcallTexGetHeight);
        }
    } else {
        if (key == "UnityEngine.Component::get_transform_Injected") return reinterpret_cast<void*>(&IcallComponentGetTransform);
        if (key == "UnityEngine.Component::get_gameObject_Injected") return reinterpret_cast<void*>(&IcallComponentGetGameObject);
        if (key == "UnityEngine.Behaviour::get_enabled_Injected") return reinterpret_cast<void*>(&IcallBehaviourGetEnabled);
        if (key == "UnityEngine.Behaviour::set_enabled_Injected") return reinterpret_cast<void*>(&IcallBehaviourSetEnabled);
        if (key == "UnityEngine.Behaviour::get_isActiveAndEnabled_Injected") return reinterpret_cast<void*>(&IcallBehaviourGetIsActiveAndEnabled);
        if (key == "UnityEngine.Camera::get_main_Injected") return reinterpret_cast<void*>(&IcallCameraGetMain);
        if (key == "UnityEngine.Camera::get_targetTexture_Injected") return reinterpret_cast<void*>(&IcallCameraGetTargetTexture);
        if (key == "UnityEngine.Camera::set_targetTexture_Injected") return reinterpret_cast<void*>(&IcallCameraSetTargetTexture);
        if (key == "UnityEngine.Camera::ResetProjectionMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraResetProj);
        if (key == "UnityEngine.Camera::ResetWorldToCameraMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraResetView);
        if (key == "UnityEngine.Camera::ResetCullingMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraResetCull);
        if (key == "UnityEngine.Camera::get_fieldOfView_Injected") return reinterpret_cast<void*>(&IcallCameraGetFov);
        if (key == "UnityEngine.Camera::set_fieldOfView_Injected") return reinterpret_cast<void*>(&IcallCameraSetFov);
        if (key == "UnityEngine.Camera::get_nearClipPlane_Injected") return reinterpret_cast<void*>(&IcallCameraGetNear);
        if (key == "UnityEngine.Camera::get_farClipPlane_Injected") return reinterpret_cast<void*>(&IcallCameraGetFar);
        if (key == "UnityEngine.Camera::get_cullingMask_Injected") return reinterpret_cast<void*>(&IcallCameraGetMask);
        if (key == "UnityEngine.Camera::set_cullingMask_Injected") return reinterpret_cast<void*>(&IcallCameraSetMask);
        if (!g_stripCameraRender && key == "UnityEngine.Camera::Render_Injected") return reinterpret_cast<void*>(&IcallCameraRender);
        if (key == "UnityEngine.RenderTexture::Create_Injected") return reinterpret_cast<void*>(&IcallRtCreate);
        if (key == "UnityEngine.RenderTexture::Release_Injected") return reinterpret_cast<void*>(&IcallRtRelease);
        if (key == "UnityEngine.RenderTexture::IsCreated_Injected") return reinterpret_cast<void*>(&IcallRtIsCreated);
        if (key == "UnityEngine.Texture::GetNativeTexturePtr_Injected") return reinterpret_cast<void*>(&IcallTexGetNativePtr);
        if (key == "UnityEngine.RenderTexture::get_width_Injected") return reinterpret_cast<void*>(&IcallTexGetWidth);
        if (key == "UnityEngine.RenderTexture::get_height_Injected") return reinterpret_cast<void*>(&IcallTexGetHeight);
    }

    // Struct _Injected names are shared across 2018.2+ and 6000.x
    if (key == "UnityEngine.Camera::get_projectionMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraGetProj);
    if (key == "UnityEngine.Camera::set_projectionMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraSetProj);
    if (key == "UnityEngine.Camera::get_worldToCameraMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraGetView);
    if (key == "UnityEngine.Camera::set_worldToCameraMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraSetView);
    if (key == "UnityEngine.Camera::get_cullingMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraGetCull);
    if (key == "UnityEngine.Camera::set_cullingMatrix_Injected") return reinterpret_cast<void*>(&IcallCameraSetCull);
    if (key == "UnityEngine.Camera::get_rect_Injected") return reinterpret_cast<void*>(&IcallCameraGetRect);
    if (key == "UnityEngine.Camera::set_rect_Injected") return reinterpret_cast<void*>(&IcallCameraSetRect);
    if (key == "UnityEngine.Transform::get_position_Injected") return reinterpret_cast<void*>(&IcallTransformGetPos);
    if (key == "UnityEngine.Transform::set_position_Injected") return reinterpret_cast<void*>(&IcallTransformSetPos);
    if (key == "UnityEngine.Transform::get_rotation_Injected") return reinterpret_cast<void*>(&IcallTransformGetRot);
    if (key == "UnityEngine.Transform::set_rotation_Injected") return reinterpret_cast<void*>(&IcallTransformSetRot);
    if (key == "UnityEngine.Transform::get_localPosition_Injected") return reinterpret_cast<void*>(&IcallTransformGetLocalPos);
    if (key == "UnityEngine.Transform::set_localPosition_Injected") return reinterpret_cast<void*>(&IcallTransformSetLocalPos);
    if (key == "UnityEngine.Transform::get_localRotation_Injected") return reinterpret_cast<void*>(&IcallTransformGetLocalRot);
    if (key == "UnityEngine.Transform::set_localRotation_Injected") return reinterpret_cast<void*>(&IcallTransformSetLocalRot);
    return nullptr;
}

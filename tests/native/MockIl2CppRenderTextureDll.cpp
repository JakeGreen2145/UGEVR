// Mock IL2CPP GameAssembly DLL for offline Il2CppRenderTextureBridge contract tests.
// Compiled in two ABI variants:
//   - Default:            Unity 2018-2023 direct icalls (self = Il2CppObject*)
//   - /DMOCK_UNITY_6000:  Unity 6000 _Injected marshalled icalls (self = native RenderTexture*/Texture*)
#include <cstddef>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockClass {
    const char* ns;
    const char* name;
    MockClass* parent;
};

struct MockField {
    const char* name;
    size_t offset;
};

struct MockImage {
    const char* name;
};

struct MockAssembly {
    MockImage* image;
};

struct MockDomain {
    int id;
};

struct MockNativeTexture {
    int32_t width;
    int32_t height;
    int32_t graphicsFormat;
    int32_t legacyFormat;
    int32_t depthStencilFormat;
    int32_t antiAliasing;
    uint8_t srgb;
    uint8_t created;
    uint8_t failCreate;
    uint8_t reserved;
    void* gpuColorResource;
    void* gpuDepthResource;
    uint32_t createCalls;
    uint32_t releaseCalls;
    uint8_t lastSuppressWarnings;
};

struct MockManagedObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr; // offset 0x10 == Il2CppRuntimeApi::kMinCachedPtrOffset
};

static_assert(offsetof(MockManagedObject, cachedPtr) == 16u, "m_CachedPtr must be at offset 16");

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly};

MockClass g_systemObjectClass{"System", "Object", nullptr};
MockClass g_unityObjectClass{"UnityEngine", "Object", &g_systemObjectClass};
MockClass g_textureClass{"UnityEngine", "Texture", &g_unityObjectClass};
MockClass g_renderTextureClass{"UnityEngine", "RenderTexture", &g_textureClass};
MockClass g_customRenderTextureClass{"UnityEngine", "CustomRenderTexture", &g_renderTextureClass};
MockClass g_texture2dClass{"UnityEngine", "Texture2D", &g_textureClass};
MockClass g_cameraClass{"UnityEngine", "Camera", &g_unityObjectClass};
MockClass g_plainManagedClass{"Game", "PlainObject", &g_systemObjectClass};

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};

// Strip control flags (configurable by tests).
constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripNativePtr = 1u << 1;
constexpr uint32_t kStripFormat = 1u << 2;
constexpr uint32_t kStripCreateRelease = 1u << 3;
constexpr uint32_t kStripPrimaryWidthHeight = 1u << 4; // forces Texture::GetDataWidth/Height alternate
constexpr uint32_t kStripColorFormat = 1u << 5;        // forces get_graphicsFormat fallback
constexpr uint32_t kHideRenderTextureClass = 1u << 6;
constexpr uint32_t kHideTextureClass = 1u << 7;
constexpr uint32_t kStripAllGetters = 1u << 8;
constexpr uint32_t kStripPrimaryNativePtr = 1u << 9;     // forces RenderTexture::GetNativeTexturePtr alternate

uint32_t g_stripFlags = 0u;
uint32_t g_icallCount = 0u;

// Sample textures managed by the mock runtime.
MockNativeTexture g_leftEyeNative{
    2048, 2048, 8 /*R8G8B8A8_SRGB*/, 0 /*ARGB32*/, 94 /*D24_UNorm_S8_UInt*/, 1, 1u, 1u, 0u, 0u,
    reinterpret_cast<void*>(0x00001000D3D12001ull),
    reinterpret_cast<void*>(0x00001000D3D12D01ull),
    0u, 0u, 0u
};
MockNativeTexture g_rightEyeNative{
    2048, 2048, 8, 0, 94, 4, 1u, 0u /*not created yet*/, 0u, 0u,
    reinterpret_cast<void*>(0x00001000D3D12002ull),
    reinterpret_cast<void*>(0x00001000D3D12D02ull),
    0u, 0u, 0u
};
MockNativeTexture g_failCreateNative{
    1024, 1024, 8, 0, 0, 1, 0u, 0u, 1u /*failCreate*/, 0u,
    nullptr, nullptr, 0u, 0u, 0u
};
MockNativeTexture g_customRtNative{
    512, 512, 48 /*R16G16B16A16_SFloat*/, 2 /*ARGBHalf*/, 0, 1, 0u, 1u, 0u, 0u,
    reinterpret_cast<void*>(0x00001000D3D12003ull),
    nullptr, 0u, 0u, 0u
};
MockNativeTexture g_tex2dNative{
    256, 256, 8, 0, 0, 1, 1u, 1u, 0u, 0u,
    reinterpret_cast<void*>(0x00001000D3D11004ull),
    nullptr, 0u, 0u, 0u
};
int g_dummyCameraNative = 42;

MockManagedObject g_leftEyeObj{&g_renderTextureClass, nullptr, &g_leftEyeNative};
MockManagedObject g_rightEyeObj{&g_renderTextureClass, nullptr, &g_rightEyeNative};
MockManagedObject g_failCreateObj{&g_renderTextureClass, nullptr, &g_failCreateNative};
MockManagedObject g_customRtObj{&g_customRenderTextureClass, nullptr, &g_customRtNative};
MockManagedObject g_destroyedRtObj{&g_renderTextureClass, nullptr, nullptr};
MockManagedObject g_tex2dObj{&g_texture2dClass, nullptr, &g_tex2dNative};
MockManagedObject g_cameraObj{&g_cameraClass, nullptr, &g_dummyCameraNative};
MockManagedObject g_plainObj{&g_plainManagedClass, nullptr, &g_leftEyeNative};

MockNativeTexture* UnwrapSelf(void* self) noexcept {
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeTexture*>(self);
#else
    auto* obj = static_cast<MockManagedObject*>(self);
    return static_cast<MockNativeTexture*>(obj->cachedPtr);
#endif
}

int32_t Icall_GetWidth(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->width : 0;
}

int32_t Icall_GetHeight(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->height : 0;
}

int32_t Icall_GetColorFormat(void* self, uint8_t suppressWarnings) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    if (!rt) return 0;
    rt->lastSuppressWarnings = suppressWarnings;
    return rt->graphicsFormat;
}

int32_t Icall_GetGraphicsFormat(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->graphicsFormat : 0;
}

int32_t Icall_GetLegacyFormat(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->legacyFormat : 0;
}

int32_t Icall_GetDepthStencilFormat(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->depthStencilFormat : 0;
}

int32_t Icall_GetAntiAliasing(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->antiAliasing : 0;
}

uint8_t Icall_GetSrgb(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->srgb : 0u;
}

uint8_t Icall_Create(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    if (!rt) return 0u;
    ++rt->createCalls;
    if (rt->failCreate != 0u) return 0u;
    rt->created = 1u;
    return 1u;
}

void Icall_Release(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    if (!rt) return;
    ++rt->releaseCalls;
    rt->created = 0u;
}

uint8_t Icall_IsCreated(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    return rt ? rt->created : 0u;
}

void* Icall_GetNativeTexturePtr(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    if (!rt || rt->created == 0u) return nullptr;
    return rt->gpuColorResource;
}

void* Icall_GetNativeDepthBufferPtr(void* self) noexcept {
    ++g_icallCount;
    auto* rt = UnwrapSelf(self);
    if (!rt || rt->created == 0u) return nullptr;
    return rt->gpuDepthResource;
}

} // namespace

// Standard IL2CPP runtime C-API exports
MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }

MOCK_EXPORT const void** il2cpp_domain_get_assemblies(const void* domain, size_t* size) {
    if (!domain || !size) return nullptr;
    *size = 1u;
    return reinterpret_cast<const void**>(g_assemblies);
}

MOCK_EXPORT const void* il2cpp_assembly_get_image(const void* assembly) {
    return assembly ? static_cast<const MockAssembly*>(assembly)->image : nullptr;
}

MOCK_EXPORT const char* il2cpp_image_get_name(const void* image) {
    return image ? static_cast<const MockImage*>(image)->name : nullptr;
}

MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (!image || !ns || !name) return nullptr;
    if (std::strcmp(ns, "UnityEngine") == 0) {
        if (std::strcmp(name, "Object") == 0) return &g_unityObjectClass;
        if (std::strcmp(name, "Texture") == 0) {
            return (g_stripFlags & kHideTextureClass) ? nullptr : &g_textureClass;
        }
        if (std::strcmp(name, "RenderTexture") == 0) {
            return (g_stripFlags & kHideRenderTextureClass) ? nullptr : &g_renderTextureClass;
        }
        if (std::strcmp(name, "CustomRenderTexture") == 0) return &g_customRenderTextureClass;
        if (std::strcmp(name, "Texture2D") == 0) return &g_texture2dClass;
        if (std::strcmp(name, "Camera") == 0) return &g_cameraClass;
    }
    return nullptr;
}

MOCK_EXPORT const char* il2cpp_class_get_name(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->name : nullptr;
}

MOCK_EXPORT const char* il2cpp_class_get_namespace(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->ns : nullptr;
}

MOCK_EXPORT void* il2cpp_class_get_parent(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->parent : nullptr;
}

MOCK_EXPORT bool il2cpp_class_is_subclass_of(void* klass, void* baseClass, bool) {
    auto* cur = static_cast<MockClass*>(klass);
    auto* target = static_cast<MockClass*>(baseClass);
    while (cur) {
        if (cur == target) return true;
        cur = cur->parent;
    }
    return false;
}

MOCK_EXPORT void* il2cpp_class_get_field_from_name(void* klass, const char* name) {
    if (klass == &g_unityObjectClass && name && std::strcmp(name, "m_CachedPtr") == 0) {
        return &g_cachedPtrField;
    }
    return nullptr;
}

MOCK_EXPORT size_t il2cpp_field_get_offset(void* field) {
    return field ? static_cast<MockField*>(field)->offset : 0u;
}

MOCK_EXPORT void* il2cpp_object_get_class(void* obj) {
    return obj ? static_cast<MockManagedObject*>(obj)->klass : nullptr;
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_stripFlags & kStripAll)) return nullptr;

#ifdef MOCK_UNITY_6000
    constexpr const char* kSuffix = "_Injected";
#else
    constexpr const char* kSuffix = "";
#endif

    auto matches = [name, kSuffix](const char* baseName) noexcept -> bool {
        const size_t baseLen = std::strlen(baseName);
        const size_t sufLen = std::strlen(kSuffix);
        return std::strncmp(name, baseName, baseLen) == 0 &&
               std::strcmp(name + baseLen, kSuffix) == 0 &&
               std::strlen(name) == baseLen + sufLen;
    };

    if (!(g_stripFlags & kStripCreateRelease)) {
        if (matches("UnityEngine.RenderTexture::Create")) return reinterpret_cast<void*>(&Icall_Create);
        if (matches("UnityEngine.RenderTexture::Release")) return reinterpret_cast<void*>(&Icall_Release);
        if (!(g_stripFlags & kStripAllGetters) && matches("UnityEngine.RenderTexture::IsCreated")) {
            return reinterpret_cast<void*>(&Icall_IsCreated);
        }
    }

    if (g_stripFlags & kStripAllGetters) {
        return nullptr;
    }

    if (!(g_stripFlags & kStripPrimaryWidthHeight)) {
        if (matches("UnityEngine.RenderTexture::get_width")) return reinterpret_cast<void*>(&Icall_GetWidth);
        if (matches("UnityEngine.RenderTexture::get_height")) return reinterpret_cast<void*>(&Icall_GetHeight);
    } else {
        if (matches("UnityEngine.Texture::GetDataWidth")) return reinterpret_cast<void*>(&Icall_GetWidth);
        if (matches("UnityEngine.Texture::GetDataHeight")) return reinterpret_cast<void*>(&Icall_GetHeight);
    }

    if (!(g_stripFlags & kStripFormat)) {
        if (!(g_stripFlags & kStripColorFormat) && matches("UnityEngine.RenderTexture::GetColorFormat")) {
            return reinterpret_cast<void*>(&Icall_GetColorFormat);
        }
        if ((g_stripFlags & kStripColorFormat) && matches("UnityEngine.RenderTexture::get_graphicsFormat")) {
            return reinterpret_cast<void*>(&Icall_GetGraphicsFormat);
        }
        if (matches("UnityEngine.RenderTexture::get_format")) return reinterpret_cast<void*>(&Icall_GetLegacyFormat);
        if (matches("UnityEngine.RenderTexture::get_depthStencilFormat")) return reinterpret_cast<void*>(&Icall_GetDepthStencilFormat);
        if (matches("UnityEngine.RenderTexture::get_antiAliasing")) return reinterpret_cast<void*>(&Icall_GetAntiAliasing);
        if (matches("UnityEngine.RenderTexture::get_sRGB")) return reinterpret_cast<void*>(&Icall_GetSrgb);
    }

    if (!(g_stripFlags & kStripNativePtr)) {
        if (!(g_stripFlags & kStripPrimaryNativePtr)) {
            if (matches("UnityEngine.Texture::GetNativeTexturePtr")) return reinterpret_cast<void*>(&Icall_GetNativeTexturePtr);
        } else {
            if (matches("UnityEngine.RenderTexture::GetNativeTexturePtr")) return reinterpret_cast<void*>(&Icall_GetNativeTexturePtr);
        }
        if (matches("UnityEngine.RenderTexture::GetNativeDepthBufferPtr")) return reinterpret_cast<void*>(&Icall_GetNativeDepthBufferPtr);
    }

    return nullptr;
}

// Test control exports
MOCK_EXPORT void MockResetState(uint32_t stripFlags) {
    g_stripFlags = stripFlags;
    g_icallCount = 0u;

    g_leftEyeNative.created = 1u;
    g_leftEyeNative.createCalls = 0u;
    g_leftEyeNative.releaseCalls = 0u;
    g_leftEyeNative.lastSuppressWarnings = 0u;

    g_rightEyeNative.created = 0u;
    g_rightEyeNative.createCalls = 0u;
    g_rightEyeNative.releaseCalls = 0u;
    g_rightEyeNative.lastSuppressWarnings = 0u;

    g_failCreateNative.created = 0u;
    g_failCreateNative.createCalls = 0u;
    g_failCreateNative.releaseCalls = 0u;
}

MOCK_EXPORT uint32_t MockGetIcallCount() { return g_icallCount; }
MOCK_EXPORT void* MockGetLeftEyeManaged() { return &g_leftEyeObj; }
MOCK_EXPORT void* MockGetLeftEyeNative() { return &g_leftEyeNative; }
MOCK_EXPORT void* MockGetRightEyeManaged() { return &g_rightEyeObj; }
MOCK_EXPORT void* MockGetRightEyeNative() { return &g_rightEyeNative; }
MOCK_EXPORT void* MockGetFailCreateManaged() { return &g_failCreateObj; }
MOCK_EXPORT void* MockGetCustomRtManaged() { return &g_customRtObj; }
MOCK_EXPORT void* MockGetDestroyedRtManaged() { return &g_destroyedRtObj; }
MOCK_EXPORT void* MockGetTexture2DManaged() { return &g_tex2dObj; }
MOCK_EXPORT void* MockGetCameraManaged() { return &g_cameraObj; }
MOCK_EXPORT void* MockGetPlainManaged() { return &g_plainObj; }
MOCK_EXPORT uint8_t MockGetLeftEyeSuppressWarnings() { return g_leftEyeNative.lastSuppressWarnings; }
MOCK_EXPORT uint32_t MockGetRightEyeCreateCalls() { return g_rightEyeNative.createCalls; }
MOCK_EXPORT uint32_t MockGetLeftEyeReleaseCalls() { return g_leftEyeNative.releaseCalls; }

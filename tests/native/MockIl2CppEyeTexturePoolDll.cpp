// Mock IL2CPP GameAssembly DLL for offline Il2CppEyeTexturePool contract tests.
// Supports both Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABIs,
// tracking live GC handles, live native RenderTextures, GPU texture creation/release,
// and controllable failure/strip modes (e.g. Right-eye creation failure, stripped icalls).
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

struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };
struct MockDomain { int id; };

struct MockManagedObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr; // offset 16 == Il2CppRuntimeApi::kMinCachedPtrOffset
};
static_assert(offsetof(MockManagedObject, cachedPtr) == 16u, "m_CachedPtr must be at offset 16");

struct MockNativeRenderTexture {
    MockManagedObject* managedSelf;
    int32_t width;
    int32_t height;
    int32_t graphicsFormat;
    int32_t legacyFormat;
    int32_t depthStencilFormat;
    int32_t depthBits;
    int32_t antiAliasing;
    uint8_t srgb;
    uint8_t created;
    uint8_t alive;
    void* gpuColorPtr;
    void* gpuDepthPtr;
};

constexpr uint32_t kStripInternalCreate = 1u << 0;
constexpr uint32_t kStripSetWidthHeight = 1u << 1;
constexpr uint32_t kStripFormatSetters = 1u << 2;
constexpr uint32_t kStripSrgbSetter = 1u << 3;
constexpr uint32_t kFailSecondCreate = 1u << 4;      // Left eye Create() succeeds; Right eye Create() returns false
constexpr uint32_t kNullSecondGpuPtr = 1u << 5;      // Right eye Create() succeeds; GetNativeTexturePtr() returns null
constexpr uint32_t kAliasSecondGpuPtr = 1u << 6;     // Right eye returns same GPU ptr as Left eye
constexpr uint32_t kClampAaTo4 = 1u << 7;            // Simulates Unity clamping AA=8 down to 4

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly};

MockClass g_systemObjectClass{"System", "Object", nullptr};
MockClass g_unityObjectClass{"UnityEngine", "Object", &g_systemObjectClass};
MockClass g_textureClass{"UnityEngine", "Texture", &g_unityObjectClass};
MockClass g_renderTextureClass{"UnityEngine", "RenderTexture", &g_textureClass};

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};

constexpr uint32_t kPoolCap = 64u;
MockManagedObject g_managedPool[kPoolCap]{};
MockNativeRenderTexture g_nativePool[kPoolCap]{};
uint32_t g_nextObjIndex = 0u;

void* g_gcHandles[128]{};
uint32_t g_nextGcSlot = 1u;
uint32_t g_activeGcHandles = 0u;

uint32_t g_flags = 0u;
uint32_t g_createAttemptCount = 0u;
uint32_t g_releaseCallCount = 0u;
uint32_t g_destroyImmediateCount = 0u;
uint32_t g_liveGpuResourceCount = 0u;
uint32_t g_liveNativeObjectCount = 0u;
uint32_t g_deadIcallCount = 0u;
uint32_t g_uncreatedNativePtrCalls = 0u;
uint64_t g_nextGpuId = 1u;
void* g_lastCreatedGpuPtr = nullptr;

MockNativeRenderTexture* UnwrapRt(void* self) noexcept {
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    auto* rt = static_cast<MockNativeRenderTexture*>(self);
    if (!rt->alive) {
        ++g_deadIcallCount;
        return nullptr;
    }
    return rt;
#else
    auto* obj = static_cast<MockManagedObject*>(self);
    if (!obj->cachedPtr) {
        ++g_deadIcallCount;
        return nullptr;
    }
    auto* rt = static_cast<MockNativeRenderTexture*>(obj->cachedPtr);
    if (!rt->alive) {
        ++g_deadIcallCount;
        return nullptr;
    }
    return rt;
#endif
}

// --- Icalls ---
void Icall_InternalCreate(void* managedObj) {
    if (!managedObj) return;
    auto* obj = static_cast<MockManagedObject*>(managedObj);
    const ptrdiff_t idx = obj - g_managedPool;
    if (idx < 0 || idx >= static_cast<ptrdiff_t>(kPoolCap)) return;

    MockNativeRenderTexture& rt = g_nativePool[idx];
    rt = {};
    rt.managedSelf = obj;
    rt.antiAliasing = 1;
    rt.alive = 1u;
    obj->cachedPtr = &rt;
    ++g_liveNativeObjectCount;
}

void Icall_SetWidth(void* self, int32_t w) {
    if (auto* rt = UnwrapRt(self)) rt->width = w;
}
void Icall_SetHeight(void* self, int32_t h) {
    if (auto* rt = UnwrapRt(self)) rt->height = h;
}
void Icall_SetColorFormat(void* self, int32_t fmt) {
    if (auto* rt = UnwrapRt(self)) rt->graphicsFormat = fmt;
}
void Icall_SetLegacyFormat(void* self, int32_t fmt) {
    if (auto* rt = UnwrapRt(self)) rt->legacyFormat = fmt;
}
void Icall_SetDepthStencilFormat(void* self, int32_t fmt) {
    if (auto* rt = UnwrapRt(self)) rt->depthStencilFormat = fmt;
}
void Icall_SetDepthBits(void* self, int32_t bits) {
    if (auto* rt = UnwrapRt(self)) rt->depthBits = bits;
}
void Icall_SetAntiAliasing(void* self, int32_t aa) {
    if (auto* rt = UnwrapRt(self)) {
        rt->antiAliasing = ((g_flags & kClampAaTo4) && aa > 4) ? 4 : aa;
    }
}
void Icall_SetSrgbReadWrite(void* self, uint8_t srgb) {
    if (auto* rt = UnwrapRt(self)) rt->srgb = srgb ? 1u : 0u;
}

int32_t Icall_GetWidth(void* self) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->width : 0;
}
int32_t Icall_GetHeight(void* self) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->height : 0;
}
int32_t Icall_GetColorFormat(void* self, uint8_t) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->graphicsFormat : 0;
}
int32_t Icall_GetLegacyFormat(void* self) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->legacyFormat : 0;
}
int32_t Icall_GetDepthStencilFormat(void* self) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->depthStencilFormat : 0;
}
int32_t Icall_GetAntiAliasing(void* self) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->antiAliasing : 0;
}
uint8_t Icall_GetSrgb(void* self) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->srgb : 0u;
}

uint8_t Icall_Create(void* self) {
    auto* rt = UnwrapRt(self);
    if (!rt) return 0u;
    ++g_createAttemptCount;
    if ((g_flags & kFailSecondCreate) && g_createAttemptCount == 2u) {
        return 0u;
    }
    if (!rt->created) {
        rt->created = 1u;
        ++g_liveGpuResourceCount;
        if ((g_flags & kNullSecondGpuPtr) && g_createAttemptCount == 2u) {
            rt->gpuColorPtr = nullptr;
        } else if ((g_flags & kAliasSecondGpuPtr) && g_createAttemptCount == 2u && g_lastCreatedGpuPtr != nullptr) {
            rt->gpuColorPtr = g_lastCreatedGpuPtr;
        } else {
            rt->gpuColorPtr = reinterpret_cast<void*>(0x0000B000D3D12000ull + g_nextGpuId++);
            g_lastCreatedGpuPtr = rt->gpuColorPtr;
        }
        rt->gpuDepthPtr = reinterpret_cast<void*>(0x0000B000D3D12D00ull + g_nextGpuId);
    }
    return 1u;
}

void Icall_Release(void* self) {
    auto* rt = UnwrapRt(self);
    if (!rt) return;
    ++g_releaseCallCount;
    if (rt->created) {
        rt->created = 0u;
        rt->gpuColorPtr = nullptr;
        rt->gpuDepthPtr = nullptr;
        if (g_liveGpuResourceCount > 0u) --g_liveGpuResourceCount;
    }
}

uint8_t Icall_IsCreated(void* self) {
    auto* rt = UnwrapRt(self);
    return rt ? rt->created : 0u;
}

void* Icall_GetNativeTexturePtr(void* self) {
    auto* rt = UnwrapRt(self);
    if (rt && !rt->created) {
        ++g_uncreatedNativePtrCalls;
    }
    return (rt && rt->created) ? rt->gpuColorPtr : nullptr;
}

void* Icall_GetNativeDepthBufferPtr(void* self) {
    auto* rt = UnwrapRt(self);
    if (rt && !rt->created) {
        ++g_uncreatedNativePtrCalls;
    }
    return (rt && rt->created) ? rt->gpuDepthPtr : nullptr;
}

void Icall_DestroyImmediate(void* self, uint8_t) {
    auto* rt = UnwrapRt(self);
    if (!rt) return;
    ++g_destroyImmediateCount;
    if (rt->created) {
        rt->created = 0u;
        if (g_liveGpuResourceCount > 0u) --g_liveGpuResourceCount;
    }
    if (rt->alive) {
        rt->alive = 0u;
        if (g_liveNativeObjectCount > 0u) --g_liveNativeObjectCount;
    }
    if (rt->managedSelf) {
        rt->managedSelf->cachedPtr = nullptr;
    }
}

} // namespace

// --- IL2CPP Runtime C-API exports ---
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
        if (std::strcmp(name, "Texture") == 0) return &g_textureClass;
        if (std::strcmp(name, "RenderTexture") == 0) return &g_renderTextureClass;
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

MOCK_EXPORT void* il2cpp_object_new(void* klass) {
    if (klass != &g_renderTextureClass || g_nextObjIndex >= kPoolCap) return nullptr;
    MockManagedObject& obj = g_managedPool[g_nextObjIndex++];
    obj = {&g_renderTextureClass, nullptr, nullptr};
    return &obj;
}

MOCK_EXPORT uint32_t il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0u;
    for (uint32_t attempt = 0u; attempt < 127u; ++attempt) {
        const uint32_t slot = ((g_nextGcSlot - 1u + attempt) % 127u) + 1u;
        if (g_gcHandles[slot] == nullptr) {
            g_gcHandles[slot] = obj;
            g_nextGcSlot = (slot % 127u) + 1u;
            ++g_activeGcHandles;
            return slot;
        }
    }
    return 0u;
}

MOCK_EXPORT void* il2cpp_gchandle_get_target(uint32_t h) {
    return (h > 0u && h < 128u) ? g_gcHandles[h] : nullptr;
}

MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    if (h > 0u && h < 128u && g_gcHandles[h] != nullptr) {
        g_gcHandles[h] = nullptr;
        if (g_activeGcHandles > 0u) --g_activeGcHandles;
    }
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name) return nullptr;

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

    if (!(g_flags & kStripInternalCreate) &&
        std::strcmp(name, "UnityEngine.RenderTexture::Internal_Create") == 0) {
        return reinterpret_cast<void*>(&Icall_InternalCreate);
    }

    if (!(g_flags & kStripSetWidthHeight)) {
        if (matches("UnityEngine.RenderTexture::set_width")) return reinterpret_cast<void*>(&Icall_SetWidth);
        if (matches("UnityEngine.RenderTexture::set_height")) return reinterpret_cast<void*>(&Icall_SetHeight);
    }

    if (!(g_flags & kStripFormatSetters)) {
        if (matches("UnityEngine.RenderTexture::SetColorFormat")) return reinterpret_cast<void*>(&Icall_SetColorFormat);
        if (matches("UnityEngine.RenderTexture::set_format")) return reinterpret_cast<void*>(&Icall_SetLegacyFormat);
        if (matches("UnityEngine.RenderTexture::set_depthStencilFormat")) return reinterpret_cast<void*>(&Icall_SetDepthStencilFormat);
        if (matches("UnityEngine.RenderTexture::set_depth")) return reinterpret_cast<void*>(&Icall_SetDepthBits);
        if (matches("UnityEngine.RenderTexture::set_antiAliasing")) return reinterpret_cast<void*>(&Icall_SetAntiAliasing);
    }

    if (!(g_flags & kStripSrgbSetter)) {
        if (matches("UnityEngine.RenderTexture::SetSRGBReadWrite")) return reinterpret_cast<void*>(&Icall_SetSrgbReadWrite);
    }

    if (matches("UnityEngine.Object::DestroyImmediate")) return reinterpret_cast<void*>(&Icall_DestroyImmediate);

    // Bridge getters & lifecycle
    if (matches("UnityEngine.RenderTexture::get_width")) return reinterpret_cast<void*>(&Icall_GetWidth);
    if (matches("UnityEngine.RenderTexture::get_height")) return reinterpret_cast<void*>(&Icall_GetHeight);
    if (matches("UnityEngine.RenderTexture::GetColorFormat")) return reinterpret_cast<void*>(&Icall_GetColorFormat);
    if (matches("UnityEngine.RenderTexture::get_format")) return reinterpret_cast<void*>(&Icall_GetLegacyFormat);
    if (matches("UnityEngine.RenderTexture::get_depthStencilFormat")) return reinterpret_cast<void*>(&Icall_GetDepthStencilFormat);
    if (matches("UnityEngine.RenderTexture::get_antiAliasing")) return reinterpret_cast<void*>(&Icall_GetAntiAliasing);
    if (matches("UnityEngine.RenderTexture::get_sRGB")) return reinterpret_cast<void*>(&Icall_GetSrgb);
    if (matches("UnityEngine.RenderTexture::Create")) return reinterpret_cast<void*>(&Icall_Create);
    if (matches("UnityEngine.RenderTexture::Release")) return reinterpret_cast<void*>(&Icall_Release);
    if (matches("UnityEngine.RenderTexture::IsCreated")) return reinterpret_cast<void*>(&Icall_IsCreated);
    if (matches("UnityEngine.Texture::GetNativeTexturePtr")) return reinterpret_cast<void*>(&Icall_GetNativeTexturePtr);
    if (matches("UnityEngine.RenderTexture::GetNativeDepthBufferPtr")) return reinterpret_cast<void*>(&Icall_GetNativeDepthBufferPtr);

    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void MockResetPool(uint32_t flags) {
    g_flags = flags;
    g_nextObjIndex = 0u;
    g_createAttemptCount = 0u;
    g_releaseCallCount = 0u;
    g_destroyImmediateCount = 0u;
    g_liveGpuResourceCount = 0u;
    g_liveNativeObjectCount = 0u;
    g_deadIcallCount = 0u;
    g_uncreatedNativePtrCalls = 0u;
    g_nextGpuId = 1u;
    g_lastCreatedGpuPtr = nullptr;
    std::memset(g_managedPool, 0, sizeof(g_managedPool));
    std::memset(g_nativePool, 0, sizeof(g_nativePool));
}

MOCK_EXPORT void MockExternalDestroyRenderTexture(void* managedObj) {
    if (!managedObj) return;
    auto* obj = static_cast<MockManagedObject*>(managedObj);
    if (obj->cachedPtr) {
        auto* rt = static_cast<MockNativeRenderTexture*>(obj->cachedPtr);
        if (rt->created) {
            rt->created = 0u;
            if (g_liveGpuResourceCount > 0u) --g_liveGpuResourceCount;
        }
        if (rt->alive) {
            rt->alive = 0u;
            if (g_liveNativeObjectCount > 0u) --g_liveNativeObjectCount;
        }
        obj->cachedPtr = nullptr;
    }
}

MOCK_EXPORT void MockExternalReleaseGpuResource(void* managedObj) {
    if (!managedObj) return;
    auto* obj = static_cast<MockManagedObject*>(managedObj);
    if (obj->cachedPtr) {
        auto* rt = static_cast<MockNativeRenderTexture*>(obj->cachedPtr);
        if (rt->created) {
            rt->created = 0u;
            rt->gpuColorPtr = nullptr;
            if (g_liveGpuResourceCount > 0u) --g_liveGpuResourceCount;
        }
    }
}

MOCK_EXPORT uint32_t MockActiveGcHandles() { return g_activeGcHandles; }
MOCK_EXPORT uint32_t MockLiveGpuResources() { return g_liveGpuResourceCount; }
MOCK_EXPORT uint32_t MockLiveNativeObjects() { return g_liveNativeObjectCount; }
MOCK_EXPORT uint32_t MockReleaseCalls() { return g_releaseCallCount; }
MOCK_EXPORT uint32_t MockDestroyImmediateCalls() { return g_destroyImmediateCount; }
MOCK_EXPORT uint32_t MockDeadIcallCount() { return g_deadIcallCount; }
MOCK_EXPORT uint32_t MockUncreatedNativePtrCalls() { return g_uncreatedNativePtrCalls; }

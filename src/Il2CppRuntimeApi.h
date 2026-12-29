#pragma once

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <mutex>
#include <string>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#if defined(UGEVR_IL2CPP_RUNTIME_EXPORTS)
#define UGEVR_IL2CPP_RUNTIME_API extern "C" __declspec(dllexport)
#elif defined(UGEVR_IL2CPP_RUNTIME_IMPORTS)
#define UGEVR_IL2CPP_RUNTIME_API extern "C" __declspec(dllimport)
#else
#define UGEVR_IL2CPP_RUNTIME_API extern "C"
#endif

namespace ugevr::il2cpp {

struct Il2CppDomain;
struct Il2CppAssembly;
struct Il2CppImage;
struct Il2CppClass;
struct FieldInfo;
struct MethodInfo;
struct Il2CppObject;
struct Il2CppThread;
struct Il2CppException;
struct Il2CppString;
struct Il2CppArray;
struct Il2CppType;

using Il2CppGcHandle = uint32_t;

enum class Il2CppRuntimeCapabilities : uint32_t {
    None = 0u,
    Domain = 1u << 0,
    Assemblies = 1u << 1,
    Classes = 1u << 2,
    Fields = 1u << 3,
    StaticFields = 1u << 4,
    Methods = 1u << 5,
    Invoke = 1u << 6,
    Threads = 1u << 7,
    GcHandles = 1u << 8,
    WeakGcHandles = 1u << 9,
    Exceptions = 1u << 10,
    Strings = 1u << 11,
    SubclassQuery = 1u << 12,
    CachedPtrLiveness = 1u << 13,
};

inline constexpr uint32_t operator&(Il2CppRuntimeCapabilities a, Il2CppRuntimeCapabilities b) noexcept {
    return static_cast<uint32_t>(a) & static_cast<uint32_t>(b);
}

inline constexpr Il2CppRuntimeCapabilities operator|(Il2CppRuntimeCapabilities a, Il2CppRuntimeCapabilities b) noexcept {
    return static_cast<Il2CppRuntimeCapabilities>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b));
}

inline constexpr bool HasCapability(Il2CppRuntimeCapabilities caps, Il2CppRuntimeCapabilities flag) noexcept {
    return (caps & flag) == static_cast<uint32_t>(flag);
}

enum class Il2CppRuntimeStatus : int32_t {
    Ok = 0,
    InvalidArgument = 1,
    NotInitialized = 2,
    MissingExport = 3,
    MissingDomain = 4,
    NotFound = 5,
    NotUnityObject = 6,
    DestroyedObject = 7,
    ManagedException = 8,
    BufferTooSmall = 9,
    InvalidFieldOffset = 10,
    ReadFault = 11,
};

enum class Il2CppGcHandleKind : int32_t {
    Strong = 0,
    Pinned = 1,
    Weak = 2,
};

struct Il2CppRuntimeExports {
    Il2CppDomain* (*domain_get)() = nullptr;
    const Il2CppAssembly** (*domain_get_assemblies)(const Il2CppDomain* domain, size_t* size) = nullptr;
    const Il2CppImage* (*assembly_get_image)(const Il2CppAssembly* assembly) = nullptr;
    const char* (*image_get_name)(const Il2CppImage* image) = nullptr;
    Il2CppClass* (*class_from_name)(const Il2CppImage* image, const char* namespaze, const char* name) = nullptr;
    const char* (*class_get_name)(Il2CppClass* klass) = nullptr;
    const char* (*class_get_namespace)(Il2CppClass* klass) = nullptr;
    Il2CppClass* (*class_get_parent)(Il2CppClass* klass) = nullptr;
    bool (*class_is_subclass_of)(Il2CppClass* klass, Il2CppClass* klassc, bool check_interfaces) = nullptr;
    FieldInfo* (*class_get_field_from_name)(Il2CppClass* klass, const char* name) = nullptr;
    const MethodInfo* (*class_get_method_from_name)(Il2CppClass* klass, const char* name, int argsCount) = nullptr;
    size_t (*field_get_offset)(FieldInfo* field) = nullptr;
    void (*field_get_value)(Il2CppObject* obj, FieldInfo* field, void* value) = nullptr;
    void (*field_set_value)(Il2CppObject* obj, FieldInfo* field, void* value) = nullptr;
    void (*field_static_get_value)(FieldInfo* field, void* value) = nullptr;
    void (*field_static_set_value)(FieldInfo* field, void* value) = nullptr;
    Il2CppClass* (*object_get_class)(Il2CppObject* obj) = nullptr;
    Il2CppObject* (__cdecl *runtime_invoke)(const MethodInfo* method, void* obj, void** params, Il2CppException** exc) = nullptr;
    Il2CppThread* (*thread_current)() = nullptr;
    Il2CppThread* (*thread_attach)(Il2CppDomain* domain) = nullptr;
    void (*thread_detach)(Il2CppThread* thread) = nullptr;
    Il2CppGcHandle (*gchandle_new)(Il2CppObject* obj, bool pinned) = nullptr;
    Il2CppGcHandle (*gchandle_new_weakref)(Il2CppObject* obj, bool track_resurrection) = nullptr;
    Il2CppObject* (*gchandle_get_target)(Il2CppGcHandle gchandle) = nullptr;
    void (*gchandle_free)(Il2CppGcHandle gchandle) = nullptr;
    void (*format_exception)(const Il2CppException* ex, char* message, int message_size) = nullptr;
    const wchar_t* (*string_chars)(Il2CppString* str) = nullptr;
    int32_t (*string_length)(Il2CppString* str) = nullptr;

    // Optional Unity bridge operations. A stripped export disables only its consumers.
    void* (__cdecl *resolve_icall)(const char*) = nullptr;
    Il2CppString* (*string_new)(const char*) = nullptr;
    Il2CppArray* (*array_new)(Il2CppClass*, uintptr_t) = nullptr;
    uint32_t (*array_length)(const Il2CppArray*) = nullptr;
    Il2CppObject* (*object_new)(Il2CppClass*) = nullptr;
    const Il2CppType* (*class_get_type)(Il2CppClass*) = nullptr;
    Il2CppObject* (*type_get_object)(const Il2CppType*) = nullptr;
};

class Il2CppRuntimeApi final {
public:
    // The class and monitor precede all instance fields. Resolve the actual field via metadata.
    static constexpr size_t kMinCachedPtrOffset = 2u * sizeof(void*);
    static constexpr size_t kMaxCachedPtrOffset = 256u;
    static constexpr int kMaxInheritanceDepth = 64;

    Il2CppRuntimeApi() = default;
    ~Il2CppRuntimeApi() = default;
    Il2CppRuntimeApi(const Il2CppRuntimeApi&) = delete;
    Il2CppRuntimeApi& operator=(const Il2CppRuntimeApi&) = delete;

    Il2CppRuntimeStatus Initialize(HMODULE gameAssemblyModule) noexcept;
    Il2CppRuntimeStatus InitializeLoadedGameAssembly() noexcept;
    void Reset() noexcept;

    bool IsInitialized() const noexcept { return module_ != nullptr; }
    HMODULE Module() const noexcept { return module_; }
    Il2CppRuntimeCapabilities Capabilities() const noexcept {
        return static_cast<Il2CppRuntimeCapabilities>(capabilities_.load(std::memory_order_acquire));
    }
    const Il2CppRuntimeExports& Exports() const noexcept { return exports_; }

    Il2CppDomain* GetDomain() const noexcept;

    Il2CppRuntimeStatus FindClass(
        const char* namespaceName,
        const char* className,
        Il2CppClass** outClass,
        const char* assemblyHint = nullptr,
        bool strictAssemblyHint = false) const noexcept;

    // Engine modules can move between Unity versions. Prefer the known
    // assembly, then search the remaining images for this exact type.
    Il2CppClass* FindUnityClass(const char* name, const char* assembly = "UnityEngine.CoreModule",
                               const char* ns = "UnityEngine") const noexcept {
        Il2CppClass* result = nullptr;
        FindClass(ns, name, &result, assembly);
        return result;
    }

    Il2CppRuntimeStatus FindField(
        Il2CppClass* klass,
        const char* fieldName,
        FieldInfo** outField,
        bool walkParents = true) const noexcept;

    Il2CppRuntimeStatus FindMethod(
        Il2CppClass* klass,
        const char* methodName,
        int argCount,
        const MethodInfo** outMethod,
        bool walkParents = true) const noexcept;

    Il2CppRuntimeStatus IsSubclassOf(
        Il2CppClass* candidate,
        Il2CppClass* baseClass,
        bool* outIsSubclass) const noexcept;

    Il2CppRuntimeStatus ResolveUnityObjectCachedPtrOffset(size_t* outOffset) noexcept;
    size_t CachedPtrOffset() const noexcept { return cachedPtrOffset_; }
    Il2CppClass* UnityObjectClass() const noexcept { return unityObjectClass_; }

    Il2CppRuntimeStatus TryReadCachedNativePtr(
        Il2CppObject* object,
        void** outNativePtr) noexcept;

    // A missing type must never silently turn a typed read into an untyped read.
    Il2CppRuntimeStatus TryReadTypedNativePtr(
        Il2CppObject* object, Il2CppClass* requiredClass, void** outNativePtr) noexcept;

    Il2CppRuntimeStatus IsUnityObjectAlive(
        Il2CppObject* object,
        bool* outAlive) noexcept;

    Il2CppRuntimeStatus ReadFieldValue(
        Il2CppObject* object,
        FieldInfo* field,
        void* outBuffer) const noexcept;

    Il2CppRuntimeStatus WriteFieldValue(
        Il2CppObject* object,
        FieldInfo* field,
        void* inBuffer) const noexcept;

    Il2CppRuntimeStatus ReadStaticFieldValue(
        FieldInfo* field,
        void* outBuffer) const noexcept;

    Il2CppRuntimeStatus WriteStaticFieldValue(
        FieldInfo* field,
        void* inBuffer) const noexcept;

    Il2CppRuntimeStatus InvokeMethod(
        const MethodInfo* method,
        void* instance,
        void** params,
        Il2CppObject** outResult,
        std::string* outExceptionText = nullptr) const noexcept;

    Il2CppRuntimeStatus FormatException(
        const Il2CppException* exception,
        std::string* outText) const noexcept;

    Il2CppRuntimeStatus ReadStringUtf16(
        Il2CppString* str,
        std::wstring* outText) const noexcept;

    Il2CppRuntimeStatus CreateGcHandle(
        Il2CppObject* object,
        Il2CppGcHandleKind kind,
        Il2CppGcHandle* outHandle) const noexcept;

    Il2CppRuntimeStatus GetGcHandleTarget(
        Il2CppGcHandle handle,
        Il2CppObject** outObject) const noexcept;

    Il2CppRuntimeStatus FreeGcHandle(Il2CppGcHandle handle) const noexcept;

    Il2CppThread* CurrentThread() const noexcept;
    Il2CppThread* AttachThread(Il2CppDomain* domain) const noexcept;
    void DetachThread(Il2CppThread* thread) const noexcept;

private:
    Il2CppRuntimeStatus ReadNativePtr(
        Il2CppObject* object, Il2CppClass* requiredClass, void** outNativePtr) noexcept;
    static bool AssemblyNameMatches(const char* imageName, const char* hint) noexcept;
    void RecomputeCapabilities() noexcept;

    HMODULE module_ = nullptr;
    Il2CppRuntimeExports exports_{};
    std::atomic<uint32_t> capabilities_{0u};
    mutable std::mutex stateMutex_{};
    Il2CppClass* unityObjectClass_ = nullptr;
    size_t cachedPtrOffset_ = 0u;
    std::atomic<bool> cachedPtrResolved_{false};
};

// Attaches the current native thread to the IL2CPP domain only if it is not already attached.
// Never detaches a thread that was already attached by Unity.
class ScopedIl2CppThread final {
public:
    explicit ScopedIl2CppThread(const Il2CppRuntimeApi& api) noexcept;
    ~ScopedIl2CppThread() noexcept;

    ScopedIl2CppThread(const ScopedIl2CppThread&) = delete;
    ScopedIl2CppThread& operator=(const ScopedIl2CppThread&) = delete;
    ScopedIl2CppThread(ScopedIl2CppThread&& other) noexcept;
    ScopedIl2CppThread& operator=(ScopedIl2CppThread&& other) noexcept;

    bool IsAttached() const noexcept { return thread_ != nullptr; }
    bool AttachedByScope() const noexcept { return attachedByScope_; }
    Il2CppThread* Thread() const noexcept { return thread_; }
    void Release() noexcept;

private:
    const Il2CppRuntimeApi* api_ = nullptr;
    Il2CppThread* thread_ = nullptr;
    bool attachedByScope_ = false;
};

class ScopedIl2CppGcHandle final {
public:
    ScopedIl2CppGcHandle() = default;
    ScopedIl2CppGcHandle(
        const Il2CppRuntimeApi& api,
        Il2CppObject* object,
        Il2CppGcHandleKind kind = Il2CppGcHandleKind::Strong) noexcept;
    ~ScopedIl2CppGcHandle() noexcept;

    ScopedIl2CppGcHandle(const ScopedIl2CppGcHandle&) = delete;
    ScopedIl2CppGcHandle& operator=(const ScopedIl2CppGcHandle&) = delete;
    ScopedIl2CppGcHandle(ScopedIl2CppGcHandle&& other) noexcept;
    ScopedIl2CppGcHandle& operator=(ScopedIl2CppGcHandle&& other) noexcept;

    bool IsValid() const noexcept { return api_ != nullptr && handle_ != 0u; }
    Il2CppGcHandle Handle() const noexcept { return handle_; }
    Il2CppRuntimeStatus LastStatus() const noexcept { return lastStatus_; }
    Il2CppObject* Target() const noexcept;
    void Release() noexcept;

private:
    const Il2CppRuntimeApi* api_ = nullptr;
    Il2CppGcHandle handle_ = 0u;
    Il2CppRuntimeStatus lastStatus_ = Il2CppRuntimeStatus::NotInitialized;
};

} // namespace ugevr::il2cpp

// C ABI boundary for managed / cross-DLL callers.
struct UgevrIl2CppRuntimeHandle;

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_CreateForModule(
    void* moduleHandle,
    UgevrIl2CppRuntimeHandle** outHandle);

UGEVR_IL2CPP_RUNTIME_API void __cdecl UgevrIl2CppRuntime_Destroy(
    UgevrIl2CppRuntimeHandle* handle);

UGEVR_IL2CPP_RUNTIME_API uint32_t __cdecl UgevrIl2CppRuntime_GetCapabilities(
    const UgevrIl2CppRuntimeHandle* handle);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_ResolveCachedPtrOffset(
    UgevrIl2CppRuntimeHandle* handle,
    uint32_t* outOffset);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FindClass(
    const UgevrIl2CppRuntimeHandle* handle,
    const char* namespaceName,
    const char* className,
    const char* assemblyHint,
    int32_t strictAssemblyHint,
    void** outClass);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FindField(
    const UgevrIl2CppRuntimeHandle* handle,
    void* klass,
    const char* fieldName,
    int32_t walkParents,
    void** outField);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FindMethod(
    const UgevrIl2CppRuntimeHandle* handle,
    void* klass,
    const char* methodName,
    int32_t argCount,
    int32_t walkParents,
    void** outMethod);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_TryReadCachedNativePtr(
    UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    void** outNativePtr);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_ReadFieldBytes(
    const UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    void* fieldInfo,
    void* outBuffer,
    uint32_t bufferSize);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_WriteFieldBytes(
    const UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    void* fieldInfo,
    const void* inBuffer,
    uint32_t bufferSize);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_InvokeNoArgs(
    const UgevrIl2CppRuntimeHandle* handle,
    void* methodInfo,
    void* instance,
    void** outResult,
    char* exceptionBuffer,
    int32_t exceptionBufferSize);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_CreateGcHandle(
    const UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    int32_t kind,
    uint32_t* outGcHandle);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_GetGcHandleTarget(
    const UgevrIl2CppRuntimeHandle* handle,
    uint32_t gcHandle,
    void** outObject);

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FreeGcHandle(
    const UgevrIl2CppRuntimeHandle* handle,
    uint32_t gcHandle);

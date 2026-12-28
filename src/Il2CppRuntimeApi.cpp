#include "Il2CppRuntimeApi.h"

#include <algorithm>
#include <cctype>
#include <cstring>
#include <new>

namespace ugevr::il2cpp {
namespace {

template <typename FnPtr>
void ResolveProc(HMODULE module, const char* name, FnPtr& outFn) noexcept {
    outFn = reinterpret_cast<FnPtr>(GetProcAddress(module, name));
}

size_t StripDllSuffixLength(const char* text) noexcept {
    if (!text) return 0u;
    const size_t len = std::strlen(text);
    if (len >= 4u) {
        const char* tail = text + (len - 4u);
        if (tail[0] == '.' &&
            std::tolower(static_cast<unsigned char>(tail[1])) == 'd' &&
            std::tolower(static_cast<unsigned char>(tail[2])) == 'l' &&
            std::tolower(static_cast<unsigned char>(tail[3])) == 'l') {
            return len - 4u;
        }
    }
    return len;
}

Il2CppRuntimeStatus SafeInspectAndReadCachedPtr(
    const Il2CppRuntimeExports& exports,
    Il2CppClass* unityObjectClass,
    size_t cachedPtrOffset,
    Il2CppObject* object,
    void** outNativePtr) noexcept {
    __try {
        Il2CppClass* objClass = exports.object_get_class(object);
        if (!objClass) {
            return Il2CppRuntimeStatus::NotUnityObject;
        }

        bool isUnityObject = (objClass == unityObjectClass);
        if (!isUnityObject) {
            if (exports.class_is_subclass_of) {
                isUnityObject = exports.class_is_subclass_of(objClass, unityObjectClass, false);
            } else if (exports.class_get_parent) {
                Il2CppClass* current = exports.class_get_parent(objClass);
                for (int depth = 0; current && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
                    if (current == unityObjectClass) {
                        isUnityObject = true;
                        break;
                    }
                    Il2CppClass* next = exports.class_get_parent(current);
                    if (next == current) break;
                    current = next;
                }
            } else {
                return Il2CppRuntimeStatus::MissingExport;
            }
        }

        if (!isUnityObject) {
            return Il2CppRuntimeStatus::NotUnityObject;
        }

        const uint8_t* ptrAddress = reinterpret_cast<const uint8_t*>(object) + cachedPtrOffset;
        void* nativePtr = nullptr;
        std::memcpy(&nativePtr, ptrAddress, sizeof(void*));
        *outNativePtr = nativePtr;
        return nativePtr != nullptr ? Il2CppRuntimeStatus::Ok : Il2CppRuntimeStatus::DestroyedObject;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        *outNativePtr = nullptr;
        return Il2CppRuntimeStatus::ReadFault;
    }
}

} // namespace

bool Il2CppRuntimeApi::AssemblyNameMatches(const char* imageName, const char* hint) noexcept {
    if (!imageName || !hint) return false;
    const size_t imageLen = StripDllSuffixLength(imageName);
    const size_t hintLen = StripDllSuffixLength(hint);
    if (imageLen != hintLen || imageLen == 0u) return false;
    for (size_t i = 0u; i < imageLen; ++i) {
        if (std::tolower(static_cast<unsigned char>(imageName[i])) !=
            std::tolower(static_cast<unsigned char>(hint[i]))) {
            return false;
        }
    }
    return true;
}

void Il2CppRuntimeApi::RecomputeCapabilities() noexcept {
    Il2CppRuntimeCapabilities caps = Il2CppRuntimeCapabilities::None;
    if (exports_.domain_get) {
        caps = caps | Il2CppRuntimeCapabilities::Domain;
    }
    if (exports_.domain_get && exports_.domain_get_assemblies && exports_.assembly_get_image) {
        caps = caps | Il2CppRuntimeCapabilities::Assemblies;
    }
    if (HasCapability(caps, Il2CppRuntimeCapabilities::Assemblies) && exports_.class_from_name) {
        caps = caps | Il2CppRuntimeCapabilities::Classes;
    }
    if (exports_.class_get_field_from_name && exports_.field_get_value && exports_.field_set_value) {
        caps = caps | Il2CppRuntimeCapabilities::Fields;
    }
    if (exports_.class_get_field_from_name && exports_.field_static_get_value) {
        caps = caps | Il2CppRuntimeCapabilities::StaticFields;
    }
    if (exports_.class_get_method_from_name) {
        caps = caps | Il2CppRuntimeCapabilities::Methods;
    }
    if (exports_.runtime_invoke) {
        caps = caps | Il2CppRuntimeCapabilities::Invoke;
    }
    if (exports_.domain_get && exports_.thread_current && exports_.thread_attach && exports_.thread_detach) {
        caps = caps | Il2CppRuntimeCapabilities::Threads;
    }
    if (exports_.gchandle_new && exports_.gchandle_get_target && exports_.gchandle_free) {
        caps = caps | Il2CppRuntimeCapabilities::GcHandles;
    }
    if (exports_.gchandle_new_weakref && exports_.gchandle_get_target && exports_.gchandle_free) {
        caps = caps | Il2CppRuntimeCapabilities::WeakGcHandles;
    }
    if (exports_.format_exception) {
        caps = caps | Il2CppRuntimeCapabilities::Exceptions;
    }
    if (exports_.string_chars && exports_.string_length) {
        caps = caps | Il2CppRuntimeCapabilities::Strings;
    }
    if (exports_.class_is_subclass_of || exports_.class_get_parent) {
        caps = caps | Il2CppRuntimeCapabilities::SubclassQuery;
    }
    if (cachedPtrResolved_.load(std::memory_order_acquire) && exports_.object_get_class &&
        HasCapability(caps, Il2CppRuntimeCapabilities::SubclassQuery)) {
        caps = caps | Il2CppRuntimeCapabilities::CachedPtrLiveness;
    }
    capabilities_.store(static_cast<uint32_t>(caps), std::memory_order_release);
}

Il2CppRuntimeStatus Il2CppRuntimeApi::Initialize(HMODULE gameAssemblyModule) noexcept {
    Reset();
    if (!gameAssemblyModule) {
        return Il2CppRuntimeStatus::InvalidArgument;
    }

    module_ = gameAssemblyModule;
    ResolveProc(module_, "il2cpp_domain_get", exports_.domain_get);
    ResolveProc(module_, "il2cpp_domain_get_assemblies", exports_.domain_get_assemblies);
    ResolveProc(module_, "il2cpp_assembly_get_image", exports_.assembly_get_image);
    ResolveProc(module_, "il2cpp_image_get_name", exports_.image_get_name);
    ResolveProc(module_, "il2cpp_class_from_name", exports_.class_from_name);
    ResolveProc(module_, "il2cpp_class_get_name", exports_.class_get_name);
    ResolveProc(module_, "il2cpp_class_get_namespace", exports_.class_get_namespace);
    ResolveProc(module_, "il2cpp_class_get_parent", exports_.class_get_parent);
    ResolveProc(module_, "il2cpp_class_is_subclass_of", exports_.class_is_subclass_of);
    ResolveProc(module_, "il2cpp_class_get_field_from_name", exports_.class_get_field_from_name);
    ResolveProc(module_, "il2cpp_class_get_method_from_name", exports_.class_get_method_from_name);
    ResolveProc(module_, "il2cpp_field_get_offset", exports_.field_get_offset);
    ResolveProc(module_, "il2cpp_field_get_value", exports_.field_get_value);
    ResolveProc(module_, "il2cpp_field_set_value", exports_.field_set_value);
    ResolveProc(module_, "il2cpp_field_static_get_value", exports_.field_static_get_value);
    ResolveProc(module_, "il2cpp_field_static_set_value", exports_.field_static_set_value);
    ResolveProc(module_, "il2cpp_object_get_class", exports_.object_get_class);
    ResolveProc(module_, "il2cpp_runtime_invoke", exports_.runtime_invoke);
    ResolveProc(module_, "il2cpp_thread_current", exports_.thread_current);
    ResolveProc(module_, "il2cpp_thread_attach", exports_.thread_attach);
    ResolveProc(module_, "il2cpp_thread_detach", exports_.thread_detach);
    ResolveProc(module_, "il2cpp_gchandle_new", exports_.gchandle_new);
    ResolveProc(module_, "il2cpp_gchandle_new_weakref", exports_.gchandle_new_weakref);
    ResolveProc(module_, "il2cpp_gchandle_get_target", exports_.gchandle_get_target);
    ResolveProc(module_, "il2cpp_gchandle_free", exports_.gchandle_free);
    ResolveProc(module_, "il2cpp_format_exception", exports_.format_exception);
    ResolveProc(module_, "il2cpp_string_chars", exports_.string_chars);
    ResolveProc(module_, "il2cpp_string_length", exports_.string_length);
    ResolveProc(module_, "il2cpp_resolve_icall", exports_.resolve_icall);
    ResolveProc(module_, "il2cpp_string_new", exports_.string_new);
    ResolveProc(module_, "il2cpp_array_new", exports_.array_new);
    ResolveProc(module_, "il2cpp_array_length", exports_.array_length);
    ResolveProc(module_, "il2cpp_object_new", exports_.object_new);
    ResolveProc(module_, "il2cpp_class_get_type", exports_.class_get_type);
    ResolveProc(module_, "il2cpp_type_get_object", exports_.type_get_object);

    RecomputeCapabilities();

    if (!exports_.domain_get) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    // Best-effort initial probe of UnityEngine.Object.m_CachedPtr; caller can retry later
    // if domain assemblies have not finished loading yet.
    size_t offset = 0u;
    (void)ResolveUnityObjectCachedPtrOffset(&offset);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::InitializeLoadedGameAssembly() noexcept {
    HMODULE mod = GetModuleHandleW(L"GameAssembly.dll");
    if (!mod) {
        return Il2CppRuntimeStatus::NotFound;
    }
    return Initialize(mod);
}

void Il2CppRuntimeApi::Reset() noexcept {
    std::lock_guard<std::mutex> lock(stateMutex_);
    module_ = nullptr;
    exports_ = {};
    capabilities_.store(0u, std::memory_order_release);
    unityObjectClass_ = nullptr;
    cachedPtrOffset_ = 0u;
    cachedPtrResolved_.store(false, std::memory_order_release);
}

Il2CppDomain* Il2CppRuntimeApi::GetDomain() const noexcept {
    if (!module_ || !exports_.domain_get) return nullptr;
    return exports_.domain_get();
}

Il2CppRuntimeStatus Il2CppRuntimeApi::FindClass(
    const char* namespaceName,
    const char* className,
    Il2CppClass** outClass,
    const char* assemblyHint,
    bool strictAssemblyHint) const noexcept {
    if (!outClass) return Il2CppRuntimeStatus::InvalidArgument;
    *outClass = nullptr;
    if (!className || className[0] == '\0') return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!HasCapability(Capabilities(), Il2CppRuntimeCapabilities::Classes)) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    Il2CppDomain* domain = exports_.domain_get();
    if (!domain) return Il2CppRuntimeStatus::MissingDomain;

    size_t assemblyCount = 0u;
    const Il2CppAssembly** assemblies = exports_.domain_get_assemblies(domain, &assemblyCount);
    if (!assemblies || assemblyCount == 0u) return Il2CppRuntimeStatus::NotFound;

    const char* ns = namespaceName ? namespaceName : "";
    const bool hasHint = assemblyHint && assemblyHint[0] != '\0';

    if (hasHint && exports_.image_get_name) {
        for (size_t i = 0u; i < assemblyCount; ++i) {
            if (!assemblies[i]) continue;
            const Il2CppImage* image = exports_.assembly_get_image(assemblies[i]);
            if (!image) continue;
            const char* imageName = exports_.image_get_name(image);
            if (!AssemblyNameMatches(imageName, assemblyHint)) continue;
            Il2CppClass* found = exports_.class_from_name(image, ns, className);
            if (found) {
                *outClass = found;
                return Il2CppRuntimeStatus::Ok;
            }
        }
        if (strictAssemblyHint) {
            return Il2CppRuntimeStatus::NotFound;
        }
    } else if (hasHint && strictAssemblyHint) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    for (size_t i = 0u; i < assemblyCount; ++i) {
        if (!assemblies[i]) continue;
        const Il2CppImage* image = exports_.assembly_get_image(assemblies[i]);
        if (!image) continue;
        if (hasHint && exports_.image_get_name &&
            AssemblyNameMatches(exports_.image_get_name(image), assemblyHint)) {
            continue;
        }
        Il2CppClass* found = exports_.class_from_name(image, ns, className);
        if (found) {
            *outClass = found;
            return Il2CppRuntimeStatus::Ok;
        }
    }

    return Il2CppRuntimeStatus::NotFound;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::FindField(
    Il2CppClass* klass,
    const char* fieldName,
    FieldInfo** outField,
    bool walkParents) const noexcept {
    if (!outField) return Il2CppRuntimeStatus::InvalidArgument;
    *outField = nullptr;
    if (!klass || !fieldName || fieldName[0] == '\0') return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.class_get_field_from_name) return Il2CppRuntimeStatus::MissingExport;

    Il2CppClass* current = klass;
    for (int depth = 0; current && depth < kMaxInheritanceDepth; ++depth) {
        FieldInfo* field = exports_.class_get_field_from_name(current, fieldName);
        if (field) {
            *outField = field;
            return Il2CppRuntimeStatus::Ok;
        }
        if (!walkParents || !exports_.class_get_parent) break;
        Il2CppClass* parent = exports_.class_get_parent(current);
        if (parent == current) break;
        current = parent;
    }

    return Il2CppRuntimeStatus::NotFound;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::FindMethod(
    Il2CppClass* klass,
    const char* methodName,
    int argCount,
    const MethodInfo** outMethod,
    bool walkParents) const noexcept {
    if (!outMethod) return Il2CppRuntimeStatus::InvalidArgument;
    *outMethod = nullptr;
    if (!klass || !methodName || methodName[0] == '\0' || argCount < -1) {
        return Il2CppRuntimeStatus::InvalidArgument;
    }
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.class_get_method_from_name) return Il2CppRuntimeStatus::MissingExport;

    Il2CppClass* current = klass;
    for (int depth = 0; current && depth < kMaxInheritanceDepth; ++depth) {
        const MethodInfo* method = exports_.class_get_method_from_name(current, methodName, argCount);
        if (method) {
            *outMethod = method;
            return Il2CppRuntimeStatus::Ok;
        }
        if (!walkParents || !exports_.class_get_parent) break;
        Il2CppClass* parent = exports_.class_get_parent(current);
        if (parent == current) break;
        current = parent;
    }

    return Il2CppRuntimeStatus::NotFound;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::IsSubclassOf(
    Il2CppClass* candidate,
    Il2CppClass* baseClass,
    bool* outIsSubclass) const noexcept {
    if (!outIsSubclass) return Il2CppRuntimeStatus::InvalidArgument;
    *outIsSubclass = false;
    if (!candidate || !baseClass) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;

    if (candidate == baseClass) {
        *outIsSubclass = true;
        return Il2CppRuntimeStatus::Ok;
    }

    if (exports_.class_is_subclass_of) {
        *outIsSubclass = exports_.class_is_subclass_of(candidate, baseClass, false);
        return Il2CppRuntimeStatus::Ok;
    }

    if (!exports_.class_get_parent) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    Il2CppClass* current = exports_.class_get_parent(candidate);
    for (int depth = 0; current && depth < kMaxInheritanceDepth; ++depth) {
        if (current == baseClass) {
            *outIsSubclass = true;
            return Il2CppRuntimeStatus::Ok;
        }
        Il2CppClass* next = exports_.class_get_parent(current);
        if (next == current) break;
        current = next;
    }

    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::ResolveUnityObjectCachedPtrOffset(size_t* outOffset) noexcept {
    if (!outOffset) return Il2CppRuntimeStatus::InvalidArgument;
    *outOffset = 0u;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (cachedPtrResolved_.load(std::memory_order_acquire)) {
        *outOffset = cachedPtrOffset_;
        return Il2CppRuntimeStatus::Ok;
    }

    std::lock_guard<std::mutex> lock(stateMutex_);
    if (cachedPtrResolved_.load(std::memory_order_relaxed)) {
        *outOffset = cachedPtrOffset_;
        return Il2CppRuntimeStatus::Ok;
    }
    if (!exports_.class_get_field_from_name || !exports_.field_get_offset) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    Il2CppClass* objClass = nullptr;
    const Il2CppRuntimeStatus classStatus = FindClass(
        "UnityEngine",
        "Object",
        &objClass,
        "UnityEngine.CoreModule",
        false);
    if (classStatus != Il2CppRuntimeStatus::Ok) {
        return classStatus;
    }

    FieldInfo* cachedPtrField = nullptr;
    const Il2CppRuntimeStatus fieldStatus = FindField(objClass, "m_CachedPtr", &cachedPtrField, false);
    if (fieldStatus != Il2CppRuntimeStatus::Ok) {
        return fieldStatus;
    }

    const size_t offset = exports_.field_get_offset(cachedPtrField);
    if (offset < kMinCachedPtrOffset ||
        offset > kMaxCachedPtrOffset ||
        (offset % alignof(void*)) != 0u) {
        return Il2CppRuntimeStatus::InvalidFieldOffset;
    }

    unityObjectClass_ = objClass;
    cachedPtrOffset_ = offset;
    cachedPtrResolved_.store(true, std::memory_order_release);
    RecomputeCapabilities();

    *outOffset = cachedPtrOffset_;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::TryReadCachedNativePtr(
    Il2CppObject* object,
    void** outNativePtr) noexcept {
    if (!outNativePtr) return Il2CppRuntimeStatus::InvalidArgument;
    *outNativePtr = nullptr;
    if (!object) return Il2CppRuntimeStatus::DestroyedObject;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.object_get_class) return Il2CppRuntimeStatus::MissingExport;

    if (!cachedPtrResolved_.load(std::memory_order_acquire)) {
        size_t offset = 0u;
        const Il2CppRuntimeStatus resolveStatus = ResolveUnityObjectCachedPtrOffset(&offset);
        if (resolveStatus != Il2CppRuntimeStatus::Ok) {
            return resolveStatus;
        }
    }

    return SafeInspectAndReadCachedPtr(
        exports_,
        unityObjectClass_,
        cachedPtrOffset_,
        object,
        outNativePtr);
}

Il2CppRuntimeStatus Il2CppRuntimeApi::IsUnityObjectAlive(
    Il2CppObject* object,
    bool* outAlive) noexcept {
    if (!outAlive) return Il2CppRuntimeStatus::InvalidArgument;
    *outAlive = false;
    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus status = TryReadCachedNativePtr(object, &nativePtr);
    if (status == Il2CppRuntimeStatus::Ok) {
        *outAlive = (nativePtr != nullptr);
        return Il2CppRuntimeStatus::Ok;
    }
    if (status == Il2CppRuntimeStatus::DestroyedObject) {
        *outAlive = false;
        return Il2CppRuntimeStatus::Ok;
    }
    return status;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::ReadFieldValue(
    Il2CppObject* object,
    FieldInfo* field,
    void* outBuffer) const noexcept {
    if (!object || !field || !outBuffer) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.field_get_value) return Il2CppRuntimeStatus::MissingExport;
    exports_.field_get_value(object, field, outBuffer);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::WriteFieldValue(
    Il2CppObject* object,
    FieldInfo* field,
    void* inBuffer) const noexcept {
    if (!object || !field || !inBuffer) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.field_set_value) return Il2CppRuntimeStatus::MissingExport;
    exports_.field_set_value(object, field, inBuffer);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::ReadStaticFieldValue(
    FieldInfo* field,
    void* outBuffer) const noexcept {
    if (!field || !outBuffer) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.field_static_get_value) return Il2CppRuntimeStatus::MissingExport;
    exports_.field_static_get_value(field, outBuffer);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::WriteStaticFieldValue(
    FieldInfo* field,
    void* inBuffer) const noexcept {
    if (!field || !inBuffer) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.field_static_set_value) return Il2CppRuntimeStatus::MissingExport;
    exports_.field_static_set_value(field, inBuffer);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::InvokeMethod(
    const MethodInfo* method,
    void* instance,
    void** params,
    Il2CppObject** outResult,
    std::string* outExceptionText) const noexcept {
    if (outResult) *outResult = nullptr;
    if (outExceptionText) outExceptionText->clear();
    if (!method) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.runtime_invoke) return Il2CppRuntimeStatus::MissingExport;

    Il2CppException* exception = nullptr;
    Il2CppObject* result = exports_.runtime_invoke(method, instance, params, &exception);
    if (exception) {
        if (outExceptionText) {
            (void)FormatException(exception, outExceptionText);
        }
        return Il2CppRuntimeStatus::ManagedException;
    }

    if (outResult) *outResult = result;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::FormatException(
    const Il2CppException* exception,
    std::string* outText) const noexcept {
    if (!exception || !outText) return Il2CppRuntimeStatus::InvalidArgument;
    outText->clear();
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;

    try {
        if (exports_.format_exception) {
            char buffer[1024]{};
            exports_.format_exception(exception, buffer, static_cast<int>(sizeof(buffer)));
            buffer[sizeof(buffer) - 1] = '\0';
            if (buffer[0] != '\0') {
                *outText = buffer;
                return Il2CppRuntimeStatus::Ok;
            }
        }

        if (exports_.object_get_class && exports_.class_get_name) {
            auto* exObject = const_cast<Il2CppObject*>(reinterpret_cast<const Il2CppObject*>(exception));
            Il2CppClass* exClass = exports_.object_get_class(exObject);
            if (exClass) {
                const char* ns = exports_.class_get_namespace ? exports_.class_get_namespace(exClass) : nullptr;
                const char* name = exports_.class_get_name(exClass);
                if (name && name[0] != '\0') {
                    if (ns && ns[0] != '\0') {
                        *outText = std::string(ns) + "." + name;
                    } else {
                        *outText = name;
                    }
                    return Il2CppRuntimeStatus::Ok;
                }
            }
        }

        *outText = "ManagedException";
        return Il2CppRuntimeStatus::Ok;
    } catch (...) {
        return Il2CppRuntimeStatus::BufferTooSmall;
    }
}

Il2CppRuntimeStatus Il2CppRuntimeApi::ReadStringUtf16(
    Il2CppString* str,
    std::wstring* outText) const noexcept {
    if (!outText) return Il2CppRuntimeStatus::InvalidArgument;
    outText->clear();
    if (!str) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.string_chars || !exports_.string_length) return Il2CppRuntimeStatus::MissingExport;

    const int32_t len = exports_.string_length(str);
    if (len < 0) return Il2CppRuntimeStatus::InvalidArgument;
    if (len == 0) return Il2CppRuntimeStatus::Ok;

    const wchar_t* chars = exports_.string_chars(str);
    if (!chars) return Il2CppRuntimeStatus::InvalidArgument;

    try {
        outText->assign(chars, static_cast<size_t>(len));
        return Il2CppRuntimeStatus::Ok;
    } catch (...) {
        return Il2CppRuntimeStatus::BufferTooSmall;
    }
}

Il2CppRuntimeStatus Il2CppRuntimeApi::CreateGcHandle(
    Il2CppObject* object,
    Il2CppGcHandleKind kind,
    Il2CppGcHandle* outHandle) const noexcept {
    if (!outHandle) return Il2CppRuntimeStatus::InvalidArgument;
    *outHandle = 0u;
    if (!object) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;

    Il2CppGcHandle handle = 0u;
    switch (kind) {
        case Il2CppGcHandleKind::Strong:
            if (!exports_.gchandle_new) return Il2CppRuntimeStatus::MissingExport;
            handle = exports_.gchandle_new(object, false);
            break;
        case Il2CppGcHandleKind::Pinned:
            if (!exports_.gchandle_new) return Il2CppRuntimeStatus::MissingExport;
            handle = exports_.gchandle_new(object, true);
            break;
        case Il2CppGcHandleKind::Weak:
            if (!exports_.gchandle_new_weakref) return Il2CppRuntimeStatus::MissingExport;
            handle = exports_.gchandle_new_weakref(object, false);
            break;
        default:
            return Il2CppRuntimeStatus::InvalidArgument;
    }

    if (handle == 0u) {
        return Il2CppRuntimeStatus::NotFound;
    }
    *outHandle = handle;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::GetGcHandleTarget(
    Il2CppGcHandle handle,
    Il2CppObject** outObject) const noexcept {
    if (!outObject) return Il2CppRuntimeStatus::InvalidArgument;
    *outObject = nullptr;
    if (handle == 0u) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.gchandle_get_target) return Il2CppRuntimeStatus::MissingExport;
    *outObject = exports_.gchandle_get_target(handle);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRuntimeApi::FreeGcHandle(Il2CppGcHandle handle) const noexcept {
    if (handle == 0u) return Il2CppRuntimeStatus::InvalidArgument;
    if (!module_) return Il2CppRuntimeStatus::NotInitialized;
    if (!exports_.gchandle_free) return Il2CppRuntimeStatus::MissingExport;
    exports_.gchandle_free(handle);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppThread* Il2CppRuntimeApi::CurrentThread() const noexcept {
    if (!module_ || !exports_.thread_current) return nullptr;
    return exports_.thread_current();
}

Il2CppThread* Il2CppRuntimeApi::AttachThread(Il2CppDomain* domain) const noexcept {
    if (!module_ || !domain || !exports_.thread_attach) return nullptr;
    return exports_.thread_attach(domain);
}

void Il2CppRuntimeApi::DetachThread(Il2CppThread* thread) const noexcept {
    if (!module_ || !thread || !exports_.thread_detach) return;
    exports_.thread_detach(thread);
}

ScopedIl2CppThread::ScopedIl2CppThread(const Il2CppRuntimeApi& api) noexcept
    : api_(&api) {
    if (!HasCapability(api.Capabilities(), Il2CppRuntimeCapabilities::Threads)) {
        return;
    }
    Il2CppThread* existing = api.CurrentThread();
    if (existing) {
        thread_ = existing;
        attachedByScope_ = false;
        return;
    }
    Il2CppDomain* domain = api.GetDomain();
    if (!domain) return;
    Il2CppThread* attached = api.AttachThread(domain);
    if (attached) {
        thread_ = attached;
        attachedByScope_ = true;
    }
}

ScopedIl2CppThread::~ScopedIl2CppThread() noexcept {
    Release();
}

ScopedIl2CppThread::ScopedIl2CppThread(ScopedIl2CppThread&& other) noexcept
    : api_(other.api_),
      thread_(other.thread_),
      attachedByScope_(other.attachedByScope_) {
    other.api_ = nullptr;
    other.thread_ = nullptr;
    other.attachedByScope_ = false;
}

ScopedIl2CppThread& ScopedIl2CppThread::operator=(ScopedIl2CppThread&& other) noexcept {
    if (this != &other) {
        Release();
        api_ = other.api_;
        thread_ = other.thread_;
        attachedByScope_ = other.attachedByScope_;
        other.api_ = nullptr;
        other.thread_ = nullptr;
        other.attachedByScope_ = false;
    }
    return *this;
}

void ScopedIl2CppThread::Release() noexcept {
    if (api_ && thread_ && attachedByScope_) {
        api_->DetachThread(thread_);
    }
    api_ = nullptr;
    thread_ = nullptr;
    attachedByScope_ = false;
}

ScopedIl2CppGcHandle::ScopedIl2CppGcHandle(
    const Il2CppRuntimeApi& api,
    Il2CppObject* object,
    Il2CppGcHandleKind kind) noexcept
    : api_(&api) {
    lastStatus_ = api.CreateGcHandle(object, kind, &handle_);
    if (lastStatus_ != Il2CppRuntimeStatus::Ok) {
        api_ = nullptr;
        handle_ = 0u;
    }
}

ScopedIl2CppGcHandle::~ScopedIl2CppGcHandle() noexcept {
    Release();
}

ScopedIl2CppGcHandle::ScopedIl2CppGcHandle(ScopedIl2CppGcHandle&& other) noexcept
    : api_(other.api_),
      handle_(other.handle_),
      lastStatus_(other.lastStatus_) {
    other.api_ = nullptr;
    other.handle_ = 0u;
    other.lastStatus_ = Il2CppRuntimeStatus::NotInitialized;
}

ScopedIl2CppGcHandle& ScopedIl2CppGcHandle::operator=(ScopedIl2CppGcHandle&& other) noexcept {
    if (this != &other) {
        Release();
        api_ = other.api_;
        handle_ = other.handle_;
        lastStatus_ = other.lastStatus_;
        other.api_ = nullptr;
        other.handle_ = 0u;
        other.lastStatus_ = Il2CppRuntimeStatus::NotInitialized;
    }
    return *this;
}

Il2CppObject* ScopedIl2CppGcHandle::Target() const noexcept {
    if (!IsValid()) return nullptr;
    Il2CppObject* obj = nullptr;
    if (api_->GetGcHandleTarget(handle_, &obj) != Il2CppRuntimeStatus::Ok) {
        return nullptr;
    }
    return obj;
}

void ScopedIl2CppGcHandle::Release() noexcept {
    if (api_ && handle_ != 0u) {
        (void)api_->FreeGcHandle(handle_);
    }
    api_ = nullptr;
    handle_ = 0u;
}

} // namespace ugevr::il2cpp

struct UgevrIl2CppRuntimeHandle {
    ugevr::il2cpp::Il2CppRuntimeApi api;
};

using ugevr::il2cpp::FieldInfo;
using ugevr::il2cpp::Il2CppClass;
using ugevr::il2cpp::Il2CppGcHandleKind;
using ugevr::il2cpp::Il2CppObject;
using ugevr::il2cpp::Il2CppRuntimeStatus;
using ugevr::il2cpp::MethodInfo;

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_CreateForModule(
    void* moduleHandle,
    UgevrIl2CppRuntimeHandle** outHandle) {
    if (!outHandle) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    *outHandle = nullptr;
    auto* handle = new (std::nothrow) UgevrIl2CppRuntimeHandle();
    if (!handle) return static_cast<int32_t>(Il2CppRuntimeStatus::NotInitialized);

    const Il2CppRuntimeStatus status = moduleHandle
        ? handle->api.Initialize(static_cast<HMODULE>(moduleHandle))
        : handle->api.InitializeLoadedGameAssembly();
    if (status != Il2CppRuntimeStatus::Ok) {
        delete handle;
        return static_cast<int32_t>(status);
    }

    *outHandle = handle;
    return static_cast<int32_t>(Il2CppRuntimeStatus::Ok);
}

UGEVR_IL2CPP_RUNTIME_API void __cdecl UgevrIl2CppRuntime_Destroy(
    UgevrIl2CppRuntimeHandle* handle) {
    delete handle;
}

UGEVR_IL2CPP_RUNTIME_API uint32_t __cdecl UgevrIl2CppRuntime_GetCapabilities(
    const UgevrIl2CppRuntimeHandle* handle) {
    if (!handle) return 0u;
    return static_cast<uint32_t>(handle->api.Capabilities());
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_ResolveCachedPtrOffset(
    UgevrIl2CppRuntimeHandle* handle,
    uint32_t* outOffset) {
    if (!handle || !outOffset) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    *outOffset = 0u;
    size_t offset = 0u;
    const Il2CppRuntimeStatus status = handle->api.ResolveUnityObjectCachedPtrOffset(&offset);
    if (status == Il2CppRuntimeStatus::Ok) {
        *outOffset = static_cast<uint32_t>(offset);
    }
    return static_cast<int32_t>(status);
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FindClass(
    const UgevrIl2CppRuntimeHandle* handle,
    const char* namespaceName,
    const char* className,
    const char* assemblyHint,
    int32_t strictAssemblyHint,
    void** outClass) {
    if (!handle || !outClass) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    Il2CppClass* klass = nullptr;
    const Il2CppRuntimeStatus status = handle->api.FindClass(
        namespaceName,
        className,
        &klass,
        assemblyHint,
        strictAssemblyHint != 0);
    *outClass = klass;
    return static_cast<int32_t>(status);
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FindField(
    const UgevrIl2CppRuntimeHandle* handle,
    void* klass,
    const char* fieldName,
    int32_t walkParents,
    void** outField) {
    if (!handle || !outField) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    FieldInfo* field = nullptr;
    const Il2CppRuntimeStatus status = handle->api.FindField(
        static_cast<Il2CppClass*>(klass),
        fieldName,
        &field,
        walkParents != 0);
    *outField = field;
    return static_cast<int32_t>(status);
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FindMethod(
    const UgevrIl2CppRuntimeHandle* handle,
    void* klass,
    const char* methodName,
    int32_t argCount,
    int32_t walkParents,
    void** outMethod) {
    if (!handle || !outMethod) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    const MethodInfo* method = nullptr;
    const Il2CppRuntimeStatus status = handle->api.FindMethod(
        static_cast<Il2CppClass*>(klass),
        methodName,
        argCount,
        &method,
        walkParents != 0);
    *outMethod = const_cast<MethodInfo*>(method);
    return static_cast<int32_t>(status);
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_TryReadCachedNativePtr(
    UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    void** outNativePtr) {
    if (!handle || !outNativePtr) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    return static_cast<int32_t>(handle->api.TryReadCachedNativePtr(
        static_cast<Il2CppObject*>(il2CppObject),
        outNativePtr));
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_ReadFieldBytes(
    const UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    void* fieldInfo,
    void* outBuffer,
    uint32_t bufferSize) {
    if (!handle || !outBuffer || bufferSize == 0u) {
        return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    }
    return static_cast<int32_t>(handle->api.ReadFieldValue(
        static_cast<Il2CppObject*>(il2CppObject),
        static_cast<FieldInfo*>(fieldInfo),
        outBuffer));
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_WriteFieldBytes(
    const UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    void* fieldInfo,
    const void* inBuffer,
    uint32_t bufferSize) {
    if (!handle || !inBuffer || bufferSize == 0u) {
        return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    }
    return static_cast<int32_t>(handle->api.WriteFieldValue(
        static_cast<Il2CppObject*>(il2CppObject),
        static_cast<FieldInfo*>(fieldInfo),
        const_cast<void*>(inBuffer)));
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_InvokeNoArgs(
    const UgevrIl2CppRuntimeHandle* handle,
    void* methodInfo,
    void* instance,
    void** outResult,
    char* exceptionBuffer,
    int32_t exceptionBufferSize) {
    if (!handle) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    if (exceptionBuffer && exceptionBufferSize > 0) {
        exceptionBuffer[0] = '\0';
    }
    try {
        Il2CppObject* result = nullptr;
        std::string exText;
        const Il2CppRuntimeStatus status = handle->api.InvokeMethod(
            static_cast<const MethodInfo*>(methodInfo),
            instance,
            nullptr,
            &result,
            exceptionBuffer && exceptionBufferSize > 0 ? &exText : nullptr);
        if (outResult) *outResult = result;
        if (status == Il2CppRuntimeStatus::ManagedException &&
            exceptionBuffer && exceptionBufferSize > 0) {
            const size_t copyLen = std::min<size_t>(
                exText.size(),
                static_cast<size_t>(exceptionBufferSize - 1));
            if (copyLen > 0u) {
                std::memcpy(exceptionBuffer, exText.data(), copyLen);
            }
            exceptionBuffer[copyLen] = '\0';
        }
        return static_cast<int32_t>(status);
    } catch (...) {
        return static_cast<int32_t>(Il2CppRuntimeStatus::BufferTooSmall);
    }
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_CreateGcHandle(
    const UgevrIl2CppRuntimeHandle* handle,
    void* il2CppObject,
    int32_t kind,
    uint32_t* outGcHandle) {
    if (!handle || !outGcHandle) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    return static_cast<int32_t>(handle->api.CreateGcHandle(
        static_cast<Il2CppObject*>(il2CppObject),
        static_cast<Il2CppGcHandleKind>(kind),
        outGcHandle));
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_GetGcHandleTarget(
    const UgevrIl2CppRuntimeHandle* handle,
    uint32_t gcHandle,
    void** outObject) {
    if (!handle || !outObject) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    Il2CppObject* obj = nullptr;
    const Il2CppRuntimeStatus status = handle->api.GetGcHandleTarget(gcHandle, &obj);
    *outObject = obj;
    return static_cast<int32_t>(status);
}

UGEVR_IL2CPP_RUNTIME_API int32_t __cdecl UgevrIl2CppRuntime_FreeGcHandle(
    const UgevrIl2CppRuntimeHandle* handle,
    uint32_t gcHandle) {
    if (!handle) return static_cast<int32_t>(Il2CppRuntimeStatus::InvalidArgument);
    return static_cast<int32_t>(handle->api.FreeGcHandle(gcHandle));
}

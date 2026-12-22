#include "Il2CppCameraDiscovery.h"

#include <algorithm>
#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

static_assert(sizeof(void*) == 8u, "Il2CppCameraDiscovery targets Windows x64 IL2CPP.");

template <typename FnPtr>
FnPtr ResolveIcall(void* (*resolver)(const char*), const char* primary, const char* secondary = nullptr) noexcept {
    if (!resolver) return nullptr;
    void* fn = primary ? resolver(primary) : nullptr;
    if (!fn && secondary) fn = resolver(secondary);
    return reinterpret_cast<FnPtr>(fn);
}

inline char ToLowerAscii(char c) noexcept {
    return (c >= 'A' && c <= 'Z') ? static_cast<char>(c | 0x20) : c;
}

struct NameHint {
    const char* text;
    size_t len;
};

template <size_t N>
constexpr NameHint MakeHint(const char (&lit)[N]) noexcept {
    return NameHint{lit, N - 1u};
}

size_t ToLowerAscii64(const char* src, char (&dst)[64]) noexcept {
    if (!src) {
        dst[0] = '\0';
        return 0u;
    }
    size_t len = 0u;
    while (len < 63u && src[len] != '\0') {
        dst[len] = ToLowerAscii(src[len]);
        ++len;
    }
    dst[len] = '\0';
    return len;
}

bool ContainsLower(const char* lower, size_t lowerLen, const NameHint& hint) noexcept {
    if (hint.len == 0u || lowerLen < hint.len) return false;
    const size_t lastStart = lowerLen - hint.len;
    const char first = hint.text[0];
    for (size_t i = 0u; i <= lastStart; ++i) {
        if (lower[i] == first && std::memcmp(lower + i, hint.text, hint.len) == 0) {
            return true;
        }
    }
    return false;
}

bool HasNegativeCameraNameHintLower(const char* lower, size_t lowerLen) noexcept {
    static constexpr NameHint kHints[] = {
        MakeHint("ui"), MakeHint("hud"), MakeHint("minimap"), MakeHint("preview"), MakeHint("portrait"),
        MakeHint("inventory"), MakeHint("overlay"), MakeHint("viewmodel"), MakeHint("weapon"), MakeHint("fpsarms")
    };
    for (const auto& hint : kHints) {
        if (ContainsLower(lower, lowerLen, hint)) return true;
    }
    return false;
}

bool HasViewmodelNameHint(const char* name) noexcept {
    char lower[64];
    const size_t lowerLen = ToLowerAscii64(name, lower);
    if (lowerLen == 0u) return false;
    static constexpr NameHint kHints[] = {
        MakeHint("viewmodel"), MakeHint("weapon"), MakeHint("fpsarms"), MakeHint("hands"), MakeHint("overlay")
    };
    for (const auto& hint : kHints) {
        if (ContainsLower(lower, lowerLen, hint)) return true;
    }
    return false;
}

bool HasPositiveWorldNameHintLower(const char* lower, size_t lowerLen) noexcept {
    static constexpr NameHint kHints[] = {
        MakeHint("main"), MakeHint("player"), MakeHint("world"), MakeHint("gameplay"), MakeHint("scene")
    };
    for (const auto& hint : kHints) {
        if (ContainsLower(lower, lowerLen, hint)) return true;
    }
    return false;
}

bool SafeReadArrayElements(
    const Il2CppArray* array,
    size_t dataOffset,
    uint32_t count,
    Il2CppObject** outElems) noexcept {
    if (!array || !outElems) return false;
    if (count == 0u) return true;
    __try {
        const uint8_t* addr = reinterpret_cast<const uint8_t*>(array) + dataOffset;
        std::memcpy(outElems, addr, static_cast<size_t>(count) * sizeof(void*));
        return true;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        return false;
    }
}

bool SafeReadArrayElement(
    const Il2CppArray* array,
    size_t dataOffset,
    uint32_t index,
    Il2CppObject** outElem) noexcept {
    if (!array || !outElem) return false;
    *outElem = nullptr;
    __try {
        const uint8_t* addr = reinterpret_cast<const uint8_t*>(array) + dataOffset +
                              static_cast<size_t>(index) * sizeof(void*);
        Il2CppObject* value = nullptr;
        std::memcpy(&value, addr, sizeof(void*));
        *outElem = value;
        return true;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        *outElem = nullptr;
        return false;
    }
}

bool SafeZeroArrayElements(
    Il2CppArray* array,
    size_t dataOffset,
    uint32_t count) noexcept {
    if (!array || count == 0u) return true;
    __try {
        uint8_t* addr = reinterpret_cast<uint8_t*>(array) + dataOffset;
        std::memset(addr, 0, static_cast<size_t>(count) * sizeof(void*));
        return true;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        return false;
    }
}

bool SafeCheckCameraSubclass(
    const Il2CppRuntimeExports& exports,
    Il2CppObject* camObj,
    Il2CppClass* cameraClass) noexcept {
    if (!camObj || !cameraClass || !exports.object_get_class) return false;
    __try {
        Il2CppClass* objClass = exports.object_get_class(camObj);
        if (!objClass) return false;
        if (objClass == cameraClass) return true;
        if (exports.class_is_subclass_of) {
            return exports.class_is_subclass_of(objClass, cameraClass, false);
        }
        if (!exports.class_get_parent) return false;
        Il2CppClass* current = exports.class_get_parent(objClass);
        for (int depth = 0; current && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
            if (current == cameraClass) return true;
            Il2CppClass* next = exports.class_get_parent(current);
            if (next == current) break;
            current = next;
        }
        return false;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        return false;
    }
}

void CopyWidePtrToAscii64(const wchar_t* chars, int32_t len, char (&dest)[64]) noexcept {
    if (!chars || len <= 0) {
        dest[0] = '\0';
        return;
    }
    const size_t n = std::min<size_t>(static_cast<size_t>(len), 63u);
    for (size_t i = 0u; i < n; ++i) {
        const wchar_t ch = chars[i];
        dest[i] = (ch >= 32 && ch <= 126) ? static_cast<char>(ch) : '?';
    }
    dest[n] = '\0';
}

} // namespace

Il2CppRuntimeStatus Il2CppCameraDiscovery::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    size_t arrayDataOffset) noexcept {
    Reset();
    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppRuntimeStatus::NotInitialized;
    }
    if (arrayDataOffset < 16u || arrayDataOffset > 128u || (arrayDataOffset % alignof(void*)) != 0u) {
        return Il2CppRuntimeStatus::InvalidArgument;
    }

    HMODULE mod = runtimeApi.Module();
    auto resolver = reinterpret_cast<ResolveIcallFn>(GetProcAddress(mod, "il2cpp_resolve_icall"));
    if (!resolver) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    api_ = &runtimeApi;
    arrayDataOffset_ = arrayDataOffset;
    resolveIcall_ = resolver;
    arrayNew_ = reinterpret_cast<ArrayNewFn>(GetProcAddress(mod, "il2cpp_array_new"));
    arrayLength_ = reinterpret_cast<ArrayLengthFn>(GetProcAddress(mod, "il2cpp_array_length"));

    // Probe direct 2018-2023 icall vs Unity 6000 _Injected marshalled icall.
    void* directDepth = resolver("UnityEngine.Camera::get_depth");
    void* injectedDepth = resolver("UnityEngine.Camera::get_depth_Injected");
    void* directMain = resolver("UnityEngine.Camera::get_main");
    void* injectedMain = resolver("UnityEngine.Camera::get_main_Injected");

    if (!directDepth && !directMain && (injectedDepth || injectedMain)) {
        abiMode_ = Il2CppCameraAbiMode::Marshalled6000;
    } else {
        abiMode_ = Il2CppCameraAbiMode::Direct2018To2023;
    }

    getAllCamerasCount_ = ResolveIcall<GetAllCamerasCountFn>(
        resolver, "UnityEngine.Camera::GetAllCamerasCount");
    getAllCamerasImpl_ = ResolveIcall<GetAllCamerasImplFn>(
        resolver, "UnityEngine.Camera::GetAllCamerasImpl");

    if (abiMode_ == Il2CppCameraAbiMode::Marshalled6000) {
        getMain_ = ResolveIcall<GetMainFn>(resolver, "UnityEngine.Camera::get_main_Injected", "UnityEngine.Camera::get_main");
        getDepth_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_depth_Injected");
        getOrthographic_ = ResolveIcall<GetBoolByteFn>(resolver, "UnityEngine.Camera::get_orthographic_Injected");
        getClearFlags_ = ResolveIcall<GetInt32Fn>(resolver, "UnityEngine.Camera::get_clearFlags_Injected");
        getCullingMask_ = ResolveIcall<GetInt32Fn>(resolver, "UnityEngine.Camera::get_cullingMask_Injected");
        getTargetTexture_ = ResolveIcall<GetPtrFn>(resolver, "UnityEngine.Camera::get_targetTexture_Injected");
        getFieldOfView_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_fieldOfView_Injected");
        getNearClip_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_nearClipPlane_Injected");
        getFarClip_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_farClipPlane_Injected");
        getIsActiveAndEnabled_ = ResolveIcall<GetBoolByteFn>(resolver, "UnityEngine.Behaviour::get_isActiveAndEnabled_Injected");
        getObjectName_ = ResolveIcall<GetStringFn>(resolver, "UnityEngine.Object::GetName_Injected");
    } else {
        getMain_ = ResolveIcall<GetMainFn>(resolver, "UnityEngine.Camera::get_main");
        getDepth_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_depth");
        getOrthographic_ = ResolveIcall<GetBoolByteFn>(resolver, "UnityEngine.Camera::get_orthographic");
        getClearFlags_ = ResolveIcall<GetInt32Fn>(resolver, "UnityEngine.Camera::get_clearFlags");
        getCullingMask_ = ResolveIcall<GetInt32Fn>(resolver, "UnityEngine.Camera::get_cullingMask");
        getTargetTexture_ = ResolveIcall<GetPtrFn>(resolver, "UnityEngine.Camera::get_targetTexture");
        getFieldOfView_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_fieldOfView");
        getNearClip_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_nearClipPlane");
        getFarClip_ = ResolveIcall<GetFloatFn>(resolver, "UnityEngine.Camera::get_farClipPlane");
        getIsActiveAndEnabled_ = ResolveIcall<GetBoolByteFn>(resolver, "UnityEngine.Behaviour::get_isActiveAndEnabled");
        getObjectName_ = ResolveIcall<GetStringFn>(resolver, "UnityEngine.Object::GetName");
    }

    // Best-effort Camera class lookup for il2cpp_array_new(Camera, N).
    (void)api_->FindClass("UnityEngine", "Camera", &cameraClass_, "UnityEngine.CoreModule", false);

    if (!SupportsMultiCameraEnumeration() && !SupportsMainCameraFallback()) {
        Reset();
        return Il2CppRuntimeStatus::MissingExport;
    }

    initialized_ = true;
    return Il2CppRuntimeStatus::Ok;
}

void Il2CppCameraDiscovery::Reset() noexcept {
    scratchHandle_.Release();
    scratchCapacity_ = 0u;
    scratchAllocations_ = 0u;
    api_ = nullptr;
    cameraClass_ = nullptr;
    arrayDataOffset_ = kDefaultArrayDataOffset;
    abiMode_ = Il2CppCameraAbiMode::Direct2018To2023;
    initialized_ = false;
    resolveIcall_ = nullptr;
    arrayNew_ = nullptr;
    arrayLength_ = nullptr;
    getAllCamerasCount_ = nullptr;
    getAllCamerasImpl_ = nullptr;
    getMain_ = nullptr;
    getDepth_ = nullptr;
    getOrthographic_ = nullptr;
    getClearFlags_ = nullptr;
    getCullingMask_ = nullptr;
    getTargetTexture_ = nullptr;
    getFieldOfView_ = nullptr;
    getNearClip_ = nullptr;
    getFarClip_ = nullptr;
    getIsActiveAndEnabled_ = nullptr;
    getObjectName_ = nullptr;
}

bool Il2CppCameraDiscovery::SupportsMultiCameraEnumeration() const noexcept {
    return api_ != nullptr &&
           cameraClass_ != nullptr &&
           arrayNew_ != nullptr &&
           arrayLength_ != nullptr &&
           getAllCamerasCount_ != nullptr &&
           getAllCamerasImpl_ != nullptr &&
           HasCapability(api_->Capabilities(), Il2CppRuntimeCapabilities::GcHandles);
}

bool Il2CppCameraDiscovery::EnsureScratchArray(
    uint32_t requiredCount,
    Il2CppArray** outArray,
    uint32_t* outSafeCap) noexcept {
    if (outArray) *outArray = nullptr;
    if (outSafeCap) *outSafeCap = 0u;
    if (requiredCount == 0u || requiredCount > kMaxCameras) return false;
    if (scratchHandle_.IsValid() && scratchCapacity_ >= requiredCount) {
        auto* existing = reinterpret_cast<Il2CppArray*>(scratchHandle_.Target());
        if (existing) {
            const uint32_t existingLen = arrayLength_(existing);
            if (existingLen >= requiredCount) {
                if (outArray) *outArray = existing;
                if (outSafeCap) *outSafeCap = std::min<uint32_t>(existingLen, scratchCapacity_);
                return true;
            }
        }
    }

    const uint32_t allocSize = std::min<uint32_t>(
        kMaxCameras,
        std::max<uint32_t>(requiredCount, 8u));
    Il2CppArray* arr = arrayNew_(cameraClass_, static_cast<uintptr_t>(allocSize));
    const uint32_t arrLen = arr ? arrayLength_(arr) : 0u;
    if (!arr || arrLen < requiredCount) {
        return false;
    }

    ScopedIl2CppGcHandle newHandle(
        *api_,
        reinterpret_cast<Il2CppObject*>(arr),
        Il2CppGcHandleKind::Strong);
    if (!newHandle.IsValid()) {
        return false;
    }

    scratchHandle_ = std::move(newHandle);
    scratchCapacity_ = allocSize;
    ++scratchAllocations_;
    auto* liveArr = reinterpret_cast<Il2CppArray*>(scratchHandle_.Target());
    const uint32_t liveLen = liveArr ? arrayLength_(liveArr) : 0u;
    if (!liveArr || liveLen < requiredCount) {
        return false;
    }
    if (outArray) *outArray = liveArr;
    if (outSafeCap) *outSafeCap = std::min<uint32_t>(liveLen, allocSize);
    return true;
}

void Il2CppCameraDiscovery::InspectCameraHandle(
    Il2CppObject* managedObject,
    void* nativePtr,
    void* mainCameraRaw,
    Il2CppCameraInfo& outInfo) const noexcept {
    outInfo = {};
    outInfo.managedObject = managedObject;
    outInfo.nativePtr = nativePtr;

    void* callTarget = (abiMode_ == Il2CppCameraAbiMode::Marshalled6000)
        ? nativePtr
        : static_cast<void*>(managedObject);

    if (abiMode_ == Il2CppCameraAbiMode::Marshalled6000) {
        outInfo.isMainCamera = (mainCameraRaw != nullptr && mainCameraRaw == nativePtr);
    } else {
        outInfo.isMainCamera = (mainCameraRaw != nullptr &&
                                (mainCameraRaw == static_cast<void*>(managedObject) || mainCameraRaw == nativePtr));
    }

    outInfo.isActiveAndEnabled = getIsActiveAndEnabled_ ? (getIsActiveAndEnabled_(callTarget) != 0u) : true;
    outInfo.depth = getDepth_ ? getDepth_(callTarget) : 0.0f;
    outInfo.orthographic = getOrthographic_ ? (getOrthographic_(callTarget) != 0u) : false;
    outInfo.clearFlags = getClearFlags_ ? getClearFlags_(callTarget) : 1;
    outInfo.cullingMask = getCullingMask_ ? getCullingMask_(callTarget) : -1;
    outInfo.targetTexture = getTargetTexture_ ? getTargetTexture_(callTarget) : nullptr;
    outInfo.fieldOfView = getFieldOfView_ ? getFieldOfView_(callTarget) : 60.0f;
    outInfo.nearClip = getNearClip_ ? getNearClip_(callTarget) : 0.1f;
    outInfo.farClip = getFarClip_ ? getFarClip_(callTarget) : 1000.0f;

    if (getObjectName_ && HasCapability(api_->Capabilities(), Il2CppRuntimeCapabilities::Strings)) {
        Il2CppString* nameStr = getObjectName_(callTarget);
        if (nameStr) {
            const auto& exports = api_->Exports();
            const int32_t len = exports.string_length(nameStr);
            if (len > 0) {
                CopyWidePtrToAscii64(exports.string_chars(nameStr), len, outInfo.name);
            }
        }
    }
}

int32_t Il2CppCameraDiscovery::ScoreCandidate(const Il2CppCameraInfo& info) noexcept {
    if (!info.isActiveAndEnabled) return -10000;
    if (info.targetTexture != nullptr) return -10000;
    if (info.orthographic) return -10000;
    if (info.cullingMask == 0) return -10000;
    if (!std::isfinite(info.fieldOfView) || info.fieldOfView <= 1.0f || info.fieldOfView >= 179.0f) return -10000;
    if (!std::isfinite(info.nearClip) || !std::isfinite(info.farClip) ||
        info.nearClip <= 0.0f || info.farClip <= info.nearClip) {
        return -10000;
    }

    int32_t score = 1000;
    if (info.isMainCamera) score += 400;
    if (info.clearFlags == 1 || info.clearFlags == 2) {
        score += 200; // Skybox or SolidColor clears the full frame
    } else if (info.clearFlags == 3 || info.clearFlags == 4) {
        score -= 150; // Depth-only or Nothing clear => likely overlay / viewmodel
    }
    if (info.farClip >= 50.0f) score += 100;
    if (info.name[0] != '\0') {
        char lower[64];
        const size_t lowerLen = ToLowerAscii64(info.name, lower);
        if (HasNegativeCameraNameHintLower(lower, lowerLen)) score -= 300;
        if (HasPositiveWorldNameHintLower(lower, lowerLen)) score += 100;
    }
    return score;
}

void Il2CppCameraDiscovery::ClassifyAndSelect(Il2CppCameraDiscoverySnapshot& snapshot) noexcept {
    snapshot.primaryIndex = -1;
    int32_t bestScore = -9999;

    for (size_t i = 0u; i < snapshot.cameras.size(); ++i) {
        Il2CppCameraInfo& cam = snapshot.cameras[i];
        cam.score = ScoreCandidate(cam);

        if (!cam.isActiveAndEnabled) {
            cam.role = Il2CppCameraRole::Inactive;
            continue;
        }
        if (cam.targetTexture != nullptr) {
            cam.role = Il2CppCameraRole::OffscreenRenderTarget;
            continue;
        }
        if (cam.orthographic) {
            cam.role = Il2CppCameraRole::OrthographicUi;
            continue;
        }
        cam.role = Il2CppCameraRole::WorldSecondary;

        if (cam.score > -9999) {
            bool better = false;
            if (snapshot.primaryIndex < 0 || cam.score > bestScore) {
                better = true;
            } else if (cam.score == bestScore) {
                const Il2CppCameraInfo& prev = snapshot.cameras[static_cast<size_t>(snapshot.primaryIndex)];
                if (cam.depth < prev.depth) {
                    better = true;
                } else if (cam.depth == prev.depth && cam.farClip > prev.farClip) {
                    better = true;
                }
            }
            if (better) {
                bestScore = cam.score;
                snapshot.primaryIndex = static_cast<int32_t>(i);
            }
        }
    }

    if (snapshot.primaryIndex >= 0) {
        Il2CppCameraInfo& primary = snapshot.cameras[static_cast<size_t>(snapshot.primaryIndex)];
        primary.role = Il2CppCameraRole::WorldPrimary;

        for (size_t i = 0u; i < snapshot.cameras.size(); ++i) {
            if (static_cast<int32_t>(i) == snapshot.primaryIndex) continue;
            Il2CppCameraInfo& cam = snapshot.cameras[i];
            if (cam.role != Il2CppCameraRole::WorldSecondary) continue;
            const bool depthOverlay = (cam.depth > primary.depth) &&
                (cam.clearFlags == 3 || cam.clearFlags == 4 || cam.farClip <= 20.0f || HasViewmodelNameHint(cam.name));
            if (depthOverlay) {
                cam.role = Il2CppCameraRole::ViewmodelOverlay;
            }
        }
    }
}

bool Il2CppCameraDiscovery::ValidateManagedCamera(Il2CppObject* camObj, void** outNativePtr) const noexcept {
    if (!outNativePtr) return false;
    *outNativePtr = nullptr;
    if (!api_ || !camObj || !cameraClass_) return false;
    void* nativePtr = nullptr;
    if (api_->TryReadCachedNativePtr(camObj, &nativePtr) != Il2CppRuntimeStatus::Ok || !nativePtr) {
        return false;
    }
    if (!SafeCheckCameraSubclass(api_->Exports(), camObj, cameraClass_)) {
        return false;
    }
    *outNativePtr = nativePtr;
    return true;
}

Il2CppRuntimeStatus Il2CppCameraDiscovery::Discover(Il2CppCameraDiscoverySnapshot& outSnapshot) noexcept {
    outSnapshot.ResetForReuse(abiMode_);
    if (!initialized_ || !api_) {
        return Il2CppRuntimeStatus::NotInitialized;
    }

    void* mainCameraRaw = getMain_ ? getMain_() : nullptr;

    try {
        if (SupportsMultiCameraEnumeration()) {
            const int32_t rawCount = getAllCamerasCount_();
            if (rawCount < 0) {
                return Il2CppRuntimeStatus::InvalidArgument;
            }
            const uint32_t count = std::min<uint32_t>(static_cast<uint32_t>(rawCount), kMaxCameras);
            outSnapshot.usedGetAllCameras = true;
            outSnapshot.reportedCameraCount = count;

            if (count > 0u) {
                Il2CppArray* scratchArray = nullptr;
                uint32_t safeCap = 0u;
                if (!EnsureScratchArray(count, &scratchArray, &safeCap)) {
                    return Il2CppRuntimeStatus::BufferTooSmall;
                }
                if (!scratchArray || safeCap < count || !SafeZeroArrayElements(scratchArray, arrayDataOffset_, safeCap)) {
                    return Il2CppRuntimeStatus::ReadFault;
                }

                const int32_t rawWritten = getAllCamerasImpl_(scratchArray);
                const uint32_t written = rawWritten > 0
                    ? std::min<uint32_t>(static_cast<uint32_t>(rawWritten), safeCap)
                    : 0u;

                if (outSnapshot.cameras.capacity() < written) {
                    outSnapshot.cameras.reserve(written);
                }

                Il2CppObject* rawCameras[kMaxCameras]{};
                const bool batchReadOk = SafeReadArrayElements(scratchArray, arrayDataOffset_, written, rawCameras);
                for (uint32_t i = 0u; i < written; ++i) {
                    Il2CppObject* camObj = nullptr;
                    if (batchReadOk) {
                        camObj = rawCameras[i];
                    } else if (!SafeReadArrayElement(scratchArray, arrayDataOffset_, i, &camObj)) {
                        ++outSnapshot.skippedInvalidCount;
                        continue;
                    }
                    if (!camObj) {
                        ++outSnapshot.skippedInvalidCount;
                        continue;
                    }

                    void* nativePtr = nullptr;
                    if (!ValidateManagedCamera(camObj, &nativePtr)) {
                        ++outSnapshot.skippedInvalidCount;
                        continue;
                    }

                    outSnapshot.cameras.emplace_back();
                    InspectCameraHandle(camObj, nativePtr, mainCameraRaw, outSnapshot.cameras.back());
                }
            }
        } else if (SupportsMainCameraFallback()) {
            outSnapshot.usedMainCameraFallback = true;
            if (mainCameraRaw) {
                outSnapshot.reportedCameraCount = 1u;
                if (abiMode_ == Il2CppCameraAbiMode::Marshalled6000) {
                    outSnapshot.cameras.emplace_back();
                    InspectCameraHandle(nullptr, mainCameraRaw, mainCameraRaw, outSnapshot.cameras.back());
                } else {
                    auto* camObj = reinterpret_cast<Il2CppObject*>(mainCameraRaw);
                    void* nativePtr = nullptr;
                    if (ValidateManagedCamera(camObj, &nativePtr)) {
                        outSnapshot.cameras.emplace_back();
                        InspectCameraHandle(camObj, nativePtr, mainCameraRaw, outSnapshot.cameras.back());
                    } else {
                        ++outSnapshot.skippedInvalidCount;
                    }
                }
            }
        } else {
            return Il2CppRuntimeStatus::MissingExport;
        }

        outSnapshot.inspectedCameraCount = static_cast<uint32_t>(outSnapshot.cameras.size());
        outSnapshot.scratchArrayAllocations = scratchAllocations_;
        ClassifyAndSelect(outSnapshot);
        return Il2CppRuntimeStatus::Ok;
    } catch (...) {
        return Il2CppRuntimeStatus::BufferTooSmall;
    }
}

} // namespace ugevr::il2cpp

#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstddef>
#include <cstdint>
#include <vector>

namespace ugevr::il2cpp {

struct Il2CppArray;

enum class Il2CppCameraAbiMode : uint8_t {
    Direct2018To2023 = 0,
    Marshalled6000 = 1,
};

enum class Il2CppCameraRole : uint8_t {
    Unknown = 0,
    Inactive = 1,
    OffscreenRenderTarget = 2,
    OrthographicUi = 3,
    ViewmodelOverlay = 4,
    WorldSecondary = 5,
    WorldPrimary = 6,
};

struct Il2CppCameraInfo {
    Il2CppObject* managedObject = nullptr;
    void* nativePtr = nullptr;
    void* targetTexture = nullptr;
    float depth = 0.0f;
    float fieldOfView = 60.0f;
    float nearClip = 0.1f;
    float farClip = 1000.0f;
    int32_t clearFlags = 1;
    int32_t cullingMask = -1;
    int32_t score = 0;
    bool isActiveAndEnabled = false;
    bool orthographic = false;
    bool isMainCamera = false;
    Il2CppCameraRole role = Il2CppCameraRole::Unknown;
    char name[64]{};
};

struct Il2CppCameraDiscoverySnapshot {
    Il2CppCameraAbiMode abiMode = Il2CppCameraAbiMode::Direct2018To2023;
    bool usedGetAllCameras = false;
    bool usedMainCameraFallback = false;
    uint32_t reportedCameraCount = 0u;
    uint32_t inspectedCameraCount = 0u;
    uint32_t skippedInvalidCount = 0u;
    uint32_t scratchArrayAllocations = 0u;
    int32_t primaryIndex = -1;
    std::vector<Il2CppCameraInfo> cameras;

    const Il2CppCameraInfo* PrimaryCamera() const noexcept {
        if (primaryIndex < 0 || static_cast<size_t>(primaryIndex) >= cameras.size()) {
            return nullptr;
        }
        return &cameras[static_cast<size_t>(primaryIndex)];
    }

    void ResetForReuse(Il2CppCameraAbiMode mode) noexcept {
        abiMode = mode;
        usedGetAllCameras = false;
        usedMainCameraFallback = false;
        reportedCameraCount = 0u;
        inspectedCameraCount = 0u;
        skippedInvalidCount = 0u;
        scratchArrayAllocations = 0u;
        primaryIndex = -1;
        cameras.clear();
    }
};

class Il2CppCameraDiscovery final {
public:
    static constexpr uint32_t kMaxCameras = 256u;
    static constexpr size_t kDefaultArrayDataOffset = 0x20u;

    Il2CppCameraDiscovery() = default;
    ~Il2CppCameraDiscovery() noexcept { Reset(); }
    Il2CppCameraDiscovery(const Il2CppCameraDiscovery&) = delete;
    Il2CppCameraDiscovery& operator=(const Il2CppCameraDiscovery&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // Auto-detects Unity 2018-2023 direct icalls vs Unity 6000 _Injected marshalled icalls.
    Il2CppRuntimeStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        size_t arrayDataOffset = kDefaultArrayDataOffset) noexcept;

    void Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    Il2CppCameraAbiMode AbiMode() const noexcept { return abiMode_; }
    bool SupportsMultiCameraEnumeration() const noexcept;
    bool SupportsMainCameraFallback() const noexcept {
        return getMain_ != nullptr &&
               (abiMode_ == Il2CppCameraAbiMode::Marshalled6000 || cameraClass_ != nullptr);
    }
    uint32_t ScratchArrayCapacity() const noexcept { return scratchCapacity_; }
    uint32_t ScratchArrayAllocations() const noexcept { return scratchAllocations_; }

    Il2CppRuntimeStatus Discover(Il2CppCameraDiscoverySnapshot& outSnapshot) noexcept;

    static int32_t ScoreCandidate(const Il2CppCameraInfo& info) noexcept;

private:
    using ResolveIcallFn = void* (*)(const char*);
    using ArrayNewFn = Il2CppArray* (*)(Il2CppClass*, uintptr_t);
    using ArrayLengthFn = uint32_t (*)(Il2CppArray*);
    using GetAllCamerasCountFn = int32_t (*)();
    using GetAllCamerasImplFn = int32_t (*)(Il2CppArray*);
    using GetMainFn = void* (*)();
    using GetFloatFn = float (*)(void*);
    using GetBoolByteFn = uint8_t (*)(void*);
    using GetInt32Fn = int32_t (*)(void*);
    using GetPtrFn = void* (*)(void*);
    using GetStringFn = Il2CppString* (*)(void*);

    bool EnsureScratchArray(uint32_t requiredCount, Il2CppArray** outArray, uint32_t* outSafeCap) noexcept;
    bool ValidateManagedCamera(Il2CppObject* camObj, void** outNativePtr) const noexcept;
    void InspectCameraHandle(
        Il2CppObject* managedObject,
        void* nativePtr,
        void* mainCameraRaw,
        Il2CppCameraInfo& outInfo) const noexcept;
    static void ClassifyAndSelect(Il2CppCameraDiscoverySnapshot& snapshot) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppClass* cameraClass_ = nullptr;
    size_t arrayDataOffset_ = kDefaultArrayDataOffset;
    Il2CppCameraAbiMode abiMode_ = Il2CppCameraAbiMode::Direct2018To2023;
    bool initialized_ = false;

    ResolveIcallFn resolveIcall_ = nullptr;
    ArrayNewFn arrayNew_ = nullptr;
    ArrayLengthFn arrayLength_ = nullptr;

    GetAllCamerasCountFn getAllCamerasCount_ = nullptr;
    GetAllCamerasImplFn getAllCamerasImpl_ = nullptr;
    GetMainFn getMain_ = nullptr;
    GetFloatFn getDepth_ = nullptr;
    GetBoolByteFn getOrthographic_ = nullptr;
    GetInt32Fn getClearFlags_ = nullptr;
    GetInt32Fn getCullingMask_ = nullptr;
    GetPtrFn getTargetTexture_ = nullptr;
    GetFloatFn getFieldOfView_ = nullptr;
    GetFloatFn getNearClip_ = nullptr;
    GetFloatFn getFarClip_ = nullptr;
    GetBoolByteFn getIsActiveAndEnabled_ = nullptr;
    GetStringFn getObjectName_ = nullptr;

    ScopedIl2CppGcHandle scratchHandle_{};
    uint32_t scratchCapacity_ = 0u;
    uint32_t scratchAllocations_ = 0u;
};

} // namespace ugevr::il2cpp

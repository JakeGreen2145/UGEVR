#pragma once

#include "Il2CppTransformPose.h"
#include "Il2CppRuntimeApi.h"

#include <cstdint>
#include <string>

namespace ugevr::il2cpp {

enum class Il2CppHierarchyAbiMode : uint8_t {
    Direct2018To2023 = 0,
    Marshalled6000 = 1,
};

struct Il2CppTransformHandle {
    Il2CppObject* managedObject = nullptr;
    void* nativePtr = nullptr;

    bool IsEmpty() const noexcept { return managedObject == nullptr && nativePtr == nullptr; }
};

struct Il2CppTransformPose {
    Il2CppVec3f position{};
    Il2CppQuatf rotation{};
    Il2CppVec3f localPosition{};
    Il2CppQuatf localRotation{};
    Il2CppVec3f lossyScale{1.0f, 1.0f, 1.0f};
    int32_t childCount = 0;
    bool activeInHierarchy = true;
    bool hasLocalPose = false;
    bool hasLossyScale = false;
    bool hasActiveState = false;
    char name[64]{};
};

class Il2CppTransformHierarchy final {
public:
    static constexpr uint32_t kMaxHierarchyDepth = 64u;
    static constexpr uint32_t kMaxTraversalNodes = 4096u;
    static constexpr int32_t kMaxChildrenPerNode = 2048;

    Il2CppTransformHierarchy() = default;
    ~Il2CppTransformHierarchy() = default;
    Il2CppTransformHierarchy(const Il2CppTransformHierarchy&) = delete;
    Il2CppTransformHierarchy& operator=(const Il2CppTransformHierarchy&) = delete;

    Il2CppRuntimeStatus Initialize(Il2CppRuntimeApi& runtimeApi) noexcept;
    void Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    Il2CppHierarchyAbiMode AbiMode() const noexcept { return abiMode_; }
    bool SupportsHierarchyWalk() const noexcept { return getParent_ != nullptr || (getChildCount_ != nullptr && getChild_ != nullptr); }
    bool SupportsWorldPoseWrite() const noexcept { return world_.CanWrite(); }
    bool SupportsLocalPoseWrite() const noexcept { return local_.CanWrite(); }

    Il2CppRuntimeStatus GetParent(
        const Il2CppTransformHandle& transform,
        Il2CppTransformHandle* outParent) const noexcept;

    Il2CppRuntimeStatus GetChildCount(
        const Il2CppTransformHandle& transform,
        int32_t* outCount) const noexcept;

    Il2CppRuntimeStatus GetChild(
        const Il2CppTransformHandle& transform,
        int32_t index,
        Il2CppTransformHandle* outChild) const noexcept;

    Il2CppRuntimeStatus ReadName(
        const Il2CppTransformHandle& transform,
        std::string* outName) const noexcept;

    Il2CppRuntimeStatus BuildCanonicalPath(
        const Il2CppTransformHandle& transform,
        std::string* outPath) const noexcept;

    Il2CppRuntimeStatus FindChildByRelativePath(
        const Il2CppTransformHandle& root,
        const char* relativePath,
        Il2CppTransformHandle* outMatch,
        bool caseInsensitive = false) const noexcept;

    Il2CppRuntimeStatus FindDescendantByName(
        const Il2CppTransformHandle& root,
        const char* targetName,
        Il2CppTransformHandle* outMatch,
        bool caseInsensitive = false,
        uint32_t maxVisitedNodes = 1024u,
        uint32_t* outVisitedCount = nullptr) const noexcept;

    Il2CppRuntimeStatus ReadPose(
        const Il2CppTransformHandle& transform,
        Il2CppTransformPose* outPose) const noexcept;

    Il2CppRuntimeStatus WriteWorldPose(
        const Il2CppTransformHandle& transform,
        const Il2CppVec3f& position,
        const Il2CppQuatf& rotation) const noexcept;

    Il2CppRuntimeStatus WriteLocalPose(
        const Il2CppTransformHandle& transform,
        const Il2CppVec3f& localPosition,
        const Il2CppQuatf& localRotation) const noexcept;

private:
    using GetPtrFn = void* (*)(void*);
    using GetIntFn = int32_t (*)(void*);
    using GetChildFn = void* (*)(void*, int32_t);
    using GetBoolByteFn = uint8_t (*)(void*);
    using GetStringFn = Il2CppString* (*)(void*);
    using GetVec3Fn = void (*)(void*, Il2CppVec3f*);

    Il2CppRuntimeStatus ResolvePoseTarget(const Il2CppTransformHandle& transform, void*& native, void*& target) const noexcept;
    Il2CppRuntimeStatus WritePose(const Il2CppTransformHandle& transform, const TransformPoseCalls& calls,
        const UnityPose& pose) const noexcept;

    Il2CppRuntimeStatus ValidateAndResolveTarget(
        const Il2CppTransformHandle& handle,
        void** outCallTarget,
        void** outIdentityKey = nullptr, bool typeChecked = false) const noexcept;

    Il2CppRuntimeStatus WrapReturnedTransform(
        void* rawReturn,
        Il2CppTransformHandle* outHandle) const noexcept;

    void* CallTargetForValidated(const Il2CppTransformHandle& handle) const noexcept;
    Il2CppRuntimeStatus ReadNameDirect(void* callTarget, std::string* outName) const noexcept;
    void ReadAsciiNameFixed(void* callTarget, char* outBuf, size_t outCap) const noexcept;
    bool MatchesAsciiNameDirect(
        void* callTarget,
        const char* target,
        size_t targetLen,
        bool caseInsensitive) const noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppClass* transformClass_ = nullptr;
    Il2CppClass* gameObjectClass_ = nullptr;
    Il2CppHierarchyAbiMode abiMode_ = Il2CppHierarchyAbiMode::Direct2018To2023;
    bool initialized_ = false;
    bool hasStringsCapability_ = false;

    GetPtrFn getParent_ = nullptr;
    GetIntFn getChildCount_ = nullptr;
    GetChildFn getChild_ = nullptr;
    GetPtrFn getGameObject_ = nullptr;
    GetBoolByteFn getActiveInHierarchy_ = nullptr;
    GetStringFn getObjectName_ = nullptr;

    TransformPoseCalls world_{}, local_{};
    GetVec3Fn getLossyScale_ = nullptr;
};

} // namespace ugevr::il2cpp

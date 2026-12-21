#include "Il2CppTransformHierarchy.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstring>
#include <deque>
#include <unordered_set>
#include <vector>

namespace ugevr::il2cpp {
namespace {

template <typename FnPtr>
FnPtr ResolveIcall(void* (*resolver)(const char*), const char* primary, const char* secondary = nullptr) noexcept {
    if (!resolver) return nullptr;
    void* fn = primary ? resolver(primary) : nullptr;
    if (!fn && secondary) fn = resolver(secondary);
    return reinterpret_cast<FnPtr>(fn);
}

bool NamesEqual(const std::string& a, const char* b, size_t bLen, bool caseInsensitive) noexcept {
    if (a.size() != bLen) return false;
    if (!caseInsensitive) {
        return std::memcmp(a.data(), b, bLen) == 0;
    }
    for (size_t i = 0u; i < bLen; ++i) {
        if (std::tolower(static_cast<unsigned char>(a[i])) !=
            std::tolower(static_cast<unsigned char>(b[i]))) {
            return false;
        }
    }
    return true;
}

bool SafeCheckSubclass(
    const Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass* targetClass) noexcept {
    if (!obj || !targetClass || !exports.object_get_class) return false;
    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        if (!cls) return false;
        if (cls == targetClass) return true;
        if (exports.class_is_subclass_of) {
            return exports.class_is_subclass_of(cls, targetClass, false);
        }
        if (!exports.class_get_parent) return false;
        Il2CppClass* cur = exports.class_get_parent(cls);
        for (int depth = 0; cur && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
            if (cur == targetClass) return true;
            Il2CppClass* next = exports.class_get_parent(cur);
            if (next == cur) break;
            cur = next;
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

std::string WideToAscii(const std::wstring& wide) {
    std::string out;
    out.reserve(wide.size());
    for (wchar_t ch : wide) {
        out.push_back((ch >= 32 && ch <= 126) ? static_cast<char>(ch) : '?');
    }
    return out;
}

} // namespace

bool Il2CppTransformHierarchy::IsFiniteVec3(const Il2CppVec3f& v) noexcept {
    return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
}

bool Il2CppTransformHierarchy::IsValidUnitQuat(const Il2CppQuatf& q) noexcept {
    if (!std::isfinite(q.x) || !std::isfinite(q.y) || !std::isfinite(q.z) || !std::isfinite(q.w)) {
        return false;
    }
    const float normSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    return std::fabs(normSq - 1.0f) <= 0.004f;
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::Initialize(Il2CppRuntimeApi& runtimeApi) noexcept {
    Reset();
    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppRuntimeStatus::NotInitialized;
    }

    auto resolver = reinterpret_cast<ResolveIcallFn>(GetProcAddress(runtimeApi.Module(), "il2cpp_resolve_icall"));
    if (!resolver) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    api_ = &runtimeApi;
    (void)api_->FindClass("UnityEngine", "Transform", &transformClass_, "UnityEngine.CoreModule", false);
    (void)api_->FindClass("UnityEngine", "GameObject", &gameObjectClass_, "UnityEngine.CoreModule", false);

    // Detect Unity 2018-2023 direct icalls vs Unity 6000 _Injected marshalled icalls.
    void* directParent = resolver("UnityEngine.Transform::GetParent");
    void* directChildCount = resolver("UnityEngine.Transform::get_childCount");
    void* injectedParent = resolver("UnityEngine.Transform::GetParent_Injected");
    void* injectedChildCount = resolver("UnityEngine.Transform::get_childCount_Injected");

    if (!directParent && !directChildCount && (injectedParent || injectedChildCount)) {
        abiMode_ = Il2CppHierarchyAbiMode::Marshalled6000;
    } else {
        abiMode_ = Il2CppHierarchyAbiMode::Direct2018To2023;
    }

    if (abiMode_ == Il2CppHierarchyAbiMode::Marshalled6000) {
        getParent_ = ResolveIcall<GetPtrFn>(resolver, "UnityEngine.Transform::GetParent_Injected");
        getChildCount_ = ResolveIcall<GetIntFn>(resolver, "UnityEngine.Transform::get_childCount_Injected");
        getChild_ = ResolveIcall<GetChildFn>(resolver, "UnityEngine.Transform::GetChild_Injected");
        getGameObject_ = ResolveIcall<GetPtrFn>(resolver, "UnityEngine.Component::get_gameObject_Injected");
        getActiveInHierarchy_ = ResolveIcall<GetBoolByteFn>(resolver, "UnityEngine.GameObject::get_activeInHierarchy_Injected");
        getObjectName_ = ResolveIcall<GetStringFn>(resolver, "UnityEngine.Object::GetName_Injected");
    } else {
        getParent_ = ResolveIcall<GetPtrFn>(resolver, "UnityEngine.Transform::GetParent");
        getChildCount_ = ResolveIcall<GetIntFn>(resolver, "UnityEngine.Transform::get_childCount");
        getChild_ = ResolveIcall<GetChildFn>(resolver, "UnityEngine.Transform::GetChild");
        getGameObject_ = ResolveIcall<GetPtrFn>(resolver, "UnityEngine.Component::get_gameObject");
        getActiveInHierarchy_ = ResolveIcall<GetBoolByteFn>(resolver, "UnityEngine.GameObject::get_activeInHierarchy");
        getObjectName_ = ResolveIcall<GetStringFn>(resolver, "UnityEngine.Object::GetName");
    }

    // Struct _Injected icall names are shared across Unity 2018.2+ and Unity 6000.x.
    getPosition_ = ResolveIcall<GetVec3Fn>(resolver, "UnityEngine.Transform::get_position_Injected");
    setPosition_ = ResolveIcall<SetVec3Fn>(resolver, "UnityEngine.Transform::set_position_Injected");
    getRotation_ = ResolveIcall<GetQuatFn>(resolver, "UnityEngine.Transform::get_rotation_Injected");
    setRotation_ = ResolveIcall<SetQuatFn>(resolver, "UnityEngine.Transform::set_rotation_Injected");
    getLocalPosition_ = ResolveIcall<GetVec3Fn>(resolver, "UnityEngine.Transform::get_localPosition_Injected");
    setLocalPosition_ = ResolveIcall<SetVec3Fn>(resolver, "UnityEngine.Transform::set_localPosition_Injected");
    getLocalRotation_ = ResolveIcall<GetQuatFn>(resolver, "UnityEngine.Transform::get_localRotation_Injected");
    setLocalRotation_ = ResolveIcall<SetQuatFn>(resolver, "UnityEngine.Transform::set_localRotation_Injected");
    getLossyScale_ = ResolveIcall<GetVec3Fn>(resolver, "UnityEngine.Transform::get_lossyScale_Injected");

    if (!getParent_ && !getChildCount_ && !getPosition_ && !getRotation_) {
        Reset();
        return Il2CppRuntimeStatus::MissingExport;
    }

    initialized_ = true;
    return Il2CppRuntimeStatus::Ok;
}

void Il2CppTransformHierarchy::Reset() noexcept {
    api_ = nullptr;
    transformClass_ = nullptr;
    gameObjectClass_ = nullptr;
    abiMode_ = Il2CppHierarchyAbiMode::Direct2018To2023;
    initialized_ = false;
    getParent_ = nullptr;
    getChildCount_ = nullptr;
    getChild_ = nullptr;
    getGameObject_ = nullptr;
    getActiveInHierarchy_ = nullptr;
    getObjectName_ = nullptr;
    getPosition_ = nullptr;
    setPosition_ = nullptr;
    getRotation_ = nullptr;
    setRotation_ = nullptr;
    getLocalPosition_ = nullptr;
    setLocalPosition_ = nullptr;
    getLocalRotation_ = nullptr;
    setLocalRotation_ = nullptr;
    getLossyScale_ = nullptr;
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::ValidateAndResolveTarget(
    const Il2CppTransformHandle& handle,
    void** outCallTarget,
    void** outIdentityKey) const noexcept {
    if (!outCallTarget) return Il2CppRuntimeStatus::InvalidArgument;
    *outCallTarget = nullptr;
    if (outIdentityKey) *outIdentityKey = nullptr;
    if (!initialized_ || !api_) return Il2CppRuntimeStatus::NotInitialized;
    if (handle.IsEmpty()) return Il2CppRuntimeStatus::InvalidArgument;

    if (handle.managedObject != nullptr) {
        void* nativePtr = nullptr;
        const Il2CppRuntimeStatus ptrStatus = api_->TryReadCachedNativePtr(handle.managedObject, &nativePtr);
        if (ptrStatus != Il2CppRuntimeStatus::Ok) {
            return ptrStatus;
        }
        if (!transformClass_ || !SafeCheckSubclass(api_->Exports(), handle.managedObject, transformClass_)) {
            return Il2CppRuntimeStatus::NotUnityObject;
        }
        *outCallTarget = (abiMode_ == Il2CppHierarchyAbiMode::Marshalled6000)
            ? nativePtr
            : static_cast<void*>(handle.managedObject);
        if (outIdentityKey) *outIdentityKey = nativePtr;
        return Il2CppRuntimeStatus::Ok;
    }

    if (abiMode_ == Il2CppHierarchyAbiMode::Marshalled6000 && handle.nativePtr != nullptr) {
        *outCallTarget = handle.nativePtr;
        if (outIdentityKey) *outIdentityKey = handle.nativePtr;
        return Il2CppRuntimeStatus::Ok;
    }

    return Il2CppRuntimeStatus::InvalidArgument;
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::WrapReturnedTransform(
    void* rawReturn,
    Il2CppTransformHandle* outHandle) const noexcept {
    if (!outHandle) return Il2CppRuntimeStatus::InvalidArgument;
    *outHandle = {};
    if (!rawReturn) return Il2CppRuntimeStatus::Ok;

    if (abiMode_ == Il2CppHierarchyAbiMode::Marshalled6000) {
        outHandle->nativePtr = rawReturn;
        return Il2CppRuntimeStatus::Ok;
    }

    auto* managed = reinterpret_cast<Il2CppObject*>(rawReturn);
    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus status = api_->TryReadCachedNativePtr(managed, &nativePtr);
    if (status != Il2CppRuntimeStatus::Ok) {
        return status;
    }
    if (!transformClass_ || !SafeCheckSubclass(api_->Exports(), managed, transformClass_)) {
        return Il2CppRuntimeStatus::NotUnityObject;
    }
    outHandle->managedObject = managed;
    outHandle->nativePtr = nativePtr;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::GetParent(
    const Il2CppTransformHandle& transform,
    Il2CppTransformHandle* outParent) const noexcept {
    if (!outParent) return Il2CppRuntimeStatus::InvalidArgument;
    *outParent = {};
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getParent_) return Il2CppRuntimeStatus::MissingExport;

    void* callTarget = nullptr;
    const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(transform, &callTarget);
    if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

    void* rawParent = getParent_(callTarget);
    return WrapReturnedTransform(rawParent, outParent);
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::GetChildCount(
    const Il2CppTransformHandle& transform,
    int32_t* outCount) const noexcept {
    if (!outCount) return Il2CppRuntimeStatus::InvalidArgument;
    *outCount = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getChildCount_) return Il2CppRuntimeStatus::MissingExport;

    void* callTarget = nullptr;
    const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(transform, &callTarget);
    if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

    const int32_t count = getChildCount_(callTarget);
    if (count < 0) return Il2CppRuntimeStatus::InvalidArgument;
    *outCount = count;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::GetChild(
    const Il2CppTransformHandle& transform,
    int32_t index,
    Il2CppTransformHandle* outChild) const noexcept {
    if (!outChild) return Il2CppRuntimeStatus::InvalidArgument;
    *outChild = {};
    if (index < 0) return Il2CppRuntimeStatus::InvalidArgument;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getChild_ || !getChildCount_) return Il2CppRuntimeStatus::MissingExport;

    void* callTarget = nullptr;
    const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(transform, &callTarget);
    if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

    const int32_t count = getChildCount_(callTarget);
    if (index >= count) return Il2CppRuntimeStatus::NotFound;

    void* rawChild = getChild_(callTarget, index);
    if (!rawChild) return Il2CppRuntimeStatus::DestroyedObject;
    return WrapReturnedTransform(rawChild, outChild);
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::ReadName(
    const Il2CppTransformHandle& transform,
    std::string* outName) const noexcept {
    if (!outName) return Il2CppRuntimeStatus::InvalidArgument;
    outName->clear();
    if (!initialized_ || !api_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getObjectName_ || !HasCapability(api_->Capabilities(), Il2CppRuntimeCapabilities::Strings)) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    void* callTarget = nullptr;
    const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(transform, &callTarget);
    if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

    Il2CppString* nameStr = getObjectName_(callTarget);
    if (!nameStr) return Il2CppRuntimeStatus::Ok;

    try {
        std::wstring wide;
        const Il2CppRuntimeStatus strStatus = api_->ReadStringUtf16(nameStr, &wide);
        if (strStatus != Il2CppRuntimeStatus::Ok) return strStatus;
        *outName = WideToAscii(wide);
        return Il2CppRuntimeStatus::Ok;
    } catch (...) {
        return Il2CppRuntimeStatus::BufferTooSmall;
    }
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::BuildCanonicalPath(
    const Il2CppTransformHandle& transform,
    std::string* outPath) const noexcept {
    if (!outPath) return Il2CppRuntimeStatus::InvalidArgument;
    outPath->clear();
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getParent_ || !getObjectName_) return Il2CppRuntimeStatus::MissingExport;

    try {
        std::vector<std::string> segments;
        std::vector<void*> visitedKeys;
        Il2CppTransformHandle current = transform;

        for (uint32_t depth = 0u; depth < kMaxHierarchyDepth; ++depth) {
            void* callTarget = nullptr;
            void* identityKey = nullptr;
            const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(current, &callTarget, &identityKey);
            if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

            if (std::find(visitedKeys.begin(), visitedKeys.end(), identityKey) != visitedKeys.end()) {
                return Il2CppRuntimeStatus::InvalidArgument; // Hierarchy cycle detected!
            }
            visitedKeys.push_back(identityKey);

            std::string segName;
            const Il2CppRuntimeStatus nameStatus = ReadName(current, &segName);
            if (nameStatus != Il2CppRuntimeStatus::Ok) return nameStatus;
            segments.push_back(std::move(segName));

            Il2CppTransformHandle parent{};
            const Il2CppRuntimeStatus parentStatus = GetParent(current, &parent);
            if (parentStatus != Il2CppRuntimeStatus::Ok) return parentStatus;
            if (parent.IsEmpty()) break;
            current = parent;

            if (depth + 1u == kMaxHierarchyDepth) {
                return Il2CppRuntimeStatus::BufferTooSmall;
            }
        }

        for (auto it = segments.rbegin(); it != segments.rend(); ++it) {
            if (!outPath->empty()) outPath->push_back('/');
            outPath->append(*it);
        }
        return Il2CppRuntimeStatus::Ok;
    } catch (...) {
        outPath->clear();
        return Il2CppRuntimeStatus::BufferTooSmall;
    }
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::FindChildByRelativePath(
    const Il2CppTransformHandle& root,
    const char* relativePath,
    Il2CppTransformHandle* outMatch,
    bool caseInsensitive) const noexcept {
    if (!outMatch) return Il2CppRuntimeStatus::InvalidArgument;
    *outMatch = {};
    if (!relativePath || relativePath[0] == '\0') return Il2CppRuntimeStatus::InvalidArgument;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getChildCount_ || !getChild_ || !getObjectName_) return Il2CppRuntimeStatus::MissingExport;

    void* rootTarget = nullptr;
    const Il2CppRuntimeStatus rootStatus = ValidateAndResolveTarget(root, &rootTarget);
    if (rootStatus != Il2CppRuntimeStatus::Ok) return rootStatus;

    try {
        Il2CppTransformHandle current = root;
        const char* p = relativePath;
        bool matchedAnySegment = false;

        while (*p != '\0') {
            while (*p == '/') ++p;
            if (*p == '\0') break;
            const char* segStart = p;
            while (*p != '\0' && *p != '/') ++p;
            const size_t segLen = static_cast<size_t>(p - segStart);
            if (segLen == 2u && segStart[0] == '.' && segStart[1] == '.') {
                return Il2CppRuntimeStatus::InvalidArgument;
            }
            if (segLen == 1u && segStart[0] == '.') {
                continue;
            }

            int32_t count = 0;
            const Il2CppRuntimeStatus countStatus = GetChildCount(current, &count);
            if (countStatus != Il2CppRuntimeStatus::Ok) return countStatus;
            const int32_t boundedCount = std::min<int32_t>(count, kMaxChildrenPerNode);

            bool found = false;
            Il2CppTransformHandle next{};
            for (int32_t i = 0; i < boundedCount; ++i) {
                Il2CppTransformHandle child{};
                if (GetChild(current, i, &child) != Il2CppRuntimeStatus::Ok) continue;
                std::string childName;
                if (ReadName(child, &childName) != Il2CppRuntimeStatus::Ok) continue;
                if (NamesEqual(childName, segStart, segLen, caseInsensitive)) {
                    next = child;
                    found = true;
                    break;
                }
            }
            if (!found) {
                return Il2CppRuntimeStatus::NotFound;
            }
            current = next;
            matchedAnySegment = true;
        }

        if (!matchedAnySegment) {
            return Il2CppRuntimeStatus::InvalidArgument;
        }
        *outMatch = current;
        return Il2CppRuntimeStatus::Ok;
    } catch (...) {
        return Il2CppRuntimeStatus::BufferTooSmall;
    }
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::FindDescendantByName(
    const Il2CppTransformHandle& root,
    const char* targetName,
    Il2CppTransformHandle* outMatch,
    bool caseInsensitive,
    uint32_t maxVisitedNodes,
    uint32_t* outVisitedCount) const noexcept {
    if (outVisitedCount) *outVisitedCount = 0u;
    if (!outMatch) return Il2CppRuntimeStatus::InvalidArgument;
    *outMatch = {};
    if (!targetName || targetName[0] == '\0') return Il2CppRuntimeStatus::InvalidArgument;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getChildCount_ || !getChild_ || !getObjectName_) return Il2CppRuntimeStatus::MissingExport;

    void* rootTarget = nullptr;
    void* rootKey = nullptr;
    const Il2CppRuntimeStatus rootStatus = ValidateAndResolveTarget(root, &rootTarget, &rootKey);
    if (rootStatus != Il2CppRuntimeStatus::Ok) return rootStatus;

    const uint32_t limit = std::clamp<uint32_t>(maxVisitedNodes, 1u, kMaxTraversalNodes);
    const size_t targetLen = std::strlen(targetName);

    try {
        std::deque<Il2CppTransformHandle> queue;
        std::unordered_set<void*> visited;
        queue.push_back(root);
        visited.insert(rootKey);

        // The budget bounds every node admitted to the queue (including the root) and every
        // child lookup, so no child count or index read happens once the budget is spent.
        uint32_t visitedCount = 0u;
        uint32_t admittedCount = 1u;
        uint32_t childReads = 0u;
        while (!queue.empty() && visitedCount < limit) {
            Il2CppTransformHandle node = queue.front();
            queue.pop_front();
            ++visitedCount;

            std::string nodeName;
            if (ReadName(node, &nodeName) == Il2CppRuntimeStatus::Ok &&
                NamesEqual(nodeName, targetName, targetLen, caseInsensitive)) {
                if (outVisitedCount) *outVisitedCount = visitedCount;
                *outMatch = node;
                return Il2CppRuntimeStatus::Ok;
            }

            if (admittedCount >= limit || childReads >= limit) continue;
            int32_t count = 0;
            if (GetChildCount(node, &count) != Il2CppRuntimeStatus::Ok) continue;
            const int32_t boundedCount = std::min<int32_t>(count, kMaxChildrenPerNode);
            for (int32_t i = 0; i < boundedCount; ++i) {
                if (admittedCount >= limit || childReads >= limit) break;
                ++childReads;
                Il2CppTransformHandle child{};
                if (GetChild(node, i, &child) != Il2CppRuntimeStatus::Ok) continue;
                void* childTarget = nullptr;
                void* childKey = nullptr;
                if (ValidateAndResolveTarget(child, &childTarget, &childKey) != Il2CppRuntimeStatus::Ok) continue;
                if (visited.insert(childKey).second) {
                    queue.push_back(child);
                    ++admittedCount;
                }
            }
        }

        if (outVisitedCount) *outVisitedCount = visitedCount;
        return Il2CppRuntimeStatus::NotFound;
    } catch (...) {
        return Il2CppRuntimeStatus::BufferTooSmall;
    }
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::ReadPose(
    const Il2CppTransformHandle& transform,
    Il2CppTransformPose* outPose) const noexcept {
    if (!outPose) return Il2CppRuntimeStatus::InvalidArgument;
    *outPose = {};
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getPosition_ || !getRotation_) return Il2CppRuntimeStatus::MissingExport;

    void* callTarget = nullptr;
    const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(transform, &callTarget);
    if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

    getPosition_(callTarget, &outPose->position);
    getRotation_(callTarget, &outPose->rotation);

    if (getLocalPosition_ && getLocalRotation_) {
        getLocalPosition_(callTarget, &outPose->localPosition);
        getLocalRotation_(callTarget, &outPose->localRotation);
        outPose->hasLocalPose = true;
    }

    if (getLossyScale_) {
        getLossyScale_(callTarget, &outPose->lossyScale);
        outPose->hasLossyScale = true;
    }

    if (getChildCount_) {
        const int32_t c = getChildCount_(callTarget);
        outPose->childCount = c > 0 ? c : 0;
    }

    if (getGameObject_ && getActiveInHierarchy_) {
        void* go = getGameObject_(callTarget);
        if (go) {
            if (abiMode_ == Il2CppHierarchyAbiMode::Marshalled6000) {
                outPose->activeInHierarchy = (getActiveInHierarchy_(go) != 0u);
                outPose->hasActiveState = true;
            } else {
                auto* goObj = reinterpret_cast<Il2CppObject*>(go);
                void* goNative = nullptr;
                if (api_->TryReadCachedNativePtr(goObj, &goNative) == Il2CppRuntimeStatus::Ok && goNative &&
                    gameObjectClass_ && SafeCheckSubclass(api_->Exports(), goObj, gameObjectClass_)) {
                    outPose->activeInHierarchy = (getActiveInHierarchy_(go) != 0u);
                    outPose->hasActiveState = true;
                }
            }
        }
    }

    std::string name;
    if (ReadName(transform, &name) == Il2CppRuntimeStatus::Ok) {
        const size_t n = std::min<size_t>(name.size(), sizeof(outPose->name) - 1u);
        if (n > 0u) std::memcpy(outPose->name, name.data(), n);
        outPose->name[n] = '\0';
    }

    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::WriteWorldPose(
    const Il2CppTransformHandle& transform,
    const Il2CppVec3f& position,
    const Il2CppQuatf& rotation) const noexcept {
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!setPosition_ || !setRotation_) return Il2CppRuntimeStatus::MissingExport;
    if (!IsFiniteVec3(position) || !IsValidUnitQuat(rotation)) return Il2CppRuntimeStatus::InvalidArgument;

    void* callTarget = nullptr;
    const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(transform, &callTarget);
    if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

    setPosition_(callTarget, &position);
    setRotation_(callTarget, &rotation);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppTransformHierarchy::WriteLocalPose(
    const Il2CppTransformHandle& transform,
    const Il2CppVec3f& localPosition,
    const Il2CppQuatf& localRotation) const noexcept {
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!setLocalPosition_ || !setLocalRotation_) return Il2CppRuntimeStatus::MissingExport;
    if (!IsFiniteVec3(localPosition) || !IsValidUnitQuat(localRotation)) return Il2CppRuntimeStatus::InvalidArgument;

    void* callTarget = nullptr;
    const Il2CppRuntimeStatus targetStatus = ValidateAndResolveTarget(transform, &callTarget);
    if (targetStatus != Il2CppRuntimeStatus::Ok) return targetStatus;

    setLocalPosition_(callTarget, &localPosition);
    setLocalRotation_(callTarget, &localRotation);
    return Il2CppRuntimeStatus::Ok;
}

} // namespace ugevr::il2cpp

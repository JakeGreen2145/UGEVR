#pragma once

#include "Il2CppBridgeSupport.h"
#include <cmath>

namespace ugevr::il2cpp {

struct Il2CppVec3f {
    float x = 0, y = 0, z = 0;
};

struct Il2CppQuatf {
    float x = 0, y = 0, z = 0, w = 1;
};

struct UnityPose {
    Il2CppVec3f position{};
    Il2CppQuatf rotation{};

    static bool Finite(const Il2CppVec3f& v) noexcept {
        return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
    }

    static bool Unit(const Il2CppQuatf& q) noexcept {
        const float norm = q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w;
        return std::isfinite(norm) && std::fabs(norm - 1.0f) <= 0.004f;
    }

    bool Valid() const noexcept { return Finite(position) && Unit(rotation); }

    bool Matches(const UnityPose& other) const noexcept {
        const auto& a = rotation;
        const auto& b = other.rotation;
        return Valid() && std::fabs(position.x - other.position.x) <= 1e-3f &&
            std::fabs(position.y - other.position.y) <= 1e-3f &&
            std::fabs(position.z - other.position.z) <= 1e-3f &&
            std::fabs(a.x*b.x + a.y*b.y + a.z*b.z + a.w*b.w) >= 0.999f;
    }

    template<class C>
    static UnityPose FromC(const C& p) noexcept {
        return {{p.posX, p.posY, p.posZ}, {p.rotX, p.rotY, p.rotZ, p.rotW}};
    }

    template<class C>
    void CopyTo(C& p) const noexcept {
        p = {position.x, position.y, position.z, rotation.x, rotation.y, rotation.z, rotation.w};
    }
};
static_assert(sizeof(Il2CppVec3f) == 12 && sizeof(Il2CppQuatf) == 16 && sizeof(UnityPose) == 28);

// A setter or getter can destroy a Transform or rebind its wrapper. Resolve
// the original identity before each engine call, including rollback and verification.
struct TransformPoseCalls {
    void (*getPosition)(void*, Il2CppVec3f*) = nullptr;
    void (*setPosition)(void*, const Il2CppVec3f*) = nullptr;
    void (*getRotation)(void*, Il2CppQuatf*) = nullptr;
    void (*setRotation)(void*, const Il2CppQuatf*) = nullptr;

    bool CanRead() const noexcept { return getPosition && getRotation; }
    bool CanWrite() const noexcept { return setPosition && setRotation; }

    template<class Resolve>
    auto Read(Resolve resolve, UnityPose& result, uint64_t& faults, void* target = nullptr) const noexcept {
        using Status = decltype(resolve(target));
        auto status = target ? Status::Ok : resolve(target);
        if (status != Status::Ok) return status;
        UnityPose value;
        if (!SehReadInjected(&value.position, getPosition, target)) {
            ++faults;
            return Status::ReadFault;
        }
        status = resolve(target);
        if (status != Status::Ok) return status;
        if (!SehReadInjected(&value.rotation, getRotation, target)) {
            ++faults;
            return Status::ReadFault;
        }
        result = value;
        return Status::Ok;
    }

    template<class Resolve>
    auto Write(Resolve resolve, const UnityPose& value, uint64_t& faults,
               const UnityPose* previous = nullptr, bool* unchanged = nullptr) const noexcept {
        void* target = nullptr;
        auto status = resolve(target);
        using Status = decltype(status);
        if (unchanged) *unchanged = status != Status::Ok;
        if (status != Status::Ok) return status;
        if (!SehInvoke(setPosition, target, &value.position)) {
            ++faults;
            return Status::ReadFault;
        }
        status = resolve(target);
        if (status != Status::Ok) return status;
        if (SehInvoke(setRotation, target, &value.rotation)) return Status::Ok;
        ++faults;
        if (previous && resolve(target) == Status::Ok && SehInvoke(setPosition, target, &previous->position)) {
            // A faulting rotation setter may have written before it faulted.
            UnityPose actual;
            if (unchanged && Read(resolve, actual, faults) == Status::Ok) *unchanged = actual.Matches(*previous);
        }
        return Status::ReadFault;
    }

    template<class Resolve, class Diagnostics>
    auto Verify(Resolve resolve, const UnityPose& expected, UnityPose& actual, Diagnostics& diagnostics) const noexcept {
        auto status = Read(resolve, actual, diagnostics.readFaults);
        using Status = decltype(status);
        if (status != Status::Ok || actual.Matches(expected)) return status;
        ++diagnostics.verificationFailures;
        return Status::WriteVerificationFailed;
    }

    template<class Resolve, class Diagnostics>
    auto Restore(Resolve resolve, const UnityPose& original, Diagnostics& diagnostics) const noexcept {
        auto status = Write(resolve, original, diagnostics.readFaults);
        if (status != decltype(status)::Ok) return status;
        UnityPose actual;
        return Verify(resolve, original, actual, diagnostics);
    }
};

} // namespace ugevr::il2cpp

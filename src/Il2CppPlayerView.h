#pragma once
#include "Il2CppIcallBridge.h"
#include "../vendor/openvr.h"

namespace ugevr::il2cpp::view {
// Unity's world-to-camera matrix already looks down -Z. Compose OpenVR
// tracking-space transforms on the left without another handedness flip.
inline Il2CppMat4 Product(const Il2CppMat4& a, const Il2CppMat4& b) {
    Il2CppMat4 result{};
    for (int i = 0; i < 4; ++i)
        for (int j = 0; j < 4; ++j)
            for (int k = 0; k < 4; ++k)
                result.m[i + j * 4] += a.m[i + k * 4] * b.m[k + j * 4];
    return result;
}

inline Il2CppMat4 Pose(const vr::HmdMatrix34_t& pose, float units) {
    Il2CppMat4 result{};
    for (int i = 0; i < 3; ++i)
        for (int j = 0; j < 4; ++j)
            result.m[i + 4 * j] = pose.m[i][j] * (j == 3 ? units : 1.f);
    result.m[15] = 1;
    return result;
}

inline Il2CppMat4 InverseRigid(const Il2CppMat4& a) {
    Il2CppMat4 result{};
    for (int i = 0; i < 3; ++i)
        for (int j = 0; j < 3; ++j) {
            result.m[i + 4 * j] = a.m[j + 4 * i];
            result.m[i + 12] -= a.m[j + 4 * i] * a.m[j + 12];
        }
    result.m[15] = 1;
    return result;
}

inline Il2CppMat4 LevelCamera(const Il2CppMat4& camera) {
    const auto world = InverseRigid(camera);
    const float length = std::hypot(world.m[8], world.m[10]);
    if (length < 0.0001f) return camera;
    const float x = world.m[8] / length, z = world.m[10] / length;
    return InverseRigid({{-z, 0, x, 0, 0, 1, 0, 0, x, 0, z, 0,
                           world.m[12], world.m[13], world.m[14], 1}});
}

// OpenVR's raw vertical tangents increase downwards. Unity expects an
// asymmetric CPU projection with near/far mapped to -1/+1.
inline Il2CppMat4 Projection(float left, float right, float top, float bottom, float n, float f) {
    return {{2 / (right - left), 0, 0, 0,
             0, 2 / (bottom - top), 0, 0,
             (right + left) / (right - left), -(bottom + top) / (bottom - top), -(f + n) / (f - n), -1,
             0, 0, -2 * f * n / (f - n), 0}};
}
} // namespace ugevr::il2cpp::view

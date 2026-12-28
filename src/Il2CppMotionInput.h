#pragma once
#include "Il2CppTransport.h"
#include "Il2CppTransformPose.h"
#include "UniversalNativeInputCoordinator.h"

namespace ugevr::il2cpp {
struct MotionInput {
    explicit MotionInput(input::RealXInputDispatch real = {});
    input::UniversalNativeInputCoordinator coordinator;
    bool enabled{}, left{}, haptics{}, attach{}, latched{}, active{};
    std::string turn, target, movement;
    float snap{}, smooth{}, yaw{};
    uint64_t lastTick{}, vibration{};
    ScopedIl2CppGcHandle held;
    void* identity{};
    bool modern{};
    TransformPoseCalls local;
    UnityPose original{};
    Il2CppRuntimeApi* runtime{};

    float Turn(float stick, float seconds);
    void Feed(input::VrControllerPairState controls, float seconds);
    void Begin(Il2CppRuntimeApi&, Il2CppObject*, Transport&, Il2CppMat4& origin, float units, bool injected);
    void Restore();
    void Stop();
    static UnityPose LocalPose(const Il2CppMat4& relative, float units);
};
}

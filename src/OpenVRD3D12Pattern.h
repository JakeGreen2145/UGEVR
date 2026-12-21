#pragma once
#include "OpenVRD3D12Submission.h"
#include <array>

namespace ugevr::d3d12 {

constexpr unsigned SceneWarmupCap = 64;
constexpr unsigned SceneScoredFrame = SceneWarmupCap + 1;

inline bool ValidOpenVRPattern(OpenVRFrame frame) noexcept {
    return frame.generation > 0 && frame.generation <= 254 &&
           frame.number > 0 && frame.number <= 250 && frame.revision > 0;
}

inline std::array<uint8_t, 4> OpenVRPatternPixel(OpenVRFrame frame, unsigned eye, unsigned band) noexcept {
    const auto generation = static_cast<uint8_t>(frame.generation);
    const auto marker = static_cast<uint8_t>(frame.number + (eye ? 2 - band : band));
    return eye ? std::array<uint8_t, 4>{generation, 255, marker, 255} :
                 std::array<uint8_t, 4>{255, generation, marker, 255};
}

}

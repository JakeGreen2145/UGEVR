#pragma once

#include <atomic>
#include <cmath>
#include <cstdint>

namespace ugevr::d3d12 {

// One immutable visual snapshot per queued Scene pair. The managed owner
// updates it only before queueing the next pair, after callback join.
inline std::atomic<int> sceneVisual{0};

struct SceneInteraction {
    bool baseline{}, moved{}, recentered{}, released{}, priorPressed{};
    float origin{}, raw{}, relative{};

    bool Sample(float x, bool pressed) noexcept {
        if (!std::isfinite(x) || std::abs(x) > 10.f) return false;
        if (!baseline) {
            if (pressed) return false;
            baseline = true;
            origin = x;
        }
        raw = x;
        relative = x - origin;
        if (!recentered) moved |= std::abs(relative) >= .05f;
        if (pressed && !priorPressed && !recentered) {
            if (!moved || std::abs(relative) < .05f) return false;
            origin = x;
            relative = 0;
            recentered = true;
        }
        if (recentered && priorPressed && !pressed) released = true;
        priorPressed = pressed;
        return true;
    }

    int Visual() const noexcept {
        const int shift = static_cast<int>(std::round(relative * 24.f));
        return (shift < -12 ? -12 : shift > 12 ? 12 : shift) + 13 + (released ? 32 : 0);
    }
};

}

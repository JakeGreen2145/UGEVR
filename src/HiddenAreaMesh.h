#pragma once
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>

namespace ugevr {
struct HiddenAreaMesh {
    // Unity's default 16-bit indices. Never truncate an oversized runtime mesh.
    static constexpr uint32_t Limit = 65532;
    std::vector<float> xy;
    uint64_t generation = 0;

    void Reset() noexcept {
        static std::atomic<uint64_t> serial{};
        generation = ++serial;
        xy.clear();
    }

    // Unit texture coordinates in the submitted view. Preserve off-screen
    // vertices for hardware clipping: clamping changes triangle edges.
    bool Append(double u, double v) {
        float x = static_cast<float>(2 * u - 1);
        float y = static_cast<float>(2 * v - 1);
        if (!std::isfinite(x) || !std::isfinite(y)) {
            xy.clear();
            return false;
        }
        xy.push_back(x);
        xy.push_back(y);
        return true;
    }

    int Read(float* pairs, int capacity, int* count, uint64_t* version) const noexcept {
        if (count) *count = 0;
        if (version) *version = 0;
        if (!count || !version || capacity < 0 || (!pairs && capacity)) return 0;
        *count = static_cast<int>(xy.size() / 2);
        *version = generation;
        if (pairs && capacity < *count) return 0;
        if (pairs && *count) std::memcpy(pairs, xy.data(), xy.size() * sizeof(float));
        return generation != 0;
    }
};
}

#pragma once
#include "../../vendor/openxr/openxr.h"
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>

namespace ugevr::openxr::direct {

struct Pixel {
    uint8_t b, g, r, a;
    bool operator==(Pixel p) const noexcept { return b == p.b && g == p.g && r == p.r && a == p.a; }
};
static_assert(sizeof(Pixel) == 4);

using Position = std::array<double, 2>;
inline Pixel Background(unsigned sequence, unsigned eye) noexcept {
    return eye ? Pixel{255, static_cast<uint8_t>(sequence * 31), 32, 255} :
                 Pixel{32, static_cast<uint8_t>(sequence * 31), 255, 255};
}
inline constexpr Pixel markers[] = {{255, 0, 255, 255}, {255, 255, 0, 255}};

inline bool Project(const XrView& view, XrVector3f point, Position& output) noexcept {
    const auto& q = view.pose.orientation;
    const auto& p = view.pose.position;
    const auto norm = q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w;
    if (!(std::abs(norm - 1) < .001)) return false;
    // Rotate the world-space offset by the inverse of the located eye pose.
    const double x = point.x - p.x, y = point.y - p.y, z = point.z - p.z;
    const double ux = -q.x, uy = -q.y, uz = -q.z;
    const double tx = 2 * (uy*z - uz*y), ty = 2 * (uz*x - ux*z), tz = 2 * (ux*y - uy*x);
    const double vx = x + q.w*tx + uy*tz - uz*ty, vy = y + q.w*ty + uz*tx - ux*tz;
    const double depth = -(z + q.w*tz + ux*ty - uy*tx);
    const double left = std::tan(view.fov.angleLeft), right = std::tan(view.fov.angleRight);
    const double down = std::tan(view.fov.angleDown), up = std::tan(view.fov.angleUp);
    if (!(depth > .01 && right > left && up > down)) return false;
    output = {(vx / depth - left) / (right - left), (up - vy / depth) / (up - down)};
    return output[0] > .08 && output[0] < .92 && output[1] > .08 && output[1] < .92;
}

struct Layout {
    double left{}, top{}, eyeWidth{}, height{};
};
inline Layout Fit(uint32_t width, uint32_t height, uint32_t eyeWidth, uint32_t eyeHeight) noexcept {
    if (!eyeWidth || !eyeHeight) return {};
    const double scale = (std::min)(width / (2. * eyeWidth), height / double(eyeHeight));
    const double fitWidth = eyeWidth * scale, fitHeight = eyeHeight * scale;
    return {(width - 2 * fitWidth) / 2, (height - fitHeight) / 2, fitWidth, fitHeight};
}

struct Measurement {
    std::array<std::array<unsigned, 2>, 2> counts{};
    std::array<std::array<Position, 2>, 2> centers{};
    std::array<double, 2> disparity{};
};

inline bool Score(const Pixel* pixels, uint32_t width, uint32_t height, Layout fit, unsigned sequence,
    const std::array<std::array<Position, 2>, 2>& projected, Measurement& measured) noexcept {
    measured = {};
    if (!pixels || width < 8 || height < 4 || width > 4096 || height > 2048 ||
        !(fit.eyeWidth > 4 && fit.height > 4)) return false;
    for (unsigned eye = 0; eye < 2; ++eye) {
        const double left = fit.left + eye * fit.eyeWidth;
        const auto x0 = static_cast<unsigned>(left + .5), x1 = static_cast<unsigned>(left + fit.eyeWidth);
        const auto y0 = static_cast<unsigned>(fit.top + .5), y1 = static_cast<unsigned>(fit.top + fit.height);
        if (x1 > width || y1 > height) return false;
        const auto sampleX = static_cast<unsigned>(left + fit.eyeWidth * .5);
        const auto sampleY = static_cast<unsigned>(fit.top + fit.height * .5);
        if (!(pixels[sampleY * width + sampleX] == Background(sequence, eye))) return false;
        for (unsigned y = y0; y < y1; ++y) for (unsigned x = x0; x < x1; ++x) {
            const auto pixel = pixels[y * width + x];
            for (unsigned m = 0; m < 2; ++m) if (pixel == markers[m]) {
                ++measured.counts[eye][m];
                auto& center = measured.centers[eye][m];
                center[0] += x + .5;
                center[1] += y + .5;
            }
        }
        for (unsigned m = 0; m < 2; ++m) {
            const auto n = measured.counts[eye][m];
            if (n < 4) return false;
            auto& center = measured.centers[eye][m];
            center[0] = center[0] / n - left;
            center[1] = center[1] / n - fit.top;
            if (std::abs(center[0] - projected[eye][m][0] * fit.eyeWidth) > 2 ||
                std::abs(center[1] - projected[eye][m][1] * fit.height) > 2) return false;
        }
    }
    for (unsigned m = 0; m < 2; ++m) measured.disparity[m] = measured.centers[0][m][0] - measured.centers[1][m][0];
    return measured.disparity[0] > measured.disparity[1] + 1 && measured.disparity[1] > 0;
}

}

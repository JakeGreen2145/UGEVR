#include "Projection.h"
#include <cstdio>
#include <vector>

int main() {
    using namespace ugevr::openxr::direct;
    XrView left{}, right{};
    left.pose.orientation.w = right.pose.orientation.w = 1;
    left.pose.position.x = -.06f;
    right.pose.position.x = .06f;
    left.fov = right.fov = {-.785398f, .785398f, .785398f, -.785398f};
    std::array<std::array<Position, 2>, 2> expected{};
    for (unsigned eye = 0; eye < 2; ++eye) {
        const auto& view = eye ? right : left;
        if (!Project(view, {0, .125f, -.5f}, expected[eye][0]) ||
            !Project(view, {0, -.5f, -2.f}, expected[eye][1])) return 1;
    }
    if (std::abs(expected[0][0][0] - .56) > .001 || std::abs(expected[1][1][0] - .485) > .001 ||
        std::abs(expected[0][0][1] - .375) > .001 || std::abs(expected[1][1][1] - .625) > .001) return 2;
    Position refused{};
    if (Project(left, {0, 0, 1}, refused)) return 3;
    left.pose.orientation = {};
    if (Project(left, {0, 0, -1}, refused)) return 4;

    constexpr unsigned width = 256, height = 160;
    const auto fit = Fit(width, height, 128, 128);
    if (fit.left != 0 || fit.top != 16 || fit.eyeWidth != 128 || fit.height != 128) return 5;
    std::vector<Pixel> image(width * height);
    constexpr unsigned centers[2][2] = {{72, 66}, {56, 62}};
    for (unsigned eye = 0; eye < 2; ++eye) {
        for (unsigned y = 16; y < 144; ++y)
            for (unsigned x = 0; x < 128; ++x) image[y * width + eye * 128 + x] = Background(2, eye);
        for (unsigned mark = 0; mark < 2; ++mark) {
            const unsigned centerY = mark ? 96 : 64;
            for (unsigned y = centerY - 3; y < centerY + 3; ++y)
                for (unsigned x = centers[eye][mark] - 3; x < centers[eye][mark] + 3; ++x)
                    image[y * width + eye * 128 + x] = markers[mark];
        }
    }
    Measurement measured{};
    if (!Score(image.data(), width, height, fit, 2, expected, measured) ||
        measured.disparity[0] != 16 || measured.disparity[1] != 4) return 6;
    if (Score(image.data(), width, height, fit, 3, expected, measured)) return 7;
    for (unsigned y = 0; y < height; ++y)
        for (unsigned x = 0; x < width / 2; ++x) std::swap(image[y * width + x], image[y * width + x + width / 2]);
    if (Score(image.data(), width, height, fit, 2, expected, measured)) return 8;
    std::puts("Projection, fitted stereo joint, stale frame and swapped eye controls passed.");
}

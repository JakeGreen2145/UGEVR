#pragma once
#include <cstdint>

namespace stereo_mock {
constexpr uint32_t kReplaceLeftColorOnFirstRender = 1u << 5;
constexpr uint32_t kReplaceLeftDepthOnSecondRender = 1u << 6;
constexpr uint32_t kStripCoreStereo = 1u << 4;
constexpr uint32_t kStripRtInternalCreate = 1u << 1;
constexpr uint32_t kDestroyCameraOnFirstRender = 1u << 2;
constexpr uint32_t kNoPrimaryCamera = 1u << 3;
constexpr uint32_t kStripCameraRenderOnly = 1u << 0;
}

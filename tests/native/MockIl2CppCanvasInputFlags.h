#pragma once

#include <cstdint>

// Faults shared by the individual bridge contracts and the combined runtime.
constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kRejectRestoreRenderMode = 1u << 1;
constexpr uint32_t kStripSetters = 1u << 2;
constexpr uint32_t kStripPlaneDistanceSetter = 1u << 3;
constexpr uint32_t kRejectRenderModeChange = 1u << 4;
constexpr uint32_t kDestroyCanvasOnSetRenderMode = 1u << 5;
constexpr uint32_t kDestroyCanvasOnSetPlaneDistance = 1u << 6;
constexpr uint32_t kStripAxisRaw = 1u << 7;
constexpr uint32_t kStripAllAxis = 1u << 8;
constexpr uint32_t kStripMousePos = 1u << 9;
constexpr uint32_t kFaultOnGetKey = 1u << 10;
constexpr uint32_t kReturnNanAxis = 1u << 11;

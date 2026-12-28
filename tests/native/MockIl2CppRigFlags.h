#pragma once
#include <cstdint>

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripLocal = 1u << 1;
constexpr uint32_t kRejectRestoreWrite = 1u << 2;
constexpr uint32_t kFaultOnSetRotation = 1u << 3;
constexpr uint32_t kDestroyOnSetPosition = 1u << 4;
constexpr uint32_t kRebindOnSetPosition = 1u << 5;
constexpr uint32_t kFaultAfterPosition = 1u << 6;
constexpr uint32_t kFaultAfterRotation = 1u << 7;

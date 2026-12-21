#pragma once

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <array>
#include <atomic>
#include <cstdint>
#include <deque>
#include <mutex>
#include <windows.h>

namespace ugevr::input {

enum class RawInputTurnMode : uint32_t {
    Smooth = 0,
    Snap = 1,
};

// Bitmask allowing managed 6DOF weapon/hand attachments to suppress specific
// RawInput channels (e.g. mouse aim + LMB/RMB) while keeping WASD/menu active.
enum RawInputSuppressionFlags : uint32_t {
    RawSuppressNone = 0u,
    RawSuppressMovementKeys = 1u << 0, // W/A/S/D + Sprint
    RawSuppressMouseLook = 1u << 1,    // Mouse X/Y deltas
    RawSuppressMouseButtons = 1u << 2, // LMB/RMB
    RawSuppressActionKeys = 1u << 3,   // Space / E / Ctrl
};

struct RawInputVrHand {
    bool connected = false;
    float thumbstickX = 0.0f;
    float thumbstickY = 0.0f;
    float trigger = 0.0f;
    float grip = 0.0f;
    bool primaryButton = false;   // Right: Jump (Space), Left: Interact (E)
    bool secondaryButton = false; // Right: Crouch (Ctrl), Left: Reload (R)
    bool thumbstickClick = false; // Left: Sprint (Shift)
    bool menuButton = false;      // Left: Esc
};

struct RawInputVrSnapshot {
    RawInputVrHand left{};
    RawInputVrHand right{};
    float deltaSeconds = 0.0f;
};

struct RawInputFallbackConfig {
    bool enabled = true;
    uint32_t sixDofSuppressionMask = RawSuppressNone;
    RawInputTurnMode turnMode = RawInputTurnMode::Smooth;
    float stickDeadzone = 0.12f;
    float keyAxisThreshold = 0.35f;
    float triggerClickThreshold = 0.55f;
    float smoothYawDotsPerSec = 900.0f;
    float smoothPitchDotsPerSec = 650.0f;
    LONG snapTurnDots = 180;
    float snapEngageThreshold = 0.65f;
    float snapReleaseThreshold = 0.30f;
    bool enablePitchLook = false; // Default yaw-only for VR comfort; HMD handles pitch.
    bool invertPitch = false;
};

struct RealRawInputDispatch {
    UINT(WINAPI* getRawInputData)(
        HRAWINPUT hRawInput,
        UINT uiCommand,
        LPVOID pData,
        PUINT pcbSize,
        UINT cbSizeHeader) = nullptr;
    UINT(WINAPI* getRawInputBuffer)(
        PRAWINPUT pData,
        PUINT pcbSize,
        UINT cbSizeHeader) = nullptr;
};

// Universal OS-boundary Win32 RawInput (mouse + keyboard) VR fallback engine.
// Generates authentic RAWINPUT mouse-delta and keyboard make/break records from
// VR controller state, serves GetRawInputData / GetRawInputBuffer hooks, and
// guarantees stuck-key/button release on disconnect, disable, or 6DOF suppression.
class NativeRawInputFallback final {
public:
    static constexpr size_t kMaxQueuedEvents = 128;

    explicit NativeRawInputFallback(
        const RawInputFallbackConfig& config = {},
        const RealRawInputDispatch& realDispatch = {}) noexcept;

    void Configure(const RawInputFallbackConfig& config) noexcept;
    void SetRealDispatch(const RealRawInputDispatch& realDispatch) noexcept;
    void SetSixDofSuppression(uint32_t suppressionMask) noexcept;

    // Advances VR input state by `snapshot.deltaSeconds`, queuing any synthetic
    // mouse-delta, mouse-button, or keyboard make/break RAWINPUT events.
    // Returns the number of newly queued synthetic events.
    uint32_t UpdateVrState(const RawInputVrSnapshot& snapshot) noexcept;

    // Dequeues the next synthetic HRAWINPUT handle (for WM_INPUT injection) or
    // returns nullptr when no synthetic events are pending.
    [[nodiscard]] HRAWINPUT PopSyntheticHandle() noexcept;
    [[nodiscard]] bool IsSyntheticHandle(HRAWINPUT handle) const noexcept;
    [[nodiscard]] size_t PendingEventCount() const noexcept;

    // Hooked Win32 RawInput API entry points.
    [[nodiscard]] UINT GetRawInputData(
        HRAWINPUT hRawInput,
        UINT uiCommand,
        LPVOID pData,
        PUINT pcbSize,
        UINT cbSizeHeader) noexcept;
    [[nodiscard]] UINT GetRawInputBuffer(
        PRAWINPUT pData,
        PUINT pcbSize,
        UINT cbSizeHeader) noexcept;

    // Query for GetAsyncKeyState / GetKeyState fallback hooks.
    [[nodiscard]] bool IsVirtualKeyHeld(uint16_t vk) const noexcept;
    [[nodiscard]] bool IsMouseButtonHeld(bool rightButton) const noexcept;

private:
    struct QueuedEvent {
        HRAWINPUT handle = nullptr;
        RAWINPUT data{};
    };

    enum KeySlot : size_t {
        KeyW = 0,
        KeyS,
        KeyA,
        KeyD,
        KeySpace,
        KeyCtrl,
        KeyE,
        KeyR,
        KeyShift,
        KeyEsc,
        KeyCount,
    };

    static constexpr uint16_t kKeyVks[KeyCount] = {
        'W', 'S', 'A', 'D', VK_SPACE, VK_LCONTROL, 'E', 'R', VK_LSHIFT, VK_ESCAPE
    };
    static constexpr uint16_t kKeyScanCodes[KeyCount] = {
        0x11, 0x1F, 0x1E, 0x20, 0x39, 0x1D, 0x12, 0x13, 0x2A, 0x01
    };

    static constexpr size_t kPoppedTableSize = 256;
    static constexpr size_t kPoppedTableMask = kPoppedTableSize - 1u;
    static constexpr uint16_t kHeldLmbBit = uint16_t{1u << KeyCount};
    static constexpr uint16_t kHeldRmbBit = uint16_t{1u << (KeyCount + 1u)};

    static size_t PoppedIndex(HRAWINPUT handle) noexcept {
        return static_cast<size_t>(reinterpret_cast<uintptr_t>(handle)) & kPoppedTableMask;
    }

    static bool IsReleaseEvent(const RAWINPUT& ri) noexcept;
    static bool IsPureMouseMove(const RAWINPUT& ri) noexcept;
    bool MakeRoomForEventLocked(bool isReleaseEvent) noexcept;
    HRAWINPUT AllocateSyntheticHandleLocked() noexcept;
    void ClearPoppedTableLocked() noexcept;
    void InsertPoppedLocked(HRAWINPUT handle, const RAWINPUT& data) noexcept;
    int FindPoppedIndexLocked(HRAWINPUT handle) const noexcept;
    void ErasePoppedAtLocked(size_t idx) noexcept;
    void SyncHeldMaskLocked() noexcept;
    void EnqueueMouseLocked(LONG dx, LONG dy, USHORT buttonFlags) noexcept;
    void EnqueueKeyLocked(KeySlot slot, bool down) noexcept;
    void ReleaseKeysInMaskLocked(bool releaseMove, bool releaseAction, bool releaseMenu) noexcept;
    void ReleaseMouseButtonsLocked() noexcept;
    void ReleaseAllHeldLocked() noexcept;

    mutable std::mutex mutex_;
    RawInputFallbackConfig config_{};
    RealRawInputDispatch real_{};
    std::atomic<decltype(RealRawInputDispatch::getRawInputData)> realGetRawInputData_{nullptr};
    std::atomic<decltype(RealRawInputDispatch::getRawInputBuffer)> realGetRawInputBuffer_{nullptr};
    std::atomic<size_t> pendingCount_{0};
    std::atomic<uint16_t> heldMask_{0};

    std::deque<QueuedEvent> queue_;
    std::array<QueuedEvent, kPoppedTableSize> poppedTable_{};
    size_t poppedCount_ = 0;
    uintptr_t nextHandleTag_ = 1;

    std::array<bool, KeyCount> heldKeys_{};
    bool heldLmb_ = false;
    bool heldRmb_ = false;
    bool snapArmed_ = true;
    bool preferPhysicalNext_ = false;
    float accumX_ = 0.0f;
    float accumY_ = 0.0f;
};

} // namespace ugevr::input

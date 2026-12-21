#include "NativeRawInputFallback.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace ugevr::input {

namespace {

constexpr uintptr_t kSyntheticHandleMarker = uintptr_t{0x5547560000000000ULL};
constexpr uintptr_t kSyntheticHandleMask = uintptr_t{0xFFFFFF0000000000ULL};

float Clamp(float v, float lo, float hi) noexcept {
    if (!std::isfinite(v)) return 0.0f;
    return (std::max)(lo, (std::min)(hi, v));
}

float ApplyDeadzone(float v, float dz) noexcept {
    const float clamped = Clamp(v, -1.0f, 1.0f);
    const float dead = Clamp(dz, 0.0f, 0.95f);
    const float mag = std::fabs(clamped);
    if (mag <= dead) return 0.0f;
    const float rescaled = (mag - dead) / (1.0f - dead);
    return (clamped < 0.0f) ? -rescaled : rescaled;
}

size_t AlignedRawInputSize() noexcept {
    constexpr size_t align = sizeof(void*);
    return (sizeof(RAWINPUT) + align - 1u) & ~(align - 1u);
}

} // namespace

NativeRawInputFallback::NativeRawInputFallback(
    const RawInputFallbackConfig& config,
    const RealRawInputDispatch& realDispatch) noexcept
    : config_(config), real_(realDispatch) {}

void NativeRawInputFallback::Configure(const RawInputFallbackConfig& config) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    config_ = config;
    if (!config_.enabled) {
        ReleaseAllHeldLocked();
    } else {
        const uint32_t sup = config_.sixDofSuppressionMask;
        ReleaseKeysInMaskLocked((sup & RawSuppressMovementKeys) != 0,
                                (sup & RawSuppressActionKeys) != 0, false);
        if (sup & RawSuppressMouseButtons) ReleaseMouseButtonsLocked();
        if (sup & RawSuppressMouseLook) {
            accumX_ = 0.0f;
            accumY_ = 0.0f;
        }
    }
}

void NativeRawInputFallback::SetRealDispatch(const RealRawInputDispatch& realDispatch) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    real_ = realDispatch;
}

void NativeRawInputFallback::SetSixDofSuppression(uint32_t suppressionMask) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    config_.sixDofSuppressionMask = suppressionMask;
    ReleaseKeysInMaskLocked((suppressionMask & RawSuppressMovementKeys) != 0,
                            (suppressionMask & RawSuppressActionKeys) != 0, false);
    if (suppressionMask & RawSuppressMouseButtons) ReleaseMouseButtonsLocked();
    if (suppressionMask & RawSuppressMouseLook) {
        accumX_ = 0.0f;
        accumY_ = 0.0f;
    }
}

HRAWINPUT NativeRawInputFallback::AllocateSyntheticHandleLocked() noexcept {
    const uintptr_t tag = (nextHandleTag_++ & uintptr_t{0x000000FFFFFFFFFFULL});
    return reinterpret_cast<HRAWINPUT>(kSyntheticHandleMarker | (tag ? tag : 1u));
}

bool NativeRawInputFallback::IsSyntheticHandle(HRAWINPUT handle) const noexcept {
    const auto val = reinterpret_cast<uintptr_t>(handle);
    return (val & kSyntheticHandleMask) == kSyntheticHandleMarker;
}

bool NativeRawInputFallback::IsReleaseEvent(const RAWINPUT& ri) noexcept {
    if (ri.header.dwType == RIM_TYPEKEYBOARD) {
        return (ri.data.keyboard.Flags & RI_KEY_BREAK) != 0;
    }
    if (ri.header.dwType == RIM_TYPEMOUSE) {
        constexpr USHORT kReleaseFlags =
            RI_MOUSE_LEFT_BUTTON_UP | RI_MOUSE_RIGHT_BUTTON_UP |
            RI_MOUSE_MIDDLE_BUTTON_UP | RI_MOUSE_BUTTON_4_UP | RI_MOUSE_BUTTON_5_UP;
        return (ri.data.mouse.usButtonFlags & kReleaseFlags) != 0;
    }
    return false;
}

bool NativeRawInputFallback::IsPureMouseMove(const RAWINPUT& ri) noexcept {
    return ri.header.dwType == RIM_TYPEMOUSE && ri.data.mouse.usButtonFlags == 0;
}

bool NativeRawInputFallback::MakeRoomForEventLocked(bool /*isReleaseEvent*/) noexcept {
    if (queue_.size() < kMaxQueuedEvents) return true;

    // 1. Prefer evicting the oldest pure mouse-move event.
    for (auto it = queue_.begin(); it != queue_.end(); ++it) {
        if (IsPureMouseMove(it->data)) {
            queue_.erase(it);
            return true;
        }
    }
    // 2. Otherwise evict the oldest non-release event so key-up/button-up are never lost.
    //    Because pending release events are deduplicated per control (<= KeyCount + 2 << kMaxQueuedEvents),
    //    this guarantees queue_.size() never exceeds kMaxQueuedEvents.
    for (auto it = queue_.begin(); it != queue_.end(); ++it) {
        if (!IsReleaseEvent(it->data)) {
            queue_.erase(it);
            return true;
        }
    }
    return false;
}

void NativeRawInputFallback::EnqueueMouseLocked(LONG dx, LONG dy, USHORT buttonFlags) noexcept {
    if (dx == 0 && dy == 0 && buttonFlags == 0) return;
    // Coalesce consecutive pure mouse-move deltas to prevent queue overflow.
    if (buttonFlags == 0 && !queue_.empty() && IsPureMouseMove(queue_.back().data)) {
        queue_.back().data.data.mouse.lLastX += dx;
        queue_.back().data.data.mouse.lLastY += dy;
        return;
    }
    constexpr USHORT kReleaseFlags =
        RI_MOUSE_LEFT_BUTTON_UP | RI_MOUSE_RIGHT_BUTTON_UP |
        RI_MOUSE_MIDDLE_BUTTON_UP | RI_MOUSE_BUTTON_4_UP | RI_MOUSE_BUTTON_5_UP;
    const USHORT incomingReleaseBits = static_cast<USHORT>(buttonFlags & kReleaseFlags);
    if (incomingReleaseBits != 0) {
        // Deduplicate pending release bits for the same mouse button(s) so repeated
        // press/release cycles cannot accumulate unbounded duplicate releases.
        for (auto it = queue_.begin(); it != queue_.end(); ) {
            if (it->data.header.dwType == RIM_TYPEMOUSE &&
                (it->data.data.mouse.usButtonFlags & incomingReleaseBits) != 0) {
                it->data.data.mouse.usButtonFlags =
                    static_cast<USHORT>(it->data.data.mouse.usButtonFlags & ~incomingReleaseBits);
                if (it->data.data.mouse.usButtonFlags == 0 &&
                    it->data.data.mouse.lLastX == 0 &&
                    it->data.data.mouse.lLastY == 0) {
                    it = queue_.erase(it);
                    continue;
                }
            }
            ++it;
        }
    }

    const bool isRelease = incomingReleaseBits != 0;
    if (!MakeRoomForEventLocked(isRelease)) return;
    QueuedEvent ev{};
    ev.handle = AllocateSyntheticHandleLocked();
    ev.data.header.dwType = RIM_TYPEMOUSE;
    ev.data.header.dwSize = static_cast<DWORD>(sizeof(RAWINPUT));
    ev.data.header.hDevice = reinterpret_cast<HANDLE>(uintptr_t{0x55475601u});
    ev.data.header.wParam = RIM_INPUT;
    ev.data.data.mouse.usFlags = MOUSE_MOVE_RELATIVE;
    ev.data.data.mouse.usButtonFlags = buttonFlags;
    ev.data.data.mouse.usButtonData = 0;
    ev.data.data.mouse.lLastX = dx;
    ev.data.data.mouse.lLastY = dy;
    queue_.push_back(ev);
}

void NativeRawInputFallback::EnqueueKeyLocked(KeySlot slot, bool down) noexcept {
    if (heldKeys_[slot] == down) return;
    heldKeys_[slot] = down;
    if (!down) {
        // Deduplicate any earlier pending release for this same VKey so each
        // control holds at most one pending RI_KEY_BREAK in the queue.
        const uint16_t vk = kKeyVks[slot];
        for (auto it = queue_.begin(); it != queue_.end(); ) {
            if (it->data.header.dwType == RIM_TYPEKEYBOARD &&
                it->data.data.keyboard.VKey == vk &&
                (it->data.data.keyboard.Flags & RI_KEY_BREAK) != 0) {
                it = queue_.erase(it);
            } else {
                ++it;
            }
        }
    }
    if (!MakeRoomForEventLocked(!down)) return;
    QueuedEvent ev{};
    ev.handle = AllocateSyntheticHandleLocked();
    ev.data.header.dwType = RIM_TYPEKEYBOARD;
    ev.data.header.dwSize = static_cast<DWORD>(sizeof(RAWINPUT));
    ev.data.header.hDevice = reinterpret_cast<HANDLE>(uintptr_t{0x55475602u});
    ev.data.header.wParam = RIM_INPUT;
    ev.data.data.keyboard.MakeCode = kKeyScanCodes[slot];
    ev.data.data.keyboard.Flags = down ? RI_KEY_MAKE : RI_KEY_BREAK;
    ev.data.data.keyboard.VKey = kKeyVks[slot];
    ev.data.data.keyboard.Message = down ? WM_KEYDOWN : WM_KEYUP;
    queue_.push_back(ev);
}

void NativeRawInputFallback::ReleaseKeysInMaskLocked(bool releaseMove, bool releaseAction, bool releaseMenu) noexcept {
    if (releaseMove) {
        EnqueueKeyLocked(KeyW, false);
        EnqueueKeyLocked(KeyS, false);
        EnqueueKeyLocked(KeyA, false);
        EnqueueKeyLocked(KeyD, false);
        EnqueueKeyLocked(KeyShift, false);
    }
    if (releaseAction) {
        EnqueueKeyLocked(KeySpace, false);
        EnqueueKeyLocked(KeyCtrl, false);
        EnqueueKeyLocked(KeyE, false);
        EnqueueKeyLocked(KeyR, false);
    }
    if (releaseMenu) {
        EnqueueKeyLocked(KeyEsc, false);
    }
}

void NativeRawInputFallback::ReleaseMouseButtonsLocked() noexcept {
    USHORT flags = 0;
    if (heldLmb_) {
        heldLmb_ = false;
        flags |= RI_MOUSE_LEFT_BUTTON_UP;
    }
    if (heldRmb_) {
        heldRmb_ = false;
        flags |= RI_MOUSE_RIGHT_BUTTON_UP;
    }
    if (flags) EnqueueMouseLocked(0, 0, flags);
}

void NativeRawInputFallback::ReleaseAllHeldLocked() noexcept {
    ReleaseKeysInMaskLocked(true, true, true);
    ReleaseMouseButtonsLocked();
    accumX_ = 0.0f;
    accumY_ = 0.0f;
    snapArmed_ = true;
}

uint32_t NativeRawInputFallback::UpdateVrState(const RawInputVrSnapshot& snapshot) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    const size_t before = queue_.size();

    const bool anyConnected = snapshot.left.connected || snapshot.right.connected;
    if (!config_.enabled || !anyConnected) {
        ReleaseAllHeldLocked();
        return static_cast<uint32_t>(queue_.size() >= before ? queue_.size() - before : 0);
    }

    const uint32_t sup = config_.sixDofSuppressionMask;
    const auto& left = snapshot.left;
    const auto& right = snapshot.right;
    const float dt = (std::isfinite(snapshot.deltaSeconds) && snapshot.deltaSeconds > 0.0f)
        ? (std::min)(snapshot.deltaSeconds, 0.25f)
        : 0.0f;

    // 1. Movement keys (Left stick -> WASD, Left stick click -> Shift)
    if (!left.connected || (sup & RawSuppressMovementKeys)) {
        ReleaseKeysInMaskLocked(true, false, false);
    } else {
        EnqueueKeyLocked(KeyW, left.thumbstickY >= config_.keyAxisThreshold);
        EnqueueKeyLocked(KeyS, left.thumbstickY <= -config_.keyAxisThreshold);
        EnqueueKeyLocked(KeyA, left.thumbstickX <= -config_.keyAxisThreshold);
        EnqueueKeyLocked(KeyD, left.thumbstickX >= config_.keyAxisThreshold);
        EnqueueKeyLocked(KeyShift, left.thumbstickClick);
    }

    // 2. Action keys (Right primary/secondary -> Space/Ctrl, Left primary/secondary -> E/R)
    if (sup & RawSuppressActionKeys) {
        ReleaseKeysInMaskLocked(false, true, false);
    } else {
        EnqueueKeyLocked(KeySpace, right.connected && right.primaryButton);
        EnqueueKeyLocked(KeyCtrl, right.connected && right.secondaryButton);
        EnqueueKeyLocked(KeyE, left.connected && left.primaryButton);
        EnqueueKeyLocked(KeyR, left.connected && left.secondaryButton);
    }

    // 3. Menu key (Left menu -> Escape)
    EnqueueKeyLocked(KeyEsc, left.connected && left.menuButton);

    // 4. Mouse look deltas (Right stick -> smooth or snap mouse X/Y)
    LONG dx = 0;
    LONG dy = 0;
    if (!right.connected || (sup & RawSuppressMouseLook)) {
        accumX_ = 0.0f;
        accumY_ = 0.0f;
        snapArmed_ = true;
    } else if (config_.turnMode == RawInputTurnMode::Snap) {
        const float rx = Clamp(right.thumbstickX, -1.0f, 1.0f);
        if (snapArmed_) {
            if (rx >= config_.snapEngageThreshold) {
                dx = config_.snapTurnDots;
                snapArmed_ = false;
            } else if (rx <= -config_.snapEngageThreshold) {
                dx = -config_.snapTurnDots;
                snapArmed_ = false;
            }
        } else if (std::fabs(rx) <= config_.snapReleaseThreshold) {
            snapArmed_ = true;
        }
    } else if (dt > 0.0f) {
        const float rx = ApplyDeadzone(right.thumbstickX, config_.stickDeadzone);
        const float ry = config_.enablePitchLook
            ? ApplyDeadzone(config_.invertPitch ? right.thumbstickY : -right.thumbstickY, config_.stickDeadzone)
            : 0.0f;
        accumX_ += rx * config_.smoothYawDotsPerSec * dt;
        accumY_ += ry * config_.smoothPitchDotsPerSec * dt;
        dx = static_cast<LONG>(std::trunc(accumX_));
        dy = static_cast<LONG>(std::trunc(accumY_));
        accumX_ -= static_cast<float>(dx);
        accumY_ -= static_cast<float>(dy);
    }

    // 5. Mouse buttons (Right trigger -> LMB, Left trigger -> RMB)
    USHORT buttonFlags = 0;
    if (sup & RawSuppressMouseButtons) {
        if (heldLmb_) {
            heldLmb_ = false;
            buttonFlags |= RI_MOUSE_LEFT_BUTTON_UP;
        }
        if (heldRmb_) {
            heldRmb_ = false;
            buttonFlags |= RI_MOUSE_RIGHT_BUTTON_UP;
        }
    } else {
        const bool wantLmb = right.connected && right.trigger >= config_.triggerClickThreshold;
        const bool wantRmb = left.connected && left.trigger >= config_.triggerClickThreshold;
        if (wantLmb != heldLmb_) {
            heldLmb_ = wantLmb;
            buttonFlags |= wantLmb ? RI_MOUSE_LEFT_BUTTON_DOWN : RI_MOUSE_LEFT_BUTTON_UP;
        }
        if (wantRmb != heldRmb_) {
            heldRmb_ = wantRmb;
            buttonFlags |= wantRmb ? RI_MOUSE_RIGHT_BUTTON_DOWN : RI_MOUSE_RIGHT_BUTTON_UP;
        }
    }

    EnqueueMouseLocked(dx, dy, buttonFlags);
    return static_cast<uint32_t>(queue_.size() >= before ? queue_.size() - before : 0);
}

HRAWINPUT NativeRawInputFallback::PopSyntheticHandle() noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    if (queue_.empty()) return nullptr;
    const QueuedEvent ev = queue_.front();
    queue_.pop_front();
    if (poppedHandles_.size() >= kMaxQueuedEvents) {
        poppedHandles_.clear();
    }
    poppedHandles_[ev.handle] = ev.data;
    return ev.handle;
}

size_t NativeRawInputFallback::PendingEventCount() const noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    return queue_.size();
}

UINT NativeRawInputFallback::GetRawInputData(
    HRAWINPUT hRawInput,
    UINT uiCommand,
    LPVOID pData,
    PUINT pcbSize,
    UINT cbSizeHeader) noexcept {
    if (!IsSyntheticHandle(hRawInput)) {
        decltype(real_.getRawInputData) realFn = nullptr;
        {
            std::lock_guard<std::mutex> lock(mutex_);
            realFn = real_.getRawInputData;
        }
        return realFn
            ? realFn(hRawInput, uiCommand, pData, pcbSize, cbSizeHeader)
            : static_cast<UINT>(-1);
    }

    if (!pcbSize || cbSizeHeader != sizeof(RAWINPUTHEADER)) return static_cast<UINT>(-1);
    if (uiCommand != RID_INPUT && uiCommand != RID_HEADER) return static_cast<UINT>(-1);

    std::lock_guard<std::mutex> lock(mutex_);
    auto it = poppedHandles_.find(hRawInput);
    if (it == poppedHandles_.end()) return static_cast<UINT>(-1);

    const UINT required = (uiCommand == RID_HEADER)
        ? static_cast<UINT>(sizeof(RAWINPUTHEADER))
        : static_cast<UINT>(sizeof(RAWINPUT));

    if (!pData) {
        *pcbSize = required;
        return 0;
    }
    if (*pcbSize < required) {
        *pcbSize = required;
        return static_cast<UINT>(-1);
    }

    if (uiCommand == RID_HEADER) {
        std::memcpy(pData, &it->second.header, sizeof(RAWINPUTHEADER));
    } else {
        std::memcpy(pData, &it->second, sizeof(RAWINPUT));
        poppedHandles_.erase(it);
    }
    *pcbSize = required;
    return required;
}

UINT NativeRawInputFallback::GetRawInputBuffer(
    PRAWINPUT pData,
    PUINT pcbSize,
    UINT cbSizeHeader) noexcept {
    if (!pcbSize || cbSizeHeader != sizeof(RAWINPUTHEADER)) return static_cast<UINT>(-1);

    const size_t stride = AlignedRawInputSize();
    decltype(real_.getRawInputBuffer) realFn = nullptr;
    size_t synthPending = 0;
    bool preferPhysical = false;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        realFn = real_.getRawInputBuffer;
        synthPending = queue_.size();
        preferPhysical = preferPhysicalNext_;
        preferPhysicalNext_ = !preferPhysicalNext_;
    }

    if (!pData) {
        UINT physBytes = 0;
        if (realFn) {
            const UINT r = realFn(nullptr, &physBytes, cbSizeHeader);
            if (r == static_cast<UINT>(-1)) physBytes = 0;
        }
        const UINT synthBytes = static_cast<UINT>(synthPending * stride);
        *pcbSize = physBytes + synthBytes;
        return 0;
    }

    if (synthPending == 0) {
        return realFn ? realFn(pData, pcbSize, cbSizeHeader) : 0u;
    }

    const size_t totalCapacity = *pcbSize;
    auto* base = reinterpret_cast<BYTE*>(pData);
    size_t offset = 0;
    UINT totalCount = 0;

    auto drainPhysical = [&]() -> bool {
        if (!realFn || offset >= totalCapacity) return false;
        UINT avail = static_cast<UINT>(totalCapacity - offset);
        auto* target = reinterpret_cast<PRAWINPUT>(base + offset);
        const UINT physCount = realFn(target, &avail, cbSizeHeader);
        if (physCount == 0 || physCount == static_cast<UINT>(-1)) return false;
        // Advance offset across the physical records using pointer-size alignment (matches NEXTRAWINPUTBLOCK).
        constexpr size_t ptrAlign = sizeof(void*);
        PRAWINPUT cur = target;
        for (UINT i = 0; i < physCount; ++i) {
            const auto nextAddr = (reinterpret_cast<uintptr_t>(cur) + cur->header.dwSize + ptrAlign - 1u) & ~(ptrAlign - 1u);
            cur = reinterpret_cast<PRAWINPUT>(nextAddr);
        }
        const auto nextOffset = static_cast<size_t>(reinterpret_cast<BYTE*>(cur) - base);
        if (nextOffset <= totalCapacity) {
            offset = nextOffset;
        } else {
            offset = totalCapacity;
        }
        totalCount += physCount;
        return true;
    };

    auto drainSynthetic = [&](size_t maxRecords) {
        std::lock_guard<std::mutex> lock(mutex_);
        size_t written = 0;
        while (!queue_.empty() && written < maxRecords && offset + stride <= totalCapacity) {
            std::memset(base + offset, 0, stride);
            std::memcpy(base + offset, &queue_.front().data, sizeof(RAWINPUT));
            queue_.pop_front();
            offset += stride;
            totalCount++;
            written++;
        }
    };

    if (preferPhysical) {
        drainPhysical();
        drainSynthetic(kMaxQueuedEvents + KeyCount + 4);
    } else {
        // Reserve room for physical input when buffer holds multiple records so
        // continuous VR events never starve physical input.
        const size_t maxFit = totalCapacity / stride;
        const size_t synthBudget = (realFn && maxFit >= 2) ? (maxFit / 2) : maxFit;
        drainSynthetic(synthBudget);
        drainPhysical();
        // Fill any leftover space with remaining synthetic events.
        drainSynthetic(kMaxQueuedEvents + KeyCount + 4);
    }

    if (totalCount == 0) {
        *pcbSize = static_cast<UINT>(stride);
        return static_cast<UINT>(-1);
    }
    *pcbSize = static_cast<UINT>(offset);
    return totalCount;
}

bool NativeRawInputFallback::IsVirtualKeyHeld(uint16_t vk) const noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    for (size_t i = 0; i < KeyCount; ++i) {
        if (kKeyVks[i] == vk) return heldKeys_[i];
    }
    return false;
}

bool NativeRawInputFallback::IsMouseButtonHeld(bool rightButton) const noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    return rightButton ? heldRmb_ : heldLmb_;
}

} // namespace ugevr::input

#pragma once

#pragma warning(push)
#pragma warning(disable: 4100) // unused parameters in Valve's empty virtual methods
#include "../test-hmd-driver/vendor/openvr_driver.h"
#pragma warning(pop)
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <memory>
#include <utility>

namespace steamxr {
constexpr uint32_t Width = 2048, Height = 1024, Row = Width * 4;

struct Selection {
    uint64_t frameId, adapterLuid, earliestTicks, latestTicks;
};

struct Readback {
    const uint8_t* bytes;
    size_t length;
    uint32_t pitch;
    uint64_t frameId, adapterLuid;
};

// The external owner must keep the source stable through retirement. A
// failed or interrupted operation never authorizes releasing a pending copy.
struct Transport {
    virtual uint64_t UtcTicks() noexcept = 0;
    virtual bool Queue(const vr::PresentInfo_t& info, uint64_t adapterLuid) noexcept = 0;
    virtual bool MapCompleted(Readback& result) noexcept = 0;
    virtual bool UnmapAndRetire() noexcept = 0;
    virtual bool LastVsync(float& seconds, uint64_t& counter) noexcept = 0;
protected:
    ~Transport() = default;
};

struct Snapshot {
    uint64_t frameId, adapterLuid, ticks;
    uint32_t sourcePitch;
    std::unique_ptr<uint8_t[]> bgra;
};

// A one-present experiment, not a driver or display scheduler. The component
// is never registered. A second callback cannot substitute another image.
class SelectedPresent final : public vr::IVRVirtualDisplay {
    enum class Phase { Armed, Queuing, Pending, Reading, Complete, Taken, Failed };
    std::atomic<Phase> phase{Phase::Armed};
    std::atomic<bool> refused{false};
    const Selection selected;
    Transport& transport;
    Snapshot image;

    bool Enter(Phase from, Phase to) noexcept {
        if (phase.compare_exchange_strong(from, to)) return true;
        // Leave the original operation drainable even on overlapping calls.
        refused.store(true);
        return false;
    }

public:
    SelectedPresent(Selection target, Transport& source)
        : selected(target), transport(source),
          image{target.frameId, target.adapterLuid, 0, 0, std::make_unique<uint8_t[]>(Row * Height)} {}

    void Present(const vr::PresentInfo_t* info, uint32_t size) noexcept override {
        if (refused.load() || !Enter(Phase::Armed, Phase::Queuing)) return;
        const auto now = transport.UtcTicks();
        if (!info || size != sizeof(*info) || !info->backbufferTextureHandle ||
            !selected.frameId || info->nFrameId != selected.frameId || !selected.adapterLuid ||
            !selected.earliestTicks || now < selected.earliestTicks || now > selected.latestTicks ||
            !std::isfinite(info->flVSyncTimeInSeconds) || info->flVSyncTimeInSeconds < 0 ||
            info->vsync != vr::VSync_NoWaitRender || !transport.Queue(*info, selected.adapterLuid)) {
            phase.store(Phase::Failed);
            return;
        }
        image.ticks = now;
        Enter(Phase::Queuing, Phase::Pending);
    }

    void WaitForPresent() noexcept override {
        if (!Enter(Phase::Pending, Phase::Reading)) return;
        Readback map{};
        if (!transport.MapCompleted(map)) {
            phase.store(Phase::Failed);
            return;
        }
        const bool valid = map.bytes && map.pitch >= Row && map.pitch <= Row + 4096 &&
            map.pitch % 4 == 0 && map.length == size_t(map.pitch) * Height &&
            map.frameId == selected.frameId && map.adapterLuid == selected.adapterLuid;
        if (valid) {
            image.sourcePitch = map.pitch;
            for (size_t y = 0; y < Height; ++y)
                std::memcpy(image.bgra.get() + y * Row, map.bytes + y * map.pitch, Row);
        }
        // Even an invalid successful map needs exactly one unmap.
        if (!transport.UnmapAndRetire() || !valid) {
            phase.store(Phase::Failed);
            return;
        }
        Enter(Phase::Reading, Phase::Complete);
    }

    bool GetTimeSinceLastVsync(float* elapsed, uint64_t* counter) noexcept override {
        float seconds = 0;
        uint64_t observed = 0;
        if (!elapsed || !counter || !transport.LastVsync(seconds, observed) ||
            !std::isfinite(seconds) || seconds < 0) return false;
        *elapsed = seconds;
        *counter = observed;
        return true;
    }

    // The owner calls this once, after both callbacks have returned.
    bool Take(Snapshot& out) noexcept {
        if (!Enter(Phase::Complete, Phase::Taken) || refused.load()) return false;
        out = std::move(image);
        return true;
    }
};
} // namespace steamxr

// Only this translation unit is linked. No graphics device or runtime.
#include "SelectedPresent.h"
#include <cassert>
#include <cstdio>
#include <limits>
#include <vector>

#ifdef NDEBUG
#error This contract requires assertions
#endif

using namespace steamxr;
constexpr Selection selected{1200, 0x0123456789abcdefULL, 70, 90};
constexpr vr::PresentInfo_t present{1234, vr::VSync_NoWaitRender, 1200, 12.5};

struct Fake final : Transport {
    static constexpr uint32_t Pitch = Row + 256;
    std::vector<uint8_t> raster = std::vector<uint8_t>(Pitch * Height, 127);
    Readback result{raster.data(), raster.size(), Pitch, selected.frameId, selected.adapterLuid};
    uint64_t ticks = 80;
    bool allowQueue = true, completed = true, retired = true, timing = true;
    int queued = 0, maps = 0, releases = 0;
    uint64_t UtcTicks() noexcept override { return ticks; }
    bool Queue(const vr::PresentInfo_t& info, uint64_t luid) noexcept override {
        assert(info.backbufferTextureHandle == 1234 && info.nFrameId == 1200);
        assert(luid == selected.adapterLuid && !maps && !releases);
        ++queued;
        return allowQueue;
    }
    bool MapCompleted(Readback& out) noexcept override {
        assert(queued == 1 && !releases);
        ++maps;
        out = result;
        return completed;
    }
    bool UnmapAndRetire() noexcept override {
        assert(maps == 1);
        ++releases;
        std::memset(raster.data(), 0, raster.size()); // immediate reuse
        return retired;
    }
    bool LastVsync(float& seconds, uint64_t& counter) noexcept override {
        seconds = 0.002f;
        counter = 97; // deliberately distinct from compositor and client frame IDs
        return timing;
    }
};

void Success() {
    Fake fake;
    // Fixed masks from the v5 synthetic generation 7, frame 48, display time 4800.
    constexpr unsigned masks[] = {0xa9bb, 0x5ac9};
    constexpr unsigned center[] = {358, 460, 563, 665};
    for (unsigned eye = 0; eye != 2; ++eye) {
        for (unsigned i = 0; i != 16; ++i) {
            auto offset = Fake::Pitch * center[i/4] + 4 * (1024 * eye + center[i%4]);
            std::memset(fake.raster.data() + offset, masks[eye] & (0x8000u >> i) ? 255 : 0, 3);
        }
    }
    fake.raster[0] = 1;
    fake.raster[(Height-1)*Fake::Pitch + Row-1] = 2;
    SelectedPresent display(selected, fake);
    vr::IVRVirtualDisplay& api = display;
    auto info = present;
    api.Present(&info, sizeof(info));
    info = {}; // callback data no longer valid
    assert(fake.queued == 1 && !fake.maps && !fake.releases);
    api.WaitForPresent();
    assert(fake.maps == 1 && fake.releases == 1 && fake.raster[0] == 0);
    float elapsed = 0;
    uint64_t counter = 0;
    assert(api.GetTimeSinceLastVsync(&elapsed, &counter) && elapsed == .002f && counter == 97);
    fake.timing = false;
    assert(!api.GetTimeSinceLastVsync(&elapsed, &counter));
    assert(!api.GetTimeSinceLastVsync(nullptr, &counter));
    Snapshot frame{};
    assert(display.Take(frame) && !display.Take(frame));
    assert(frame.ticks == 80 && frame.frameId == 1200 && frame.adapterLuid == selected.adapterLuid);
    assert(frame.sourcePitch == Fake::Pitch && frame.bgra[0] == 1 && frame.bgra[Row*Height-1] == 2);
    FILE* file = nullptr;
    assert(!fopen_s(&file, "synthetic.bgra", "wbx") && file);
    assert(std::fwrite(frame.bgra.get(), Row, Height, file) == Height && !std::fclose(file));
}

void Refusals() {
    for (int i = 0; i < 8; ++i) {
        Fake fake;
        SelectedPresent display(selected, fake);
        auto info = present;
        if (i == 0) info.backbufferTextureHandle = 0;
        if (i == 1) info.nFrameId++;
        if (i == 2) info.flVSyncTimeInSeconds = std::numeric_limits<double>::quiet_NaN();
        if (i == 3) info.vsync = vr::VSync_WaitRender;
        if (i == 4) fake.ticks = 69;
        if (i == 5) fake.ticks = 91;
        display.Present(i == 6 ? nullptr : &info, i == 7 ? 0 : sizeof(info));
        display.Present(&present, sizeof(present));
        display.WaitForPresent();
        Snapshot out{};
        assert(!display.Take(out) && !fake.queued && !fake.maps && !fake.releases);
    }
    for (int i = 0; i < 11; ++i) {
        Fake fake;
        SelectedPresent display(selected, fake);
        if (i == 0) fake.allowQueue = false;
        if (i == 1) fake.completed = false;
        if (i == 2) fake.result.frameId++;
        if (i == 3) fake.result.adapterLuid++;
        if (i == 4) fake.result.pitch = Row - 4;
        if (i == 5) fake.result.length--;
        if (i == 6) fake.result.bytes = nullptr;
        if (i == 7) fake.retired = false;
        display.Present(&present, sizeof(present));
        if (i == 8) display.Present(&present, sizeof(present));
        Snapshot out{};
        if (i == 9) assert(!display.Take(out));
        display.WaitForPresent();
        if (i == 10) display.WaitForPresent();
        assert(!display.Take(out) && !out.bgra);
        assert(fake.queued == 1 && fake.maps == (i == 0 ? 0 : 1) && fake.releases == (i < 2 ? 0 : 1));
    }
}

int main() {
    assert(!std::strcmp(vr::IVRVirtualDisplay_Version, "IVRVirtualDisplay_002"));
    Success();
    Refusals();
    std::puts("PASS private virtual display callbacks, single copy, timing and 19 refusal paths");
}

// Private same-process fixture. No shared resources, adapter enumeration,
// OpenVR/OpenXR entry points, driver factory or swapchain.
#include "Staging.h"
#include <dxgi1_2.h>
#include <cstdio>
#include <cstdlib>
#include <vector>

using namespace steamxr;
constexpr uint64_t Token = 1234; // local lookup value only, never a Windows handle
constexpr uint64_t PresentId = 1200;
constexpr vr::PresentInfo_t Info{Token, vr::VSync_NoWaitRender, PresentId, 12.5};

static void Check(bool ok, const char* reason) {
    if (!ok) {
        std::fprintf(stderr, "FAIL %s\n", reason);
        std::exit(1);
    }
}

static std::vector<uint8_t> Pattern() {
    // Independent fixed codes for generation 1, application frame 7 at 77777777 ns.
    std::vector<uint8_t> image(Row * Height);
    for (unsigned y = 0; y < Height; ++y) {
        for (unsigned x = 0; x < Width; ++x) {
            auto p = image.data() + y * Row + x * 4;
            p[0] = uint8_t(x);
            p[1] = uint8_t(y);
            p[2] = uint8_t((x >> 8) + (y >> 8) * 16);
            p[3] = 255;
        }
    }
    constexpr unsigned centers[] = {358, 460, 563, 665};
    constexpr unsigned words[] = {0x9e07, 0xfc5c};
    for (unsigned eye = 0; eye < 2; ++eye)
        for (unsigned cell = 0; cell < 16; ++cell) {
            auto offset = Row * centers[cell/4] + 4 * (1024 * eye + centers[cell%4]);
            std::memset(image.data() + offset, words[eye] & (0x8000u >> cell) ? 255 : 0, 3);
        }
    return image;
}

struct FixtureOwner final : Owner {
    ComPtr<ID3D11Texture2D> texture;
    int acquisitions = 0, releases = 0;
    bool held = false, denyRetire = false;

    FixtureOwner(ID3D11Device* device, const std::vector<uint8_t>& image) {
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = Width;
        desc.Height = Height;
        desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.Usage = D3D11_USAGE_DEFAULT;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA initial{image.data(), Row, 0};
        Check(device->CreateTexture2D(&desc, &initial, &texture) == S_OK, "generated texture");
    }

    bool Acquire(const vr::PresentInfo_t& info, ID3D11Texture2D*& out) noexcept override {
        if (held || acquisitions || info.backbufferTextureHandle != Token ||
            info.nFrameId != PresentId) return false;
        held = true;
        ++acquisitions;
        out = texture.Get();
        return true;
    }

    bool Retire() noexcept override {
        if (!held || releases) return false;
        ++releases;
        if (denyRetire) return false;
        held = false;
        return true;
    }

    bool Overwrite(ID3D11DeviceContext* context, const std::vector<uint8_t>& replacement) {
        if (held || releases != 1) return false;
        context->UpdateSubresource(texture.Get(), 0, nullptr, replacement.data(), Row, 0);
        return true;
    }

    uint64_t UtcTicks() noexcept override { return 80; } // synthetic journal
    bool LastVsync(float&, uint64_t&) noexcept override { return false; }
};

// Observe the replacement on the original texture before taking the
// snapshot. Merely enqueueing UpdateSubresource wouldn't prove reuse.
static void VerifyOverwrite(ID3D11Device* device, ID3D11DeviceContext* context,
                            ID3D11Texture2D* source, const std::vector<uint8_t>& replacement) {
    D3D11_TEXTURE2D_DESC desc{};
    source->GetDesc(&desc);
    desc.Usage = D3D11_USAGE_STAGING;
    desc.BindFlags = 0;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> check;
    Check(device->CreateTexture2D(&desc, nullptr, &check) == S_OK, "overwrite readback");
    context->CopyResource(check.Get(), source);
    context->Flush();
    D3D11_MAPPED_SUBRESOURCE mapped{};
    const auto limit = std::chrono::steady_clock::now() + std::chrono::milliseconds(100);
    for (;;) {
        const auto hr = context->Map(check.Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &mapped);
        if (hr == S_OK) break;
        Check(hr == DXGI_ERROR_WAS_STILL_DRAWING && std::chrono::steady_clock::now() < limit,
              "overwrite did not complete");
        Sleep(1);
    }
    bool matches = mapped.pData && mapped.RowPitch >= Row;
    const auto* data = static_cast<const uint8_t*>(mapped.pData);
    for (size_t y = 0; matches && y < Height; ++y)
        matches = !std::memcmp(data + y * mapped.RowPitch, replacement.data() + y * Row, Row);
    context->Unmap(check.Get(), 0);
    Check(matches, "replacement bytes");
}

static void Save(const Snapshot& frame) {
    FILE* file = nullptr;
    Check(!fopen_s(&file, "warp.bgra", "wbx") && file, "new raster");
    Check(std::fwrite(frame.bgra.get(), Row, Height, file) == Height && !std::fclose(file), "write raster");
    Check(!fopen_s(&file, "warp.json", "wx") && file, "new metadata");
    const int written = std::fprintf(file,
        "{\"luid\":\"%016llx\",\"frameId\":%llu,\"ticks\":%llu,\"sourcePitch\":%u,\"pitch\":%u}\n",
        frame.adapterLuid, frame.frameId, frame.ticks, frame.sourcePitch, Row);
    Check(written > 0 && !std::fclose(file), "write metadata");
}

int main() {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    Check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context) == S_OK, "WARP only");
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<IDXGIAdapter1> software;
    DXGI_ADAPTER_DESC1 desc{};
    Check(SUCCEEDED(device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
          SUCCEEDED(adapter.As(&software)) && SUCCEEDED(software->GetDesc1(&desc)) &&
          (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE), "expected software device");
    const uint64_t luid = (uint64_t(uint32_t(desc.AdapterLuid.HighPart)) << 32) | desc.AdapterLuid.LowPart;
    Check(luid != 0, "missing WARP identity");
    const Selection selected{PresentId, luid, 70, 90};
    const auto image = Pattern();
    const std::vector<uint8_t> replacement(Row * Height, 0x42);
    for (const bool padded : {false, true}) {
        FixtureOwner owner(device.Get(), image);
        D3D11Transfer transfer(owner);
        Check(transfer.Prepare(device.Get(), padded), "prepare readback");
        SelectedPresent display(selected, transfer);
        display.Present(&Info, sizeof(Info));
        Check(owner.held && transfer.NeedsReconciliation(), "capture owns texture");
        Check(!owner.Overwrite(context.Get(), replacement), "pending overwrite");
        Check(!transfer.Queue(Info, luid), "pending reuse");
        display.WaitForPresent();
        Check(owner.releases == 1 && !owner.held && !transfer.NeedsReconciliation(), "retirement");
        Check(!transfer.Queue(Info, luid), "stale transfer");
        ID3D11Texture2D* rejected = nullptr;
        Check(!owner.Acquire(Info, rejected) && !rejected, "stale lease");
        Check(owner.Overwrite(context.Get(), replacement), "reuse after retirement");
        VerifyOverwrite(device.Get(), context.Get(), owner.texture.Get(), replacement);
        Snapshot frame{};
        Check(display.Take(frame) && !display.Take(frame), "single output");
        Check(frame.frameId == PresentId && frame.adapterLuid == luid && frame.ticks == 80 &&
              (!padded || frame.sourcePitch >= Row + 256), "readback identity or pitch");
        Check(!std::memcmp(frame.bgra.get(), image.data(), image.size()), "full raster mismatch");
        std::printf("PASS WARP padded=%d mapped pitch=%u packed=%u adapter=%016llx\n",
                    int(padded), frame.sourcePitch, Row, luid);
        if (padded) Save(frame);
    }
    {
        FixtureOwner owner(device.Get(), image);
        D3D11Transfer transfer(owner);
        Check(transfer.Prepare(device.Get()), "refusal readback");
        auto wrong = Info;
        ++wrong.backbufferTextureHandle;
        Check(!transfer.Queue(wrong, luid) && !transfer.Queue(Info, luid ^ 1) && !owner.acquisitions,
              "unknown fixture token or adapter");
        owner.denyRetire = true;
        SelectedPresent display(selected, transfer);
        display.Present(&Info, sizeof(Info));
        display.WaitForPresent();
        Snapshot out{};
        Check(!display.Take(out) && !out.bgra && owner.held && owner.releases == 1 &&
              transfer.NeedsReconciliation(), "uncertain retirement published");
        Check(!transfer.Queue(Info, luid) && !owner.Overwrite(context.Get(), replacement), "quarantine");
        // This fixture owns every object and the successful Map was already
        // unmapped. Drop the quarantined objects together without reuse.
    }
    Check(device->GetDeviceRemovedReason() == S_OK, "WARP removal");
    std::puts("PASS overwrite read back before Take, pending/stale reuse, foreign token/LUID and failed retirement refused");
}

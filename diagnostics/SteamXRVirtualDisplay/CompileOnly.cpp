// Type-check the D3D11 path only. No link step, exports, device creation,
// external handle import, driver factory or registration.
#define NOMINMAX
#include <d3d11.h>
#include <wrl/client.h>
#include <chrono>
#include "SelectedPresent.h"

namespace steamxr {
using Microsoft::WRL::ComPtr;

// Intentionally no implementation here. An authenticated provider would
// have to resolve the callback handle and guarantee the original writer
// has completed and will not reuse the image until Retire succeeds.
struct Owner {
    virtual bool Acquire(const vr::PresentInfo_t&, ID3D11Texture2D*& borrowed) noexcept = 0;
    virtual bool Retire() noexcept = 0;
    virtual uint64_t UtcTicks() noexcept = 0;
    virtual bool LastVsync(float&, uint64_t&) noexcept = 0;
protected:
    ~Owner() = default;
};

// Use a preallocated readback on the same dedicated immediate context.
// A pending copy or uncertain retirement stays in the original owner's custody.
class D3D11Transfer final : public Transport {
    Owner& owner;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Texture2D> staging;
    uint64_t adapter = 0, frame = 0;
    bool acquired = false, queued = false, mapped = false;

public:
    explicit D3D11Transfer(Owner& input) : owner(input) {}
    D3D11Transfer(const D3D11Transfer&) = delete;

    bool Prepare(ID3D11Device* supplied) noexcept {
        if (!supplied || device) return false;
        device = supplied;
        ComPtr<IDXGIDevice> dxgi;
        ComPtr<IDXGIAdapter> gpu;
        DXGI_ADAPTER_DESC desc{};
        if (FAILED(device.As(&dxgi)) || FAILED(dxgi->GetAdapter(&gpu)) ||
            FAILED(gpu->GetDesc(&desc))) return false;
        adapter = (uint64_t(uint32_t(desc.AdapterLuid.HighPart)) << 32) | desc.AdapterLuid.LowPart;
        device->GetImmediateContext(&context);
        D3D11_TEXTURE2D_DESC target{};
        target.Width = Width;
        target.Height = Height;
        target.MipLevels = target.ArraySize = target.SampleDesc.Count = 1;
        target.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        target.Usage = D3D11_USAGE_STAGING;
        target.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        return context && adapter && SUCCEEDED(device->CreateTexture2D(&target, nullptr, &staging));
    }

    uint64_t UtcTicks() noexcept override { return owner.UtcTicks(); }
    bool LastVsync(float& seconds, uint64_t& counter) noexcept override {
        return owner.LastVsync(seconds, counter);
    }

    bool Queue(const vr::PresentInfo_t& info, uint64_t luid) noexcept override {
        if (!staging || acquired || queued || frame || adapter != luid) return false;
        ID3D11Texture2D* source = nullptr;
        if (!owner.Acquire(info, source)) return false;
        acquired = true;
        D3D11_TEXTURE2D_DESC desc{};
        ComPtr<ID3D11Device> origin;
        if (source) {
            source->GetDevice(&origin);
            source->GetDesc(&desc);
        }
        if (origin.Get() != device.Get() || desc.Width != Width || desc.Height != Height ||
            desc.MipLevels != 1 || desc.ArraySize != 1 || desc.SampleDesc.Count != 1 ||
            desc.SampleDesc.Quality != 0 || desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM ||
            desc.Usage != D3D11_USAGE_DEFAULT || device->GetDeviceRemovedReason() != S_OK) {
            acquired = !owner.Retire();
            return false;
        }
        frame = info.nFrameId;
        context->CopyResource(staging.Get(), source);
        queued = true;
        return true;
    }

    bool MapCompleted(Readback& out) noexcept override {
        if (!queued || mapped) return false;
        using Clock = std::chrono::steady_clock;
        const auto deadline = Clock::now() + std::chrono::milliseconds(50);
        context->Flush();
        D3D11_MAPPED_SUBRESOURCE view{};
        do {
            const auto hr = context->Map(staging.Get(), 0, D3D11_MAP_READ,
                                         D3D11_MAP_FLAG_DO_NOT_WAIT, &view);
            if (hr == S_OK) {
                mapped = true;
                out = {static_cast<const uint8_t*>(view.pData), size_t(view.RowPitch) * Height,
                       view.RowPitch, frame, adapter};
                return true;
            }
            if (hr != DXGI_ERROR_WAS_STILL_DRAWING) return false;
            Sleep(1);
        } while (Clock::now() < deadline);
        return false;
    }

    bool UnmapAndRetire() noexcept override {
        if (!mapped) return false;
        context->Unmap(staging.Get(), 0);
        mapped = queued = false;
        acquired = !owner.Retire();
        return !acquired && device->GetDeviceRemovedReason() == S_OK;
    }

    bool NeedsReconciliation() const noexcept { return acquired || queued || mapped; }
};

// Force code generation for the complete adapter, including the virtual
// dispatch tables. Nothing in the stand-in executable references this object.
struct CompiledPath {
    D3D11Transfer transfer;
    SelectedPresent display;
    CompiledPath(Owner&, Selection);
    bool Prepare(ID3D11Device*) noexcept;
};

CompiledPath::CompiledPath(Owner& owner, Selection selection)
    : transfer(owner), display(selection, transfer) {}

bool CompiledPath::Prepare(ID3D11Device* supplied) noexcept {
    return transfer.Prepare(supplied);
}
} // namespace steamxr

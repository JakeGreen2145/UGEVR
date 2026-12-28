#define UGEVR_SHADOW_IMPLEMENTATION
#include "D3D11BuiltInShadowBridge.h"
#include <d3d11.h>
#include <wrl/client.h>

namespace {
using Microsoft::WRL::ComPtr;

struct Slot {
    void* token = nullptr;
    ComPtr<ID3D11Texture2D> anchor, destination;
    UgevrShadowReceipt receipt{};
    bool complete = false;
};

Slot slots[8];
uintptr_t lastToken = 0;
SRWLOCK mutex = SRWLOCK_INIT;
struct Guard {
    Guard() { AcquireSRWLockExclusive(&mutex); }
    ~Guard() { ReleaseSRWLockExclusive(&mutex); }
};

DXGI_FORMAT DepthFamily(DXGI_FORMAT format) {
    switch (format) {
    case DXGI_FORMAT_R16_TYPELESS:
    case DXGI_FORMAT_D16_UNORM: return DXGI_FORMAT_D16_UNORM;
    case DXGI_FORMAT_R24G8_TYPELESS:
    case DXGI_FORMAT_D24_UNORM_S8_UINT: return DXGI_FORMAT_D24_UNORM_S8_UINT;
    case DXGI_FORMAT_R32_TYPELESS:
    case DXGI_FORMAT_D32_FLOAT: return DXGI_FORMAT_D32_FLOAT;
    case DXGI_FORMAT_R32G8X24_TYPELESS:
    case DXGI_FORMAT_D32_FLOAT_S8X24_UINT: return DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
    default: return DXGI_FORMAT_UNKNOWN;
    }
}

bool SingleSurface(const D3D11_TEXTURE2D_DESC& desc) {
    return desc.Width && desc.Height && desc.MipLevels == 1 && desc.ArraySize == 1 &&
        desc.SampleDesc.Count == 1 && desc.SampleDesc.Quality == 0;
}

void Capture(Slot& slot) {
    auto& receipt = slot.receipt;
    auto* dst = slot.destination.Get();
    ComPtr<ID3D11Device> device, anchorDevice;
    slot.anchor->GetDevice(&anchorDevice);
    if (dst) dst->GetDevice(&device);
    else device = anchorDevice;
    if (!device || device.Get() != anchorDevice.Get()) return;

    ComPtr<ID3D11DeviceContext> ctx;
    device->GetImmediateContext(&ctx);
    if (!ctx) return;
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11DepthStencilView> dsv;
    ctx->OMGetRenderTargets(1, &rtv, &dsv);
    if (!dsv) return;

    ComPtr<ID3D11Resource> resource;
    dsv->GetResource(&resource);
    ComPtr<ID3D11Texture2D> src;
    if (!resource || FAILED(resource.As(&src))) return;
    D3D11_TEXTURE2D_DESC source{};
    src->GetDesc(&source);
    receipt.ObservedWidth = source.Width;
    receipt.ObservedHeight = source.Height;
    receipt.ObservedFormat = source.Format;

    ComPtr<ID3D11Device> sourceDevice;
    src->GetDevice(&sourceDevice);
    D3D11_DEPTH_STENCIL_VIEW_DESC view{};
    dsv->GetDesc(&view);
    const auto family = DepthFamily(source.Format);
    if (sourceDevice.Get() != device.Get() || !SingleSurface(source) ||
        family == DXGI_FORMAT_UNKNOWN || family != view.Format ||
        view.ViewDimension != D3D11_DSV_DIMENSION_TEXTURE2D || view.Texture2D.MipSlice != 0 ||
        FAILED(device->GetDeviceRemovedReason())) return;

    receipt.ValidSource = 1;
    if (!dst || dst == src.Get()) return;
    D3D11_TEXTURE2D_DESC target{};
    dst->GetDesc(&target);
    if (!SingleSurface(target) || target.Width != source.Width || target.Height != source.Height ||
        target.Usage != D3D11_USAGE_DEFAULT || DepthFamily(target.Format) != family) return;

    // CopyResource has no HRESULT. The receipt proves validated submission on
    // Unity's immediate context, where the subsequent mask pass is ordered.
    ctx->CopyResource(dst, src.Get());
    if (SUCCEEDED(device->GetDeviceRemovedReason())) receipt.CopySucceeded = 1;
}

void __stdcall RenderEvent(int eventId, void* token) {
    if (eventId != UgevrShadowCaptureEvent || !token) return;
    Guard guard;
    for (auto& slot : slots) {
        if (slot.token != token || slot.complete) continue;
        Capture(slot);
        slot.anchor.Reset();
        slot.destination.Reset();
        slot.complete = true;
        return;
    }
}
void __stdcall SimpleRenderEvent(int eventId) {
    if (eventId <= 0) return;
    RenderEvent(UgevrShadowCaptureEvent, reinterpret_cast<void*>(static_cast<uintptr_t>(static_cast<uint32_t>(eventId))));
}
}

uint32_t __cdecl UgevrShadow_GetAbiVersion() { return 1; }
UgevrShadowEvent __cdecl UgevrShadow_GetRenderEventFunc() { return RenderEvent; }
UgevrShadowSimpleEvent __cdecl UgevrShadow_GetSimpleRenderEventFunc() { return SimpleRenderEvent; }

void* __cdecl UgevrShadow_QueueCapture(void* anchor, void* destination, int64_t pairId, int32_t lightId) {
    if (!anchor || pairId <= 0 || !lightId) return nullptr;
    Guard guard;
    if (lastToken == UINTPTR_MAX) return nullptr;
    for (auto& slot : slots) {
        if (slot.token) continue;
        // Retain live resources before Unity can release them. Only the opaque
        // sequence number crosses the asynchronous command buffer boundary.
        if (FAILED(static_cast<IUnknown*>(anchor)->QueryInterface(IID_PPV_ARGS(&slot.anchor))) ||
            (destination && FAILED(static_cast<IUnknown*>(destination)->QueryInterface(IID_PPV_ARGS(&slot.destination))))) {
            slot = {};
            return nullptr;
        }
        slot.receipt.PairId = pairId;
        slot.receipt.LightInstanceId = lightId;
        slot.token = reinterpret_cast<void*>(++lastToken);
        return slot.token;
    }
    return nullptr;
}

int32_t __cdecl UgevrShadow_ReadReceipt(void* token, UgevrShadowReceipt* output) {
    if (output) *output = {};
    if (!token) return -1;
    Guard guard;
    for (auto& slot : slots) {
        if (slot.token != token) continue;
        if (output && !slot.complete) return 0;
        if (output) *output = slot.receipt;
        slot = {};
        return output ? 1 : -1;
    }
    return -1;
}

void __cdecl UgevrShadow_Reset() {
    Guard guard;
    // Never recycle token identities, even after a reset.
    for (auto& slot : slots) slot = {};
}

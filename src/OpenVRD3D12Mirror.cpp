#include "OpenVRD3D12Mirror.h"

namespace ugevr::d3d12 {
using Microsoft::WRL::ComPtr;

OpenVRD3D12Mirror::~OpenVRD3D12Mirror() {
    if (!copied) {
        Release();
        return;
    }
    // Pending or uncertain GPU use cannot be safely freed. The admitted
    // host must keep the observer and runtime alive through explicit Finish.
    (void)device.Detach();
    (void)context.Detach();
    (void)fence.Detach();
    for (unsigned eye = 0; eye < 2; ++eye) {
        (void)sources[eye].Detach();
        (void)staging[eye].Detach();
    }
}

bool OpenVRD3D12Mirror::Snapshot(uint32_t& index) const noexcept {
    vr::Compositor_FrameTiming timing{};
    timing.m_nSize = sizeof(timing);
    if (!runtime || runtime->GetCurrentSceneFocusProcess() != pid ||
        runtime->GetLastFrameRenderer() != pid || !runtime->GetFrameTiming(&timing) ||
        !timing.m_nNumFramePresents || runtime->GetLastFrameRenderer() != pid ||
        runtime->GetCurrentSceneFocusProcess() != pid) return false;
    index = timing.m_nFrameIndex;
    return true;
}

OpenVRD3D12Mirror::Result OpenVRD3D12Mirror::Start(vr::IVRCompositor& compositor, LUID adapter,
    uint32_t sceneProcess, uint32_t priorPresent, uint8_t marker) noexcept {
    if (runtime || !sceneProcess || !marker) return Result::Refused;
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> matched;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) ||
        FAILED(factory->EnumAdapterByLuid(adapter, IID_PPV_ARGS(&matched))) ||
        FAILED(D3D11CreateDevice(matched.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, nullptr, 0,
                                 D3D11_SDK_VERSION, &device, nullptr, &context))) return Result::Refused;
    runtime = &compositor;
    pid = sceneProcess;
    expectedMarker = marker;
    uncertain = false;
    const auto refuse = [&] { Release(); return Result::Refused; };
    if (!Snapshot(frame) || frame <= priorPresent) return refuse();
    D3D11_QUERY_DESC captureFence{D3D11_QUERY_EVENT, 0};
    if (FAILED(device->CreateQuery(&captureFence, &fence))) return refuse();

    D3D11_BOX bounds[2]{};
    for (unsigned eye = 0; eye < 2; ++eye) {
        if (runtime->GetMirrorTextureD3D11(eye ? vr::Eye_Right : vr::Eye_Left, device.Get(),
            reinterpret_cast<void**>(&views[eye])) != vr::VRCompositorError_None || !views[eye])
            return refuse();
        ComPtr<ID3D11Resource> resource;
        views[eye]->GetResource(&resource);
        if (!resource || FAILED(resource.As(&sources[eye]))) return refuse();
        ComPtr<ID3D11Device> owner;
        sources[eye]->GetDevice(&owner);
        D3D11_TEXTURE2D_DESC desc{};
        sources[eye]->GetDesc(&desc);
        D3D11_SHADER_RESOURCE_VIEW_DESC view{};
        views[eye]->GetDesc(&view);
        if (owner.Get() != device.Get() || !desc.Width || !desc.Height || desc.SampleDesc.Count != 1 ||
            desc.ArraySize != 1 || view.ViewDimension != D3D11_SRV_DIMENSION_TEXTURE2D ||
            view.Texture2D.MostDetailedMip != 0 ||
            (desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM))
            return refuse();
        format[eye] = desc.Format;
        const auto x = desc.Width / 2, y = desc.Height / 2;
        bounds[eye] = {x, y, 0, x + 1, y + 1, 1};
        const D3D11_TEXTURE2D_DESC one{1, 1, 1, 1, desc.Format, {1, 0},
                                      D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ, 0};
        if (FAILED(device->CreateTexture2D(&one, nullptr, &staging[eye]))) return refuse();
    }
    if (views[0] == views[1] || sources[0].Get() == sources[1].Get()) return refuse();
    uint32_t index{};
    if (!Snapshot(index) || index != frame) return refuse();
    for (unsigned eye = 0; eye < 2; ++eye)
        context->CopySubresourceRegion(staging[eye].Get(), 0, 0, 0, 0, sources[eye].Get(), 0, &bounds[eye]);
    context->End(fence.Get());
    context->Flush();
    copied = true;
    return Result::Pending;
}

OpenVRD3D12Mirror::Result OpenVRD3D12Mirror::Finish(Evidence& evidence) noexcept {
    if (!copied || !runtime) return Result::Refused;
    BOOL done = FALSE;
    const auto completed = context->GetData(fence.Get(), &done, sizeof(done), D3D11_ASYNC_GETDATA_DONOTFLUSH);
    if (FAILED(completed)) uncertain = true;
    if (completed != S_OK || !done) return Result::Pending;
    copied = false;
    uint32_t index{};
    Evidence captured{pid, frame, {}};
    bool accepted = !uncertain && Snapshot(index) && frame == index;
    for (unsigned eye = 0; accepted && eye < 2; ++eye) {
        D3D11_MAPPED_SUBRESOURCE bytes{};
        if (FAILED(context->Map(staging[eye].Get(), 0, D3D11_MAP_READ, 0, &bytes))) {
            accepted = false;
            break;
        }
        const auto* p = static_cast<const uint8_t*>(bytes.pData);
        if (!p || bytes.RowPitch < 4) accepted = false;
        else if (format[eye] == DXGI_FORMAT_B8G8R8A8_UNORM) captured.rgba[eye] = {p[2], p[1], p[0], p[3]};
        else captured.rgba[eye] = {p[0], p[1], p[2], p[3]};
        context->Unmap(staging[eye].Get(), 0);
    }
    accepted = accepted && Snapshot(index) && frame == index && MatchPixels(expectedMarker, captured);
    Release();
    if (!accepted) return Result::Refused;
    evidence = captured;
    return Result::Complete;
}

void OpenVRD3D12Mirror::Release() noexcept {
    for (unsigned eye = 0; eye < 2; ++eye) {
        sources[eye].Reset();
        if (views[eye]) runtime->ReleaseMirrorTextureD3D11(views[eye]);
        views[eye] = nullptr;
        staging[eye].Reset();
    }
    runtime = nullptr;
    fence.Reset();
    context.Reset();
    device.Reset();
}
}

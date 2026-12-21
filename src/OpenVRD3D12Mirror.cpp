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
    uint32_t sceneProcess, uint32_t priorPresent, OpenVRFrame source) noexcept {
    if (runtime || !sceneProcess || !ValidOpenVRPattern(source)) return Result::Refused;
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> matched;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) ||
        FAILED(factory->EnumAdapterByLuid(adapter, IID_PPV_ARGS(&matched))) ||
        FAILED(D3D11CreateDevice(matched.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, nullptr, 0,
                                 D3D11_SDK_VERSION, &device, nullptr, &context))) return Result::Refused;
    runtime = &compositor;
    pid = sceneProcess;
    sourceFrame = source;
    uncertain = false;
    const auto refuse = [&] { Release(); return Result::Refused; };
    D3D11_QUERY_DESC captureFence{D3D11_QUERY_EVENT, 0};
    if (FAILED(device->CreateQuery(&captureFence, &fence))) return refuse();

    D3D11_BOX bounds[2][3]{};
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
        if (owner.Get() != device.Get() || desc.Width < 6 || !desc.Height || desc.SampleDesc.Count != 1 ||
            desc.ArraySize != 1 || view.ViewDimension != D3D11_SRV_DIMENSION_TEXTURE2D ||
            view.Texture2D.MostDetailedMip != 0 ||
            (desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM))
            return refuse();
        format[eye] = desc.Format;
        for (unsigned band = 0; band < 3; ++band) {
            const auto x = static_cast<UINT>(uint64_t{2 * band + 1} * desc.Width / 6);
            const auto y = desc.Height / 2;
            bounds[eye][band] = {x, y, 0, x + 1, y + 1, 1};
        }
        const D3D11_TEXTURE2D_DESC one{3, 1, 1, 1, desc.Format, {1, 0},
                                      D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ, 0};
        if (FAILED(device->CreateTexture2D(&one, nullptr, &staging[eye]))) return refuse();
    }
    if (views[0] == views[1] || sources[0].Get() == sources[1].Get()) return refuse();
    if (!Snapshot(frame) || frame <= priorPresent) return refuse();
    for (unsigned eye = 0; eye < 2; ++eye)
        for (unsigned band = 0; band < 3; ++band)
            context->CopySubresourceRegion(staging[eye].Get(), 0, band, 0, 0,
                                           sources[eye].Get(), 0, &bounds[eye][band]);
    uint32_t index{};
    uncertain = !Snapshot(index) || index != frame;
    context->End(fence.Get());
    context->Flush();
    copied = true;
    deadline = std::chrono::steady_clock::now() + std::chrono::seconds(5);
    return Result::Pending;
}

OpenVRD3D12Mirror::Result OpenVRD3D12Mirror::Finish(Evidence& evidence) noexcept {
    if (!copied || !runtime) return Result::Refused;
    BOOL done = FALSE;
    const auto completed = context->GetData(fence.Get(), &done, sizeof(done), D3D11_ASYNC_GETDATA_DONOTFLUSH);
    if (FAILED(completed) || std::chrono::steady_clock::now() >= deadline) uncertain = true;
    if (completed != S_OK || !done) return uncertain ? Result::Held : Result::Pending;
    copied = false;
    uint32_t index{};
    Evidence captured{pid, frame, sourceFrame, {}};
    bool accepted = !uncertain && Snapshot(index) && frame == index;
    for (unsigned eye = 0; accepted && eye < 2; ++eye) {
        D3D11_MAPPED_SUBRESOURCE bytes{};
        if (FAILED(context->Map(staging[eye].Get(), 0, D3D11_MAP_READ, 0, &bytes))) {
            accepted = false;
            break;
        }
        const auto* p = static_cast<const uint8_t*>(bytes.pData);
        if (!p || bytes.RowPitch < 12) accepted = false;
        else for (unsigned band = 0; band < 3; ++band, p += 4)
            if (format[eye] == DXGI_FORMAT_B8G8R8A8_UNORM)
                captured.rgba[eye][band] = {p[2], p[1], p[0], p[3]};
            else captured.rgba[eye][band] = {p[0], p[1], p[2], p[3]};
        context->Unmap(staging[eye].Get(), 0);
    }
    accepted = accepted && Snapshot(index) && frame == index && MatchPixels(sourceFrame, captured);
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

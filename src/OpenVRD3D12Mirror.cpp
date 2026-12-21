#include "OpenVRD3D12Mirror.h"
#include <utility>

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
        if (owner.Get() != device.Get() || desc.Width < 6 || desc.Width > 2048 || !desc.Height ||
            desc.Height > 2048 || desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality ||
            desc.ArraySize != 1 || view.ViewDimension != D3D11_SRV_DIMENSION_TEXTURE2D ||
            view.Texture2D.MostDetailedMip != 0 || view.Format != desc.Format ||
            (desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM))
            return refuse();
        if (eye && (width != desc.Width || height != desc.Height)) return refuse();
        width = desc.Width;
        height = desc.Height;
        format[eye] = desc.Format;
        const D3D11_TEXTURE2D_DESC one{width, height, 1, 1, desc.Format, {1, 0},
                                      D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ, 0};
        if (FAILED(device->CreateTexture2D(&one, nullptr, &staging[eye]))) return refuse();
    }
    if (views[0] == views[1] || sources[0].Get() == sources[1].Get()) return refuse();
    if (!Snapshot(frame) || frame <= priorPresent) return refuse();
    for (unsigned eye = 0; eye < 2; ++eye)
        context->CopySubresourceRegion(staging[eye].Get(), 0, 0, 0, 0, sources[eye].Get(), 0, nullptr);
    afterCopies = 0;
    uncertain = !Snapshot(afterCopies) || afterCopies != frame;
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
    Evidence captured{pid, frame, afterCopies, 0, sourceFrame, width, height, {format[0], format[1]}, {}, {}};
    bool accepted = !uncertain && Snapshot(index) && frame == index;
    for (unsigned eye = 0; accepted && eye < 2; ++eye) {
        auto& pixels = captured.pixels[eye];
        try { pixels.resize(static_cast<size_t>(width) * height * 4); }
        catch (...) { accepted = false; break; }
        D3D11_MAPPED_SUBRESOURCE bytes{};
        if (FAILED(context->Map(staging[eye].Get(), 0, D3D11_MAP_READ, 0, &bytes))) {
            accepted = false;
            break;
        }
        const auto* p = static_cast<const uint8_t*>(bytes.pData);
        if (!p || bytes.RowPitch < width * 4) accepted = false;
        else {
            const bool bgra = format[eye] == DXGI_FORMAT_B8G8R8A8_UNORM;
            for (unsigned row = 0; row < height; ++row) {
                const auto* input = p + static_cast<size_t>(row) * bytes.RowPitch;
                auto* output = pixels.data() + static_cast<size_t>(row) * width * 4;
                for (unsigned column = 0; column < width; ++column, input += 4, output += 4) {
                    output[0] = input[bgra ? 2 : 0];
                    output[1] = input[1];
                    output[2] = input[bgra ? 0 : 2];
                    output[3] = input[3];
                }
            }
            for (unsigned band = 0; band < 3; ++band) {
                const auto column = (2 * band + 1) * width / 6;
                const auto* sample = pixels.data() + (static_cast<size_t>(height / 2) * width + column) * 4;
                captured.rgba[eye][band] = {sample[0], sample[1], sample[2], sample[3]};
            }
        }
        context->Unmap(staging[eye].Get(), 0);
    }
    accepted = accepted && Snapshot(captured.afterRead) && frame == captured.afterRead && MatchPixels(sourceFrame, captured);
    Release();
    if (!accepted) return Result::Refused;
    evidence = std::move(captured);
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

#pragma once
#include <wrl/client.h>
#include "UnityD3D12OpenXR.h"
#include "UnityD3D12Adapter.h"
#include "UnityD3D12SteamXRFixture.h"
#include "D3D12DepthMotionSubmitBridge.h"

namespace ugevr::d3d12 {
struct XRState {
    uint64_t generation;
    XROwner host;
    XRStatus report{};
    std::optional<SteamXRFixture> steam;
    const D3D12DepthMotionSubmitBridge* depthBridge = nullptr;
    XRState(uint64_t binding, XROwner owner) : generation(binding), host(owner) {}
    bool Prepare(XRStep, const openxr::Frame*, const Texture*) noexcept;
    void Render(UnityAdapter*, int id, const Stereo&, uint64_t& counter) noexcept;
    void Close() noexcept {
        if (report.phase != XRPhase::Closed) report.phase = XRPhase::Closing;
    }
private:
    void Stop() noexcept;
    DWORD thread = 0;
    uint64_t number = 0;
    XRStep step = XRStep::Start;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> sessionQueue;
    std::optional<openxr::D3D12Instance> instance;
};
}

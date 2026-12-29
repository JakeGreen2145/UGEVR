#pragma once
#include <wrl/client.h>
#include "UnityD3D12OpenXR.h"
#include "UnityD3D12Adapter.h"
#include "UnityD3D12SteamXRFixture.h"

namespace ugevr::d3d12 {
class LiveSpaceWarp;

struct XRState {
    uint64_t generation;
    XROwner host;
    XRStatus report{};
    bool requestEyeGaze = false;
    std::optional<bool> monoWarp;
    DXGI_FORMAT* monoColorFormat = nullptr;
    const HiddenAreaMesh* Mask(unsigned eye) const noexcept {
        return instance && report.phase == XRPhase::Predicted ? instance->Mask(eye) : nullptr;
    }
    bool WarpAvailable() const noexcept { return warp != nullptr; }
    openxr::ActionMailbox motion;
    std::optional<SteamXRFixture> steam;
    XRState(uint64_t binding, XROwner owner) : generation(binding), host(owner) {}
    bool Prepare(XRStep, const openxr::Frame*, const Texture*) noexcept;
    bool StageWarp(const XRSpaceWarpFrame&, const Texture*) noexcept;
    void Render(UnityAdapter*, int id, const Stereo&, uint64_t& counter) noexcept;
    void Close() noexcept {
        if (report.phase != XRPhase::Closed) report.phase = XRPhase::Closing;
    }
private:
    void Stop() noexcept;
    void RenderStep(UnityAdapter*, int, const Stereo&, uint64_t&) noexcept;
    std::shared_ptr<LiveSpaceWarp> warp;
    XRSpaceWarpFrame snapshots{};
    std::array<Microsoft::WRL::ComPtr<ID3D12Resource>, 4> held{};
    bool replaced = false, replacing = false, resize = false;
    unsigned drainTicks = 0;
    DWORD thread = 0;
    uint64_t number = 0;
    XRStep step = XRStep::Start;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> sessionQueue;
    std::optional<openxr::D3D12Instance> instance;
};
}

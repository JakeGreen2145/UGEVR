#pragma once
#include "OpenXRD3D12Session.h"
#include "OpenXRInstance.h"

namespace ugevr::openxr {

namespace detail {
struct D3D12Graphics {
    using Dispatch = D3D12SessionDispatch;
    static constexpr auto extension = XR_KHR_D3D12_ENABLE_EXTENSION_NAME;
    static constexpr auto requirements = "xrGetD3D12GraphicsRequirementsKHR";
    static constexpr auto limit = D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION;
};
}

// Single-use, serialized on one thread, including deferred cleanup.
class D3D12Instance final {
public:
    // Opt-in via UGEVR_OPENXR_DEPTH_HANDOFF=1 (default OFF).
    [[nodiscard]] static bool IsDepthHandoffEnvEnabled() noexcept;
    explicit D3D12Instance(uint64_t& lastGeneration, bool requestDepthHandoff = IsDepthHandoffEnvEnabled(),
                           bool requestEyeGaze = false, bool forceWarp = false);
    ~D3D12Instance();
    D3D12Instance(const D3D12Instance&) = delete;
    D3D12Instance& operator=(const D3D12Instance&) = delete;

    // Borrowed dispatch must remain valid through Stop or deferred Collect.
    [[nodiscard]] bool Open(PFN_xrGetInstanceProcAddr, PFN_xrDestroyInstance destroyExport);
    [[nodiscard]] bool Load(const wchar_t* trustedAbsoluteLoaderPath);
    [[nodiscard]] bool CreateSession(ID3D12Device*, ID3D12CommandQueue*, DXGI_FORMAT, unsigned flightSlots = 1,
                                     bool allowSrgbFallback = false);
    [[nodiscard]] bool AttachProjection(std::shared_ptr<D3D12ProjectionProducer>) noexcept;
    [[nodiscard]] bool AttachInput(std::unique_ptr<SessionInput>) noexcept;
    [[nodiscard]] XrResult SampleInput(const Frame&) noexcept;
    [[nodiscard]] bool RequestExit() noexcept;
    [[nodiscard]] bool Poll();
    [[nodiscard]] bool CheckExtent(bool& changed) const noexcept;
    [[nodiscard]] Report Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>&,
                                 bool* positionTracked = nullptr) noexcept;
    [[nodiscard]] D3D12StereoReport Finish(const Frame&, D3D12StereoSource*) noexcept;
    [[nodiscard]] d3d12::Result Fence() noexcept;
    [[nodiscard]] d3d12::Result SlotReady() noexcept;
    [[nodiscard]] D3D12StereoReport Run(uint64_t generation, uint64_t number, D3D12StereoSource&) noexcept;
    [[nodiscard]] bool Stop() noexcept;
    // Reap abandoned owners. False while any still have outstanding work.
    [[nodiscard]] static bool Collect() noexcept;
    const HiddenAreaMesh* Mask(unsigned eye) const noexcept;
    const InstanceStatus& Status() const noexcept;
    const D3D12SessionStatus* Session() const noexcept;

private:
    uint64_t& counter;
    struct State;
    std::unique_ptr<State> state;
    static thread_local State* retired;
};

}

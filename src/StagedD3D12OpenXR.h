#pragma once
#include "V5Copy.h"
#include "OpenXRD3D12Session.h"
#include <wrl/client.h>

namespace v5xr {
namespace xr = ugevr::openxr;

// Resolved from one pinned V5Copy DLL. No C++ ownership crosses that boundary.
struct Producer {
    decltype(&V5Generation) generation;
    decltype(&V5Stage) stage;
    decltype(&V5Take) take;
    decltype(&V5Cancel) cancel;
};

struct Progress {
    v5copy::Result producer;
    std::optional<xr::D3D12StereoReport> finished;
};

// One serialized, non-reentrant owner. The host coordinates reset and holds
// Unity inputs through producer retirement, even if this owner is abandoned.
class StagedD3D12OpenXR final {
public:
    StagedD3D12OpenXR(Producer api, xr::D3D12SessionDispatch dispatch, uint64_t& counter)
        : copy(api), session(dispatch, counter) {}
    ~StagedD3D12OpenXR() { (void)Stop(); }

    [[nodiscard]] bool Create(XrInstance, XrSystemId, ID3D12Device*, uint32_t, uint32_t, DXGI_FORMAT);
    [[nodiscard]] bool AttachInput(std::unique_ptr<xr::SessionInput> input) noexcept {
        return session.AttachInput(std::move(input));
    }
    [[nodiscard]] bool Poll();
    [[nodiscard]] bool RequestExit(PFN_xrRequestExitSession request) {
        return !prediction && !token && session.RequestExit(request);
    }
    [[nodiscard]] xr::Report Predict(uint64_t generation, uint64_t number, uint64_t revision,
                                      std::array<XrView, 2>& views);
    [[nodiscard]] v5copy::Ticket Stage(xr::Frame, uint64_t revision, v5copy::Eyes inputs);
    [[nodiscard]] Progress Finish(uint64_t currentRevision);
    [[nodiscard]] ugevr::d3d12::Result Fence() { return session.Fence(); }
    [[nodiscard]] bool Stop(bool provenDiscard = false);
    const xr::D3D12SessionStatus& Status() const { return session.Status(); }
private:
    const Producer copy;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> queue;
    xr::D3D12Session session;
    DXGI_FORMAT format{};
    uint64_t epoch = 0, revision = 0;
    std::optional<xr::Frame> prediction;
    void* token = nullptr;
};
}

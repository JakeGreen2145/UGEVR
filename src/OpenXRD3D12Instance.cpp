#include "OpenXRD3D12Instance.h"

namespace ugevr::openxr {
struct D3D12Instance::State : detail::InstanceCore<detail::D3D12Graphics> {
    std::optional<D3D12Session> session;
    State* next = nullptr;

    bool Drain() noexcept {
        status.ready = false;
        if (session && !session->Stop()) return false;
        Stop();
        return true;
    }
};

thread_local D3D12Instance::State* D3D12Instance::retired = nullptr;

bool D3D12Instance::IsDepthHandoffEnvEnabled() noexcept {
    wchar_t value[8]{};
    const DWORD len = GetEnvironmentVariableW(L"UGEVR_OPENXR_DEPTH_HANDOFF", value, static_cast<DWORD>(std::size(value)));
    return len == 1 && value[0] == L'1';
}

D3D12Instance::D3D12Instance(uint64_t& lastGeneration, bool requestDepthHandoff, bool requestEyeGaze, bool forceWarp)
    : counter(lastGeneration), state(std::make_unique<State>()) {
    state->requestVisibilityMask = true;
    state->requestEyeGaze = requestEyeGaze;
    state->requestDepth = requestDepthHandoff;
    wchar_t value[8]{};
    const DWORD len = GetEnvironmentVariableW(L"UGEVR_OPENXR_SPACE_WARP", value, 8);
    state->requestSpaceWarp = requestDepthHandoff &&
        (forceWarp || (len == 1 && value[0] == L'1') || (len == 4 && !_wcsicmp(value, L"true")));
}

D3D12Instance::~D3D12Instance() {
    // Transfer the whole ownership chain without allocating during shutdown.
    if (!Stop()) {
        state->next = retired;
        retired = state.release();
    }
}

bool D3D12Instance::Collect() noexcept {
    auto** link = &retired;
    while (*link) {
        auto* item = *link;
        if (item->Drain()) {
            *link = item->next;
            delete item;
        } else {
            link = &item->next;
        }
    }
    return !retired;
}

bool D3D12Instance::Stop() noexcept { return state->Drain(); }

bool D3D12Instance::Load(const wchar_t* path) {
    return !state->session && state->Load(path);
}

bool D3D12Instance::Open(PFN_xrGetInstanceProcAddr get, PFN_xrDestroyInstance release) {
    return !state->session && state->Open(get, release);
}

bool D3D12Instance::CreateSession(ID3D12Device* device, ID3D12CommandQueue* queue, DXGI_FORMAT format,
                                  unsigned flightSlots, bool allowSrgbFallback) {
    if (!state->status.ready || state->session) return false;
    auto& session = state->session.emplace(state->api, counter, state->getVisibilityMask);
    return session.Create(state->instance, state->system, device, queue,
                          state->status.width, state->status.height, format,
                          state->status.depthEnabled, state->status.spaceWarpEnabled, flightSlots,
                          state->status.warpExtent, allowSrgbFallback);
}

bool D3D12Instance::AttachProjection(std::shared_ptr<D3D12ProjectionProducer> producer) noexcept {
    return state->session && state->session->AttachProjection(std::move(producer));
}

bool D3D12Instance::AttachInput(std::unique_ptr<SessionInput> input) noexcept {
    return state->session && state->session->AttachInput(std::move(input));
}

XrResult D3D12Instance::SampleInput(const Frame& frame) noexcept {
    return state->session ? state->session->SampleInput(frame) : XR_ERROR_SESSION_NOT_RUNNING;
}

bool D3D12Instance::RequestExit() noexcept {
    return state->session && state->session->RequestExit(state->ExitRequest());
}

bool D3D12Instance::CheckExtent(bool& changed) const noexcept {
    StereoExtent extent;
    changed = false;
    if (!state->QueryExtent(extent)) return false;
    changed = extent.width != state->status.width || extent.height != state->status.height;
    return true;
}

bool D3D12Instance::Poll() { return state->status.ready && state->session && state->session->Poll(); }

Report D3D12Instance::Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& views,
                              bool* positionTracked) noexcept {
    if (positionTracked) *positionTracked = false;
    if (!state->session) return {{generation, number, 0}};
    auto report = state->session->Predict(generation, number, views, positionTracked);
    return report;
}

D3D12StereoReport D3D12Instance::Finish(const Frame& frame, D3D12StereoSource* source) noexcept {
    if (!state->session) return {{frame}, {}, {}};
    auto report = state->session->Finish(frame, source);
    return report;
}

d3d12::Result D3D12Instance::Fence() noexcept {
    return state->session ? state->session->Fence() : d3d12::Result::InvalidBinding;
}

d3d12::Result D3D12Instance::SlotReady() noexcept {
    return state->session ? state->session->SlotReady() : d3d12::Result::InvalidBinding;
}

D3D12StereoReport D3D12Instance::Run(uint64_t generation, uint64_t number, D3D12StereoSource& source) noexcept {
    if (state->session) return state->session->Run(generation, number, source);
    return {{{generation, number, 0}}, {}, {}};
}

const HiddenAreaMesh* D3D12Instance::Mask(unsigned eye) const noexcept {
    return state->session ? state->session->Mask(eye) : nullptr;
}

const InstanceStatus& D3D12Instance::Status() const noexcept { return state->status; }

const D3D12SessionStatus* D3D12Instance::Session() const noexcept {
    return state->session ? &state->session->Status() : nullptr;
}

}

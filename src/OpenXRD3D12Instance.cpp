#include "OpenXRD3D12Instance.h"

namespace ugevr::openxr {
namespace {
struct D3D12Graphics {
    using Dispatch = D3D12SessionDispatch;
    static constexpr auto extension = XR_KHR_D3D12_ENABLE_EXTENSION_NAME;
    static constexpr auto requirements = "xrGetD3D12GraphicsRequirementsKHR";
    static constexpr auto limit = D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION;
};
}

struct D3D12Instance::State : detail::InstanceCore<D3D12Graphics> {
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

D3D12Instance::D3D12Instance(uint64_t& lastGeneration, bool requestDepthHandoff, bool requestEyeGaze)
    : counter(lastGeneration), state(std::make_unique<State>()) {
    state->requestEyeGaze = requestEyeGaze;
    state->requestDepth = requestDepthHandoff;
    wchar_t value[8]{};
    const DWORD len = GetEnvironmentVariableW(L"UGEVR_OPENXR_SPACE_WARP", value, 8);
    state->requestSpaceWarp = requestDepthHandoff &&
        ((len == 1 && value[0] == L'1') || (len == 4 && !_wcsicmp(value, L"true")));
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
                                  unsigned flightSlots) {
    if (!state->status.ready || state->session) return false;
    auto& session = state->session.emplace(state->api, counter);
    return session.Create(state->instance, state->system, device, queue,
                          state->status.width, state->status.height, format,
                          state->depthEnabled, state->spaceWarpEnabled, flightSlots, state->status.warpExtent);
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

bool D3D12Instance::RequestExit(PFN_xrGetInstanceProcAddr get) noexcept {
    PFN_xrVoidFunction request{};
    return state->session && get && get(state->instance, "xrRequestExitSession", &request) == XR_SUCCESS &&
        request && state->session->RequestExit(detail::Function<PFN_xrRequestExitSession>(request));
}

bool D3D12Instance::CheckExtent(bool& changed) const noexcept {
    changed = false;
    XrViewConfigurationView eyes[2]{{XR_TYPE_VIEW_CONFIGURATION_VIEW}, {XR_TYPE_VIEW_CONFIGURATION_VIEW}};
    uint32_t count{};
    if (!state->status.ready || !state->views ||
        state->views(state->instance, state->system, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO,
                     2, &count, eyes) != XR_SUCCESS || count != 2) return false;
    uint32_t width = D3D12Graphics::limit, height = D3D12Graphics::limit;
    for (const auto& eye : eyes) {
        if (!eye.recommendedImageRectWidth || !eye.recommendedImageRectHeight ||
            eye.recommendedImageRectWidth > eye.maxImageRectWidth ||
            eye.recommendedImageRectHeight > eye.maxImageRectHeight ||
            !eye.recommendedSwapchainSampleCount ||
            eye.recommendedSwapchainSampleCount > eye.maxSwapchainSampleCount) return false;
        width = (std::min)(width, eye.recommendedImageRectWidth);
        height = (std::min)(height, eye.recommendedImageRectHeight);
    }
    changed = width != state->status.width || height != state->status.height;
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

const InstanceStatus& D3D12Instance::Status() const noexcept { return state->status; }

const D3D12SessionStatus* D3D12Instance::Session() const noexcept {
    return state->session ? &state->session->Status() : nullptr;
}

}

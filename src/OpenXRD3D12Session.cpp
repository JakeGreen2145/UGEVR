#include "OpenXRD3D12Session.h"
#include <new>
#include <wrl/client.h>

namespace ugevr::openxr {
namespace {
bool Matches(ID3D12Device* device, ID3D12CommandQueue* queue,
             const XrGraphicsRequirementsD3D12KHR& required) noexcept {
    const auto luid = device->GetAdapterLuid();
    Microsoft::WRL::ComPtr<ID3D12Device> owner;
    D3D12_FEATURE_DATA_FEATURE_LEVELS levels{1, &required.minFeatureLevel};
    return luid.HighPart == required.adapterLuid.HighPart && luid.LowPart == required.adapterLuid.LowPart &&
        device->GetNodeCount() == 1 && SUCCEEDED(device->GetDeviceRemovedReason()) &&
        SUCCEEDED(device->CheckFeatureSupport(D3D12_FEATURE_FEATURE_LEVELS, &levels, sizeof(levels))) &&
        levels.MaxSupportedFeatureLevel >= required.minFeatureLevel &&
        queue->GetDesc().Type == D3D12_COMMAND_LIST_TYPE_DIRECT &&
        SUCCEEDED(queue->GetDevice(IID_PPV_ARGS(&owner))) && owner.Get() == device;
}
}

// Allocate before creating handles. Abandoning a stalled copy needs no allocation.
struct D3D12Session::Resources {
    XrInstance instance;
    D3D12SessionDispatch xr;
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> queue;
    D3D12RunningStereo binding{};
    std::optional<D3D12Frame> frame;
    std::unique_ptr<SessionInput> input;
    std::shared_ptr<D3D12ProjectionProducer> projection;
    D3D12SessionStatus saved{};
    bool ending = false;
    bool exitRequested = false;
    bool projected = false;
    Resources* next = nullptr;

    bool Drain(D3D12SessionStatus& status) noexcept {
        if (frame) {
            status.fence = frame->Stop();
            status.draining = status.fence == d3d12::Result::Pending ||
                              status.fence == d3d12::Result::SignalFailed;
            if (status.draining) return false;
            if (status.fence == d3d12::Result::DeviceLost &&
                status.restart != Restart::Instance && status.restart != Restart::Exit) {
                status.restart = Restart::Device;
                status.stopped = true;
                if (status.reason == Stage::None) status.reason = Stage::Device;
            }
            frame.reset();
        }
        if (ending && projection && !projection->Drain(false, status.projectionCleanup)) {
            status.draining = true;
            return false;
        }
        status.draining = false;
        if (ending) {
            ending = false;
            const auto result = xr.end(binding.session);
            status.endSession = result;
            if (result != XR_SUCCESS) {
                status.stopped = true;
                if (status.reason == Stage::None) status.reason = Stage::End;
                status.failure = result;
                if (result == XR_ERROR_INSTANCE_LOST) status.restart = Restart::Instance;
                else if (status.restart == Restart::None) status.restart = Restart::Session;
            }
        }
        if (!status.stopped) return true;
        if (projection) {
            status.draining = !projection->Drain(true, status.projectionCleanup);
            if (status.draining) return false;
            projection.reset();
        }
        detail::SessionCore::CloseInput(input, status);
        detail::SessionCore::DestroyTargets(xr, binding, status);
        return true;
    }
};

thread_local D3D12Session::Resources* D3D12Session::retired = nullptr;

D3D12Session::D3D12Session(D3D12SessionDispatch api, uint64_t& lastGeneration,
                           PFN_xrGetVisibilityMaskKHR getMask) noexcept
    : xr(api), counter(lastGeneration), getVisibilityMask(getMask) {}

D3D12Session::~D3D12Session() {
    if (!Stop()) {
        resources->saved = status;
        resources->next = retired;
        retired = resources.release();
    }
}

bool D3D12Session::Collect(XrInstance owner, D3D12SessionStatus& result) noexcept {
    auto** link = &retired;
    while (*link && (*link)->instance != owner) link = &(*link)->next;
    if (!*link) return true;
    auto* item = *link;
    const bool done = item->Drain(item->saved);
    result = item->saved;
    if (done) {
        *link = item->next;
        delete item;
    }
    return done;
}

bool D3D12Session::Create(XrInstance owner, XrSystemId system, ID3D12Device* graphics,
                          ID3D12CommandQueue* queue, uint32_t width, uint32_t height, DXGI_FORMAT format,
                          bool depthExtensionEnabled, bool spaceWarpExtensionEnabled, unsigned flightSlots,
                          XrExtent2Di warpExtent, bool allowSrgbFallback) {
    if (instance || status.stopped || status.reason != Stage::None) return false;
    if (!owner || !system || !graphics || !queue || !width || !height ||
        !flightSlots || flightSlots > 2 ||
        width > D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION || height > D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION ||
        !detail::ValidSession(xr, format) || !xr.frames.Complete())
        return Retire(Stage::Configuration, XR_ERROR_VALIDATION_FAILURE);

    for (auto* item = retired; item; item = item->next)
        if (item->instance == owner) return Retire(Stage::Configuration, XR_ERROR_CALL_ORDER_INVALID);
    instance = owner;
    XrGraphicsRequirementsD3D12KHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D12_KHR};
    auto result = xr.requirements(instance, system, &requirements);
    if (result != XR_SUCCESS) return Retire(Stage::Requirements, result);
    if (!Matches(graphics, queue, requirements))
        return Retire(Stage::Device, XR_ERROR_GRAPHICS_DEVICE_INVALID, Restart::Device);

    resources.reset(new (std::nothrow) Resources{});
    if (!resources) return Retire(Stage::Session, XR_ERROR_OUT_OF_MEMORY);
    resources->instance = instance;
    resources->xr = xr;
    resources->device = graphics;
    resources->queue = queue;
    auto& binding = resources->binding;
    binding.depthExtensionEnabled = depthExtensionEnabled;
    binding.spaceWarpExtensionEnabled = spaceWarpExtensionEnabled;
    binding.warpExtent = warpExtent;
    binding.flightSlots = flightSlots;
    status.depthExtensionEnabled = depthExtensionEnabled;
    status.spaceWarpExtensionEnabled = spaceWarpExtensionEnabled;
    binding.graphics = {XR_TYPE_GRAPHICS_BINDING_D3D12_KHR, nullptr, graphics, queue};
    detail::Targets targets{width, height, format, XR_SWAPCHAIN_USAGE_SAMPLED_BIT};
    if (allowSrgbFallback && format == DXGI_FORMAT_R8G8B8A8_UNORM) {
        targets.allowConversion = true;
        targets.gammaRgbaBytes = true;
        targets.rgbaOnlyFallback = true;
    }
    if (!detail::SessionCore::Create(*this, binding, system, &binding.graphics, targets, status.format)) return false;
    if (format == DXGI_FORMAT_UNKNOWN || status.format != format) binding.runtimeFormat = status.format;
    return true;
}

bool D3D12Session::Drain() noexcept {
    status.generation = 0;
    if (resources && !resources->Drain(status)) return false;
    if (status.stopped) resources.reset();
    return true;
}

bool D3D12Session::Retire(Stage reason, std::optional<XrResult> failure, Restart restart) noexcept {
    status.RecordFailure(reason, failure, restart);
    (void)Stop();
    return false;
}

bool D3D12Session::Stop() noexcept {
    status.stopped = true;
    return Drain();
}

bool D3D12Session::StartFrames() {
    resources->frame.emplace(xr.frames, resources->binding, counter + 1);
    const auto result = resources->frame->Initialize();
    if (result != XR_SUCCESS) return Retire(Stage::Images, result);
    status.fence.reset();
    return true;
}

bool D3D12Session::EndFrames() noexcept {
    resources->ending = true;
    return Drain() && !status.stopped;
}

bool D3D12Session::AttachProjection(std::shared_ptr<D3D12ProjectionProducer> producer) noexcept {
    if (!resources || !producer || resources->projection || status.state != XR_SESSION_STATE_UNKNOWN ||
        !status.depthExtensionEnabled || !status.spaceWarpExtensionEnabled) return false;
    resources->projection = std::move(producer);
    return resources->projection->Bind(resources->binding.session, xr);
}

bool D3D12Session::AttachInput(std::unique_ptr<SessionInput> input) noexcept {
    return resources && detail::SessionCore::AttachInput(
        *this, resources->binding, resources->input, std::move(input));
}

XrResult D3D12Session::SampleInput(const Frame& frame) noexcept {
    if (!resources || !resources->input || status.state != XR_SESSION_STATE_FOCUSED)
        return XR_SESSION_NOT_FOCUSED;
    const auto result = resources->input->Sample(frame);
    if (result != XR_SUCCESS && result != XR_SESSION_NOT_FOCUSED) FailInput(frame, result);
    return result;
}

void D3D12Session::FailInput(const Frame& frame, XrResult result) noexcept {
    if (!resources || !resources->frame) return;
    const auto report = resources->frame->FailPrediction(frame, result);
    status.inputFailure = result;
    detail::SessionCore::FailFrame(*this, report, false);
}

bool D3D12Session::RequestExit(PFN_xrRequestExitSession request) noexcept {
    if (!request || !resources || !status.generation || status.draining || status.stopped ||
        resources->exitRequested || !resources->projected || Fence() != d3d12::Result::Complete) return false;
    if (request(resources->binding.session) != XR_SUCCESS) return false;
    resources->exitRequested = true;
    return true;
}

bool D3D12Session::Poll() {
    if (!resources) return false;
    if (status.draining && (!Drain() || status.stopped)) return false;
    const auto previous = status.state;
    bool polled = detail::SessionCore::Poll(*this, resources->binding.session, resources->input.get(),
                                            resources->frame.has_value());
    if (resources && resources->frame && status.state != previous) resources->frame->ResetWarpHistory();
    return polled;
}

Report D3D12Session::Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& views,
                             bool* positionTracked) noexcept {
    if (positionTracked) *positionTracked = false;
    if (!status.generation || resources->exitRequested) return {{generation, number, 0}};
    auto report = resources->frame->Predict(generation, number, views, positionTracked);
    if (report.outcome == Outcome::Predicted) {
        // VisibilityMask maps down/up to NDC -1/+1. UnityD3D12Eyes calls RenderPair
        // with flipY=false for OpenXR and the depth VS passes XY through unchanged.
        // Only OpenVR's inverted submission bounds require UploadOpenVrHam12's Y flip.
        for (unsigned eye = 0; eye < 2; ++eye)
            masks[eye].Update(getVisibilityMask, resources->binding.session, generation, eye, views[eye].fov);
    }
    return Observe({report, {}, {}}).protocol;
}

D3D12StereoReport D3D12Session::Finish(const Frame& frame, D3D12StereoSource* source) noexcept {
    if (!status.generation) return {{frame}, {}, {}};
    auto report = resources->frame->Finish(frame, source);
    return Observe(report);
}

d3d12::Result D3D12Session::Fence() noexcept {
    return status.generation ? resources->frame->Poll() : d3d12::Result::InvalidBinding;
}

d3d12::Result D3D12Session::SlotReady() noexcept {
    return status.generation ? resources->frame->SlotReady() : d3d12::Result::InvalidBinding;
}

D3D12StereoReport D3D12Session::Run(uint64_t generation, uint64_t number, D3D12StereoSource& source) noexcept {
    if (!status.generation || resources->exitRequested) return {{{generation, number, 0}}, {}, {}};
    return Observe(resources->frame->Run(generation, number, source));
}

D3D12StereoReport D3D12Session::Observe(D3D12StereoReport report) noexcept {
    const auto& p = report.protocol;
    resources->projected = p.outcome == Outcome::Submitted && p.end == XR_SUCCESS;
    if (p.teardownRequired)
        detail::SessionCore::FailFrame(*this, p, report.transfer == d3d12::Result::DeviceLost);
    return report;
}

}

#include "OpenXRD3D12Session.h"
#include "OpenXRInstance.h"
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
                status.restart != D3D12Restart::Instance && status.restart != D3D12Restart::Exit) {
                status.restart = D3D12Restart::Device;
                status.stopped = true;
                if (status.reason == D3D12Stage::None) status.reason = D3D12Stage::Device;
            }
            frame.reset();
        }
        if (ending) {
            ending = false;
            const auto result = xr.end(binding.session);
            status.endSession = result;
            if (result != XR_SUCCESS) {
                status.stopped = true;
                if (status.reason == D3D12Stage::None) status.reason = D3D12Stage::End;
                status.failure = result;
                if (result == XR_ERROR_INSTANCE_LOST) status.restart = D3D12Restart::Instance;
                else if (status.restart == D3D12Restart::None) status.restart = D3D12Restart::Session;
            }
        }
        if (!status.stopped) return true;
        if (input) {
            status.destroyInput = input->Close();
            input.reset();
        }
        if (binding.color) status.destroyColor = xr.destroyColor(binding.color);
        if (binding.space) status.destroySpace = xr.destroySpace(binding.space);
        if (binding.session) status.destroySession = xr.destroy(binding.session);
        if (status.destroySession && XR_FAILED(*status.destroySession) && status.restart != D3D12Restart::Exit)
            status.restart = D3D12Restart::Instance;
        return true;
    }
};

thread_local D3D12Session::Resources* D3D12Session::retired = nullptr;

D3D12Session::D3D12Session(D3D12SessionDispatch api, uint64_t& lastGeneration) noexcept
    : xr(api), counter(lastGeneration) {}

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
                          bool depthExtensionEnabled, bool spaceWarpExtensionEnabled, unsigned flightSlots) {
    if (instance || status.stopped || status.reason != D3D12Stage::None) return false;
    if (!owner || !system || !graphics || !queue || !width || !height ||
        !flightSlots || flightSlots > 2 ||
        width > D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION || height > D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION ||
        (format != DXGI_FORMAT_UNKNOWN && format != DXGI_FORMAT_R8G8B8A8_UNORM &&
         format != DXGI_FORMAT_R8G8B8A8_UNORM_SRGB &&
         format != DXGI_FORMAT_B8G8R8A8_UNORM && format != DXGI_FORMAT_B8G8R8A8_UNORM_SRGB) ||
        !xr.requirements || !xr.create || !xr.formats || !xr.createSpace || !xr.createColor || !xr.poll ||
        !xr.begin || !xr.end || !xr.destroyColor || !xr.destroySpace || !xr.destroy ||
        !xr.frames.enumerate || !xr.frames.wait || !xr.frames.begin || !xr.frames.locate ||
        !xr.frames.acquire || !xr.frames.waitImage || !xr.frames.release || !xr.frames.end)
        return Retire(D3D12Stage::Configuration, XR_ERROR_VALIDATION_FAILURE);

    for (auto* item = retired; item; item = item->next)
        if (item->instance == owner) return Retire(D3D12Stage::Configuration, XR_ERROR_CALL_ORDER_INVALID);
    instance = owner;
    XrGraphicsRequirementsD3D12KHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D12_KHR};
    auto result = xr.requirements(instance, system, &requirements);
    if (result != XR_SUCCESS) return Retire(D3D12Stage::Requirements, result);
    if (!Matches(graphics, queue, requirements))
        return Retire(D3D12Stage::Device, XR_ERROR_GRAPHICS_DEVICE_INVALID, D3D12Restart::Device);

    resources.reset(new (std::nothrow) Resources{});
    if (!resources) return Retire(D3D12Stage::Session, XR_ERROR_OUT_OF_MEMORY);
    resources->instance = instance;
    resources->xr = xr;
    resources->device = graphics;
    resources->queue = queue;
    auto& binding = resources->binding;
    binding.blend = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    binding.depthExtensionEnabled = depthExtensionEnabled;
    binding.spaceWarpExtensionEnabled = spaceWarpExtensionEnabled;
    binding.flightSlots = flightSlots;
    status.depthExtensionEnabled = depthExtensionEnabled;
    status.spaceWarpExtensionEnabled = spaceWarpExtensionEnabled;
    binding.graphics = {XR_TYPE_GRAPHICS_BINDING_D3D12_KHR, nullptr, graphics, queue};
    XrSessionCreateInfo info{XR_TYPE_SESSION_CREATE_INFO, &binding.graphics, 0, system};
    XrSession session{};
    result = xr.create(instance, &info, &session);
    if (XR_SUCCEEDED(result)) binding.session = session;
    if (result != XR_SUCCESS) return Retire(D3D12Stage::Session, result);
    if (!session) return Retire(D3D12Stage::Session, XR_ERROR_RUNTIME_FAILURE);

    const bool negotiated = format == DXGI_FORMAT_UNKNOWN;
    if (negotiated) {
        constexpr DXGI_FORMAT preferred[] = {
            DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_R8G8B8A8_UNORM,
            DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM,
        };
        auto rank = std::size(preferred);
        try {
            result = detail::Require(int64_t{}, [&](uint32_t n, uint32_t* count, int64_t* out) {
                return xr.formats(session, n, count, out);
            }, [&](int64_t value) {
                for (size_t i = 0; i < rank; ++i) if (value == preferred[i]) {
                    rank = i;
                    break;
                }
                return rank == 0;
            }, XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED);
        } catch (const std::bad_alloc&) { result = XR_ERROR_OUT_OF_MEMORY; }
        if (result == XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED && rank < std::size(preferred)) result = XR_SUCCESS;
        if (result == XR_SUCCESS) format = preferred[rank];
    } else result = detail::RequireFormat(xr.formats, session, format);
    if (result == XR_SUCCESS) {
        status.format = format;
        if (negotiated) binding.runtimeFormat = format;
    }
    if (result != XR_SUCCESS) return Retire(D3D12Stage::Formats, result);

    XrReferenceSpaceCreateInfo local{XR_TYPE_REFERENCE_SPACE_CREATE_INFO, nullptr,
        XR_REFERENCE_SPACE_TYPE_LOCAL, {{0, 0, 0, 1}, {0, 0, 0}}};
    XrSpace space{};
    result = xr.createSpace(session, &local, &space);
    if (XR_SUCCEEDED(result)) binding.space = space;
    if (result != XR_SUCCESS) return Retire(D3D12Stage::Space, result);
    if (!space) return Retire(D3D12Stage::Space, XR_ERROR_RUNTIME_FAILURE);

    XrSwapchainCreateInfo color{XR_TYPE_SWAPCHAIN_CREATE_INFO, nullptr, 0,
        XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT,
        format, 1, width, height, 1, 2, 1};
    XrSwapchain swap{};
    result = xr.createColor(session, &color, &swap);
    if (XR_SUCCEEDED(result)) binding.color = swap;
    if (result != XR_SUCCESS) return Retire(D3D12Stage::Color, result);
    if (!swap) return Retire(D3D12Stage::Color, XR_ERROR_RUNTIME_FAILURE);
    return true;
}

bool D3D12Session::Drain() noexcept {
    status.generation = 0;
    if (resources && !resources->Drain(status)) return false;
    if (status.stopped) resources.reset();
    return true;
}

bool D3D12Session::Retire(D3D12Stage reason, std::optional<XrResult> failure, D3D12Restart restart) noexcept {
    status.reason = reason;
    status.failure = failure;
    status.restart = failure == XR_ERROR_INSTANCE_LOST ? D3D12Restart::Instance : restart;
    (void)Stop();
    return false;
}

bool D3D12Session::Stop() noexcept {
    status.stopped = true;
    return Drain();
}

void D3D12Session::Transition(XrSessionState next) {
    auto& binding = resources->binding;
    auto& frame = resources->frame;
    const auto previous = status.state;
    if (previous == next && next != XR_SESSION_STATE_UNKNOWN) return;
    status.state = next;
    if (resources->input && next != XR_SESSION_STATE_FOCUSED) resources->input->Cancel();
    switch (next) {
    case XR_SESSION_STATE_READY: {
        if (frame || counter == UINT64_MAX ||
            (previous != XR_SESSION_STATE_UNKNOWN && previous != XR_SESSION_STATE_IDLE)) break;
        XrSessionBeginInfo info{XR_TYPE_SESSION_BEGIN_INFO, nullptr, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO};
        auto result = xr.begin(binding.session, &info);
        if (result != XR_SUCCESS) {
            Retire(D3D12Stage::Begin, result);
            return;
        }
        frame.emplace(xr.frames, binding, counter + 1);
        try {
            result = frame->Initialize();
        } catch (const std::bad_alloc&) {
            result = XR_ERROR_OUT_OF_MEMORY;
        }
        if (result != XR_SUCCESS) Retire(D3D12Stage::Images, result);
        else {
            status.fence.reset();
            status.generation = ++counter;
        }
        return;
    }
    case XR_SESSION_STATE_SYNCHRONIZED:
    case XR_SESSION_STATE_VISIBLE:
    case XR_SESSION_STATE_FOCUSED:
        if (frame) return;
        break;
    case XR_SESSION_STATE_IDLE:
        if (!frame) return;
        break;
    case XR_SESSION_STATE_STOPPING: {
        if (!frame) break;
        resources->ending = true;
        Drain();
        return;
    }
    case XR_SESSION_STATE_LOSS_PENDING:
        Retire(D3D12Stage::State);
        return;
    case XR_SESSION_STATE_EXITING:
        Retire(D3D12Stage::State, {}, D3D12Restart::Exit);
        return;
    default:
        break;
    }
    Retire(D3D12Stage::State, XR_ERROR_CALL_ORDER_INVALID);
}

bool D3D12Session::AttachInput(std::unique_ptr<SessionInput> input) noexcept {
    if (!resources || !input || resources->input || status.state != XR_SESSION_STATE_UNKNOWN) return false;
    resources->input = std::move(input);
    const auto result = resources->input->Attach(instance, resources->binding.session, resources->binding.space);
    return result == XR_SUCCESS || Retire(D3D12Stage::Configuration, result);
}

XrResult D3D12Session::SampleInput(const Frame& frame) noexcept {
    if (!resources || !resources->input || status.state != XR_SESSION_STATE_FOCUSED)
        return XR_SESSION_NOT_FOCUSED;
    return resources->input->Sample(frame);
}

void D3D12Session::FailInput(const Frame& frame, XrResult result) noexcept {
    if (!resources || !resources->frame) return;
    if (result == XR_ERROR_INSTANCE_LOST || result == XR_ERROR_SESSION_LOST ||
        result == XR_ERROR_SESSION_NOT_RUNNING || result == XR_ERROR_HANDLE_INVALID) {
        resources->frame->AbandonPrediction();
    } else {
        (void)Finish(frame, nullptr);
    }
    if (!status.stopped) (void)Retire(D3D12Stage::Frame, result);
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
    const auto session = resources->binding.session;
    XrEventDataBuffer event;
    event.type = XR_TYPE_EVENT_DATA_BUFFER;
    event.next = nullptr;
    auto result = xr.poll(instance, &event);
    if (result == XR_EVENT_UNAVAILABLE) return false;
    if (result != XR_SUCCESS) return Retire(D3D12Stage::Poll, result);
    switch (event.type) {
    case XR_TYPE_EVENT_DATA_INTERACTION_PROFILE_CHANGED:
        if (resources->input && reinterpret_cast<const XrEventDataInteractionProfileChanged&>(event).session == session)
            resources->input->Cancel();
        break;
    case XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED: {
        const auto& change = reinterpret_cast<const XrEventDataSessionStateChanged&>(event);
        if (change.session == session) Transition(change.state);
        break;
    }
    case XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING: {
        const auto& change = reinterpret_cast<const XrEventDataReferenceSpaceChangePending&>(event);
        if (change.session == session && change.referenceSpaceType == XR_REFERENCE_SPACE_TYPE_LOCAL)
            return Retire(D3D12Stage::ReferenceChange);
        break;
    }
    case XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING:
        return Retire(D3D12Stage::Poll, {}, D3D12Restart::Instance);
    case XR_TYPE_EVENT_DATA_EVENTS_LOST:
        return Retire(D3D12Stage::EventsLost);
    }
    return !status.stopped && !status.draining;
}

Report D3D12Session::Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& views,
                             bool* positionTracked) noexcept {
    if (positionTracked) *positionTracked = false;
    if (!status.generation || resources->exitRequested) return {{generation, number, 0}};
    auto report = resources->frame->Predict(generation, number, views, positionTracked);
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
    if (p.teardownRequired) {
        auto restart = report.transfer == d3d12::Result::DeviceLost ? D3D12Restart::Device : D3D12Restart::Session;
        std::optional<XrResult> first;
        auto observe = [&](std::optional<int32_t> result) {
            if (!result || *result == XR_SUCCESS) return;
            if (!first) first = static_cast<XrResult>(*result);
            if (*result == XR_ERROR_INSTANCE_LOST) restart = D3D12Restart::Instance;
        };
        observe(p.wait);
        if (p.begin != XR_FRAME_DISCARDED) observe(p.begin);
        observe(p.locate);
        observe(p.acquire);
        if (p.imageWait != XR_TIMEOUT_EXPIRED || p.retry != XR_SUCCESS) observe(p.imageWait);
        observe(p.retry);
        observe(p.release);
        observe(p.end);
        Retire(D3D12Stage::Frame, first, restart);
    }
    return report;
}

}

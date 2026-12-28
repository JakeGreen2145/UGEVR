#include "OpenXRD3D11Session.h"
#include "OpenXRInstance.h"
#include <new>

namespace ugevr::openxr {
namespace {
bool Matches(ID3D11Device* device, const XrGraphicsRequirementsD3D11KHR& required) {
    Microsoft::WRL::ComPtr<IDXGIDevice> dxgi;
    Microsoft::WRL::ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    return device->GetFeatureLevel() >= required.minFeatureLevel &&
        SUCCEEDED(device->GetDeviceRemovedReason()) &&
        SUCCEEDED(device->QueryInterface(IID_PPV_ARGS(&dxgi))) &&
        SUCCEEDED(dxgi->GetAdapter(&adapter)) && SUCCEEDED(adapter->GetDesc(&desc)) &&
        desc.AdapterLuid.HighPart == required.adapterLuid.HighPart &&
        desc.AdapterLuid.LowPart == required.adapterLuid.LowPart;
}
}

bool D3D11Session::Create(XrInstance owner, XrSystemId system, ID3D11Device* graphics,
                          uint32_t width, uint32_t height, DXGI_FORMAT format, SceneColor scene, bool depthEnabled) {
    if (instance || status.stopped || status.reason != Stage::None) return false;
    if (!owner || !system || !graphics || !width || !height ||
        width > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION || height > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION ||
        (format != DXGI_FORMAT_UNKNOWN && format != DXGI_FORMAT_R8G8B8A8_UNORM &&
         format != DXGI_FORMAT_R8G8B8A8_UNORM_SRGB &&
         format != DXGI_FORMAT_B8G8R8A8_UNORM && format != DXGI_FORMAT_B8G8R8A8_UNORM_SRGB) ||
        !xr.requirements || !xr.create || !xr.formats || !xr.createSpace || !xr.createColor || !xr.poll ||
        !xr.begin || !xr.end || !xr.destroyColor || !xr.destroySpace || !xr.destroy)
        return Retire(Stage::Configuration, XR_ERROR_VALIDATION_FAILURE);

    instance = owner;
    XrGraphicsRequirementsD3D11KHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR};
    auto result = xr.requirements(instance, system, &requirements);
    if (result != XR_SUCCESS) return Retire(Stage::Requirements, result);
    if (!Matches(graphics, requirements))
        return Retire(Stage::Device, XR_ERROR_GRAPHICS_DEVICE_INVALID, Restart::Device);

    device = graphics;
    binding.device = graphics;
    binding.blend = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    XrGraphicsBindingD3D11KHR gpu{XR_TYPE_GRAPHICS_BINDING_D3D11_KHR, nullptr, graphics};
    XrSessionCreateInfo info{XR_TYPE_SESSION_CREATE_INFO, &gpu, 0, system};
    XrSession session{};
    result = xr.create(instance, &info, &session);
    if (XR_SUCCEEDED(result)) binding.session = session;
    if (result != XR_SUCCESS) return Retire(Stage::Session, result);

    if (!session) return Retire(Stage::Session, XR_ERROR_RUNTIME_FAILURE);
    if (format == DXGI_FORMAT_UNKNOWN) {
        // Select only exact formats supported by the stereo copy path.
        constexpr DXGI_FORMAT preferred[] = {
            DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_R8G8B8A8_UNORM,
            DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM,
        };
        size_t best = std::size(preferred);
        try {
            result = detail::Require(int64_t{}, [&](uint32_t n, uint32_t* count, int64_t* out) {
                return xr.formats(session, n, count, out);
            }, [&](int64_t value) {
                for (size_t rank = 0; rank < best; ++rank) {
                    if (value == preferred[rank]) {
                        best = rank;
                        break;
                    }
                }
                return best == 0;
            }, XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED);
        } catch (const std::bad_alloc&) { result = XR_ERROR_OUT_OF_MEMORY; }
        if (result == XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED && best < std::size(preferred))
            result = XR_SUCCESS;
        if (result == XR_SUCCESS) format = preferred[best];
    } else if (scene != SceneColor::Exact && format == DXGI_FORMAT_R8G8B8A8_UNORM) {
        // Prefer a byte copy even if the runtime lists sRGB first. Remember
        // the first convertible format while looking for an exact match.
        DXGI_FORMAT fallback = DXGI_FORMAT_UNKNOWN;
        try {
            result = detail::Require(int64_t{}, [&](uint32_t n, uint32_t* count, int64_t* out) {
                return xr.formats(session, n, count, out);
            }, [&](int64_t value) {
                if (!fallback && (value == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB ||
                                  value == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB))
                    fallback = static_cast<DXGI_FORMAT>(value);
                return value == format;
            }, XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED);
        } catch (const std::bad_alloc&) { result = XR_ERROR_OUT_OF_MEMORY; }
        if (result == XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED && fallback) {
            format = fallback;
            binding.fallback = scene;
            result = XR_SUCCESS;
        }
    } else result = detail::RequireFormat(xr.formats, session, format);
    if (result != XR_SUCCESS) return Retire(Stage::Formats, result);
    binding.format = format;
    binding.width = width;
    binding.height = height;
    if (depthEnabled) {
        result = detail::RequireFormat(xr.formats, session, DXGI_FORMAT_D24_UNORM_S8_UINT);
        if (result != XR_SUCCESS && result != XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED)
            return Retire(Stage::Formats, result);
        depthEnabled = result == XR_SUCCESS;
    }

    XrReferenceSpaceCreateInfo local{XR_TYPE_REFERENCE_SPACE_CREATE_INFO, nullptr,
        XR_REFERENCE_SPACE_TYPE_LOCAL, {{0, 0, 0, 1}, {0, 0, 0}}};
    XrSpace space{};
    result = xr.createSpace(session, &local, &space);
    if (XR_SUCCEEDED(result)) binding.space = space;
    if (result != XR_SUCCESS) return Retire(Stage::Space, result);

    XrSwapchainCreateInfo color{XR_TYPE_SWAPCHAIN_CREATE_INFO, nullptr, 0,
        XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT,
        format, 1, width, height, 1, 2, 1};
    XrSwapchain swap{};
    result = xr.createColor(session, &color, &swap);
    if (XR_SUCCEEDED(result)) binding.color = swap;
    if (result != XR_SUCCESS) return Retire(Stage::Color, result);
    if (!swap) return Retire(Stage::Color, XR_ERROR_RUNTIME_FAILURE);
    if (depthEnabled) {
        XrSwapchainCreateInfo depth{XR_TYPE_SWAPCHAIN_CREATE_INFO, nullptr, 0,
            XR_SWAPCHAIN_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT,
            DXGI_FORMAT_D24_UNORM_S8_UINT, 1, width, height, 1, 2, 1};
        XrSwapchain handle{};
        result = xr.createColor(session, &depth, &handle);
        if (XR_SUCCEEDED(result) && handle != swap) binding.depth = handle;
        if (result != XR_SUCCESS) return Retire(Stage::Depth, result);
        if (!binding.depth) return Retire(Stage::Depth, XR_ERROR_RUNTIME_FAILURE);
        status.depthEnabled = true;
    }
    return true;
}

bool D3D11Session::AttachInput(std::unique_ptr<SessionInput> requested) noexcept {
    if (!requested || input || !binding.session || status.state != XR_SESSION_STATE_UNKNOWN) return false;
    input = std::move(requested);
    const auto result = input->Attach(instance, binding.session, binding.space);
    if (result == XR_SUCCESS) return true;
    status.inputFailure = result;
    return Retire(Stage::Configuration, result);
}

void D3D11Session::Invalidate() noexcept {
    if (input) input->Cancel();
    status.generation = 0;
    if (frame) frame->Stop();
    frame.reset();
}

void D3D11Session::Close() noexcept {
    Invalidate();
    if (input) {
        status.destroyInput = input->Close();
        input.reset();
        if (*status.destroyInput != XR_SUCCESS && status.restart != Restart::Exit)
            status.restart = Restart::Instance;
    }
    if (binding.depth) status.destroyDepth = xr.destroyColor(binding.depth);
    if (binding.color) status.destroyColor = xr.destroyColor(binding.color);
    if (binding.space) status.destroySpace = xr.destroySpace(binding.space);
    if (binding.session) status.destroySession = xr.destroy(binding.session);
    if (status.destroySession && XR_FAILED(*status.destroySession) && status.restart != Restart::Exit)
        status.restart = Restart::Instance;
    binding = {};
    device.Reset();
}

bool D3D11Session::Retire(Stage reason, std::optional<XrResult> failure, Restart restart) noexcept {
    status.reason = reason;
    status.failure = failure;
    status.restart = failure == XR_ERROR_INSTANCE_LOST ? Restart::Instance : restart;
    Close();
    return false;
}

void D3D11Session::Stop() noexcept {
    status.stopped = true;
    Close();
}

void D3D11Session::Transition(XrSessionState next) {
    const auto previous = status.state;
    if (previous == next && next != XR_SESSION_STATE_UNKNOWN) return;
    status.state = next;
    if (input && next != XR_SESSION_STATE_FOCUSED) input->Cancel();
    switch (next) {
    case XR_SESSION_STATE_READY: {
        if (frame || counter == UINT64_MAX ||
            (previous != XR_SESSION_STATE_UNKNOWN && previous != XR_SESSION_STATE_IDLE)) break;
        XrSessionBeginInfo info{XR_TYPE_SESSION_BEGIN_INFO, nullptr, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO};
        auto result = xr.begin(binding.session, &info);
        if (result != XR_SUCCESS) {
            Retire(Stage::Begin, result);
            return;
        }
        frame.emplace(xr.frames, binding, counter + 1);
        frame->localChange = localChange;
        try {
            result = frame->Initialize();
        } catch (const std::bad_alloc&) {
            result = XR_ERROR_OUT_OF_MEMORY;
        }
        if (result != XR_SUCCESS)
            Retire(Stage::Images, result, result == XR_ERROR_GRAPHICS_DEVICE_INVALID ? Restart::Device : Restart::Session);
        else status.generation = ++counter;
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
        Invalidate();
        auto result = xr.end(binding.session);
        if (result != XR_SUCCESS) Retire(Stage::End, result);
        return;
    }
    case XR_SESSION_STATE_LOSS_PENDING:
        Retire(Stage::State);
        return;
    case XR_SESSION_STATE_EXITING:
        Retire(Stage::State, {}, Restart::Exit);
        return;
    default:
        break;
    }
    Retire(Stage::State, XR_ERROR_CALL_ORDER_INVALID);
}

bool D3D11Session::Poll() {
    if (!binding.session) return false;
    XrEventDataBuffer event;
    event.type = XR_TYPE_EVENT_DATA_BUFFER;
    event.next = nullptr;
    auto result = xr.poll(instance, &event);
    if (result == XR_EVENT_UNAVAILABLE) return false;
    if (result != XR_SUCCESS) return Retire(Stage::Poll, result);
    switch (event.type) {
    case XR_TYPE_EVENT_DATA_VISIBILITY_MASK_CHANGED_KHR: {
        const auto& change = reinterpret_cast<const XrEventDataVisibilityMaskChangedKHR&>(event);
        if (change.session == binding.session && change.viewConfigurationType == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO &&
            change.viewIndex < 2) masks[change.viewIndex].dirty = true;
        break;
    }
    case XR_TYPE_EVENT_DATA_INTERACTION_PROFILE_CHANGED:
        if (input && reinterpret_cast<const XrEventDataInteractionProfileChanged&>(event).session == binding.session)
            input->Cancel();
        break;
    case XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED: {
        const auto& change = reinterpret_cast<const XrEventDataSessionStateChanged&>(event);
        if (change.session == binding.session) Transition(change.state);
        break;
    }
    case XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING: {
        const auto& change = reinterpret_cast<const XrEventDataReferenceSpaceChangePending&>(event);
        if (change.session == binding.session && change.referenceSpaceType == XR_REFERENCE_SPACE_TYPE_LOCAL) {
            // One outstanding boundary. Overlapping changes require a fresh session.
            if (change.changeTime <= 0 || localChange || counter == UINT64_MAX)
                return Retire(Stage::ReferenceChange);
            localChange = change.changeTime;
            if (frame) frame->localChange = localChange;
        }
        break;
    }
    case XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING:
        return Retire(Stage::Poll, {}, Restart::Instance);
    case XR_TYPE_EVENT_DATA_EVENTS_LOST:
        return Retire(Stage::EventsLost);
    }
    return binding.session != XR_NULL_HANDLE;
}

Report D3D11Session::Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& views) noexcept {
    auto report = frame->Predict(generation, number, views);
    if (report.outcome == Outcome::Predicted)
        for (uint32_t eye = 0; eye < 2; ++eye)
            masks[eye].Update(getVisibilityMask, binding.session, generation, eye, views[eye].fov);
    if (!input || report.outcome == Outcome::Stale) return report;
    if (report.outcome != Outcome::Predicted || status.state != XR_SESSION_STATE_FOCUSED) {
        input->Cancel();
        return report;
    }
    const auto result = input->Sample(report.frame);
    if (result != XR_SUCCESS) {
        status.inputFailure = result;
        // Match the frame protocol: loss pending still owes an empty end.
        // Once the session is unavailable even that call is invalid.
        if (result == XR_ERROR_INSTANCE_LOST || result == XR_ERROR_SESSION_LOST ||
            result == XR_ERROR_SESSION_NOT_RUNNING || result == XR_ERROR_HANDLE_INVALID) {
            frame.reset();
            report.outcome = Outcome::LossPending;
        } else {
            report = frame->Finish(report.frame, nullptr).protocol;
            if (result == XR_SESSION_LOSS_PENDING) report.outcome = Outcome::LossPending;
        }
        report.teardownRequired = true;
    }
    return report;
}

StereoReport D3D11Session::Run(uint64_t generation, uint64_t number, StereoSource& source) noexcept {
    if (!frame) return {{{generation, number, 0}}, {}, {}};
    if (!input) return Observe(frame->Run(generation, number, source));
    std::array<XrView, 2> views{};
    auto report = Predict(generation, number, views);
    if (report.outcome != Outcome::Predicted) return Observe({report, {}, {}});
    return Observe(frame->Finish(report.frame, &source));
}

StereoReport D3D11Session::Observe(StereoReport report) noexcept {
    const auto& p = report.protocol;
    if (p.teardownRequired) {
        auto restart = report.transfer == TransferResult::DeviceLost ? Restart::Device : Restart::Session;
        if (status.inputFailure) {
            if (p.end == XR_ERROR_INSTANCE_LOST) restart = Restart::Instance;
            Retire(Stage::Frame, status.inputFailure, restart);
            return report;
        }
        // Keep the first refusal, even if a later cleanup call requires a
        // stronger restart. A discarded previous frame still permits rendering.
        std::optional<XrResult> first;
        auto observe = [&](const char* call, std::optional<int32_t> result) {
            if (!result || *result == XR_SUCCESS) return;
            if (*result == XR_ERROR_INSTANCE_LOST) restart = Restart::Instance;
            if (!first) {
                first = static_cast<XrResult>(*result);
                status.failedFrameCall = call;
            }
        };
        observe("xrWaitFrame", p.wait);
        if (p.begin != XR_FRAME_DISCARDED) observe("xrBeginFrame", p.begin);
        observe("xrLocateViews", p.locate);
        observe("xrAcquireSwapchainImage", p.acquire);
        observe("xrWaitSwapchainImage", p.imageWait);
        observe("xrWaitSwapchainImage", p.retry);
        observe("xrAcquireSwapchainImage(depth)", p.depth.acquire);
        observe("xrWaitSwapchainImage(depth)", p.depth.imageWait);
        observe("xrWaitSwapchainImage(depth)", p.depth.retry);
        observe("xrReleaseSwapchainImage(depth)", p.depth.release);
        observe("xrReleaseSwapchainImage", p.release);
        observe("xrEndFrame", p.end);
        Retire(Stage::Frame, first, restart);
    } else if (frame && localChange && p.outcome == Outcome::Skipped && p.frame.displayTime >= localChange) {
        // WaitFrame suppressed rendering and xrEndFrame succeeded without a layer.
        if (counter == UINT64_MAX || !frame->loop.AdvanceGeneration(counter + 1)) {
            Retire(Stage::ReferenceChange);
        } else {
            status.generation = ++counter;
            frame->localChange = localChange = 0;
        }
    }
    return report;
}

}

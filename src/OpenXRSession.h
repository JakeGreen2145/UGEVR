#pragma once
#include "OpenXRInstance.h"
#include "OpenXRSessionInput.h"
#include "StereoColor.h"
#include <memory>

namespace ugevr::openxr {

enum class Restart { None, Session, Device, Instance, Exit };
enum class Stage { None, Configuration, Requirements, Device, Session, Space, Color,
                   Poll, EventsLost, State, Begin, Images, End, ReferenceChange, Frame, Formats, Depth };

namespace detail {
struct SessionState {
    XrSessionState state = XR_SESSION_STATE_UNKNOWN;
    uint64_t generation = 0; // Zero disables frame dispatch.
    bool stopped = false;
    Restart restart = Restart::None;
    Stage reason = Stage::None;
    std::optional<XrResult> failure, inputFailure, destroyInput, destroyColor, destroySpace, destroySession;
    const char* failedFrameCall = nullptr; // Static literal, valid after loader retirement.

    void RecordFailure(Stage stage, std::optional<XrResult> result, Restart recovery) noexcept {
        reason = stage;
        failure = result;
        restart = result == XR_ERROR_INSTANCE_LOST ? Restart::Instance : recovery;
    }
};

template<class Api>
bool ValidSession(const Api& xr, DXGI_FORMAT format) noexcept {
    return xr.requirements && xr.create && xr.formats && xr.createSpace && xr.createColor && xr.poll &&
        xr.begin && xr.end && xr.destroyColor && xr.destroySpace && xr.destroy &&
        (format == DXGI_FORMAT_UNKNOWN || SupportedColor(format));
}

struct Targets {
    uint32_t width, height;
    DXGI_FORMAT format;
    XrSwapchainUsageFlags extraUsage = 0;
    bool allowConversion = false;
    XrSwapchain* depth = nullptr;
    DXGI_FORMAT* warpDepth = nullptr;
    bool gammaRgbaBytes = false;
    bool rgbaOnlyFallback = false;
};

// Exact requests stay exact unless the D3D11 caller explicitly permits conversion.
// Negotiation instead uses our copy path's preference order, independent of runtime order.
inline XrResult SelectFormat(PFN_xrEnumerateSwapchainFormats enumerate, XrSession session,
                             Targets& targets) {
    std::vector<int64_t> formats;
    try {
        auto result = ReadList(int64_t{}, [&](uint32_t n, uint32_t* count, int64_t* out) {
            return enumerate(session, n, count, out);
        }, formats, XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED);
        if (result != XR_SUCCESS) return result;
    } catch (const std::bad_alloc&) { return XR_ERROR_OUT_OF_MEMORY; }

    auto supports = [&](DXGI_FORMAT candidate) {
        return std::find(formats.begin(), formats.end(), candidate) != formats.end();
    };
    if (!supports(DXGI_FORMAT_D24_UNORM_S8_UINT)) targets.depth = nullptr;
    if (targets.warpDepth && supports(DXGI_FORMAT_R16G16B16A16_FLOAT)) {
        for (auto candidate : {DXGI_FORMAT_D32_FLOAT, DXGI_FORMAT_D24_UNORM_S8_UINT, DXGI_FORMAT_D16_UNORM}) {
            if (supports(candidate)) {
                *targets.warpDepth = candidate;
                break;
            }
        }
    }
    auto& format = targets.format;
    if (format == DXGI_FORMAT_UNKNOWN) {
        for (auto candidate : StereoFormats) if (supports(candidate)) {
            format = candidate;
            return XR_SUCCESS;
        }
    } else if (supports(format)) return XR_SUCCESS;
    else if (targets.allowConversion && format == DXGI_FORMAT_R8G8B8A8_UNORM) {
        // Gamma RGBA8 already contains display codes. Prefer a byte copy over
        // two swizzle draws and a full array copy even when BGRA is listed first.
        if (targets.gammaRgbaBytes && supports(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB)) {
            format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
            return XR_SUCCESS;
        }
        if (targets.rgbaOnlyFallback) return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        for (auto candidate : formats) {
            if (candidate == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB || candidate == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB) {
                format = static_cast<DXGI_FORMAT>(candidate);
                return XR_SUCCESS;
            }
        }
    }
    return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
}

// A qualified success may return an owned handle even when startup must stop.
template<class Create, class Owner, class Info, class Handle>
XrResult CreateHandle(Create create, Owner owner, const Info& info, Handle& handle) {
    Handle value{};
    const auto result = create(owner, &info, &value);
    if (XR_SUCCEEDED(result)) handle = value;
    return result == XR_SUCCESS && !value ? XR_ERROR_RUNTIME_FAILURE : result;
}

// Each adapter owns its device and GPU synchronization. All runtime handles
// enter the binding as they are acquired so Retire can unwind partial setup.
struct SessionCore {
    template<class Owner, class Binding>
    static bool Create(Owner& owner, Binding& binding, XrSystemId system, const void* gpu,
                       Targets targets, DXGI_FORMAT& selected) {
        const auto& xr = owner.xr;
        binding.blend = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
        XrSessionCreateInfo info{XR_TYPE_SESSION_CREATE_INFO, gpu, 0, system};
        auto result = CreateHandle(xr.create, owner.instance, info, binding.session);
        if (result != XR_SUCCESS) return owner.Retire(Stage::Session, result);

        result = SelectFormat(xr.formats, binding.session, targets);
        if (result != XR_SUCCESS) return owner.Retire(Stage::Formats, result);
        selected = targets.format;

        XrReferenceSpaceCreateInfo local{XR_TYPE_REFERENCE_SPACE_CREATE_INFO, nullptr,
            XR_REFERENCE_SPACE_TYPE_LOCAL, {{0, 0, 0, 1}, {0, 0, 0}}};
        result = CreateHandle(xr.createSpace, binding.session, local, binding.space);
        if (result != XR_SUCCESS) return owner.Retire(Stage::Space, result);
        XrSwapchainCreateInfo chain{XR_TYPE_SWAPCHAIN_CREATE_INFO, nullptr, 0,
            XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT | targets.extraUsage,
            selected, 1, targets.width, targets.height, 1, 2, 1};
        result = CreateHandle(xr.createColor, binding.session, chain, binding.color);
        if (result != XR_SUCCESS) return owner.Retire(Stage::Color, result);
        if (targets.depth) {
            chain.usageFlags = XR_SWAPCHAIN_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT;
            chain.format = DXGI_FORMAT_D24_UNORM_S8_UINT;
            XrSwapchain handle{};
            result = CreateHandle(xr.createColor, binding.session, chain, handle);
            if (handle != binding.color) *targets.depth = handle;
            if (result != XR_SUCCESS) return owner.Retire(Stage::Depth, result);
            if (!*targets.depth) return owner.Retire(Stage::Depth, XR_ERROR_RUNTIME_FAILURE);
        }
        return true;
    }

    template<class Owner, class Binding>
    static bool AttachInput(Owner& owner, const Binding& binding, std::unique_ptr<SessionInput>& input,
                            std::unique_ptr<SessionInput> requested) noexcept {
        if (!requested || input || !binding.session || owner.status.state != XR_SESSION_STATE_UNKNOWN) return false;
        input = std::move(requested);
        const auto result = input->Attach(owner.instance, binding.session, binding.space);
        if (result == XR_SUCCESS) return true;
        owner.status.inputFailure = result;
        return owner.Retire(Stage::Configuration, result);
    }

    template<class Owner>
    static void FailFrame(Owner& owner, const Report& report, bool deviceLost) noexcept {
        const auto failure = report.Failure();
        auto result = owner.status.inputFailure;
        if (!result) {
            owner.status.failedFrameCall = failure.call;
            if (failure.result) result = static_cast<XrResult>(*failure.result);
        }
        owner.Retire(Stage::Frame, result, failure.instanceLost ? Restart::Instance :
                     deviceLost ? Restart::Device : Restart::Session);
    }

    static void CloseInput(std::unique_ptr<SessionInput>& input, SessionState& status) noexcept {
        if (!input) return;
        status.destroyInput = input->Close();
        input.reset();
        if (*status.destroyInput != XR_SUCCESS && status.restart != Restart::Exit)
            status.restart = Restart::Instance;
    }

    template<class Api, class Binding>
    static void DestroyTargets(const Api& xr, const Binding& binding, SessionState& status) noexcept {
        if (binding.color) status.destroyColor = xr.destroyColor(binding.color);
        if (binding.space) status.destroySpace = xr.destroySpace(binding.space);
        if (binding.session) status.destroySession = xr.destroy(binding.session);
        if (status.destroySession && XR_FAILED(*status.destroySession) && status.restart != Restart::Exit)
            status.restart = Restart::Instance;
    }

    // Poll only on a live, non-draining owner. Retire and EndFrames can destroy
    // the session, so no borrowed input or frame survives either call.
    template<class Owner>
    static bool Poll(Owner& owner, XrSession session, SessionInput* input, bool running) {
        XrEventDataBuffer event;
        event.type = XR_TYPE_EVENT_DATA_BUFFER;
        event.next = nullptr;
        auto result = owner.xr.poll(owner.instance, &event);
        if (result == XR_EVENT_UNAVAILABLE) return false;
        if (result != XR_SUCCESS) return owner.Retire(Stage::Poll, result);
        switch (event.type) {
        case XR_TYPE_EVENT_DATA_VISIBILITY_MASK_CHANGED_KHR: {
            const auto& change = reinterpret_cast<const XrEventDataVisibilityMaskChangedKHR&>(event);
            if (change.session == session && change.viewConfigurationType == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO &&
                change.viewIndex < 2) owner.MaskChanged(change.viewIndex);
            break;
        }
        case XR_TYPE_EVENT_DATA_INTERACTION_PROFILE_CHANGED:
            if (input && reinterpret_cast<const XrEventDataInteractionProfileChanged&>(event).session == session)
                input->Cancel();
            break;
        case XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED: {
            const auto& change = reinterpret_cast<const XrEventDataSessionStateChanged&>(event);
            if (change.session == session) return Transition(owner, session, input, running, change.state);
            break;
        }
        case XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING: {
            const auto& change = reinterpret_cast<const XrEventDataReferenceSpaceChangePending&>(event);
            if (change.session == session && change.referenceSpaceType == XR_REFERENCE_SPACE_TYPE_LOCAL)
                return owner.ReferenceChange(change.changeTime);
            break;
        }
        case XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING:
            return owner.Retire(Stage::Poll, {}, Restart::Instance);
        case XR_TYPE_EVENT_DATA_EVENTS_LOST:
            return owner.Retire(Stage::EventsLost);
        }
        return true;
    }

    template<class Owner>
    static bool Transition(Owner& owner, XrSession session, SessionInput* input, bool running, XrSessionState next) {
        const auto previous = owner.status.state;
        if (previous == next && next != XR_SESSION_STATE_UNKNOWN) return true;
        owner.status.state = next;
        if (input && next != XR_SESSION_STATE_FOCUSED) input->Cancel();
        switch (next) {
        case XR_SESSION_STATE_READY: {
            if (running || owner.counter == UINT64_MAX ||
                (previous != XR_SESSION_STATE_UNKNOWN && previous != XR_SESSION_STATE_IDLE)) break;
            XrSessionBeginInfo info{XR_TYPE_SESSION_BEGIN_INFO, nullptr, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO};
            auto result = owner.xr.begin(session, &info);
            if (result != XR_SUCCESS) return owner.Retire(Stage::Begin, result);
            try {
                if (!owner.StartFrames()) return false;
            } catch (const std::bad_alloc&) {
                return owner.Retire(Stage::Images, XR_ERROR_OUT_OF_MEMORY);
            }
            owner.status.generation = ++owner.counter;
            return true;
        }
        case XR_SESSION_STATE_SYNCHRONIZED:
        case XR_SESSION_STATE_VISIBLE:
        case XR_SESSION_STATE_FOCUSED:
            if (running) return true;
            break;
        case XR_SESSION_STATE_IDLE:
            if (!running) return true;
            break;
        case XR_SESSION_STATE_STOPPING:
            if (running) return owner.EndFrames();
            break;
        case XR_SESSION_STATE_LOSS_PENDING:
            return owner.Retire(Stage::State);
        case XR_SESSION_STATE_EXITING:
            return owner.Retire(Stage::State, {}, Restart::Exit);
        }
        return owner.Retire(Stage::State, XR_ERROR_CALL_ORDER_INVALID);
    }
};
}
}

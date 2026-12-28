#pragma once
#include "OpenXRInstance.h"
#include "OpenXRSessionInput.h"
#include <dxgiformat.h>

namespace ugevr::openxr {

enum class Restart { None, Session, Device, Instance, Exit };
enum class Stage { None, Configuration, Requirements, Device, Session, Space, Color,
                   Poll, EventsLost, State, Begin, Images, End, ReferenceChange, Frame, Formats, Depth };

namespace detail {
inline constexpr DXGI_FORMAT preferredFormats[] = {
    DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_R8G8B8A8_UNORM,
    DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM,
};

template<class Api>
bool ValidSession(const Api& xr, DXGI_FORMAT format) noexcept {
    return xr.requirements && xr.create && xr.formats && xr.createSpace && xr.createColor && xr.poll &&
        xr.begin && xr.end && xr.destroyColor && xr.destroySpace && xr.destroy &&
        (format == DXGI_FORMAT_UNKNOWN ||
         std::find(std::begin(preferredFormats), std::end(preferredFormats), format) != std::end(preferredFormats));
}

// Exact requests stay exact unless the D3D11 caller explicitly permits conversion.
// Negotiation instead uses our copy path's preference order, independent of runtime order.
inline XrResult SelectFormat(PFN_xrEnumerateSwapchainFormats enumerate, XrSession session,
                             DXGI_FORMAT& format, bool allowConversion = false) {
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
    if (format == DXGI_FORMAT_UNKNOWN) {
        for (auto candidate : preferredFormats) if (supports(candidate)) {
            format = candidate;
            return XR_SUCCESS;
        }
    } else if (supports(format)) return XR_SUCCESS;
    else if (allowConversion && format == DXGI_FORMAT_R8G8B8A8_UNORM) {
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

template<class Api, class Binding>
XrResult CreateLocalSpace(const Api& xr, Binding& binding) {
    XrReferenceSpaceCreateInfo local{XR_TYPE_REFERENCE_SPACE_CREATE_INFO, nullptr,
        XR_REFERENCE_SPACE_TYPE_LOCAL, {{0, 0, 0, 1}, {0, 0, 0}}};
    return CreateHandle(xr.createSpace, binding.session, local, binding.space);
}

template<class Api, class Binding>
XrResult CreateColor(const Api& xr, Binding& binding, DXGI_FORMAT format, uint32_t width, uint32_t height,
                     XrSwapchainUsageFlags extraUsage = 0) {
    XrSwapchainCreateInfo color{XR_TYPE_SWAPCHAIN_CREATE_INFO, nullptr, 0,
        XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT | extraUsage,
        format, 1, width, height, 1, 2, 1};
    return CreateHandle(xr.createColor, binding.session, color, binding.color);
}

template<class Api, class Binding, class Status>
void DestroyTargets(const Api& xr, const Binding& binding, Status& status) noexcept {
    if (binding.color) status.destroyColor = xr.destroyColor(binding.color);
    if (binding.space) status.destroySpace = xr.destroySpace(binding.space);
    if (binding.session) status.destroySession = xr.destroy(binding.session);
    if (status.destroySession && XR_FAILED(*status.destroySession) && status.restart != Restart::Exit)
        status.restart = Restart::Instance;
}

// Poll only on a live, non-draining owner. Retire and EndFrames can destroy
// the session, so no borrowed input or frame survives either call.
struct SessionEvents {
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

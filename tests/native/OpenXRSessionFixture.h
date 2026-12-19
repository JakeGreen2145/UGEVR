#pragma once
#include "../../src/OpenXRD3D11Session.h"
#include "OpenXRWarp.h"
#include <string>

using namespace ugevr::openxr;

namespace {
auto instance = reinterpret_cast<XrInstance>(uintptr_t{1});
auto session = reinterpret_cast<XrSession>(uintptr_t{2});
auto space = reinterpret_cast<XrSpace>(uintptr_t{3});
auto color = reinterpret_cast<XrSwapchain>(uintptr_t{4});
ID3D11Device* device;
Texture* image;
LUID luid;
std::string trace;
XrEventDataBuffer event{};
XrResult createColor = XR_SUCCESS, destroySpace = XR_SUCCESS, waitResult = XR_SUCCESS;
XrResult beginResult = XR_SUCCESS, endResult = XR_SUCCESS;
bool mismatch = false;

void Expect(const char* calls) {
    Check(trace == calls, calls);
    trace.clear();
}

template<class T>
void Queue(const T& data) {
    memcpy(&event, &data, sizeof(data));
}

void State(D3D11Session& owner, XrSessionState next, XrSession target = session) {
    Queue(XrEventDataSessionStateChanged{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, target, next});
    (void)owner.Poll();
}

SessionDispatch Api() {
    return {
        [](XrInstance i, XrSystemId id, XrGraphicsRequirementsD3D11KHR* r) {
            Check(i == instance && id == 9 && r->type == XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR, "requirements");
            r->adapterLuid = luid;
            if (mismatch) r->adapterLuid.LowPart ^= 1;
            r->minFeatureLevel = D3D_FEATURE_LEVEL_10_0;
            trace += 'R';
            return XR_SUCCESS;
        },
        [](XrInstance i, const XrSessionCreateInfo* info, XrSession* out) {
            auto* gpu = static_cast<const XrGraphicsBindingD3D11KHR*>(info->next);
            Check(i == instance && info->type == XR_TYPE_SESSION_CREATE_INFO && info->systemId == 9 &&
                gpu && gpu->type == XR_TYPE_GRAPHICS_BINDING_D3D11_KHR && gpu->device == device, "binding");
            trace += 'S';
            *out = session;
            return XR_SUCCESS;
        },
        [](XrSession s, uint32_t capacity, uint32_t* count, int64_t* out) {
            Check(s == session && ((!capacity && !out) || (capacity == 2 && out)), "format enumeration");
            *count = 2;
            if (out) {
                out[0] = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
                out[1] = DXGI_FORMAT_R8G8B8A8_UNORM;
            }
            return XR_SUCCESS;
        },
        [](XrSession s, const XrReferenceSpaceCreateInfo* info, XrSpace* out) {
            Check(s == session && info->type == XR_TYPE_REFERENCE_SPACE_CREATE_INFO &&
                info->referenceSpaceType == XR_REFERENCE_SPACE_TYPE_LOCAL &&
                info->poseInReferenceSpace.orientation.w == 1, "local space");
            trace += 'L';
            *out = space;
            return XR_SUCCESS;
        },
        [](XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
            Check(s == session && info->type == XR_TYPE_SWAPCHAIN_CREATE_INFO &&
                info->width == 13 && info->height == 7 && info->arraySize == 2 && info->sampleCount == 1 &&
                info->mipCount == 1 && info->faceCount == 1 && info->format == DXGI_FORMAT_R8G8B8A8_UNORM &&
                info->usageFlags == (XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT | XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT),
                "stereo array");
            trace += 'C';
            *out = color; // Dirty output even on failure.
            return createColor;
        },
        [](XrInstance i, XrEventDataBuffer* out) {
            Check(i == instance && out->type == XR_TYPE_EVENT_DATA_BUFFER && !out->next, "poll");
            trace += 'P';
            if (!event.type) return XR_EVENT_UNAVAILABLE;
            *out = event;
            event = {};
            return XR_SUCCESS;
        },
        [](XrSession s, const XrSessionBeginInfo* info) {
            Check(s == session && info->type == XR_TYPE_SESSION_BEGIN_INFO &&
                info->primaryViewConfigurationType == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, "begin");
            trace += 'B';
            return beginResult;
        },
        [](XrSession s) { Check(s == session, "end"); trace += 'E'; return endResult; },
        [](XrSwapchain c) { Check(c == color, "destroy color"); trace += 'c'; return XR_SUCCESS; },
        [](XrSpace l) { Check(l == space, "destroy space"); trace += 'l'; return destroySpace; },
        [](XrSession s) { Check(s == session, "destroy session"); trace += 's'; return XR_SUCCESS; },
        {
            [](XrSwapchain c, uint32_t capacity, uint32_t* count, XrSwapchainImageBaseHeader* data) {
                Check(c == color, "enumerate");
                *count = 1;
                if (capacity) reinterpret_cast<XrSwapchainImageD3D11KHR*>(data)->texture = image;
                trace += 'I';
                return XR_SUCCESS;
            },
            [](XrSession s, const XrFrameWaitInfo*, XrFrameState* state) {
                Check(s == session, "frame owner");
                state->predictedDisplayTime = 55;
                state->shouldRender = XR_FALSE;
                trace += 'W';
                return waitResult;
            },
            [](XrSession, const XrFrameBeginInfo*) { trace += 'b'; return XR_SUCCESS; },
            [](XrSession, const XrViewLocateInfo*, XrViewState*, uint32_t, uint32_t*, XrView*) {
                Check(false, "unexpected locate"); return XR_ERROR_RUNTIME_FAILURE;
            },
            [](XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t*) { return XR_ERROR_RUNTIME_FAILURE; },
            [](XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_ERROR_RUNTIME_FAILURE; },
            [](XrSwapchain, const XrSwapchainImageReleaseInfo*) { return XR_ERROR_RUNTIME_FAILURE; },
            [](XrSession s, const XrFrameEndInfo* info) {
                Check(s == session && !info->layerCount && info->displayTime == 55, "skip");
                trace += 'e';
                return XR_SUCCESS;
            }
        }
    };
}

struct Source : StereoSource {
    Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override {
        Check(false, "unexpected render");
        return {};
    }
};

bool Create(D3D11Session& owner) {
    return owner.Create(instance, 9, device, 13, 7, DXGI_FORMAT_R8G8B8A8_UNORM);
}
}

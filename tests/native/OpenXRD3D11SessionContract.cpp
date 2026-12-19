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

int main() {
    Warp warp;
    device = warp.device.Get();
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    Check(SUCCEEDED(warp.device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
        SUCCEEDED(adapter->GetDesc(&desc)), "WARP LUID");
    luid = desc.AdapterLuid;
    auto target = warp.Make(Color(2), 20);
    image = target.Get();
    const auto refs = References(device), imageRefs = References(image);
    uint64_t counter = 40;
    Source source;
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner) && !Create(owner) && References(device) == refs + 1, "single create and retain");
        Check(!owner.Poll() && owner.Run(41, 1, source).protocol.outcome == Outcome::Inactive, "idle gate");
        State(owner, XR_SESSION_STATE_READY, reinterpret_cast<XrSession>(uintptr_t{5}));
        State(owner, XR_SESSION_STATE_IDLE);
        State(owner, XR_SESSION_STATE_READY);
        State(owner, XR_SESSION_STATE_READY);
        Expect("RSLCPPPPBIIP");
        State(owner, XR_SESSION_STATE_SYNCHRONIZED);
        State(owner, XR_SESSION_STATE_VISIBLE);
        State(owner, XR_SESSION_STATE_FOCUSED);
        State(owner, XR_SESSION_STATE_VISIBLE);
        Check(owner.Status().generation == 41 && owner.Run(41, 1, source).protocol.outcome == Outcome::Skipped,
            "focus loss keeps frame pacing");
        State(owner, XR_SESSION_STATE_SYNCHRONIZED);
        State(owner, XR_SESSION_STATE_STOPPING);
        Check(!owner.Status().generation && owner.Run(41, 2, source).protocol.outcome == Outcome::Inactive, "stop gate");
        Expect("PPPPWbePPE");
        State(owner, XR_SESSION_STATE_IDLE);
        State(owner, XR_SESSION_STATE_READY);
        Check(owner.Run(41, 2, source).protocol.outcome == Outcome::Stale &&
            owner.Run(42, 1, source).protocol.outcome == Outcome::Skipped, "replacement identity");
        State(owner, XR_SESSION_STATE_STOPPING);
        owner.Stop();
        Check(!owner.Poll() && !Create(owner) && owner.Status().stopped, "cancel pending resume");
        Expect("PPBIIWbePEcls");
    }
    Check(References(device) == refs && References(image) == imageRefs, "balanced COM lifetime");
    {
        D3D11Session owner(Api(), counter);
        mismatch = true;
        Check(!Create(owner) && owner.Status().restart == Restart::Device, "wrong LUID");
        mismatch = false;
        Expect("R");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(!owner.Create(instance, 9, device, 13, 7, DXGI_FORMAT_B8G8R8A8_UNORM) &&
            owner.Status().reason == Stage::Formats && owner.Status().failure == XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED &&
            owner.Status().destroySession == XR_SUCCESS, "refuse channel substitution before space or color");
        Expect("RSs");
    }
    {
        auto api = Api();
        api.formats = [](XrSession, uint32_t capacity, uint32_t* count, int64_t*) {
            *count = capacity + 1;
            return XR_SUCCESS;
        };
        D3D11Session owner(api, counter);
        Check(!Create(owner) && owner.Status().reason == Stage::Formats &&
            owner.Status().failure == XR_ERROR_RUNTIME_FAILURE, "reject count beyond capacity");
        Expect("RSs");
    }
    {
        D3D11Session owner(Api(), counter);
        createColor = XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        destroySpace = XR_ERROR_RUNTIME_FAILURE;
        Check(!Create(owner) && owner.Status().failure == createColor && owner.Status().destroySpace == destroySpace &&
            owner.Status().destroySession == XR_SUCCESS && !owner.Status().destroyColor, "partial cleanup evidence");
        createColor = destroySpace = XR_SUCCESS;
        Expect("RSLCls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "illegal transition fixture");
        State(owner, XR_SESSION_STATE_FOCUSED);
        Check(owner.Status().reason == Stage::State && !owner.Status().generation, "reject focus before begin");
        Expect("RSLCPcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "loss fixture");
        State(owner, XR_SESSION_STATE_READY);
        waitResult = XR_ERROR_INSTANCE_LOST;
        Check(owner.Run(43, 1, source).protocol.wait == waitResult && !owner.Status().generation, "frame retirement");
        owner.Stop();
        Check(owner.Status().stopped && owner.Status().restart == Restart::Instance && !owner.Poll(), "sticky loss");
        Check(owner.Status().failure == waitResult && owner.Status().failedFrameCall &&
            !std::strcmp(owner.Status().failedFrameCall, "xrWaitFrame"), "preserve wait failure after stop");
        Expect("RSLCPBIIWcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "reference fixture");
        State(owner, XR_SESSION_STATE_READY);
        Queue(XrEventDataReferenceSpaceChangePending{XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING,
            nullptr, session, XR_REFERENCE_SPACE_TYPE_LOCAL});
        Check(!owner.Poll() && owner.Status().reason == Stage::ReferenceChange &&
            owner.Status().restart == Restart::Session && !owner.Status().generation, "reference retirement");
        Expect("RSLCPBIIPcls");
    }
    for (auto state : {XR_SESSION_STATE_LOSS_PENDING, XR_SESSION_STATE_EXITING}) {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "terminal state fixture");
        State(owner, state);
        Check(owner.Status().restart == (state == XR_SESSION_STATE_EXITING ? Restart::Exit : Restart::Session),
            "terminal disposition");
        Expect("RSLCPcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "begin refusal fixture");
        beginResult = XR_ERROR_SESSION_NOT_READY;
        State(owner, XR_SESSION_STATE_READY);
        Check(owner.Status().reason == Stage::Begin && owner.Status().failure == beginResult &&
            !owner.Status().generation, "no images on failed begin");
        beginResult = XR_SUCCESS;
        Expect("RSLCPBcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "image refusal fixture");
        image = nullptr;
        State(owner, XR_SESSION_STATE_READY);
        Check(owner.Status().reason == Stage::Images && !owner.Status().generation && counter == 44,
            "failed initialization publishes no generation");
        image = target.Get();
        Expect("RSLCPBIIcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "end refusal fixture");
        State(owner, XR_SESSION_STATE_READY);
        endResult = XR_ERROR_INSTANCE_LOST;
        State(owner, XR_SESSION_STATE_STOPPING);
        Check(owner.Status().reason == Stage::End && owner.Status().restart == Restart::Instance &&
            !owner.Status().generation, "failed end prevents resume");
        endResult = XR_SUCCESS;
        Expect("RSLCPBIIPEcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "missed events fixture");
        State(owner, XR_SESSION_STATE_READY);
        Queue(XrEventDataEventsLost{XR_TYPE_EVENT_DATA_EVENTS_LOST, nullptr, 1});
        Check(!owner.Poll() && owner.Status().reason == Stage::EventsLost && !owner.Status().generation,
            "untrusted state retires");
        Expect("RSLCPBIIPcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "instance loss fixture");
        Queue(XrEventDataInstanceLossPending{XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING});
        Check(!owner.Poll() && owner.Status().restart == Restart::Instance, "instance event");
        Expect("RSLCPcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "scope cleanup fixture");
        State(owner, XR_SESSION_STATE_READY);
    }
    Expect("RSLCPBIIcls");
    waitResult = XR_SUCCESS;
    auto local = XrEventDataReferenceSpaceChangePending{XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING,
        nullptr, session, XR_REFERENCE_SPACE_TYPE_LOCAL, 55};
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "overlapping reference changes");
        State(owner, XR_SESSION_STATE_READY);
        Queue(local);
        Check(owner.Poll(), "first change pending");
        Queue(local);
        Check(!owner.Poll() && owner.Status().reason == Stage::ReferenceChange &&
              !owner.Status().generation, "second pending change requires restart");
        Expect("RSLCPBIIPPcls");
    }
    {
        D3D11Session owner(Api(), counter);
        Check(Create(owner), "reference change across pause");
        State(owner, XR_SESSION_STATE_READY);
        Queue(local);
        Check(owner.Poll(), "pending before stop");
        State(owner, XR_SESSION_STATE_STOPPING);
        State(owner, XR_SESSION_STATE_IDLE);
        State(owner, XR_SESSION_STATE_READY);
        const auto resumed = counter;
        Check(owner.Run(resumed, 1, source).protocol.outcome == Outcome::Skipped &&
              owner.Status().generation == resumed + 1, "paused change lost");
        owner.Stop();
        Expect("RSLCPBIIPPEPPBIIWbecls");
    }
    {
        auto api = Api();
        api.frames.end = [](XrSession, const XrFrameEndInfo*) { return XR_ERROR_INSTANCE_LOST; };
        D3D11Session owner(api, counter);
        Check(Create(owner), "reference boundary end failure");
        State(owner, XR_SESSION_STATE_READY);
        Queue(local);
        Check(owner.Poll(), "pending before failure");
        const auto initial = counter;
        Check(owner.Run(initial, 1, source).protocol.outcome == Outcome::EndFailed &&
              owner.Status().restart == Restart::Instance && counter == initial &&
              !owner.Status().generation, "failed end cannot publish replacement");
        Expect("RSLCPBIIPWbcls");
    }
    Check(References(device) == refs && References(image) == imageRefs, "scope releases device only");
    std::puts("OpenXR D3D11 session contract passed (scripted dispatch, WARP).");
}

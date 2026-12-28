#include "OpenXRSessionFixture.h"
#include "../../src/OpenXRActionMailbox.h"
#include <map>

namespace {
std::map<std::string, XrPath> paths;
XrPath Path(const std::string& text) {
    auto& id = paths[text];
    if (!id) id = paths.size();
    return id;
}
XrPath User(int h) { return Path(h ? "/user/hand/right" : "/user/hand/left"); }
constexpr const char* touch = "/interaction_profiles/oculus/touch_controller";
constexpr const char* indexProfile = "/interaction_profiles/valve/index_controller";
auto set = reinterpret_cast<XrActionSet>(uintptr_t{10});
std::map<XrAction, std::string> names;
int frameNo, syncs, spaces, suggestions, locations, submitted;
bool attached, located, synced, unsupported, partial, withFeedback;
int pulses, stopped;
std::string* bindingTrace;
XrTime Time() { return frameNo * 11000000LL; }
bool Held() { return frameNo == 4 || frameNo == 5 || frameNo == 6 || frameNo == 10 ||
                     frameNo == 15 || frameNo == 22 || (frameNo >= 31 && frameNo <= 34) ||
                     frameNo == 38 || frameNo == 39; }

XrResult ToPath(XrInstance i, const char* text, XrPath* out) {
    Check(i == instance, "path instance");
    *out = Path(text);
    return XR_SUCCESS;
}
XrResult NewSet(XrInstance i, const XrActionSetCreateInfo* info, XrActionSet* out) {
    Check(i == instance && !strcmp(info->actionSetName, "gameplay"), "set owner");
    *out = set;
    return XR_SUCCESS;
}
XrResult NewAction(XrActionSet s, const XrActionCreateInfo* info, XrAction* out) {
    Check(s == set && info->countSubactionPaths == 2 && info->subactionPaths[0] == User(0) &&
        info->subactionPaths[1] == User(1), "hand subactions");
    *out = reinterpret_cast<XrAction>(100 + names.size());
    names[*out] = info->actionName;
    return XR_SUCCESS;
}
XrResult Suggest(XrInstance i, const XrInteractionProfileSuggestedBinding* b) {
    const bool isTouch = b->interactionProfile == Path(touch);
    Check(i == instance && (isTouch || b->interactionProfile == Path(indexProfile)) &&
        b->countSuggestedBindings == (withFeedback ? 14u : 12u), "profile suggestion");
    if (withFeedback) {
        for (int h = 0; h < 2; ++h) {
            const auto& output = b->suggestedBindings[12 + h];
            Check(names.at(output.action) == "vibration" &&
                output.binding == Path(h ? "/user/hand/right/output/haptic" : "/user/hand/left/output/haptic"),
                "explicit hand output bindings");
        }
    }
    if (bindingTrace) {
        for (uint32_t j = 0; j < b->countSuggestedBindings; ++j) {
            const auto& item = b->suggestedBindings[j];
            for (const auto& path : paths) if (path.second == item.binding)
                *bindingTrace += std::string(isTouch ? "touch " : "index ") +
                    names.at(item.action) + " " + path.first + "\n";
        }
        ++suggestions;
        return XR_SUCCESS;
    }
    for (const char* side : {"left", "right"}) {
        const std::string prefix = std::string("/user/hand/") + side + "/input/";
        std::map<std::string, std::string> expected{{"stick","thumbstick"}, {"trigger","trigger/value"},
            {"squeeze","squeeze/value"}, {"primary", isTouch && !strcmp(side,"left") ? "x/click" : "a/click"},
            {"aim","aim/pose"}, {"grip","grip/pose"}};
        for (uint32_t j = 0; j < b->countSuggestedBindings; ++j) {
            const auto& item = b->suggestedBindings[j];
            auto it = expected.find(names.at(item.action));
            if (it != expected.end() && item.binding == Path(prefix + it->second)) expected.erase(it);
        }
        Check(expected.empty(), "handed bindings");
    }
    ++suggestions;
    return unsupported ? XR_ERROR_PATH_UNSUPPORTED : XR_SUCCESS;
}
XrResult NewSpace(XrSession s, const XrActionSpaceCreateInfo* info, XrSpace* out) {
    Check(s == session && info->poseInActionSpace.orientation.w == 1, "action space");
    const int h = info->subactionPath == User(1);
    const int grip = names.at(info->action) == "grip";
    *out = reinterpret_cast<XrSpace>(uintptr_t{20} + h*2 + grip);
    if (partial && spaces == 2) return XR_ERROR_RUNTIME_FAILURE; // dirty output
    ++spaces;
    return XR_SUCCESS;
}
XrResult Attach(XrSession s, const XrSessionActionSetsAttachInfo* info) {
    Check(s == session && !attached && info->countActionSets == 1 && info->actionSets[0] == set &&
        suggestions == 2 && spaces == 4 && trace.find('B') == std::string::npos, "attach before begin");
    attached = true;
    trace += 'A';
    return XR_SUCCESS;
}
XrResult Sync(XrSession s, const XrActionsSyncInfo* info) {
    Check(s == session && located && !synced && info->countActiveActionSets == 1 &&
        info->activeActionSets[0].actionSet == set && !info->activeActionSets[0].subactionPath, "single sync");
    synced = true;
    ++syncs;
    printf("sync %d time=%lld\n", frameNo, Time());
    if (frameNo == 18) return XR_SESSION_NOT_FOCUSED;
    if (frameNo == 24) return XR_ERROR_INSTANCE_LOST;
    return frameNo == 23 ? XR_SESSION_LOSS_PENDING : XR_SUCCESS;
}
XrResult Profile(XrSession s, XrPath user, XrInteractionProfileState* out) {
    Check(s == session && synced, "profile frame");
    out->interactionProfile = Path(frameNo < 12 || (frameNo == 16 && user == User(1)) ? touch : indexProfile);
    return XR_SUCCESS;
}
bool Right(XrSession s, const XrActionStateGetInfo* q, const char* name) {
    Check(s == session && synced && names.at(q->action) == name &&
        (q->subactionPath == User(0) || q->subactionPath == User(1)), "action query");
    return q->subactionPath == User(1);
}
XrResult Stick(XrSession s, const XrActionStateGetInfo* q, XrActionStateVector2f* out) {
    const auto right = Right(s, q, "stick");
    out->isActive = XR_TRUE;
    if (Held()) out->currentState = right ? XrVector2f{0,-.4f} : XrVector2f{.6f,0};
    return XR_SUCCESS;
}
XrResult Scalar(XrSession s, const XrActionStateGetInfo* q, XrActionStateFloat* out) {
    const auto trigger = names.at(q->action) == "trigger";
    const auto right = Right(s, q, trigger ? "trigger" : "squeeze");
    out->isActive = XR_TRUE;
    if (Held()) out->currentState = trigger ? (right ? .75f : .9f) : .25f;
    return XR_SUCCESS;
}
XrResult Button(XrSession s, const XrActionStateGetInfo* q, XrActionStateBoolean* out) {
    out->isActive = XR_TRUE;
    out->currentState = Right(s, q, "primary") && Held();
    return XR_SUCCESS;
}
XrResult Pose(XrSession s, const XrActionStateGetInfo* q, XrActionStatePose* out) {
    const bool grip = names.at(q->action) == "grip";
    const auto right = Right(s, q, grip ? "grip" : "aim");
    out->isActive = !(grip && right && frameNo == 5);
    return XR_SUCCESS;
}
XrResult Locate(XrSpace action, XrSpace base, XrTime time, XrSpaceLocation* out) {
    Check(base == space && time == Time() && located && synced, "same LOCAL and predicted time");
    ++locations;
    out->locationFlags = frameNo == 17 ? 0 : 15;
    const auto id = reinterpret_cast<uintptr_t>(action);
    Check(id >= 20 && id <= 23, "known hand space");
    // Alternate moving hands. Each pose has a different axis or rotation sign.
    const float left = static_cast<float>((frameNo + 1) / 2);
    const float right = static_cast<float>(frameNo / 2);
    const float l = frameNo % 4 == 1 || frameNo % 4 == 2 ? .6f : -.6f;
    const float r = frameNo % 4 >= 2 ? .6f : -.6f;
    switch (id) {
    case 20: out->pose = {{l,0,0,.8f},{-left,1,-2}}; break;
    case 21: out->pose = {{0,l,0,.8f},{-left,3,-4}}; break;
    case 22: out->pose = {{0,0,r,.8f},{5,right,-6}}; break;
    case 23: out->pose = {{-r,0,0,.8f},{7,right,-8}}; break;
    }
    // Keep valid coordinates. Only one tracked bit on one space goes missing.
    if ((frameNo == 32 || frameNo == 33) && id == 23)
        out->locationFlags &= ~XrSpaceLocationFlags{XR_SPACE_LOCATION_POSITION_TRACKED_BIT};
    if (frameNo == 39 && id == 20)
        out->locationFlags &= ~XrSpaceLocationFlags{XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT};
    return XR_SUCCESS;
}
XrResult DropSpace(XrSpace) {
    --spaces;
    trace += 'd';
    return partial && spaces == 1 ? XR_ERROR_HANDLE_INVALID : XR_SUCCESS;
}
XrResult DropSet(XrActionSet s) {
    Check(!spaces && s == set, "action spaces precede set teardown");
    trace += 'D';
    return XR_SUCCESS;
}
XrResult ApplyPulse(XrSession s, const XrHapticActionInfo* info, const XrHapticBaseHeader* header) {
    const auto& pulse = *reinterpret_cast<const XrHapticVibration*>(header);
    Check(s == session && names.at(info->action) == "vibration" && info->subactionPath == User(1) &&
        pulse.type == XR_TYPE_HAPTIC_VIBRATION && pulse.amplitude == .5f && pulse.frequency == 160 &&
        pulse.duration > 0 && pulse.duration <= 100000000, "bounded owned right pulse");
    ++pulses;
    return XR_SUCCESS;
}
XrResult StopPulse(XrSession s, const XrHapticActionInfo* info) {
    Check(s == session && names.at(info->action) == "vibration" && info->subactionPath == User(1),
        "stop only pulsed hand");
    ++stopped;
    return XR_SUCCESS;
}
XrResult Resolve(XrInstance i, const char* name, PFN_xrVoidFunction* address) {
    Check(i == instance, "same resolver instance");
#define ENTRY(symbol, fn) if (!strcmp(name, #symbol)) { PFN_##symbol typed = fn; \
    memcpy(address, &typed, sizeof(typed)); return XR_SUCCESS; }
    ENTRY(xrApplyHapticFeedback, ApplyPulse)
    ENTRY(xrStopHapticFeedback, StopPulse)
    ENTRY(xrStringToPath, ToPath)
    ENTRY(xrCreateActionSet, NewSet)
    ENTRY(xrCreateAction, NewAction)
    ENTRY(xrSuggestInteractionProfileBindings, Suggest)
    ENTRY(xrCreateActionSpace, NewSpace)
    ENTRY(xrAttachSessionActionSets, Attach)
    ENTRY(xrSyncActions, Sync)
    ENTRY(xrGetCurrentInteractionProfile, Profile)
    ENTRY(xrGetActionStateBoolean, Button)
    ENTRY(xrGetActionStateFloat, Scalar)
    ENTRY(xrGetActionStateVector2f, Stick)
    ENTRY(xrGetActionStatePose, Pose)
    ENTRY(xrLocateSpace, Locate)
    ENTRY(xrDestroySpace, DropSpace)
    ENTRY(xrDestroyActionSet, DropSet)
#undef ENTRY
    return XR_ERROR_FUNCTION_UNSUPPORTED;
}

struct Producer final : StereoSource {
    Eyes eyes{};
    Eyes Render(const Frame& f, const std::array<XrView, 2>&) noexcept override {
        Check(f.displayTime == Time() && f.number == static_cast<uint64_t>(frameNo), "producer frame");
        return eyes;
    }
};
SessionDispatch Frames() {
    auto api = Api();
    api.frames.wait = [](XrSession s, const XrFrameWaitInfo*, XrFrameState* out) {
        Check(s == session && attached, "frame session");
        out->predictedDisplayTime = Time();
        out->shouldRender = XR_TRUE;
        return XR_SUCCESS;
    };
    api.frames.locate = [](XrSession s, const XrViewLocateInfo* info, XrViewState* state, uint32_t,
                           uint32_t* count, XrView*) {
        Check(s == session && info->space == space && info->displayTime == Time() && !located, "view identity");
        located = true;
        *count = 2;
        state->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
        return XR_SUCCESS;
    };
    api.frames.acquire = [](XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t* out) {
        *out = 0; return XR_SUCCESS;
    };
    api.frames.waitImage = [](XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_SUCCESS; };
    api.frames.release = [](XrSwapchain, const XrSwapchainImageReleaseInfo*) { return XR_SUCCESS; };
    api.frames.end = [](XrSession s, const XrFrameEndInfo* info) {
        Check(s == session && info->displayTime == Time() &&
              info->layerCount == (frameNo == 23 || frameNo == 26 ? 0u : 1u),
              "independent projection trace");
        submitted += info->layerCount;
        printf("frame %d layers=%u time=%lld\n", frameNo, info->layerCount, info->displayTime);
        return XR_SUCCESS;
    };
    return api;
}

std::string boundary;
void Boundary(const ActionPair* pair, InputState) {
    if (!pair) { boundary += "cancel "; return; }
    boundary += std::to_string(pair->frame.generation) + "/" + std::to_string(pair->frame.number) + " ";
}
}

// Test-only bridge. Record the actual strings reaching the scripted dispatch.
extern "C" __declspec(dllexport) const char* InspectBindings(uint32_t touchMask, uint32_t indexMask) {
    static std::string observed;
    observed.clear();
    bindingTrace = &observed;
    attached = false;
    suggestions = 0;
    names.clear();
    trace.clear();
    Actions owner(Resolve, Boundary, ActionBindings{touchMask, indexMask});
    const auto result = owner.Attach(instance, session, space);
    bindingTrace = nullptr;
    if (result != XR_SUCCESS) {
        Check(result == XR_ERROR_VALIDATION_FAILURE && !suggestions && names.empty(), "reject before setup");
        return nullptr;
    }
    Check(attached && owner.Close() == XR_SUCCESS && spaces == 0 && trace == "AddddD", "binding lifecycle");
    return observed.c_str();
}

extern "C" __declspec(dllexport) void RunActionFixture(Actions::Publish publish) {
    static_assert(sizeof(ActionPair) == 184 && sizeof(ActionHand) == 76);
    ActionMailbox box;
    ActionPair sample{{4, 9, 123}}, copied{};
    sample.hands[1].trigger = 0.75f;
    ActionMailbox::Receive(&box, &sample, InputState::Active);
    Check(!box.Snapshot(sample.frame, copied), "disabled input");
    box.enabled = true;
    Check(box.Snapshot(sample.frame, copied) && copied.hands[1].trigger == 0.75f &&
          box.Snapshot(sample.frame, copied), "snapshot lost during producer retirement");
    Check(!box.Snapshot({5, 9, 123}, copied) && !box.Snapshot({4, 10, 123}, copied) &&
          !box.Snapshot({4, 9, 124}, copied), "stale controller snapshot");
    ActionMailbox::Receive(&box, nullptr, InputState::Inactive);
    Check(!box.Snapshot(sample.frame, copied), "revoked controller snapshot");
    Warp warp;
    device = warp.device.Get();
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    Check(SUCCEEDED(warp.device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
        SUCCEEDED(adapter->GetDesc(&desc)), "WARP LUID");
    luid = desc.AdapterLuid;
    auto target = warp.Make(Color(2), 20), left = warp.Make(Color(1), 8), right = warp.Make(Color(1), 12);
    image = target.Get();
    Producer producer;
    producer.eyes = {left.Get(), right.Get()};
    uint64_t counter = 40;
    for (auto result : {XR_ERROR_RUNTIME_FAILURE, XR_SESSION_LOSS_PENDING}) {
        createColor = result;
        D3D11Session setup(Api(), counter);
        Check(!Create(setup) && setup.Status().reason == Stage::Color && setup.Status().failure == result,
              "preserve swapchain creation failure");
        // A dirty output on error is not owned. A qualified success is.
        Expect(result == XR_SESSION_LOSS_PENDING ? "RSLCcls" : "RSLCls");
    }
    createColor = XR_SUCCESS;
    {
        D3D11Session failed(Api(), counter);
        partial = true;
        Check(Create(failed) && !failed.AttachInput(std::make_unique<Actions>(Resolve, publish)) &&
            failed.Status().inputFailure == XR_ERROR_RUNTIME_FAILURE &&
            failed.Status().destroyInput == XR_ERROR_HANDLE_INVALID && failed.Status().restart == Restart::Instance,
            "partial setup preserves failure and cleanup uncertainty");
        Expect("RSLCddDcls");
        partial = false;
        suggestions = 0;
        names.clear();
    }
    {
        D3D11Session refused(Api(), counter);
        unsupported = true;
        Check(Create(refused) && !refused.AttachInput(std::make_unique<Actions>(Resolve, publish)) &&
            refused.Status().inputFailure == XR_ERROR_PATH_UNSUPPORTED, "unsupported input fails before begin");
        Expect("RSLCDcls");
        unsupported = false;
        suggestions = 0;
        names.clear();
    }
    D3D11Session owner(Frames(), counter);
    auto input = std::make_unique<Actions>(Resolve, publish);
    auto* observed = input.get();
    Check(Create(owner) && owner.AttachInput(std::move(input)), "opt-in actions");
    State(owner, XR_SESSION_STATE_READY);
    Expect("RSLCAPBII");
    Check(!owner.AttachInput(std::make_unique<Actions>(Resolve, publish)), "late attach");
    State(owner, XR_SESSION_STATE_FOCUSED);
    for (frameNo = 1; frameNo <= 23; ++frameNo) {
        if (frameNo == 11) State(owner, XR_SESSION_STATE_VISIBLE);
        if (frameNo == 12) State(owner, XR_SESSION_STATE_FOCUSED);
        located = synced = false;
        locations = 0;
        const auto report = owner.Run(41, frameNo, producer);
        Check(synced == (frameNo != 11), "focus gating");
        if (frameNo == 23) {
            Check(report.protocol.outcome == Outcome::LossPending && report.protocol.teardownRequired &&
                report.protocol.end == XR_SUCCESS, "balanced loss pending");
            break;
        }
        Check(report.protocol.outcome == Outcome::Submitted && owner.Run(41, frameNo, producer).protocol.outcome == Outcome::Stale,
              "render, then stale prediction");
        if (frameNo == 5 || frameNo == 18) Check(observed->State() == InputState::Inactive, "inactive action");
        else if (frameNo == 16) Check(observed->State() == InputState::Profile, "profile mismatch");
        else if (frameNo == 17) Check(observed->State() == InputState::Tracking, "invalid pose");
        else if (frameNo != 11) Check(locations == 4 && observed->State() == InputState::Active, "four poses");
    }
    Check(syncs == 22 && submitted == 22 && owner.Status().restart == Restart::Session &&
        owner.Status().inputFailure == XR_SESSION_LOSS_PENDING && owner.Status().destroyInput == XR_SUCCESS &&
        trace.substr(trace.size()-8) == "ddddDcls", "loss cleanup and frame counts");
    owner.Stop();
    attached = located = synced = false;
    suggestions = 0;
    names.clear();
    trace.clear();
    D3D11Session lost(Frames(), counter);
    Check(Create(lost) && lost.AttachInput(std::make_unique<Actions>(Resolve, publish)), "replacement session");
    State(lost, XR_SESSION_STATE_READY);
    State(lost, XR_SESSION_STATE_FOCUSED);
    frameNo = 24;
    const auto fatal = lost.Run(42, 1, producer);
    Check(!fatal.protocol.end && fatal.protocol.teardownRequired && lost.Status().restart == Restart::Instance &&
        lost.Status().inputFailure == XR_ERROR_INSTANCE_LOST, "no end after instance loss");
    attached = false;
    suggestions = 0;
    names.clear();
    trace.clear();
    D3D11Session changed(Frames(), counter);
    Check(Create(changed) && changed.AttachInput(std::make_unique<Actions>(Resolve, Boundary)), "space fixture");
    State(changed, XR_SESSION_STATE_READY);
    State(changed, XR_SESSION_STATE_FOCUSED);
    for (frameNo = 25; frameNo <= 27; ++frameNo) {
        located = synced = false;
        if (frameNo == 26) {
            Queue(XrEventDataReferenceSpaceChangePending{XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING,
                nullptr, session, XR_REFERENCE_SPACE_TYPE_LOCAL, Time()});
            Check(changed.Poll(), "LOCAL event");
        }
        const auto result = changed.Run(changed.Status().generation, frameNo, producer);
        Check(synced == (frameNo != 26) &&
            result.protocol.outcome == (frameNo == 26 ? Outcome::Skipped : Outcome::Submitted), "boundary skip");
    }
    State(changed, XR_SESSION_STATE_LOSS_PENDING);
    changed.Stop();
    Check(boundary == "43/25 cancel 44/27 cancel ", "one cancellation per LOCAL change or loss");

    attached = false;
    suggestions = 0;
    names.clear();
    trace.clear();
    D3D11Session tracking(Frames(), counter);
    auto hands = std::make_unique<Actions>(Resolve, publish);
    auto* stream = hands.get();
    Check(Create(tracking) && tracking.AttachInput(std::move(hands)), "tracking fixture");
    State(tracking, XR_SESSION_STATE_READY);
    State(tracking, XR_SESSION_STATE_FOCUSED);
    for (frameNo = 28; frameNo <= 39; ++frameNo) {
        located = synced = false;
        locations = 0;
        const auto report = tracking.Run(45, frameNo, producer);
        const bool missing = frameNo == 32 || frameNo == 33 || frameNo == 39;
        Check(report.protocol.outcome == Outcome::Submitted && synced &&
              locations == (frameNo == 39 ? 1 : 4) &&
              stream->State() == (missing ? InputState::Tracking : InputState::Active),
              "one-hand loss preserves projection and rejects partial pair");
    }
    State(tracking, XR_SESSION_STATE_LOSS_PENDING);
    tracking.Stop();
    Check(!spaces && tracking.Status().destroyInput == XR_SUCCESS, "tracking cleanup");
    attached = false;
    suggestions = 0;
    names.clear();
    trace.clear();
    withFeedback = true;
    ActionFeedback feedback;
    Actions motion(Resolve, [](void*, const ActionPair*, InputState) {}, nullptr, {}, ActionScope::FullPair, &feedback);
    Check(motion.Attach(instance, session, space) == XR_SUCCESS, "motion feedback setup");
    frameNo = 40;
    located = true;
    synced = false;
    Check(motion.Sample({46, 40, Time()}) == XR_SUCCESS, "motion source admitted");
    Check(!feedback.Queue(2, .5f, 1000, 160, Time()) && !feedback.Queue(0, .5f, 100000001, 160, Time()),
        "reject invalid hand or deadline");
    Check(feedback.Queue(0, .5f, 100000000, 160, Time()-1) && feedback.Queue(1, .5f, 100000000, 160, Time()),
        "queue stale left and live right");
    ++frameNo;
    synced = false;
    Check(motion.Sample({46, 41, Time()}) == XR_SUCCESS && pulses == 1 && !stopped, "one owned pulse");
    motion.Cancel();
    Check(stopped == 1 && motion.Close() == XR_SUCCESS && stopped == 1, "cancel once before cleanup");
    fflush(stdout);
}

#pragma once
#include "OpenXREyeGaze.h"
#include <memory>
#include <chrono>
#include <mutex>

namespace ugevr::openxr {
enum class HandProfile : uint32_t { None, Touch, Index };
enum class InputState : uint32_t { Idle, Active, Inactive, Profile, Tracking, Invalid, Failed, Closed };

// Frozen at construction. In each profile bits 0/1 select the alternate
// primary click for left/right, bits 2/3 exchange those hands' two scalars.
struct ActionBindings {
    uint32_t touch{}, index{};
};

// Unity may queue a bounded offer while the render thread is busy. Only
// the owning render thread touches the action, session and runtime dispatch.
struct ActionFeedback {
    struct Offer {
        bool pending{};
        float amplitude{}, frequency{};
        XrDuration duration{};
        XrTime displayTime{};
        std::chrono::steady_clock::time_point expires{};
    };
    std::mutex mutex;
    Offer hands[2]{};
    bool Queue(unsigned hand, float amplitude, XrDuration duration, float frequency, XrTime time) noexcept;
};

struct ActionHand {
    XrVector2f stick{};
    float trigger{}, squeeze{};
    XrBool32 primary{};
    XrPosef aim{}, grip{};
};
struct ActionPair {
    Frame frame{};
    HandProfile profile{};
    ActionHand hands[2]{}; // left, right in the session LOCAL reference space
};

// A callback borrows one complete pair, or receives nullptr once to cancel a
// previously published stream. Copy synchronously. Never enter OpenXR from it.
enum class ActionScope { FullPair, RightTrigger };

class Actions final : public SessionInput {
public:
    using Publish = void (*)(const ActionPair*, InputState);
    using Deliver = void (*)(void*, const ActionPair*, InputState);
    Actions(PFN_xrGetInstanceProcAddr resolve, Publish publish, ActionBindings plan = {}) noexcept
        : bindings(plan), get(resolve), send(publish) {}
    Actions(PFN_xrGetInstanceProcAddr resolve, Deliver callback, void* owner, ActionBindings plan = {},
            ActionScope scope = ActionScope::FullPair, ActionFeedback* output = nullptr) noexcept
        : bindings(plan), scope(scope), get(resolve), deliver(callback), context(owner), feedback(output) {}
    std::unique_ptr<EyeGaze> gaze;
    Actions(const Actions&) = delete;
    Actions& operator=(const Actions&) = delete;
    ~Actions() override { Close(); }
    XrResult Attach(XrInstance, XrSession, XrSpace) noexcept override;
    XrResult Sample(const Frame&) noexcept override;
    void Cancel() noexcept override {
        if (gaze) gaze->Cancel();
        if (state == InputState::Active) Reset(InputState::Idle);
    }
    XrResult Close() noexcept override;
    InputState State() const noexcept { return state; }
private:
    enum Channel { Stick, Trigger, Squeeze, Primary, Aim, Grip, Count };
    XrResult Setup(XrInstance) noexcept;
    XrResult Read(ActionPair&) noexcept;
    void Reset(InputState) noexcept;
    const ActionBindings bindings;
    const ActionScope scope = ActionScope::FullPair;
    PFN_xrGetInstanceProcAddr get;
    void Notify(const ActionPair* pair) noexcept {
        if (deliver) deliver(context, pair, state);
        else send(pair, state);
    }
    Publish send{};
    Deliver deliver{};
    void* context{};
    ActionFeedback* feedback{};
    XrAction vibration{};
    PFN_xrApplyHapticFeedback applyHaptic{};
    PFN_xrStopHapticFeedback stopHaptic{};
    bool vibrating[2]{};
    void DispatchFeedback(bool cancel, XrTime previous) noexcept;
    PFN_xrStringToPath path{};
    PFN_xrCreateActionSet createSet{};
    PFN_xrCreateAction create{};
    PFN_xrSuggestInteractionProfileBindings suggest{};
    PFN_xrCreateActionSpace createSpace{};
    PFN_xrAttachSessionActionSets attach{};
    PFN_xrSyncActions sync{};
    PFN_xrGetCurrentInteractionProfile profile{};
    PFN_xrGetActionStateBoolean button{};
    PFN_xrGetActionStateFloat scalar{};
    PFN_xrGetActionStateVector2f vector{};
    PFN_xrGetActionStatePose pose{};
    PFN_xrLocateSpace locate{};
    PFN_xrDestroySpace destroySpace{};
    PFN_xrDestroyActionSet destroySet{};
    XrSession session{};
    XrSpace local{}, spaces[2][2]{};
    XrPath users[2]{}, profiles[2]{};
    XrActionSet set{};
    XrAction actions[Count]{};
    Frame last{};
    HandProfile current{};
    InputState state = InputState::Idle;
};
}

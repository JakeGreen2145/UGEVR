#include "OpenXRActions.h"
#include <cmath>
#include <cstdio>
#include <cstring>

namespace ugevr::openxr {
namespace {
template<class F>
XrResult Resolve(PFN_xrGetInstanceProcAddr get, XrInstance instance, const char* name, F& function) {
    PFN_xrVoidFunction address{};
    const auto result = get(instance, name, &address);
    if (result != XR_SUCCESS) return result;
    if (!address) return XR_ERROR_FUNCTION_UNSUPPORTED;
    static_assert(sizeof(address) == sizeof(function));
    std::memcpy(&function, &address, sizeof(address));
    return XR_SUCCESS;
}

bool Valid(const XrPosef& p) {
    const auto& q = p.orientation;
    const auto& v = p.position;
    return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z) &&
        std::abs(q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w - 1.f) < .001f;
}
}

bool ActionFeedback::Queue(unsigned hand, float amplitude, XrDuration duration, float frequency, XrTime time) noexcept {
    if (hand >= 2 || !(amplitude >= 0 && amplitude <= 1) || !(frequency >= 0 && frequency <= 500) ||
        duration < 0 || duration > 100000000 || (duration && (!time || !amplitude))) return false;
    std::lock_guard lock(mutex);
    hands[hand] = {true, amplitude, frequency, duration, time,
        std::chrono::steady_clock::now() + std::chrono::nanoseconds(duration)};
    return true;
}

void Actions::DispatchFeedback(bool cancel, XrTime previous) noexcept {
    if (!feedback) return;
    ActionFeedback::Offer offers[2]{};
    {
        std::lock_guard lock(feedback->mutex);
        for (int h = 0; h < 2; ++h) {
            offers[h] = feedback->hands[h];
            feedback->hands[h] = {};
        }
    }
    if (!vibration || !session) return;
    for (int h = 0; h < 2; ++h) {
        const auto& offer = offers[h];
        if (!cancel && !offer.pending) continue;
        XrHapticActionInfo info{XR_TYPE_HAPTIC_ACTION_INFO, nullptr, vibration, users[h]};
        const auto remaining = std::chrono::duration_cast<std::chrono::nanoseconds>(
            offer.expires - std::chrono::steady_clock::now()).count();
        if (cancel || !offer.duration || offer.displayTime != previous || remaining <= 0) {
            if (vibrating[h] && stopHaptic(session, &info) == XR_SUCCESS) vibrating[h] = false;
            continue;
        }
        XrHapticVibration pulse{XR_TYPE_HAPTIC_VIBRATION, nullptr, remaining, offer.frequency, offer.amplitude};
        if (applyHaptic(session, &info, reinterpret_cast<const XrHapticBaseHeader*>(&pulse)) == XR_SUCCESS)
            vibrating[h] = true;
    }
}

void Actions::Reset(InputState reason) noexcept {
    DispatchFeedback(true, 0);
    const bool held = state == InputState::Active;
    state = reason;
    current = HandProfile::None;
    if (held) Notify(nullptr);
}

XrResult Actions::Close() noexcept {
    Reset(InputState::Closed);
    XrResult first = gaze ? gaze->Close() : XR_SUCCESS;
    for (auto& hand : spaces) for (auto& space : hand) if (space) {
        const auto result = destroySpace(space);
        if (first == XR_SUCCESS) first = result;
        space = {};
    }
    // The set owns all of its actions. Destroy action spaces first.
    if (set) {
        const auto result = destroySet(set);
        if (first == XR_SUCCESS) first = result;
        set = {};
    }
    session = {};
    return first;
}

XrResult Actions::Attach(XrInstance instance, XrSession owner, XrSpace base) noexcept {
    if (!instance || !owner || !base || !get || (!send && !deliver)) return XR_ERROR_VALIDATION_FAILURE;
    if ((bindings.touch | bindings.index) > 15) return XR_ERROR_VALIDATION_FAILURE;
    if (session || state != InputState::Idle) return XR_ERROR_CALL_ORDER_INVALID;
    session = owner;
    local = base;
    const auto result = Setup(instance);
    if (result != XR_SUCCESS) state = InputState::Failed;
    return result;
}

// Positive qualified results (including loss pending) are never usable input.
#define XR_INPUT(call) do { const auto result_ = (call); if (result_ != XR_SUCCESS) return result_; } while (false)
XrResult Actions::Setup(XrInstance instance) noexcept {
#define BIND(field, name) XR_INPUT(Resolve(get, instance, #name, field))
    if (feedback) {
        BIND(applyHaptic, xrApplyHapticFeedback);
        BIND(stopHaptic, xrStopHapticFeedback);
    }
    BIND(path, xrStringToPath);
    BIND(createSet, xrCreateActionSet);
    BIND(create, xrCreateAction);
    BIND(suggest, xrSuggestInteractionProfileBindings);
    BIND(createSpace, xrCreateActionSpace);
    BIND(attach, xrAttachSessionActionSets);
    BIND(sync, xrSyncActions);
    BIND(profile, xrGetCurrentInteractionProfile);
    BIND(button, xrGetActionStateBoolean);
    BIND(scalar, xrGetActionStateFloat);
    BIND(vector, xrGetActionStateVector2f);
    BIND(pose, xrGetActionStatePose);
    BIND(locate, xrLocateSpace);
    BIND(destroySpace, xrDestroySpace);
    BIND(destroySet, xrDestroyActionSet);
#undef BIND
    const char* hands[] = {"/user/hand/left", "/user/hand/right"};
    XR_INPUT(path(instance, hands[0], &users[0]));
    XR_INPUT(path(instance, hands[1], &users[1]));
    XrActionSetCreateInfo info{XR_TYPE_ACTION_SET_CREATE_INFO, nullptr, "gameplay", "Gameplay", 0};
    XrActionSet created{};
    const auto setResult = createSet(instance, &info, &created);
    if (XR_SUCCEEDED(setResult)) set = created;
    if (setResult != XR_SUCCESS) return setResult;
    const char* names[] = {"stick", "trigger", "squeeze", "primary", "aim", "grip"};
    constexpr XrActionType types[] = {XR_ACTION_TYPE_VECTOR2F_INPUT, XR_ACTION_TYPE_FLOAT_INPUT,
        XR_ACTION_TYPE_FLOAT_INPUT, XR_ACTION_TYPE_BOOLEAN_INPUT, XR_ACTION_TYPE_POSE_INPUT, XR_ACTION_TYPE_POSE_INPUT};
    for (int k = 0; k < Count; ++k) {
        XrActionCreateInfo action{XR_TYPE_ACTION_CREATE_INFO};
        strcpy_s(action.actionName, names[k]);
        strcpy_s(action.localizedActionName, names[k]);
        action.actionType = types[k];
        action.countSubactionPaths = 2;
        action.subactionPaths = users;
        XR_INPUT(create(set, &action, &actions[k]));
    }
    if (feedback) {
        XrActionCreateInfo action{XR_TYPE_ACTION_CREATE_INFO, nullptr, "vibration",
            XR_ACTION_TYPE_VIBRATION_OUTPUT, 2, users, "Vibration"};
        XR_INPUT(create(set, &action, &vibration));
    }
    const char* paths[] = {"/interaction_profiles/oculus/touch_controller", "/interaction_profiles/valve/index_controller"};
    const char* inputs[] = {"thumbstick", "trigger/value", "squeeze/value", "a/click", "aim/pose", "grip/pose"};
    for (int p = 0; p < 2; ++p) {
        XR_INPUT(path(instance, paths[p], &profiles[p]));
        const auto flags = p == 0 ? bindings.touch : bindings.index;
        XrActionSuggestedBinding suggested[2 * Count + 2]{};
        for (int h = 0; h < 2; ++h) for (int k = 0; k < Count; ++k) {
            const char* component = inputs[k];
            if (k == Primary) {
                const bool alternate = (flags & (1u << h)) != 0;
                component = p == 0 && h == 0 ? (alternate ? "y/click" : "x/click")
                                              : (alternate ? "b/click" : "a/click");
            } else if ((flags & (4u << h)) && (k == Trigger || k == Squeeze)) {
                component = inputs[k == Trigger ? Squeeze : Trigger];
            }
            char full[XR_MAX_PATH_LENGTH]{};
            sprintf_s(full, "%s/input/%s", hands[h], component);
            auto& binding = suggested[h * Count + k];
            binding.action = actions[k];
            XR_INPUT(path(instance, full, &binding.binding));
        }
        if (feedback) for (int h = 0; h < 2; ++h) {
            char full[XR_MAX_PATH_LENGTH]{};
            sprintf_s(full, "%s/output/haptic", hands[h]);
            auto& binding = suggested[2 * Count + h];
            binding.action = vibration;
            XR_INPUT(path(instance, full, &binding.binding));
        }
        XrInteractionProfileSuggestedBinding suggestion{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING,
            nullptr, profiles[p], 2 * Count + (feedback ? 2u : 0u), suggested};
        const auto result = suggest(instance, &suggestion);
        if (result == XR_ERROR_PATH_UNSUPPORTED) profiles[p] = XR_NULL_PATH;
        else if (result != XR_SUCCESS) return result;
    }
    if (!profiles[0] && !profiles[1]) return XR_ERROR_PATH_UNSUPPORTED;
    for (int h = 0; h < 2; ++h) for (int k = 0; k < 2; ++k) {
        XrActionSpaceCreateInfo space{XR_TYPE_ACTION_SPACE_CREATE_INFO, nullptr, actions[Aim + k],
            users[h], {{0,0,0,1}, {0,0,0}}};
        XrSpace createdSpace{};
        const auto spaceResult = createSpace(session, &space, &createdSpace);
        if (XR_SUCCEEDED(spaceResult)) spaces[h][k] = createdSpace;
        if (spaceResult != XR_SUCCESS) return spaceResult;
    }
    if (gaze) gaze->Join(instance, session, set);
    XrSessionActionSetsAttachInfo sets{XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO, nullptr, 1, &set};
    return attach(session, &sets);
}

XrResult Actions::Read(ActionPair& pair) noexcept {
    XrActiveActionSet active{set, XR_NULL_PATH};
    XrActionsSyncInfo info{XR_TYPE_ACTIONS_SYNC_INFO, nullptr, 1, &active};
    const auto synchronized = sync(session, &info);
    if (gaze) {
        if (synchronized == XR_SUCCESS) gaze->Sample(pair.frame);
        else gaze->Cancel();
    }
    XR_INPUT(synchronized);
    if (scope == ActionScope::RightTrigger) {
        XrActionStateGetInfo query{XR_TYPE_ACTION_STATE_GET_INFO, nullptr, actions[Trigger], users[1]};
        XrActionStateFloat trigger{XR_TYPE_ACTION_STATE_FLOAT};
        XR_INPUT(scalar(session, &query, &trigger));
        if (!trigger.isActive) return XR_SESSION_NOT_FOCUSED;
        if (!(trigger.currentState >= 0 && trigger.currentState <= 1)) {
            Reset(InputState::Invalid);
            return XR_SUCCESS;
        }
        pair.hands[1].trigger = trigger.currentState;
        state = InputState::Active;
        Notify(&pair);
        return XR_SUCCESS;
    }
    for (int h = 0; h < 2; ++h) {
        XrInteractionProfileState selected{XR_TYPE_INTERACTION_PROFILE_STATE};
        XR_INPUT(profile(session, users[h], &selected));
        const auto id = selected.interactionProfile;
        const auto kind = !id ? HandProfile::None : id == profiles[0] ? HandProfile::Touch :
            id == profiles[1] ? HandProfile::Index : HandProfile::None;
        if (kind == HandProfile::None || (h && kind != pair.profile)) {
            Reset(InputState::Profile);
            return XR_SUCCESS;
        }
        pair.profile = kind;
        auto& hand = pair.hands[h];
        XrActionStateGetInfo query{XR_TYPE_ACTION_STATE_GET_INFO, nullptr, actions[Stick], users[h]};
        XrActionStateVector2f stick{XR_TYPE_ACTION_STATE_VECTOR2F};
        XR_INPUT(vector(session, &query, &stick));
        query.action = actions[Primary];
        XrActionStateBoolean pressed{XR_TYPE_ACTION_STATE_BOOLEAN};
        XR_INPUT(button(session, &query, &pressed));
        if (!stick.isActive || !pressed.isActive) return XR_SESSION_NOT_FOCUSED;
        hand.stick = stick.currentState;
        hand.primary = pressed.currentState;
        if (!(std::abs(hand.stick.x) <= 1 && std::abs(hand.stick.y) <= 1) || hand.primary > XR_TRUE) {
            Reset(InputState::Invalid);
            return XR_SUCCESS;
        }
        for (int k = 0; k < 2; ++k) {
            query.action = actions[Trigger + k];
            XrActionStateFloat value{XR_TYPE_ACTION_STATE_FLOAT};
            XR_INPUT(scalar(session, &query, &value));
            if (!value.isActive) return XR_SESSION_NOT_FOCUSED;
            if (!(value.currentState >= 0 && value.currentState <= 1)) {
                Reset(InputState::Invalid);
                return XR_SUCCESS;
            }
            (k ? hand.squeeze : hand.trigger) = value.currentState;
            query.action = actions[Aim + k];
            XrActionStatePose poseState{XR_TYPE_ACTION_STATE_POSE};
            XR_INPUT(pose(session, &query, &poseState));
            if (!poseState.isActive) return XR_SESSION_NOT_FOCUSED;
            XrSpaceLocation location{XR_TYPE_SPACE_LOCATION};
            XR_INPUT(locate(spaces[h][k], local, pair.frame.displayTime, &location));
            constexpr auto required = XR_SPACE_LOCATION_POSITION_VALID_BIT | XR_SPACE_LOCATION_ORIENTATION_VALID_BIT |
                XR_SPACE_LOCATION_POSITION_TRACKED_BIT | XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT;
            if ((location.locationFlags & required) != required || !Valid(location.pose)) {
                Reset(InputState::Tracking);
                return XR_SUCCESS;
            }
            (k ? hand.grip : hand.aim) = location.pose;
        }
    }
    if (current != HandProfile::None && current != pair.profile) Reset(InputState::Profile);
    current = pair.profile;
    state = InputState::Active;
    Notify(&pair);
    return XR_SUCCESS;
}
#undef XR_INPUT

XrResult Actions::Sample(const Frame& id) noexcept {
    if (!session || state == InputState::Failed) return XR_ERROR_CALL_ORDER_INVALID;
    if (!id.generation || !id.number || id.displayTime <= last.displayTime || id.generation < last.generation ||
        (id.generation == last.generation && id.number <= last.number)) {
        Reset(InputState::Failed);
        return XR_ERROR_TIME_INVALID;
    }
    if (id.generation != last.generation) Reset(InputState::Idle);
    const auto previous = last.displayTime;
    last = id;
    ActionPair pair{id};
    const auto result = Read(pair);
    if (result == XR_SESSION_NOT_FOCUSED) {
        Reset(InputState::Inactive);
        return XR_SUCCESS;
    }
    if (result != XR_SUCCESS) Reset(InputState::Failed);
    else if (state == InputState::Active) DispatchFeedback(false, previous);
    return result;
}
}

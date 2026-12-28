#include "OpenXREyeGaze.h"
#include <atomic>
#include <cmath>
#include <cstring>

namespace {
// Each host DLL has one serialized session owner. Atomic payload words avoid
// racing even on a rejected read. Never spin while the other thread is paused.
static_assert(std::atomic<uint64_t>::is_always_lock_free);
using Words = uint64_t[sizeof(UgevrOpenXrGazeSample) / sizeof(uint64_t)];
std::atomic<bool> available{};
std::atomic<uint64_t> sequence{}, payload[sizeof(Words) / sizeof(uint64_t)]{};

void Publish(const UgevrOpenXrGazeSample& sample) noexcept {
    Words words;
    std::memcpy(words, &sample, sizeof(words));
    ++sequence;
    for (size_t i = 0; i < sizeof(words) / sizeof(*words); ++i) payload[i] = words[i];
    ++sequence;
}
}

int __cdecl UgevrOpenXrGazeAvailable() noexcept { return available.load(); }

int __cdecl UgevrReadOpenXrGaze(UgevrOpenXrGazeSample* out) noexcept {
    if (!out) return 0;
    *out = {};
    const auto before = sequence.load();
    if (before & 1) return 0;
    Words words;
    for (size_t i = 0; i < sizeof(words) / sizeof(*words); ++i) words[i] = payload[i];
    if (before != sequence.load()) return 0;
    std::memcpy(out, words, sizeof(words));
    return out->valid != 0;
}

namespace ugevr::openxr {
bool EyeGaze::Setup(XrInstance instance, XrSession owner, XrActionSet set) noexcept {
    if (!get || !instance || !owner) return false;
    session = owner;
    auto bind = [&](auto& target, const char* name) {
        PFN_xrVoidFunction raw{};
        if (get(instance, name, &raw) != XR_SUCCESS || !raw) return false;
        std::memcpy(&target, &raw, sizeof(raw));
        return true;
    };
    PFN_xrStringToPath path{};
    PFN_xrCreateAction create{};
    PFN_xrSuggestInteractionProfileBindings suggest{};
    PFN_xrCreateReferenceSpace reference{};
    PFN_xrCreateActionSpace createSpace{};
    if (!bind(path, "xrStringToPath") || !bind(create, "xrCreateAction") ||
        !bind(suggest, "xrSuggestInteractionProfileBindings") ||
        !bind(reference, "xrCreateReferenceSpace") || !bind(createSpace, "xrCreateActionSpace") ||
        !bind(destroySpace, "xrDestroySpace") || !bind(pose, "xrGetActionStatePose") ||
        !bind(locate, "xrLocateSpace")) return false;

    PFN_xrAttachSessionActionSets attach{};
    if (!set) {
        PFN_xrCreateActionSet createSet{};
        XrActionSetCreateInfo info{XR_TYPE_ACTION_SET_CREATE_INFO, nullptr, "foveation", "Foveation", 0};
        XrActionSet created{};
        if (!bind(createSet, "xrCreateActionSet") || !bind(destroySet, "xrDestroyActionSet") ||
            !bind(attach, "xrAttachSessionActionSets") || !bind(sync, "xrSyncActions") ||
            createSet(instance, &info, &created) != XR_SUCCESS || !created) return false;
        set = owned = created;
    }
    XrPath profile{}, gaze{};
    XrActionCreateInfo actionInfo{XR_TYPE_ACTION_CREATE_INFO, nullptr, "eye_gaze",
        XR_ACTION_TYPE_POSE_INPUT, 0, nullptr, "Eye gaze"};
    if (path(instance, "/interaction_profiles/ext/eye_gaze_interaction", &profile) != XR_SUCCESS ||
        path(instance, "/user/eyes_ext/input/gaze_ext/pose", &gaze) != XR_SUCCESS ||
        create(set, &actionInfo, &action) != XR_SUCCESS || !action) return false;
    XrActionSuggestedBinding binding{action, gaze};
    XrInteractionProfileSuggestedBinding bindings{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING,
        nullptr, profile, 1, &binding};
    constexpr XrPosef identity{{0, 0, 0, 1}, {}};
    XrReferenceSpaceCreateInfo base{XR_TYPE_REFERENCE_SPACE_CREATE_INFO, nullptr, XR_REFERENCE_SPACE_TYPE_VIEW, identity};
    XrActionSpaceCreateInfo source{XR_TYPE_ACTION_SPACE_CREATE_INFO, nullptr, action, XR_NULL_PATH, identity};
    XrSpace createdView{}, createdSpace{};
    if (suggest(instance, &bindings) != XR_SUCCESS ||
        reference(session, &base, &createdView) != XR_SUCCESS || !createdView) return false;
    view = createdView;
    if (createSpace(session, &source, &createdSpace) != XR_SUCCESS || !createdSpace) return false;
    space = createdSpace;
    XrSessionActionSetsAttachInfo sets{XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO, nullptr, 1, &owned};
    return !owned || attach(session, &sets) == XR_SUCCESS;
}

void EyeGaze::Join(XrInstance instance, XrSession owner, XrActionSet borrowed) noexcept {
    if (Setup(instance, owner, borrowed)) available = true;
    else Close();
}

XrResult EyeGaze::Attach(XrInstance instance, XrSession owner, XrSpace) noexcept {
    Join(instance, owner, XR_NULL_HANDLE);
    return XR_SUCCESS; // Gaze setup is optional even on an advertising runtime.
}

void EyeGaze::Cancel() noexcept {
    if (session) Publish({});
}

XrResult EyeGaze::Close() noexcept {
    if (session) available = false;
    Cancel();
    XrResult first = XR_SUCCESS;
    auto record = [&](XrResult r) { if (first == XR_SUCCESS) first = r; };
    if (space) record(destroySpace(space));
    if (view) record(destroySpace(view));
    if (owned) record(destroySet(owned));
    view = space = {};
    owned = {};
    session = {};
    return first;
}

XrResult EyeGaze::Sample(const Frame& frame) noexcept {
    if (!session) return XR_SUCCESS;
    XrActiveActionSet active{owned, XR_NULL_PATH};
    XrActionsSyncInfo info{XR_TYPE_ACTIONS_SYNC_INFO, nullptr, 1, &active};
    XrActionStateGetInfo query{XR_TYPE_ACTION_STATE_GET_INFO, nullptr, action, XR_NULL_PATH};
    XrActionStatePose state{XR_TYPE_ACTION_STATE_POSE};
    XrEyeGazeSampleTimeEXT time{XR_TYPE_EYE_GAZE_SAMPLE_TIME_EXT};
    XrSpaceLocation location{XR_TYPE_SPACE_LOCATION, &time};
    constexpr auto required = XR_SPACE_LOCATION_ORIENTATION_VALID_BIT | XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT;
    if ((owned && sync(session, &info) != XR_SUCCESS) ||
        pose(session, &query, &state) != XR_SUCCESS || !state.isActive ||
        locate(space, view, frame.displayTime, &location) != XR_SUCCESS ||
        (location.locationFlags & required) != required || time.time <= 0) {
        Cancel();
        return XR_SUCCESS;
    }
    const auto& q = location.pose.orientation;
    const float norm = q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w;
    if (!std::isfinite(norm) || norm < 1e-6f) {
        Cancel();
        return XR_SUCCESS;
    }
    const float scale = 2.f / norm;
    Publish({frame.generation, frame.number, frame.displayTime, time.time,
        -scale * (q.x*q.z + q.w*q.y), scale * (q.w*q.x - q.y*q.z),
        scale * (q.x*q.x + q.y*q.y) - 1.f, 1});
    return XR_SUCCESS;
}
}

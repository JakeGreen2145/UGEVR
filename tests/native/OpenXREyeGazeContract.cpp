#include "../../src/OpenXRD3D11Instance.h"
#include "../../src/OpenXREyeGaze.h"
#include <cassert>
#include <cmath>
#include <cstdio>

using namespace ugevr::openxr;
namespace {
const auto instance = reinterpret_cast<XrInstance>(uintptr_t{4});
constexpr auto graphicsExtension = XR_KHR_D3D11_ENABLE_EXTENSION_NAME;
void Check(bool value, const char*) { assert(value); }
}
#include "OpenXRScriptedNegotiation.h"

namespace {
const auto session = reinterpret_cast<XrSession>(uintptr_t{5});
const auto set = reinterpret_cast<XrActionSet>(uintptr_t{6});
const auto action = reinterpret_cast<XrAction>(uintptr_t{7});
const auto view = reinterpret_cast<XrSpace>(uintptr_t{8});
const auto gazeSpace = reinterpret_cast<XrSpace>(uintptr_t{9});
bool advertised, requested, supported, rejected, active = true, tracked = true, refuseSpace;
unsigned created, queried, attached, synced, spacesDestroyed, setsDestroyed;

XrResult Enumerate(const char* layer, uint32_t n, uint32_t* count, XrExtensionProperties* out) {
    const auto result = Extensions(layer, n, count, out);
    if (n && advertised) {
        // Force the optional match to occur after the required graphics entry.
        strcpy_s(out[0].extensionName, graphicsExtension);
        strcpy_s(out[1].extensionName, XR_EXT_EYE_GAZE_INTERACTION_EXTENSION_NAME);
    }
    return result;
}
XrResult Open(const XrInstanceCreateInfo* info, XrInstance* out) {
    ++created;
    if (info->enabledExtensionCount == 1) return Create(info, out);
    assert(requested && advertised && info->enabledExtensionCount == 2 &&
        !strcmp(info->enabledExtensionNames[1], XR_EXT_EYE_GAZE_INTERACTION_EXTENSION_NAME));
    if (rejected) return XR_ERROR_EXTENSION_NOT_PRESENT;
    *out = instance;
    return XR_SUCCESS;
}
XrResult Properties(XrInstance i, XrSystemId system, XrSystemProperties* out) {
    assert(i == instance && system == 9 && out->type == XR_TYPE_SYSTEM_PROPERTIES);
    auto* eyes = static_cast<XrSystemEyeGazeInteractionPropertiesEXT*>(out->next);
    assert(eyes && eyes->type == XR_TYPE_SYSTEM_EYE_GAZE_INTERACTION_PROPERTIES_EXT);
    ++queried;
    eyes->supportsEyeGazeInteraction = supported;
    return XR_SUCCESS;
}
XrResult CreateSet(XrInstance, const XrActionSetCreateInfo*, XrActionSet* out) {
    *out = set;
    return XR_SUCCESS;
}
XrResult CreatePose(XrActionSet owner, const XrActionCreateInfo* info, XrAction* out) {
    assert(owner == set && info->actionType == XR_ACTION_TYPE_POSE_INPUT && !info->countSubactionPaths);
    *out = action;
    return XR_SUCCESS;
}
XrResult Path(XrInstance, const char* name, XrPath* out) {
    if (!strcmp(name, "/interaction_profiles/ext/eye_gaze_interaction")) *out = 1;
    else {
        assert(!strcmp(name, "/user/eyes_ext/input/gaze_ext/pose"));
        *out = 2;
    }
    return XR_SUCCESS;
}
XrResult Suggest(XrInstance, const XrInteractionProfileSuggestedBinding* info) {
    assert(info->interactionProfile == 1 && info->countSuggestedBindings == 1 &&
        info->suggestedBindings[0].action == action && info->suggestedBindings[0].binding == 2);
    return XR_SUCCESS;
}
XrResult Reference(XrSession s, const XrReferenceSpaceCreateInfo* info, XrSpace* out) {
    assert(s == session && info->referenceSpaceType == XR_REFERENCE_SPACE_TYPE_VIEW &&
        info->poseInReferenceSpace.orientation.w == 1);
    *out = view;
    return XR_SUCCESS;
}
XrResult Space(XrSession s, const XrActionSpaceCreateInfo* info, XrSpace* out) {
    assert(s == session && info->action == action && info->poseInActionSpace.orientation.w == 1);
    *out = gazeSpace;
    return refuseSpace ? XR_ERROR_RUNTIME_FAILURE : XR_SUCCESS;
}
XrResult Attach(XrSession s, const XrSessionActionSetsAttachInfo* info) {
    assert(s == session && info->countActionSets == 1 && *info->actionSets == set);
    ++attached;
    return XR_SUCCESS;
}
XrResult Sync(XrSession s, const XrActionsSyncInfo* info) {
    assert(s == session && info->countActiveActionSets == 1 && info->activeActionSets->actionSet == set);
    ++synced;
    return XR_SUCCESS;
}
XrResult State(XrSession, const XrActionStateGetInfo* query, XrActionStatePose* out) {
    assert(query->action == action);
    out->isActive = active;
    return XR_SUCCESS;
}
XrResult Locate(XrSpace space, XrSpace base, XrTime time, XrSpaceLocation* out) {
    assert(space == gazeSpace && base == view && time == 20000000);
    auto* stamp = static_cast<XrEyeGazeSampleTimeEXT*>(out->next);
    assert(stamp && stamp->type == XR_TYPE_EYE_GAZE_SAMPLE_TIME_EXT);
    stamp->time = time - 1000000;
    out->locationFlags = XR_SPACE_LOCATION_ORIENTATION_VALID_BIT |
        (tracked ? XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT : 0);
    out->pose.orientation = {0, -std::sin(0.2f), 0, std::cos(0.2f)};
    return XR_SUCCESS;
}
XrResult DestroySpace(XrSpace) { ++spacesDestroyed; return XR_SUCCESS; }
XrResult DestroySet(XrActionSet) { ++setsDestroyed; return XR_SUCCESS; }
void Unused() { assert(false); }

XrResult Get(XrInstance, const char* key, PFN_xrVoidFunction* out) {
    auto bind = [&](auto fn) { std::memcpy(out, &fn, sizeof(fn)); };
#define BIND(name, fn) if (!strcmp(key, #name)) { bind(fn); return XR_SUCCESS; }
    BIND(xrEnumerateInstanceExtensionProperties, Enumerate)
    BIND(xrCreateInstance, Open)
    BIND(xrDestroyInstance, DestroyInstance)
    BIND(xrGetSystem, System)
    BIND(xrGetSystemProperties, Properties)
    BIND(xrEnumerateViewConfigurations, Configs)
    BIND(xrEnumerateViewConfigurationViews, Views)
    BIND(xrEnumerateEnvironmentBlendModes, Modes)
    BIND(xrCreateActionSet, CreateSet)
    BIND(xrCreateAction, CreatePose)
    BIND(xrStringToPath, Path)
    BIND(xrSuggestInteractionProfileBindings, Suggest)
    BIND(xrCreateReferenceSpace, Reference)
    BIND(xrCreateActionSpace, Space)
    BIND(xrAttachSessionActionSets, Attach)
    BIND(xrSyncActions, Sync)
    BIND(xrGetActionStatePose, State)
    BIND(xrLocateSpace, Locate)
    BIND(xrDestroySpace, DestroySpace)
    BIND(xrDestroyActionSet, DestroySet)
#undef BIND
    bind(Unused);
    return XR_SUCCESS;
}
}

int main() {
    for (unsigned flags = 0; flags < 16; ++flags) {
        requested = (flags & 1) != 0;
        advertised = (flags & 2) != 0;
        supported = (flags & 4) != 0;
        rejected = (flags & 8) != 0;
        created = queried = 0;
        detail::InstanceCore<detail::D3D11Graphics> core;
        core.requestEyeGaze = requested;
        assert(core.Open(Get, Fallback) && core.status.ready);
        const bool enabled = requested && advertised && !rejected;
        assert(created == (requested && advertised && rejected ? 2u : 1u));
        assert(queried == unsigned(enabled) && core.status.eyeGazeSupported == (enabled && supported));
        core.Stop();
    }
    UgevrOpenXrGazeSample sample{};
    const Frame frame{3, 42, 20000000};
    EyeGaze input(Get);
    assert(input.Attach(instance, session, nullptr) == XR_SUCCESS && attached == 1 && UgevrOpenXrGazeAvailable());
    assert(input.Sample(frame) == XR_SUCCESS && synced == 1 && UgevrReadOpenXrGaze(&sample));
    assert(sample.generation == 3 && sample.number == 42 && sample.displayTime == frame.displayTime &&
        sample.sampleTime == 19000000 && std::fabs(sample.x - std::sin(0.4f)) < 1e-5f &&
        std::fabs(sample.z + std::cos(0.4f)) < 1e-5f && sample.y == 0);
    tracked = false;
    assert(input.Sample(frame) == XR_SUCCESS && !UgevrReadOpenXrGaze(&sample));
    tracked = true;
    active = false;
    assert(input.Sample(frame) == XR_SUCCESS && !UgevrReadOpenXrGaze(&sample));
    assert(input.Close() == XR_SUCCESS && spacesDestroyed == 2 && setsDestroyed == 1 && !UgevrOpenXrGazeAvailable());
    active = true;
    input.Join(instance, session, set);
    assert(input.Sample(frame) == XR_SUCCESS && UgevrReadOpenXrGaze(&sample));
    assert(attached == 1 && synced == 3); // Shared controller set has its own sync.
    input.Cancel();
    assert(!UgevrReadOpenXrGaze(&sample) && !sample.valid);
    assert(input.Close() == XR_SUCCESS && spacesDestroyed == 4 && setsDestroyed == 1);
    refuseSpace = true;
    assert(input.Attach(instance, session, nullptr) == XR_SUCCESS);
    assert(input.Sample(frame) == XR_SUCCESS && !UgevrReadOpenXrGaze(&sample));
    assert(spacesDestroyed == 5 && setsDestroyed == 2 && attached == 1);
    puts("PASS optional OpenXR gaze, shared set, VIEW ray, timestamps, tracking loss and cleanup");
}

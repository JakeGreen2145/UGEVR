// Compiled only into the dedicated scripted action loader, inside its fixture namespace.
namespace script {
constexpr auto setId = uintptr_t{100};
unsigned actions, suggestions, spaces, attached, syncs, poses, removed, closed;
uint64_t lastSync;
bool refuseDestroy, refuseSync;
bool expectCustom;
unsigned jitterProfile;
unsigned FirstRunPairs() { return jitterProfile ? 15u : 4u; }
// Pair 16 is the restart boundary. The recipient explicitly binds again
// after that pair, before the held sample at scenario step 16.
float Pressure() {
    constexpr float levels[] = {0, .9f, 0, 0, 0, .790f, .810f, .799f, .601f, .599f,
        .810f, .021f, .800f, .019f, .800f, .750f, .9f, .9f, 0, 0, 0, .810f, .599f};
    return syncs < _countof(levels) ? levels[syncs] : 0;
}
char pathNames[40][XR_MAX_PATH_LENGTH]{};
XrPath observed[24]{};
const XrPath left = 11, right = 12, touch = 13, index = 14;
bool Right(XrPath path) { return path == right; }
bool Held() { return syncs == 4 || syncs == 8; }
bool synced() { return lastSync && lastSync == static_cast<uint64_t>(predicted); }
bool valid(XrSession s, const XrActionStateGetInfo* q, uintptr_t id) {
    return s == session && synced() && q->action == reinterpret_cast<XrAction>(id) &&
        (q->subactionPath == left || q->subactionPath == right);
}
XrResult XRAPI_CALL xrStringToPath(XrInstance i, const char* text, XrPath* out) {
    if (i != instance) return Fail(Order);
    if (!strcmp(text, "/user/hand/left")) *out = left;
    else if (!strcmp(text, "/user/hand/right")) *out = right;
    else if (!strcmp(text, "/interaction_profiles/oculus/touch_controller")) *out = touch;
    else if (!strcmp(text, "/interaction_profiles/valve/index_controller")) *out = index;
    else {
        const char* prefix = "/user/hand/left/input/";
        const bool lhs = !strncmp(text, prefix, strlen(prefix));
        if (!lhs) prefix = "/user/hand/right/input/";
        if (strncmp(text, prefix, strlen(prefix))) return Fail(Configuration);
        const char* parts[] = {"thumbstick","trigger/value","squeeze/value","a/click","aim/pose","grip/pose","x/click","y/click","b/click"};
        for (unsigned k = 0; k < _countof(parts); ++k) {
            if (!strcmp(text + strlen(prefix), parts[k])) {
                *out = (lhs ? 20u : 30u) + k;
                strcpy_s(pathNames[*out], text);
                return XR_SUCCESS;
            }
        }
        return Fail(Configuration);
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrCreateActionSet(XrInstance i, const XrActionSetCreateInfo* info, XrActionSet* out) {
    if (i != instance || begins || actions || strcmp(info->actionSetName,"gameplay")) return Fail(Order);
    *out = reinterpret_cast<XrActionSet>(setId);
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrCreateAction(XrActionSet set, const XrActionCreateInfo* info, XrAction* out) {
    const char* names[] = {"stick","trigger","squeeze","primary","aim","grip"};
    if (set != reinterpret_cast<XrActionSet>(setId) || actions >= 6 || strcmp(info->actionName,names[actions]) ||
        info->countSubactionPaths != 2 || info->subactionPaths[0] != left || info->subactionPaths[1] != right)
        return Fail(Configuration);
    *out = reinterpret_cast<XrAction>(setId + 1 + actions++);
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrSuggestInteractionProfileBindings(XrInstance i, const XrInteractionProfileSuggestedBinding* info) {
    if (i != instance || actions != 6 || info->interactionProfile != (suggestions ? index : touch) ||
        info->countSuggestedBindings != 12) return Fail(Configuration);
    // Independent path IDs for Touch left Y + scalar swap, Index right B + scalar swap.
    constexpr XrPath custom[2][12] = {
        {20,22,21,27,24,25,30,31,32,33,34,35},
        {20,21,22,23,24,25,30,32,31,38,34,35}
    };
    if (suggestions >= 2) return Fail(Configuration);
    for (unsigned k=0; k<12; ++k) {
        const auto& b = info->suggestedBindings[k];
        const XrPath expected = expectCustom ? custom[suggestions][k] :
            (k == 3 && !suggestions ? 26 : (k < 6 ? 20 : 30) + k%6);
        if (b.action != reinterpret_cast<XrAction>(setId + 1 + k%6) ||
            b.binding != expected) return Fail(Configuration);
        observed[suggestions * 12 + k] = b.binding;
    }
    ++suggestions;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrCreateActionSpace(XrSession s, const XrActionSpaceCreateInfo* info, XrSpace* out) {
    if (s != session || spaces >= 4 || info->subactionPath != (spaces < 2 ? left : right) ||
        info->action != reinterpret_cast<XrAction>(setId + 5 + spaces%2)) return Fail(Configuration);
    *out = reinterpret_cast<XrSpace>(setId + 10 + spaces++);
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrAttachSessionActionSets(XrSession s, const XrSessionActionSetsAttachInfo* info) {
    if (s != session || begins || attached || suggestions != 2 || spaces != 4 || info->countActionSets != 1 ||
        info->actionSets[0] != reinterpret_cast<XrActionSet>(setId)) return Fail(Order);
    ++attached;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrSyncActions(XrSession s, const XrActionsSyncInfo* info) {
    if (s != session || !attached || phase != Phase::Located || currentState != XR_SESSION_STATE_FOCUSED ||
        !running || info->countActiveActionSets != 1 || info->activeActionSets[0].subactionPath ||
        info->activeActionSets[0].actionSet != reinterpret_cast<XrActionSet>(setId) ||
        lastSync >= static_cast<uint64_t>(predicted) || poses != 4*syncs) return Fail(Order);
    lastSync = predicted;
    ++syncs;
    return refuseSync && syncs == 5 ? XR_ERROR_RUNTIME_FAILURE : XR_SUCCESS;
}
XrResult XRAPI_CALL xrGetCurrentInteractionProfile(XrSession s, XrPath user, XrInteractionProfileState* out) {
    if (s != session || (user != left && user != right)) return Fail(Order);
    out->interactionProfile = (jitterProfile ? jitterProfile : begins) == 1 ? touch : index;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrGetActionStateVector2f(XrSession s, const XrActionStateGetInfo* q, XrActionStateVector2f* out) {
    if (!valid(s,q,101)) return Fail(Order);
    out->isActive = XR_TRUE;
    if (!jitterProfile && Held()) out->currentState = Right(q->subactionPath) ? XrVector2f{0,-.4f} : XrVector2f{.6f,0};
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrGetActionStateFloat(XrSession s, const XrActionStateGetInfo* q, XrActionStateFloat* out) {
    const bool trigger = valid(s,q,102);
    if (!trigger && !valid(s,q,103)) return Fail(Order);
    out->isActive = XR_TRUE;
    if (jitterProfile) out->currentState = trigger && Right(q->subactionPath) ? Pressure() : 0;
    else if (Held()) out->currentState = trigger ? (Right(q->subactionPath) ? .75f : .9f) : .25f;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrGetActionStateBoolean(XrSession s, const XrActionStateGetInfo* q, XrActionStateBoolean* out) {
    if (!valid(s,q,104)) return Fail(Order);
    out->isActive = XR_TRUE;
    bool pushed = jitterProfile ? syncs == 1 || (syncs >= 5 && syncs <= 9) ||
        (syncs >= 14 && syncs <= 17) || syncs == 21 : Held();
    out->currentState = pushed && Right(q->subactionPath);
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrGetActionStatePose(XrSession s, const XrActionStateGetInfo* q, XrActionStatePose* out) {
    if (!valid(s,q,105) && !valid(s,q,106)) return Fail(Order);
    out->isActive = XR_TRUE;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrLocateSpace(XrSpace id, XrSpace base, XrTime time, XrSpaceLocation* out) {
    if (base != space || time != predicted || !synced() ||
        id != reinterpret_cast<XrSpace>(setId + 10 + poses%4)) return Fail(Order);
    out->locationFlags = 15;
    out->pose = {{0,0,0,1},{float(poses%4+1),float(syncs),0}};
    ++poses;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL xrDestroyActionSet(XrActionSet set) {
    if (set != reinterpret_cast<XrActionSet>(setId) || removed != spaces || closed++) return Fail(Order);
    return refuseDestroy ? XR_ERROR_RUNTIME_FAILURE : XR_SUCCESS;
}
XrResult Poll(XrEventDataBuffer* out) {
    constexpr XrSessionState steps[]{XR_SESSION_STATE_IDLE, XR_SESSION_STATE_READY, XR_SESSION_STATE_SYNCHRONIZED,
        XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_FOCUSED, XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_SYNCHRONIZED,
        XR_SESSION_STATE_STOPPING, XR_SESSION_STATE_IDLE, XR_SESSION_STATE_READY, XR_SESSION_STATE_SYNCHRONIZED,
        XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_FOCUSED};
    if (!attached) return Fail(Order);
    if (eventDelivered) { eventDelivered = false; return XR_EVENT_UNAVAILABLE; }
    if (eventIndex == _countof(steps) || (eventIndex == 5 && submitted < FirstRunPairs())) return XR_EVENT_UNAVAILABLE;
    if (eventIndex == 5 && (validPairs != FirstRunPairs() || syncs != FirstRunPairs())) return Fail(Order);
    currentState = steps[eventIndex++];
    XrEventDataSessionStateChanged event{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, session, currentState,
        predicted + eventIndex};
    memcpy(out, &event, sizeof(event));
    eventDelivered = eventIndex == 1;
    return XR_SUCCESS;
}
}
EXPORT void __cdecl ProbeFailActionSync() { script::refuseSync = true; }
EXPORT int __cdecl ProbeEnableJitter(unsigned profile) {
    if (script::jitterProfile || script::attached || script::expectCustom || begins || (profile != 1 && profile != 2))
        return 0;
    script::jitterProfile = profile;
    return 1;
}
EXPORT void __cdecl ProbeExpectCustomBindings() { script::expectCustom = true; }
EXPORT const char* __cdecl ProbeSuggestedPath(unsigned row) {
    if (!destroyed || failure || script::suggestions != 2 || row >= 24) return nullptr;
    return script::pathNames[script::observed[row]];
}
EXPORT void __cdecl ProbeFailActionCleanup() { script::refuseDestroy = true; }
EXPORT int __cdecl ProbeReadActions(unsigned* count, unsigned* locations, unsigned* released) {
    *count = script::syncs;
    *locations = script::poses;
    *released = script::removed;
    return destroyed && !failure && script::attached == 1 && script::closed == 1 && begins == 2 && ends == 1;
}

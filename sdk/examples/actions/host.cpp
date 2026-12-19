// Private host bindings for the managed example. No loader, device or runtime.
#include "ActionPublisher.h"

namespace {
constexpr ugevr_action_source origin{42, UGEVR_SOURCE_OPENXR, UGEVR_PROFILE_INDEX};
ugevr::ActionPublisher& host() {
    static ugevr::ActionPublisher publisher(origin);
    return publisher;
}
}

#define EXPORT extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL
EXPORT BeginActions(const ugevr_action_client* client) {
    return client ? host().start(*client) : UGEVR_INVALID;
}
EXPORT StopActions() { return host().stop(); }
EXPORT NextActions(uint32_t event, uint32_t frame) {
    ugevr_actions a{sizeof(ugevr_actions), UGEVR_ACTION_ABI, origin, 3, frame, 5,
                    10000000000LL + frame, event};
    if (event == UGEVR_ACTION_CANCELLED)
        return host().cancel(UGEVR_PHASE_ACTIONS_READY, a).status;
    if (event == UGEVR_ACTION_SAMPLE) {
        a.buttons = UGEVR_BUTTON_SOUTH | UGEVR_BUTTON_START;
        a.move_x = -1;
        a.move_y = 0.25;
        a.look_x = 1;
        a.look_y = -0.5;
        a.trigger = 0.75;
    }
    return host().publish(UGEVR_PHASE_ACTIONS_READY, a).status;
}

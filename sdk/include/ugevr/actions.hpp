#pragma once
#include "actions.h"

namespace ugevr {
inline ugevr_action_client action_client(ugevr_action_source origin, ugevr_on_actions callback,
                                         void* user) noexcept {
    return {sizeof(ugevr_action_client), UGEVR_ACTION_ABI, UGEVR_CAP_ACTIONS,
            UGEVR_PHASE_ACTIONS_READY, UGEVR_THREAD_FRAME_OWNER, origin, callback, user};
}

inline ugevr_status read_actions(const ugevr_action_api* api, ugevr_action_handle handle,
                                 ugevr_actions& out) noexcept {
    out = {};
    if (!api || api->size < sizeof(*api)) return UGEVR_INVALID;
    if (api->version != UGEVR_ACTION_ABI) return UGEVR_VERSION;
    if (!(api->capabilities & UGEVR_CAP_ACTIONS) || !api->read) return UGEVR_UNSUPPORTED;
    if (api->phase != UGEVR_PHASE_ACTIONS_READY) return UGEVR_WRONG_PHASE;
    if (api->thread != UGEVR_THREAD_FRAME_OWNER) return UGEVR_WRONG_THREAD;
    ugevr_actions copy{};
    copy.size = sizeof(copy);
    copy.version = UGEVR_ACTION_ABI;
    const auto status = api->read(handle, &copy);
    if (status == UGEVR_OK) out = copy;
    return status;
}
}

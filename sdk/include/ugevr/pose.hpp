#pragma once
#include "pose.h"

namespace ugevr {
inline ugevr_pose_client pose_client(ugevr_on_pose callback, void* user) noexcept {
    return {sizeof(ugevr_pose_client), UGEVR_POSE_ABI, UGEVR_CAP_HEAD_POSE,
            UGEVR_PHASE_POSE_READY, UGEVR_THREAD_FRAME_OWNER, callback, user};
}

inline ugevr_status read_pose(const ugevr_pose_api* api, ugevr_pose_handle handle,
                              ugevr_pose& out) noexcept {
    if (!api || api->size < sizeof(*api)) return UGEVR_INVALID;
    if (api->version != UGEVR_POSE_ABI) return UGEVR_VERSION;
    if (!(api->capabilities & UGEVR_CAP_HEAD_POSE) || !api->read) return UGEVR_UNSUPPORTED;
    if (api->phase != UGEVR_PHASE_POSE_READY) return UGEVR_WRONG_PHASE;
    if (api->thread != UGEVR_THREAD_FRAME_OWNER) return UGEVR_WRONG_THREAD;
    ugevr_pose copy{};
    copy.size = sizeof(copy);
    copy.version = UGEVR_POSE_ABI;
    const auto result = api->read(handle, &copy);
    if (result == UGEVR_OK) out = copy;
    return result;
}
}

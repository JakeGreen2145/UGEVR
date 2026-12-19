#include "fixture.h"

static int32_t UGEVR_CALL ready(void* context, const ugevr_pose_api* api, ugevr_pose_handle handle) {
    fixture_receipt* receipt = (fixture_receipt*)context;
    ugevr_pose pose = {0};
    pose.size = sizeof pose;
    pose.version = UGEVR_POSE_ABI;
    if (api->phase != UGEVR_PHASE_POSE_READY || api->thread != UGEVR_THREAD_FRAME_OWNER ||
        api->read(handle, &pose) != UGEVR_OK) return 1;
    if (pose.frame == 2 && receipt->request_stop(receipt->owner) != UGEVR_BUSY) return 2;
    /* The module and borrow must still be live after the nested stop request. */
    if (api->read(handle, &pose) != UGEVR_OK) return 3;
    ++receipt->ready;
    receipt->last_frame = pose.frame;
    return 0;
}

__declspec(dllexport) ugevr_status UGEVR_CALL QueryPoseFixture(uint32_t version,
    fixture_receipt* receipt, ugevr_pose_client* out) {
    ugevr_pose_client client = {0};
    if (version != UGEVR_POSE_ABI) return UGEVR_VERSION;
    if (!receipt || !receipt->request_stop || !out || out->size < sizeof client) return UGEVR_INVALID;
    client.size = sizeof client;
    client.version = version;
    client.phase = UGEVR_PHASE_POSE_READY;
    client.thread = UGEVR_THREAD_FRAME_OWNER;
    client.required_capabilities = UGEVR_CAP_HEAD_POSE;
    client.on_pose = ready;
    client.user = receipt;
    *out = client;
    return UGEVR_OK;
}

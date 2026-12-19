#include "client.h"

static int32_t UGEVR_CALL observe(void* context, const ugevr_pose_api* pose, ugevr_pose_handle handle) {
    device_sample* sample = (device_sample*)context;
    ugevr_pose head = {0};
    ugevr_device_identity next = {0};
    head.size = sizeof head;
    head.version = UGEVR_POSE_ABI;
    next.size = sizeof next;
    next.version = UGEVR_DEVICE_ABI;
    if (sample->deliveries) {
        if (sample->api->read(sample->previous, &next) != UGEVR_EXPIRED || next.device_id) return 1;
        ++sample->expired;
    }
    if (pose->read(handle, &head) != UGEVR_OK ||
        sample->api->read(handle, &next) != UGEVR_OK ||
        next.generation != head.generation || next.frame != head.frame ||
        !next.session_id || !next.device_id) return 2;
    sample->copy = next;
    sample->previous = handle;
    ++sample->deliveries;
    return 0;
}

ugevr_pose_client subscribe_device(device_sample* sample, const ugevr_device_api* api) {
    ugevr_pose_client client = {0};
    if (!sample || !api || api->size < sizeof *api || api->version != UGEVR_DEVICE_ABI ||
        !api->read) return client;
    sample->api = api;
    client.size = sizeof client;
    client.version = UGEVR_POSE_ABI;
    client.required_capabilities = UGEVR_CAP_HEAD_POSE;
    client.phase = UGEVR_PHASE_POSE_READY;
    client.thread = UGEVR_THREAD_FRAME_OWNER;
    client.on_pose = observe;
    client.user = sample;
    return client;
}

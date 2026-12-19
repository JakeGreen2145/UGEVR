#include "client.h"
#include <assert.h>

static int32_t UGEVR_CALL observe(void* user, const ugevr_pose_api* api, ugevr_pose_handle handle) {
    sample_state* state = (sample_state*)user;
    ugevr_pose pose = {0};
    ugevr_pose_handle altered = handle;
    struct { ugevr_pose value; uint64_t tail; } extended = {0};
    assert(api && api->size >= sizeof(*api) && api->version == UGEVR_POSE_ABI);
    assert(api->capabilities == UGEVR_CAP_HEAD_POSE && api->read);
    assert(api->thread == UGEVR_THREAD_FRAME_OWNER && api->phase == UGEVR_PHASE_POSE_READY);
    assert(api->read(handle, &pose) == UGEVR_INVALID);
    pose.size = sizeof(pose);
    assert(api->read(handle, &pose) == UGEVR_VERSION);
    pose.version = UGEVR_POSE_ABI;
    if (state->calls) {
        assert(state->previous.lease != handle.lease);
        assert(api->read(state->previous, &pose) == UGEVR_EXPIRED);
    }
    ++altered.generation;
    assert(api->read(altered, &pose) == UGEVR_EXPIRED);
    assert(pose.frame == 0);
    if (api->read(handle, &pose) != UGEVR_OK) return 1;
    assert(pose.generation == handle.generation);
    extended.value.size = sizeof(extended);
    extended.value.version = UGEVR_POSE_ABI;
    extended.tail = UINT64_MAX;
    assert(api->read(handle, &extended.value) == UGEVR_OK);
    assert(extended.tail == UINT64_MAX && extended.value.frame == pose.frame);
    state->last = pose;
    state->previous = handle;
    state->api = api;
    ++state->calls;
    return state->result;
}

ugevr_pose_client sample_client(sample_state* state) {
    ugevr_pose_client client = {sizeof(client), UGEVR_POSE_ABI, UGEVR_CAP_HEAD_POSE,
                                UGEVR_PHASE_POSE_READY, UGEVR_THREAD_FRAME_OWNER, observe, state};
    return client;
}

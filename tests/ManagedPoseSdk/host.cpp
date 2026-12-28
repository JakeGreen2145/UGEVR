#include "PosePublisher.h"

// Test-only bindings. One publisher constructed on the first caller's thread.
static ugevr::PosePublisher& publisher() {
    static ugevr::PosePublisher instance;
    return instance;
}

extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL Start(const ugevr_pose_client* client) {
    return publisher().start(*client);
}

extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL Stop() {
    return publisher().stop();
}

extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL Publish(
    uint64_t generation, uint64_t frame, int32_t* code, int32_t* threw) {
    const auto report = publisher().publish(UGEVR_PHASE_POSE_READY, generation, frame,
                                            {1.25, -2.5, 3.75, 0.1, -0.2, 0.3, 0.9273618495495703});
    *code = report.client_code;
    *threw = report.threw ? 1 : 0;
    return report.status;
}

// Simulate a host reporting success with the wrong snapshot header or generation.
static ugevr_status UGEVR_CALL malformed(ugevr_pose_handle h, ugevr_pose* out) {
    out->generation = h.generation;
    out->frame = 42;
    if (h.lease == 1) --out->size;
    if (h.lease == 2) ++out->version;
    if (h.lease == 3) ++out->generation;
    return UGEVR_OK;
}

extern "C" __declspec(dllexport) int32_t UGEVR_CALL Malformed(const ugevr_pose_client* client, uint64_t fault) {
    const ugevr_pose_api api{sizeof(api), UGEVR_POSE_ABI, UGEVR_CAP_HEAD_POSE,
                             UGEVR_PHASE_POSE_READY, UGEVR_THREAD_FRAME_OWNER, malformed};
    return client->on_pose(client->user, &api, {fault, 7, 1});
}

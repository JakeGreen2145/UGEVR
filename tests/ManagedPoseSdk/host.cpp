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

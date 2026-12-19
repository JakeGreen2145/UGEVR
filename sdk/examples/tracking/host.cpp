// Private controlled head publisher. Both grips come from the cooperating
// frame owner, never from an additional runtime or device enumeration.
#include "PosePublisher.h"
namespace {
ugevr::PosePublisher& host() {
    static ugevr::PosePublisher publisher;
    return publisher;
}
}
#define EXPORT extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL
EXPORT Begin(const ugevr_pose_client* client) { return host().start(*client); }
EXPORT End() { return host().stop(); }
EXPORT Head(uint64_t generation, uint64_t frame, double x) {
    constexpr double half = 0.7071067811865476;
    return host().publish(UGEVR_PHASE_POSE_READY, generation, frame, {x, 2, 3, 0, half, 0, half}).status;
}

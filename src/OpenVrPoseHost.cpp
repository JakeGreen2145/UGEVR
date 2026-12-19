#include "PosePublisher.h"
#include <new>

// Private injector bindings. The managed frame owner retains the only pointer.
extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL CreatePosePublisher(
    const ugevr_pose_client* client, ugevr::PosePublisher** result) noexcept {
    if (!client || !result) return UGEVR_INVALID;
    *result = nullptr;
    auto* publisher = new (std::nothrow) ugevr::PosePublisher;
    if (!publisher) return UGEVR_EXHAUSTED;
    auto status = publisher->start(*client);
    if (status == UGEVR_OK) *result = publisher;
    else delete publisher;
    return status;
}

extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL PublishTrackingHead(
    ugevr::PosePublisher* publisher, uint64_t generation, uint64_t frame,
    const ugevr::HeadPose* head, int32_t* code, int64_t* elapsed) noexcept {
    if (!publisher || !head || !code || !elapsed) return UGEVR_INVALID;
    auto report = publisher->publish(UGEVR_PHASE_POSE_READY, generation, frame, *head);
    *code = report.client_code;
    *elapsed = report.elapsed_ns;
    return report.status;
}

extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL DestroyPosePublisher(
    ugevr::PosePublisher* publisher) noexcept {
    if (!publisher) return UGEVR_INVALID;
    const auto status = publisher->stop();
    if (status == UGEVR_OK) delete publisher;
    return status;
}

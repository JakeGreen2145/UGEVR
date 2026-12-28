#pragma once
#include "FrameSubscription.h"

namespace ugevr {
struct HeadPose {
    double x, y, z, qx, qy, qz, qw;
};

// Construct, dispatch, stop and destroy on the frame owner. One explicit client.
class PosePublisher final {
public:
    PosePublisher() noexcept = default;
    PosePublisher(const PosePublisher&) = delete;
    PosePublisher& operator=(const PosePublisher&) = delete;
    ugevr_status start(const ugevr_pose_client& client) noexcept;
    CallbackReport publish(uint32_t phase, uint64_t generation, uint64_t frame,
                           HeadPose head) noexcept;
    ugevr_status stop() noexcept;

private:
    detail::FrameSubscription<ugevr_pose, ugevr_pose_client, &ugevr_pose_client::on_pose> subscription_;
    uint64_t generation_ = 0, frame_ = 0;
};
}

#pragma once
#include <ugevr/pose.h>

namespace ugevr {
struct HeadPose {
    double x, y, z, qx, qy, qz, qw;
};

struct CallbackReport {
    ugevr_status status;
    int32_t client_code;
    uint64_t generation, frame;
    int64_t elapsed_ns;
    bool threw;
};

// Construct, dispatch, stop and destroy on the frame owner. One explicit client.
class PosePublisher final {
public:
    PosePublisher() noexcept;
    PosePublisher(const PosePublisher&) = delete;
    PosePublisher& operator=(const PosePublisher&) = delete;
    ugevr_status start(const ugevr_pose_client& client) noexcept;
    CallbackReport publish(uint32_t phase, uint64_t generation, uint64_t frame,
                           HeadPose head) noexcept;
    ugevr_status stop() noexcept;

private:
    const uint64_t owner_;
    ugevr_pose_client client_{};
    uint64_t generation_ = 0, frame_ = 0;
    bool dispatching_ = false;
};
}

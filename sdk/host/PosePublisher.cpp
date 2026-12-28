#include "PosePublisher.h"
#include <cmath>

namespace {
extern "C" ugevr_status UGEVR_CALL read_head(ugevr_pose_handle h, ugevr_pose* out) noexcept {
    if (!out || out->size < sizeof(*out)) return UGEVR_INVALID;
    if (out->version != UGEVR_POSE_ABI) return UGEVR_VERSION;
    return ugevr::detail::Borrow<ugevr_pose>::read(h, out);
}

constexpr ugevr_pose_api api{sizeof(ugevr_pose_api), UGEVR_POSE_ABI, UGEVR_CAP_HEAD_POSE,
                             UGEVR_PHASE_POSE_READY, UGEVR_THREAD_FRAME_OWNER, read_head};
}

namespace ugevr {
ugevr_status PosePublisher::start(const ugevr_pose_client& client) noexcept {
    const auto status = subscription_.validate(client, api, true);
    if (status == UGEVR_OK) subscription_.attach(client);
    return status;
}

ugevr_status PosePublisher::stop() noexcept { return subscription_.stop(); }

CallbackReport PosePublisher::publish(uint32_t phase, uint64_t generation, uint64_t frame,
                                      HeadPose p) noexcept {
    const auto status = subscription_.check(phase, api.phase);
    if (status != UGEVR_OK) return {status};
    if (!generation || !frame) return {UGEVR_INVALID};
    if (generation < generation_ || (generation == generation_ && frame <= frame_))
        return {UGEVR_EXPIRED};
    const double norm2 = p.qx*p.qx + p.qy*p.qy + p.qz*p.qz + p.qw*p.qw;
    if (!std::isfinite(p.x) || !std::isfinite(p.y) || !std::isfinite(p.z) ||
        !std::isfinite(norm2) || std::abs(norm2 - 1) > 1e-6) return {UGEVR_INVALID};

    const ugevr_pose snapshot{sizeof(ugevr_pose), api.version, generation, frame,
                               p.x, p.y, p.z, p.qx, p.qy, p.qz, p.qw};
    const auto result = subscription_.deliver(api, snapshot);
    if (result.status != UGEVR_EXHAUSTED) {
        generation_ = generation;
        frame_ = frame;
    }
    return result;
}
}

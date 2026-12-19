#include "PosePublisher.h"
#include <atomic>
#include <chrono>
#include <cmath>

namespace {
// Never wrap or recycle identities, even across publisher reconstruction.
uint64_t next_id() noexcept {
    static std::atomic<uint64_t> last{0};
    auto id = last.load(std::memory_order_relaxed);
    while (id != UINT64_MAX) {
        if (last.compare_exchange_weak(id, id + 1, std::memory_order_relaxed)) return id + 1;
    }
    return 0;
}

thread_local const uint64_t thread_id = next_id();
thread_local const ugevr_pose* current = nullptr;
thread_local uint64_t lease = 0;

extern "C" ugevr_status UGEVR_CALL read_head(ugevr_pose_handle h, ugevr_pose* out) noexcept {
    if (!out || out->size < sizeof(*out)) return UGEVR_INVALID;
    if (out->version != UGEVR_POSE_ABI) return UGEVR_VERSION;
    if (h.owner != thread_id) return UGEVR_WRONG_THREAD;
    if (!current || h.lease != lease || h.generation != current->generation) return UGEVR_EXPIRED;
    *out = *current;
    return UGEVR_OK;
}

constexpr ugevr_pose_api api{sizeof(ugevr_pose_api), UGEVR_POSE_ABI, UGEVR_CAP_HEAD_POSE,
                             UGEVR_PHASE_POSE_READY, UGEVR_THREAD_FRAME_OWNER, read_head};
}

namespace ugevr {
PosePublisher::PosePublisher() noexcept : owner_(thread_id) {}

ugevr_status PosePublisher::start(const ugevr_pose_client& client) noexcept {
    if (!owner_) return UGEVR_EXHAUSTED;
    if (owner_ != thread_id) return UGEVR_WRONG_THREAD;
    if (client_.on_pose) return UGEVR_BUSY;
    if (client.size < sizeof(client)) return UGEVR_INVALID;
    if (client.version != api.version) return UGEVR_VERSION;
    if (client.required_capabilities & ~api.capabilities) return UGEVR_UNSUPPORTED;
    if (client.phase != api.phase) return UGEVR_WRONG_PHASE;
    if (client.thread != api.thread) return UGEVR_WRONG_THREAD;
    if (!client.on_pose) return UGEVR_INVALID;
    client_ = client;
    return UGEVR_OK;
}

ugevr_status PosePublisher::stop() noexcept {
    if (owner_ != thread_id) return UGEVR_WRONG_THREAD;
    if (dispatching_) return UGEVR_BUSY;
    client_ = {};
    return UGEVR_OK;
}

CallbackReport PosePublisher::publish(uint32_t phase, uint64_t generation, uint64_t frame,
                                      HeadPose p) noexcept {
    if (owner_ != thread_id) return {UGEVR_WRONG_THREAD};
    if (!client_.on_pose) return {UGEVR_STOPPED};
    if (current) return {UGEVR_BUSY};
    if (phase != api.phase) return {UGEVR_WRONG_PHASE};
    if (!generation || !frame) return {UGEVR_INVALID};
    if (generation < generation_ || (generation == generation_ && frame <= frame_))
        return {UGEVR_EXPIRED};
    const double norm2 = p.qx*p.qx + p.qy*p.qy + p.qz*p.qz + p.qw*p.qw;
    if (!std::isfinite(p.x) || !std::isfinite(p.y) || !std::isfinite(p.z) ||
        !std::isfinite(norm2) || std::abs(norm2 - 1) > 1e-6) return {UGEVR_INVALID};

    lease = next_id();
    if (!lease) return {UGEVR_EXHAUSTED};
    generation_ = generation;
    frame_ = frame;
    const ugevr_pose snapshot{sizeof(ugevr_pose), api.version, generation, frame,
                               p.x, p.y, p.z, p.qx, p.qy, p.qz, p.qw};
    CallbackReport result{UGEVR_OK, 0, generation, frame};
    using namespace std::chrono;
    dispatching_ = true;
    current = &snapshot;
    const auto begin = steady_clock::now();
    try {
        result.client_code = client_.on_pose(client_.user, &api, {lease, generation, owner_});
    } catch (...) {
        result.threw = true;
    }
    current = nullptr;
    dispatching_ = false;
    result.elapsed_ns = duration_cast<nanoseconds>(steady_clock::now() - begin).count();
    if (result.threw || result.client_code) {
        result.status = UGEVR_CALLBACK_FAILED;
        stop();
    }
    return result;
}
}

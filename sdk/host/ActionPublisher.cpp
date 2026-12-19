#include "ActionPublisher.h"
#include <atomic>
#include <chrono>
#include <cmath>

namespace {
uint64_t next_id() noexcept {
    static std::atomic<uint64_t> last{0};
    auto id = last.load(std::memory_order_relaxed);
    while (id != UINT64_MAX) {
        if (last.compare_exchange_weak(id, id + 1, std::memory_order_relaxed)) return id + 1;
    }
    return 0;
}

thread_local const uint64_t thread_id = next_id();
thread_local const ugevr_actions* current = nullptr;
thread_local uint64_t lease = 0;

extern "C" ugevr_status UGEVR_CALL read_actions(ugevr_action_handle h, ugevr_actions* out) noexcept {
    if (!out || out->size < sizeof(*out)) return UGEVR_INVALID;
    if (out->version != UGEVR_ACTION_ABI) return UGEVR_VERSION;
    *out = {};
    out->size = sizeof(*out);
    out->version = UGEVR_ACTION_ABI;
    if (h.owner != thread_id) return UGEVR_WRONG_THREAD;
    if (!current || h.lease != lease || h.generation != current->generation) return UGEVR_EXPIRED;
    *out = *current;
    return UGEVR_OK;
}

constexpr ugevr_action_api api{sizeof(ugevr_action_api), UGEVR_ACTION_ABI, UGEVR_CAP_ACTIONS,
                               UGEVR_PHASE_ACTIONS_READY, UGEVR_THREAD_FRAME_OWNER, read_actions};

bool matches(ugevr_action_source a, ugevr_action_source b) noexcept {
    return a.binding == b.binding && a.source == b.source && a.profile == b.profile;
}
}

namespace ugevr {
ActionPublisher::ActionPublisher(ugevr_action_source origin) noexcept : owner_(thread_id), origin_(origin) {}

ugevr_status ActionPublisher::start(const ugevr_action_client& client) noexcept {
    if (!owner_) return UGEVR_EXHAUSTED;
    if (owner_ != thread_id) return UGEVR_WRONG_THREAD;
    if (client_.on_actions) return UGEVR_BUSY;
    if (client.size < sizeof(client)) return UGEVR_INVALID;
    if (client.version != api.version) return UGEVR_VERSION;
    if (client.required_capabilities != api.capabilities) return UGEVR_UNSUPPORTED;
    if (client.phase != api.phase) return UGEVR_WRONG_PHASE;
    if (client.thread != api.thread) return UGEVR_WRONG_THREAD;
    if (!client.on_actions || !origin_.binding) return UGEVR_INVALID;
    if (origin_.source != UGEVR_SOURCE_OPENXR ||
        (origin_.profile != UGEVR_PROFILE_TOUCH && origin_.profile != UGEVR_PROFILE_INDEX) ||
        !matches(client.origin, origin_)) return UGEVR_UNSUPPORTED;
    client_ = client;
    return UGEVR_OK;
}

ugevr_status ActionPublisher::stop() noexcept {
    if (owner_ != thread_id) return UGEVR_WRONG_THREAD;
    if (dispatching_) return UGEVR_BUSY;
    client_ = {};
    active_ = false;
    return UGEVR_OK;
}

ugevr_status ActionPublisher::check(uint32_t phase, ugevr_action_source origin) const noexcept {
    if (owner_ != thread_id) return UGEVR_WRONG_THREAD;
    if (!client_.on_actions) return UGEVR_STOPPED;
    if (current) return UGEVR_BUSY;
    if (phase != api.phase) return UGEVR_WRONG_PHASE;
    if (!matches(origin, origin_)) return UGEVR_UNSUPPORTED;
    return UGEVR_OK;
}

CallbackReport ActionPublisher::publish(uint32_t phase, ugevr_actions a) noexcept {
    const auto status = check(phase, a.origin);
    if (status != UGEVR_OK) return {status};
    if (a.size != sizeof(a) || !a.generation || !a.frame || a.display_time <= 0) return {UGEVR_INVALID};
    if (a.version != api.version) return {UGEVR_VERSION};
    if (a.generation < identity_.generation || a.epoch < identity_.epoch ||
        (a.generation == identity_.generation &&
         (a.frame <= identity_.frame || a.display_time <= identity_.display_time))) return {UGEVR_EXPIRED};
    if (active_) {
        if (a.event_kind != UGEVR_ACTION_SAMPLE || a.generation != identity_.generation ||
            a.epoch != identity_.epoch) return {UGEVR_EXPIRED};
    } else {
        if (a.event_kind != UGEVR_ACTION_ADMITTED) return {UGEVR_EXPIRED};
        if (a.buttons || a.move_x != 0 || a.move_y != 0 || a.look_x != 0 || a.look_y != 0 ||
            a.trigger != 0) return {UGEVR_INVALID};
    }
    constexpr auto buttons = UGEVR_BUTTON_WEST | UGEVR_BUTTON_SOUTH | UGEVR_BUTTON_EAST | UGEVR_BUTTON_START;
    if ((a.buttons & ~buttons) || !(std::abs(a.move_x) <= 1 && std::abs(a.move_y) <= 1 &&
        std::abs(a.look_x) <= 1 && std::abs(a.look_y) <= 1 && a.trigger >= 0 && a.trigger <= 1))
        return {UGEVR_INVALID};

    identity_ = {};
    identity_.size = sizeof(identity_);
    identity_.version = api.version;
    identity_.origin = origin_;
    identity_.generation = a.generation;
    identity_.frame = a.frame;
    identity_.epoch = a.epoch;
    identity_.display_time = a.display_time;
    identity_.event_kind = UGEVR_ACTION_CANCELLED;
    active_ = true;
    return deliver(a);
}

CallbackReport ActionPublisher::cancel(uint32_t phase, const ugevr_actions& last) noexcept {
    const auto status = check(phase, last.origin);
    if (status != UGEVR_OK) return {status};
    if (last.size != sizeof(last)) return {UGEVR_INVALID};
    if (last.version != api.version) return {UGEVR_VERSION};
    if (!active_ || last.generation != identity_.generation || last.frame != identity_.frame ||
        last.epoch != identity_.epoch || last.display_time != identity_.display_time) return {UGEVR_EXPIRED};
    active_ = false;
    return deliver(identity_);
}

CallbackReport ActionPublisher::deliver(const ugevr_actions& snapshot) noexcept {
    lease = next_id();
    if (!lease) {
        stop();
        return {UGEVR_EXHAUSTED};
    }
    CallbackReport result{UGEVR_OK, 0, snapshot.generation, snapshot.frame};
    using namespace std::chrono;
    dispatching_ = true;
    current = &snapshot;
    const auto begin = steady_clock::now();
    try {
        result.client_code = client_.on_actions(client_.user, &api, {lease, snapshot.generation, owner_});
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

#include "ActionPublisher.h"
#include <cmath>

namespace {
extern "C" ugevr_status UGEVR_CALL read_actions(ugevr_action_handle h, ugevr_actions* out) noexcept {
    if (!out || out->size < sizeof(*out)) return UGEVR_INVALID;
    if (out->version != UGEVR_ACTION_ABI) return UGEVR_VERSION;
    *out = {};
    out->size = sizeof(*out);
    out->version = UGEVR_ACTION_ABI;
    return ugevr::detail::Borrow<ugevr_actions>::read(h, out);
}

constexpr ugevr_action_api api{sizeof(ugevr_action_api), UGEVR_ACTION_ABI, UGEVR_CAP_ACTIONS,
                               UGEVR_PHASE_ACTIONS_READY, UGEVR_THREAD_FRAME_OWNER, read_actions};

bool matches(ugevr_action_source a, ugevr_action_source b) noexcept {
    return a.binding == b.binding && a.source == b.source && a.profile == b.profile;
}
}

namespace ugevr {
ActionPublisher::ActionPublisher(ugevr_action_source origin) noexcept : origin_(origin) {}

ugevr_status ActionPublisher::start(const ugevr_action_client& client) noexcept {
    const auto status = subscription_.validate(client, api, false);
    if (status != UGEVR_OK) return status;
    if (!origin_.binding) return UGEVR_INVALID;
    if (origin_.source != UGEVR_SOURCE_OPENXR ||
        (origin_.profile != UGEVR_PROFILE_TOUCH && origin_.profile != UGEVR_PROFILE_INDEX) ||
        !matches(client.origin, origin_)) return UGEVR_UNSUPPORTED;
    subscription_.attach(client);
    return UGEVR_OK;
}

ugevr_status ActionPublisher::stop() noexcept {
    const auto status = subscription_.stop();
    if (status == UGEVR_OK) active_ = false;
    return status;
}

ugevr_status ActionPublisher::check(uint32_t phase, ugevr_action_source origin) const noexcept {
    const auto status = subscription_.check(phase, api.phase);
    if (status != UGEVR_OK) return status;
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
    const auto result = subscription_.deliver(api, snapshot);
    if (result.status != UGEVR_OK) stop();
    return result;
}
}

#pragma once
#include <ugevr/actions.h>
#include "PosePublisher.h" // CallbackReport

namespace ugevr {
// One frame-owner mirror per explicit local recipient. Only mirror committed events.
class ActionPublisher final {
public:
    explicit ActionPublisher(ugevr_action_source origin) noexcept;
    ActionPublisher(const ActionPublisher&) = delete;
    ActionPublisher& operator=(const ActionPublisher&) = delete;
    ugevr_status start(const ugevr_action_client& client) noexcept;
    CallbackReport publish(uint32_t phase, ugevr_actions accepted) noexcept;
    CallbackReport cancel(uint32_t phase, const ugevr_actions& last) noexcept;
    ugevr_status stop() noexcept;

private:
    ugevr_status check(uint32_t phase, ugevr_action_source origin) const noexcept;
    CallbackReport deliver(const ugevr_actions& snapshot) noexcept;
    const uint64_t owner_;
    const ugevr_action_source origin_;
    ugevr_action_client client_{};
    ugevr_actions identity_{}; // high water and cancellation identity, never controls
    bool active_ = false, dispatching_ = false;
};
}

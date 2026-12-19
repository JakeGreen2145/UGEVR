// Explicit private host bindings. One recipient at a time on this frame owner.
#include "ActionPublisher.h"
#include <memory>

namespace {
thread_local std::unique_ptr<ugevr::ActionPublisher> host;
thread_local uint64_t last_binding = 0;
}

#define EXPORT extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL
EXPORT BeginLocal(const ugevr_action_client* client) {
    if (!client || client->size < sizeof(*client)) return UGEVR_INVALID;
    if (host) return UGEVR_BUSY;
    if (client->origin.binding <= last_binding) return UGEVR_EXPIRED;
    auto next = std::unique_ptr<ugevr::ActionPublisher>(new (std::nothrow) ugevr::ActionPublisher(client->origin));
    if (!next) return UGEVR_EXHAUSTED;
    const auto result = next->start(*client);
    if (result == UGEVR_OK) {
        last_binding = client->origin.binding;
        host = std::move(next);
    }
    return result;
}

EXPORT PublishLocal(const ugevr_actions* value) {
    if (!host) return UGEVR_STOPPED;
    if (!value || value->size != sizeof(*value)) return UGEVR_INVALID;
    const auto result = value->event_kind == UGEVR_ACTION_CANCELLED
        ? host->cancel(UGEVR_PHASE_ACTIONS_READY, *value)
        : host->publish(UGEVR_PHASE_ACTIONS_READY, *value);
    // Callback failure unregisters inside ActionPublisher and releases the managed root.
    if (result.status == UGEVR_CALLBACK_FAILED) host.reset();
    return result.status;
}

EXPORT EndLocal() {
    if (!host) return UGEVR_OK;
    const auto result = host->stop();
    if (result == UGEVR_OK) host.reset();
    return result;
}

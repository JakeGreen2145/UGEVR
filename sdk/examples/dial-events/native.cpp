#include <ugevr/pose.h>
#include <thread>

namespace {
struct Capture {
    uint32_t size, version;
    uint64_t subscription;
    int32_t call, level;
};
static_assert(sizeof(Capture) == 24);
using Reply = int32_t (UGEVR_CALL *)(uint64_t subscription, int32_t call, int32_t percent);

// Single resident fixture. Only the original owner can change registration.
bool owner() {
    static const auto thread = std::this_thread::get_id();
    return std::this_thread::get_id() == thread;
}
uint64_t serial = 0, active = 0;
int32_t last = 0, deliveries = 0;
bool dispatching = false;
}

#define EXPORT extern "C" __declspec(dllexport) ugevr_status UGEVR_CALL
EXPORT BeginDial(uint64_t* ticket) {
    if (!owner()) return UGEVR_WRONG_THREAD;
    if (!ticket) return UGEVR_INVALID;
    if (active) return UGEVR_BUSY;
    if (serial == UINT64_MAX) return UGEVR_EXHAUSTED;
    last = 0;
    active = ++serial;
    *ticket = active;
    return UGEVR_OK;
}

EXPORT EndDial(uint64_t ticket) {
    if (!owner()) return UGEVR_WRONG_THREAD;
    if (!active || ticket != active) return UGEVR_EXPIRED;
    if (dispatching) return UGEVR_BUSY;
    active = 0;
    return UGEVR_OK;
}

// Both pointers are borrowed only for this call. No cached managed delegate.
EXPORT Captured(const Capture* value, Reply reply) {
    if (!owner()) return UGEVR_WRONG_THREAD;
    if (dispatching) return UGEVR_BUSY;
    if (!value || value->size != sizeof(Capture) || !reply) return UGEVR_INVALID;
    if (value->version != 1) return UGEVR_VERSION;
    if (!active || value->subscription != active || value->call <= last) return UGEVR_EXPIRED;
    if (value->level < 0 || value->level > 100) return UGEVR_INVALID;
    last = value->call;
    ++deliveries;
    dispatching = true;
    const auto result = reply(active, last, value->level);
    dispatching = false;
    return result == 0 ? UGEVR_OK : UGEVR_CALLBACK_FAILED;
}

extern "C" __declspec(dllexport) int32_t UGEVR_CALL DeliveryCount() {
    return owner() ? deliveries : -1;
}

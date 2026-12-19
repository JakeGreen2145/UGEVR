#include "ActionPublisher.h"
#include <ugevr/actions.hpp>
#include <cassert>
#include <cstdio>
#include <limits>
#include <thread>

extern "C" ugevr_action_client c_client(ugevr_actions*);
extern "C" void check_expired();

constexpr ugevr_action_source origin{42, UGEVR_SOURCE_OPENXR, UGEVR_PROFILE_INDEX};
constexpr auto ready = UGEVR_PHASE_ACTIONS_READY;

static int32_t UGEVR_CALL observe(void* user, const ugevr_action_api* api, ugevr_action_handle h) {
    auto& host = *static_cast<ugevr::ActionPublisher*>(user);
    ugevr_actions copy{};
    assert(ugevr::read_actions(api, h, copy) == UGEVR_OK && copy.origin.binding == 42);
    assert(copy.event_kind == UGEVR_ACTION_ADMITTED && copy.frame == 2);
    assert(host.stop() == UGEVR_BUSY && host.cancel(ready, copy).status == UGEVR_BUSY);
    auto wrong = *api;
    wrong.phase = UGEVR_PHASE_POSE_READY;
    assert(ugevr::read_actions(&wrong, h, copy) == UGEVR_WRONG_PHASE && !copy.frame);
    std::thread other([&] {
        assert(ugevr::read_actions(api, h, copy) == UGEVR_WRONG_THREAD);
        assert(host.stop() == UGEVR_WRONG_THREAD);
        assert(host.publish(ready, {}).status == UGEVR_WRONG_THREAD);
    });
    other.join();
    ++h.generation;
    assert(ugevr::read_actions(api, h, copy) == UGEVR_EXPIRED);
    return 27;
}

int main() {
    ugevr::ActionPublisher host(origin);
    ugevr_actions received{};
    auto client = c_client(&received);
    ugevr_actions a{sizeof(ugevr_actions), UGEVR_ACTION_ABI, origin, 1, 1, 0, 10, UGEVR_ACTION_ADMITTED};
    assert(host.publish(ready, a).status == UGEVR_STOPPED);
    auto bad = client;
    bad.size--;
    assert(host.start(bad) == UGEVR_INVALID);
    bad = client; bad.version++;
    assert(host.start(bad) == UGEVR_VERSION);
    bad = client; bad.required_capabilities |= UGEVR_CAP_HEAD_POSE;
    assert(host.start(bad) == UGEVR_UNSUPPORTED);
    bad = client; bad.phase = UGEVR_PHASE_POSE_READY;
    assert(host.start(bad) == UGEVR_WRONG_PHASE);
    bad = client; bad.thread++;
    assert(host.start(bad) == UGEVR_WRONG_THREAD);
    bad = client; bad.origin.binding++;
    assert(host.start(bad) == UGEVR_UNSUPPORTED);
    assert(host.start(client) == UGEVR_OK && host.start(client) == UGEVR_BUSY);
    assert(host.publish(0, a).status == UGEVR_WRONG_PHASE);
    a.trigger = 1;
    assert(host.publish(ready, a).status == UGEVR_INVALID);
    a.trigger = 0;
    assert(host.publish(ready, a).status == UGEVR_OK && received.frame == 1);
    a.event_kind = UGEVR_ACTION_SAMPLE;
    assert(host.publish(ready, a).status == UGEVR_EXPIRED);
    a.frame++;
    assert(host.publish(ready, a).status == UGEVR_EXPIRED);
    a.display_time++;
    a.look_x = std::numeric_limits<double>::quiet_NaN();
    assert(host.publish(ready, a).status == UGEVR_INVALID);
    a.look_x = -1;
    a.buttons = 16;
    assert(host.publish(ready, a).status == UGEVR_INVALID);
    a.buttons = UGEVR_BUTTON_WEST | UGEVR_BUTTON_EAST;
    a.origin.profile = UGEVR_PROFILE_TOUCH;
    assert(host.publish(ready, a).status == UGEVR_UNSUPPORTED);
    a.origin = origin;
    assert(host.publish(ready, a).status == UGEVR_OK);
    assert(received.look_x == -1 && received.buttons == a.buttons);
    check_expired();
    auto stale = received;
    stale.origin = bad.origin;
    assert(host.cancel(ready, stale).status == UGEVR_UNSUPPORTED);
    stale = received;
    stale.frame--;
    assert(host.cancel(ready, stale).status == UGEVR_EXPIRED);
    const auto last = received;
    a.frame++; a.display_time++; a.epoch++;
    assert(host.publish(ready, a).status == UGEVR_EXPIRED);
    assert(host.cancel(ready, last).status == UGEVR_OK);
    assert(received.event_kind == UGEVR_ACTION_CANCELLED && !received.buttons && !received.look_x);
    assert(received.frame == 2 && received.display_time == 11 && !received.epoch && received.origin.binding == 42);
    assert(host.cancel(ready, last).status == UGEVR_EXPIRED);
    assert(host.publish(ready, a).status == UGEVR_EXPIRED);
    a = {sizeof(a), UGEVR_ACTION_ABI, origin, 2, 1, 1, 20, UGEVR_ACTION_ADMITTED};
    assert(host.publish(ready, a).status == UGEVR_OK && received.generation == 2);
    assert(host.cancel(ready, last).status == UGEVR_EXPIRED);
    assert(host.stop() == UGEVR_OK);
    check_expired();
    assert(host.start(ugevr::action_client(origin, observe, &host)) == UGEVR_OK);
    assert(host.publish(ready, a).status == UGEVR_EXPIRED);
    a.frame++; a.display_time++;
    auto failure = host.publish(ready, a);
    assert(failure.status == UGEVR_CALLBACK_FAILED && failure.client_code == 27);
    assert(host.publish(ready, a).status == UGEVR_STOPPED);
    std::puts("Independent action C and C++ checks passed");
}

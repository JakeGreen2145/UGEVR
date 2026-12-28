#include "client.h"
#include <ugevr/pose.hpp>
#include "PosePublisher.h"
#include "ActionPublisher.h"
#include <ugevr/actions.hpp>
#include <cassert>
#include <cstdio>
#include <thread>
#include <limits>

using namespace ugevr;
constexpr auto ready = UGEVR_PHASE_POSE_READY;
constexpr HeadPose head{1.25, -2, 3.5, .5, -.5, .5, .5};

extern "C" int32_t UGEVR_CALL failing(void* user, const ugevr_pose_api* api, ugevr_pose_handle h) {
    auto& host = *static_cast<PosePublisher*>(user);
    ugevr_pose copy{};
    assert(read_pose(api, h, copy) == UGEVR_OK && copy.frame == 2);
    assert(host.stop() == UGEVR_BUSY);
    assert(host.publish(ready, 8, 3, head).status == UGEVR_BUSY);
    std::thread worker([&] {
        ugevr_pose other{};
        assert(read_pose(api, h, other) == UGEVR_WRONG_THREAD);
        assert(host.stop() == UGEVR_WRONG_THREAD);
        assert(host.publish(ready, 8, 3, head).status == UGEVR_WRONG_THREAD);
    });
    worker.join();
    throw 42; // Deliberately violate the contract to exercise the host guard.
}

// A mixed host must not accept a previous pose token as its first action
// lease, even when the caller supplied exactly the same frame and generation.
static int32_t UGEVR_CALL actions(void* user, const ugevr_action_api* api, ugevr_action_handle h) {
    const auto old = static_cast<sample_state*>(user)->previous;
    ugevr_actions copy{};
    assert(read_actions(api, h, copy) == UGEVR_OK && copy.frame == 9);
    const ugevr_action_handle stale{old.lease, old.generation, old.owner};
    return read_actions(api, stale, copy) == UGEVR_EXPIRED && !copy.frame ? 0 : 1;
}

int main() {
    sample_state state{};
    auto client = sample_client(&state);
    {
        PosePublisher host;
        assert(host.publish(ready, 7, 9, head).status == UGEVR_STOPPED);
        auto bad = client;
        --bad.size;
        assert(host.start(bad) == UGEVR_INVALID);
        bad = client;
        ++bad.version;
        assert(host.start(bad) == UGEVR_VERSION);
        bad = client;
        bad.required_capabilities |= 2;
        assert(host.start(bad) == UGEVR_UNSUPPORTED);
        bad = client;
        ++bad.phase;
        assert(host.start(bad) == UGEVR_WRONG_PHASE);
        bad = client;
        ++bad.thread;
        assert(host.start(bad) == UGEVR_WRONG_THREAD);
        assert(host.start(client) == UGEVR_OK);
        assert(host.start(client) == UGEVR_BUSY);
        assert(host.publish(0, 7, 9, head).status == UGEVR_WRONG_PHASE);
        auto invalid = head;
        invalid.x = std::numeric_limits<double>::infinity();
        assert(host.publish(ready, 7, 9, invalid).status == UGEVR_INVALID);
        invalid = head;
        invalid.qw = 0;
        assert(host.publish(ready, 7, 9, invalid).status == UGEVR_INVALID);
        assert(state.calls == 0);
        auto report = host.publish(ready, 7, 9, head);
        assert(report.status == UGEVR_OK && report.elapsed_ns >= 0);
        const ugevr_action_source origin{42, UGEVR_SOURCE_OPENXR, UGEVR_PROFILE_TOUCH};
        ActionPublisher input(origin);
        assert(input.start(action_client(origin, actions, &state)) == UGEVR_OK);
        const ugevr_actions first{sizeof(ugevr_actions), UGEVR_ACTION_ABI, origin, 7, 9, 0, 10, UGEVR_ACTION_ADMITTED};
        if (input.publish(UGEVR_PHASE_ACTIONS_READY, first).status != UGEVR_OK) {
            std::puts("Expired pose token matched current action lease");
            return 1;
        }
        assert(input.stop() == UGEVR_OK);
        const auto& p = state.last;
        assert(p.generation == 7 && p.frame == 9 && p.x == 1.25 && p.y == -2 && p.z == 3.5);
        assert(p.qx == .5 && p.qy == -.5 && p.qz == .5 && p.qw == .5);
        ugevr_pose copy{};
        assert(read_pose(state.api, state.previous, copy) == UGEVR_EXPIRED);
        assert(host.publish(ready, 7, 9, head).status == UGEVR_EXPIRED);
        assert(host.publish(ready, 7, 10, head).status == UGEVR_OK);
        assert(host.publish(ready, 8, 1, {0, 0, 0, 0, 0, 0, 1}).status == UGEVR_OK);
        assert(p.generation == 8 && p.frame == 1 && p.x == 0 && p.qw == 1);
        assert(host.publish(ready, 7, 11, head).status == UGEVR_EXPIRED);
        assert(host.stop() == UGEVR_OK && host.stop() == UGEVR_OK);
        assert(host.publish(ready, 8, 2, head).status == UGEVR_STOPPED && state.calls == 3);
        assert(host.start(pose_client(failing, &host)) == UGEVR_OK);
        assert(host.publish(ready, 7, 12, head).status == UGEVR_EXPIRED);
        report = host.publish(ready, 8, 2, head);
        assert(report.status == UGEVR_CALLBACK_FAILED && report.threw && report.frame == 2);
        assert(host.publish(ready, 8, 3, head).status == UGEVR_STOPPED);
    }
    PosePublisher replacement;
    state.result = 37;
    assert(replacement.start(client) == UGEVR_OK);
    const auto failure = replacement.publish(ready, 8, 1, head);
    assert(failure.status == UGEVR_CALLBACK_FAILED && failure.client_code == 37 && !failure.threw);
    assert(failure.generation == 8 && failure.frame == 1 && failure.elapsed_ns >= 0);
    assert(replacement.publish(ready, 8, 2, head).status == UGEVR_STOPPED && state.calls == 4);
    state.result = 0;
    client.required_capabilities = 0;
    assert(replacement.start(client) == UGEVR_OK);
    assert(replacement.publish(ready, 8, 1, head).status == UGEVR_EXPIRED);
    assert(replacement.publish(ready, 8, 2, head).status == UGEVR_OK && state.calls == 5);
    assert(replacement.stop() == UGEVR_OK);
    std::puts("Pose SDK controlled host passed");
}

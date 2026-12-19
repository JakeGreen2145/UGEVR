#include "client.h"
#include "PosePublisher.h"
#include <cassert>
#include <cstdio>
#include <thread>

namespace {
// Only the cooperating owner supplies these labels and IDs, never the client.
struct Session {
    uint64_t generation, session, device;
    uint32_t runtime, graphics;
};
struct Scope {
    const ugevr_pose_api* pose;
    Session current;
};
thread_local const Scope* active = nullptr;

extern "C" ugevr_status UGEVR_CALL identify(ugevr_pose_handle borrow, ugevr_device_identity* out) noexcept {
    if (!out || out->size < sizeof *out) return UGEVR_INVALID;
    if (out->version != UGEVR_DEVICE_ABI) return UGEVR_VERSION;
    if (!active) return UGEVR_EXPIRED;
    ugevr_pose pose{sizeof(ugevr_pose), UGEVR_POSE_ABI};
    const auto status = active->pose->read(borrow, &pose);
    if (status != UGEVR_OK) return status;
    const auto& s = active->current;
    if (s.generation != pose.generation) return UGEVR_EXPIRED;
    *out = {sizeof *out, UGEVR_DEVICE_ABI, s.runtime, s.graphics, s.generation,
            pose.frame, s.session, s.device};
    return UGEVR_OK;
}
constexpr ugevr_device_api api{sizeof(ugevr_device_api), UGEVR_DEVICE_ABI, identify};

class Owner {
    ugevr::PosePublisher publisher;
    ugevr_pose_client extension{};
    Session current{};
    const std::thread::id thread = std::this_thread::get_id();
    static int32_t UGEVR_CALL forward(void* context, const ugevr_pose_api* pose, ugevr_pose_handle handle) {
        auto& self = *static_cast<Owner*>(context);
        const Scope scope{pose, self.current};
        struct Reset { ~Reset() { active = nullptr; } } reset;
        active = &scope;
        return self.extension.on_pose(self.extension.user, pose, handle);
    }
public:
    ugevr_status replace(Session next) {
        if (thread != std::this_thread::get_id()) return UGEVR_WRONG_THREAD;
        if (active) return UGEVR_BUSY;
        if (next.generation <= current.generation) return UGEVR_EXPIRED;
        if (!next.session || !next.device) return UGEVR_INVALID;
        if ((next.runtime != UGEVR_RUNTIME_OPENXR && next.runtime != UGEVR_RUNTIME_OPENVR) ||
            (next.graphics != UGEVR_GRAPHICS_D3D11 && next.graphics != UGEVR_GRAPHICS_D3D12))
            return UGEVR_UNSUPPORTED;
        current = next;
        return UGEVR_OK;
    }
    ugevr_status start(ugevr_pose_client client) {
        if (!client.on_pose) return UGEVR_INVALID;
        auto relay = client;
        relay.user = this;
        relay.on_pose = forward;
        const auto status = publisher.start(relay);
        if (status == UGEVR_OK) extension = client;
        return status;
    }
    ugevr_status stop() { return publisher.stop(); }
    ugevr_status send(uint64_t generation, uint64_t frame) {
        if (thread != std::this_thread::get_id()) return UGEVR_WRONG_THREAD;
        if (!generation || generation != current.generation) return UGEVR_EXPIRED;
        return publisher.publish(UGEVR_PHASE_POSE_READY, generation, frame, {0,1,0,0,0,0,1}).status;
    }
};

struct Probe {
    Owner& owner;
    ugevr_pose_client client;
    static int32_t UGEVR_CALL deliver(void* context, const ugevr_pose_api* pose, ugevr_pose_handle handle) {
        auto& p = *static_cast<Probe*>(context);
        assert(p.owner.stop() == UGEVR_BUSY && p.owner.replace({}) == UGEVR_BUSY);
        ugevr_device_identity out{sizeof out, UGEVR_DEVICE_ABI};
        out.device_id = 123;
        std::thread foreign([&] {
            assert(api.read(handle, &out) == UGEVR_EXPIRED);
            assert(p.owner.replace({}) == UGEVR_WRONG_THREAD);
        });
        foreign.join();
        auto altered = handle;
        ++altered.generation;
        assert(api.read(altered, &out) == UGEVR_EXPIRED);
        ++out.version;
        assert(api.read(handle, &out) == UGEVR_VERSION);
        out.size = 1;
        assert(api.read(handle, &out) == UGEVR_INVALID && out.device_id == 123);
        return p.client.on_pose(p.client.user, pose, handle);
    }
};
}

int main() {
    Owner owner;
    device_sample sample{};
    auto bad = api;
    ++bad.version;
    assert(owner.start(subscribe_device(&sample, &bad)) == UGEVR_INVALID);
    Probe probe{owner, subscribe_device(&sample, &api)};
    auto client = probe.client;
    client.on_pose = Probe::deliver;
    client.user = &probe;
    assert(owner.start(client) == UGEVR_OK);
    const Session first{7, 101, 41, UGEVR_RUNTIME_OPENXR, UGEVR_GRAPHICS_D3D11};
    assert(owner.send(7, 1) == UGEVR_EXPIRED);
    assert(owner.replace(first) == UGEVR_OK && owner.send(7, 1) == UGEVR_OK);
    assert(sample.copy.runtime == first.runtime && sample.copy.graphics == first.graphics);
    assert(sample.copy.session_id == 101 && sample.copy.device_id == 41);
    auto old = sample.previous;
    auto copy = sample.copy;
    assert(api.read(old, &copy) == UGEVR_EXPIRED);
    assert(owner.replace({8, 102, 0, 1, 1}) == UGEVR_INVALID);
    assert(owner.replace({8, 102, 42, 99, 1}) == UGEVR_UNSUPPORTED);
    assert(owner.send(7, 2) == UGEVR_OK);
    const Session second{8, 102, 42, UGEVR_RUNTIME_OPENVR, UGEVR_GRAPHICS_D3D12};
    assert(owner.replace(second) == UGEVR_OK);
    assert(owner.replace(first) == UGEVR_EXPIRED && owner.send(7, 3) == UGEVR_EXPIRED);
    assert(owner.send(8, 1) == UGEVR_OK);
    assert(sample.copy.runtime == second.runtime && sample.copy.graphics == second.graphics);
    assert(sample.copy.session_id == 102 && sample.copy.device_id == 42 && sample.copy.frame == 1);
    assert(owner.replace({9, 101, 41, first.runtime, first.graphics}) == UGEVR_OK);
    assert(owner.send(9, 1) == UGEVR_OK && sample.copy.generation == 9);
    assert(sample.deliveries == 4 && sample.expired == 3);
    assert(owner.stop() == UGEVR_OK && owner.send(9, 2) == UGEVR_STOPPED);
    assert(api.read(sample.previous, &copy) == UGEVR_EXPIRED && copy.generation == 7);
    std::puts("Device extension replacement and expiry passed");
}

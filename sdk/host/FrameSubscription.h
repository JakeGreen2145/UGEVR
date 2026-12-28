#pragma once
#include <ugevr/pose.h>
#include <atomic>
#include <chrono>

namespace ugevr {
struct CallbackReport {
    ugevr_status status;
    int32_t client_code;
    uint64_t generation, frame;
    int64_t elapsed_ns;
    bool threw;
};

namespace detail {
// All publisher types in this host module draw from the same non-wrapping
// sequence. Replacing a publisher or changing channels cannot revive a lease.
inline uint64_t next_id() noexcept {
    static std::atomic<uint64_t> last{0};
    auto id = last.load(std::memory_order_relaxed);
    while (id != UINT64_MAX) {
        if (last.compare_exchange_weak(id, id + 1, std::memory_order_relaxed)) return id + 1;
    }
    return 0;
}

inline uint64_t thread_id() noexcept {
    thread_local const uint64_t id = next_id();
    return id;
}

// The borrow slot is shared by all publishers of one snapshot type on this
// thread. Re-entry cannot replace a live snapshot, even via another publisher.
template<class Snapshot>
struct Borrow {
    static inline thread_local const Snapshot* current = nullptr;
    static inline thread_local uint64_t lease = 0;

    template<class Handle>
    static ugevr_status read(Handle h, Snapshot* out) noexcept {
        if (h.owner != thread_id()) return UGEVR_WRONG_THREAD;
        if (!current || h.lease != lease || h.generation != current->generation) return UGEVR_EXPIRED;
        *out = *current;
        return UGEVR_OK;
    }
};

template<class Snapshot, class Client, auto Callback>
class FrameSubscription {
    using Slot = Borrow<Snapshot>;
    const uint64_t owner_ = thread_id();
    Client client_{};
    bool dispatching_ = false;

public:
    template<class Api>
    ugevr_status validate(const Client& client, const Api& api, bool allowDiscovery) const noexcept {
        if (!owner_) return UGEVR_EXHAUSTED;
        if (owner_ != thread_id()) return UGEVR_WRONG_THREAD;
        if (client_.*Callback) return UGEVR_BUSY;
        if (client.size < sizeof(client)) return UGEVR_INVALID;
        if (client.version != api.version) return UGEVR_VERSION;
        if (client.required_capabilities != api.capabilities &&
            !(allowDiscovery && client.required_capabilities == 0)) return UGEVR_UNSUPPORTED;
        if (client.phase != api.phase) return UGEVR_WRONG_PHASE;
        if (client.thread != api.thread) return UGEVR_WRONG_THREAD;
        return client.*Callback ? UGEVR_OK : UGEVR_INVALID;
    }

    void attach(const Client& client) noexcept { client_ = client; }

    ugevr_status stop() noexcept {
        if (owner_ != thread_id()) return UGEVR_WRONG_THREAD;
        if (dispatching_) return UGEVR_BUSY;
        client_ = {};
        return UGEVR_OK;
    }

    ugevr_status check(uint32_t phase, uint32_t expected) const noexcept {
        if (owner_ != thread_id()) return UGEVR_WRONG_THREAD;
        if (!(client_.*Callback)) return UGEVR_STOPPED;
        if (Slot::current) return UGEVR_BUSY;
        return phase == expected ? UGEVR_OK : UGEVR_WRONG_PHASE;
    }

    template<class Api>
    CallbackReport deliver(const Api& api, const Snapshot& snapshot) noexcept {
        Slot::lease = next_id();
        if (!Slot::lease) return {UGEVR_EXHAUSTED};
        CallbackReport result{UGEVR_OK, 0, snapshot.generation, snapshot.frame};
        using namespace std::chrono;
        dispatching_ = true;
        Slot::current = &snapshot;
        const auto begin = steady_clock::now();
        try {
            result.client_code = (client_.*Callback)(client_.user, &api, {Slot::lease, snapshot.generation, owner_});
        } catch (...) {
            result.threw = true;
        }
        Slot::current = nullptr;
        dispatching_ = false;
        result.elapsed_ns = duration_cast<nanoseconds>(steady_clock::now() - begin).count();
        if (result.threw || result.client_code) {
            result.status = UGEVR_CALLBACK_FAILED;
            client_ = {};
        }
        return result;
    }
};
} // namespace detail
} // namespace ugevr

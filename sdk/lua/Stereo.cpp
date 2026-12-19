// Synthetic owner only. Fixed, reviewed chunks. No profile or file access.
#include "Session.h"
#include <cstdlib>
#include <chrono>
#include <iostream>

namespace {
using namespace std::chrono;
using example::Session;

void require(bool ok) {
    if (!ok) {
        std::cerr << "Unexpected stereo callback or pair result\n";
        std::exit(1);
    }
}

// Inclusive deadline, checked after the protected callback and GC step.
// Subtract only after checking the first interval to avoid summing durations.
constexpr bool exceeded(int64_t call, int64_t gc, int64_t limit) {
    return call >= limit || gc >= limit - call;
}
static_assert(!exceeded(5, 4, 10) && exceeded(5, 5, 10) && exceeded(11, 0, 10));

struct Slot {
    Session session;
    uint64_t ticket = 0, calls = 0, collections = 0, fault_frame = 0;
    int64_t limit_ns = INT64_MAX;
    std::string fault;

    void start(const char* file, const char* source) {
        require(session.start(example::Activation::manual, "stereo", file, source, 1) == UGEVR_OK);
        ticket = session.active();
        require(ticket);
    }

    void deliver(uint64_t frame, ugevr::HeadPose head) {
        if (!session.active()) return;
        const auto report = session.publish(1, frame, head);
        require(report.generation == 1 && report.frame == frame && report.elapsed_ns >= 0);
        ++calls;
        std::cout << session.name() << " frame=" << frame << " callback_ns=" << report.elapsed_ns;
        if (report.status == UGEVR_CALLBACK_FAILED) {
            require(!session.active());
            fault = session.error();
            require(!fault.empty());
            std::cout << " gc=skipped";
        } else {
            require(report.status == UGEVR_OK);
            const auto begin = steady_clock::now();
            const bool stepped = session.step_gc(ticket);
            const auto gc = duration_cast<nanoseconds>(steady_clock::now() - begin).count();
            require(stepped && gc >= 0);
            ++collections;
            std::cout << " gc_step_ns=" << gc;
            if (exceeded(report.elapsed_ns, gc, limit_ns)) {
                require(session.stop(ticket) == UGEVR_OK);
                fault = "time budget reached";
            }
        }
        if (!fault.empty()) {
            fault_frame = frame;
            std::cout << " fault=" << fault;
        }
        std::cout << '\n';
    }
};

struct Eye {
    uint64_t frame;
    double x, height;
};

void exercise(const char* file, const char* source, const char* expected, bool deadline) {
    Slot failing, healthy;
    failing.start(file, source);
    healthy.start("height.lua", "return function(read) local x,y=read() return y end");
    Eye pairs[5][2]{};
    for (uint64_t frame = 1; frame <= 5; ++frame) {
        const ugevr::HeadPose head{0, 1.0 + double(frame) / 8, 0, 0, 0, 0, 1};
        // A zero allowance forces the deadline without sleeping or relying on clock granularity.
        if (deadline && frame == 2) failing.limit_ns = 0;
        failing.deliver(frame, head);
        healthy.deliver(frame, head);
        require(healthy.session.active() && healthy.session.result() == head.y);
        // Both eyes consume the same frame's copied value, never a second Lua callback.
        const double height = healthy.session.result();
        pairs[frame-1][0] = {frame, head.x - .032, height};
        pairs[frame-1][1] = {frame, head.x + .032, height};
    }
    for (uint64_t i = 0; i < 5; ++i) {
        const auto& left = pairs[i][0];
        const auto& right = pairs[i][1];
        require(left.frame == i+1 && left.frame == right.frame && right.x - left.x == .064);
        require(left.height == right.height && left.height == 1.0 + double(i+1) / 8);
    }
    require(failing.session.name() == std::string("@stereo/") + file);
    require(failing.fault_frame == 2 && failing.fault.find(expected) != std::string::npos);
    require(failing.calls == 2 && failing.collections == (deadline ? 2u : 1u));
    require(!failing.session.step_gc(failing.ticket) && failing.session.stop(failing.ticket) == UGEVR_EXPIRED);
    require(healthy.calls == 5 && healthy.collections == 5 && healthy.fault.empty());
    require(healthy.session.stop(healthy.ticket) == UGEVR_OK);
}
}

int main(int argc, char** argv) {
    if (argc != 2 || std::string_view(argv[1]) != "--approved-fixture") return 2;
    exercise("error.lua", "local n=0 return function() n=n+1 if n==2 then missing() end return n end",
             "stereo/error.lua:1:", false);
    exercise("loop.lua", "local n=0 return function() n=n+1 if n==2 then while true do end end return n end",
             "instruction budget exceeded", false);
    exercise("deadline.lua", "return function() local t={1,2,3} return t[1] end",
             "time budget reached", true);
    std::cout << "Lua stereo isolation passed (3 x 5 synthetic pairs)\n";
}

#include "Session.h"
#include <cassert>
#include <cstdio>

using namespace example;
constexpr ugevr::HeadPose head{2, 3, 4, 0, 0, 0, 1};
constexpr auto count = "local n=0 return function() n=n+1 return n end";

static void lifecycle() {
    Session s;
    assert(s.start(Activation::off, "demo", "a.lua", "while true do end", 1) == UGEVR_STOPPED);
    assert(s.publish(1, 1, head).status == UGEVR_STOPPED);
    assert(s.start(Activation::startup, "../demo", "a.lua", count, 1) == UGEVR_INVALID);
    assert(s.start(Activation::startup, "demo", "../a.lua", count, 1) == UGEVR_INVALID);
    assert(s.start(Activation::startup, "demo", "a.lua", count, 1) == UGEVR_OK);
    assert(s.start(Activation::manual, "demo", "b.lua", count, 1) == UGEVR_BUSY);
    auto first = s.active();
    std::thread other([&] {
        assert(s.stop(first) == UGEVR_WRONG_THREAD);
        assert(s.reload(first, count) == UGEVR_WRONG_THREAD);
        assert(s.publish(2, 1, head).status == UGEVR_WRONG_THREAD);
    });
    other.join();
    for (uint64_t i = 1; i <= 100; ++i) {
        auto report = s.publish(1, i, head);
        assert(report.status == UGEVR_OK && report.frame == i && report.generation == 1);
        assert(report.elapsed_ns >= 0 && s.result() == 1);
        auto old = s.active();
        assert(s.reload(old, count) == UGEVR_OK && s.active() > old);
        assert(s.stop(old) == UGEVR_EXPIRED && s.reload(old, "bad") == UGEVR_EXPIRED);
        assert(s.publish(1, i, head).status == UGEVR_EXPIRED);
    }
    assert(s.publish(2, 1, head).status == UGEVR_EXPIRED && !s.active());
    assert(s.start(Activation::manual, "demo", "a.lua", count, 1) == UGEVR_EXPIRED);
    assert(s.start(Activation::manual, "demo", "a.lua", count, 2) == UGEVR_OK);
    assert(s.publish(1, 101, head).status == UGEVR_EXPIRED);
    assert(s.publish(2, 1, head).status == UGEVR_OK && s.result() == 1);
    assert(s.reload(s.active(), "return (") == UGEVR_CALLBACK_FAILED);
    assert(!s.active() && s.publish(2, 2, head).status == UGEVR_STOPPED);
    assert(s.start(Activation::manual, "demo", "b.lua", count, 2) == UGEVR_OK);
    assert(s.stop(s.active()) == UGEVR_OK && s.publish(2, 3, head).status == UGEVR_STOPPED);
    assert(s.publish(3, 1, head).status == UGEVR_STOPPED);
    assert(s.start(Activation::manual, "demo", "b.lua", count, 2) == UGEVR_EXPIRED);
}

static void failure(std::string_view source, const char* diagnostic, bool load = false) {
    Session s;
    auto status = s.start(Activation::manual, "demo", "bad.lua", source, 1);
    if (load) {
        assert(status == UGEVR_CALLBACK_FAILED);
    } else {
        assert(status == UGEVR_OK);
        auto report = s.publish(1, 1, head);
        assert(report.status == UGEVR_CALLBACK_FAILED && report.client_code && !report.threw);
    }
    assert(s.name() == "@demo/bad.lua" && !s.active());
    std::printf("%s %s\n", s.name().c_str(), s.error().c_str());
    assert(s.error().find(diagnostic) != std::string::npos);
    assert(s.publish(1, 2, head).status == UGEVR_STOPPED);
    assert(s.start(Activation::manual, "demo", "ok.lua", count, 1) == UGEVR_OK);
    assert(s.publish(1, 3, head).status == UGEVR_OK && s.result() == 1);
}

int main() {
    lifecycle();
    Session s;
    assert(s.start(Activation::manual, "demo", "borrow.lua", R"(
        local saved
        return function(read)
            if saved then return saved() end
            saved = read
            local x,y,z,qx,qy,qz,qw = read()
            return x+y+z+qx+qy+qz+qw
        end)", 1) == UGEVR_OK);
    assert(s.publish(1, 1, head).status == UGEVR_OK && s.result() == 10);
    assert(s.publish(1, 2, head).status == UGEVR_CALLBACK_FAILED);
    assert(!s.active() && s.error().find("pose read failed (-6)") != std::string::npos);
    failure("return 1", "expected a pose callback", true);
    failure("return (", "bad.lua:1", true);
    failure("\x1bLua", "binary", true);
    failure(std::string(Script::max_source + 1, ' '), "invalid source", true);
    failure("while true do end", "instruction budget", true);
    failure("return function() while true do end end", "instruction budget");
    failure("return function() local s='x' for i=1,24 do s=s..s end return #s end", "memory");
    failure("return function() return 0/0 end", "finite number");
    failure("return function() return io.open('../outside') end", "bad.lua:1");
    failure("return function() return os.execute('') end", "bad.lua:1");
    assert(s.start(Activation::manual, "demo", "limits.lua", R"(
        return function()
            if io or os or debug or load or loadfile or dofile or require or package
                or coroutine or pcall or xpcall or socket or string or getmetatable then return 0 end
            return 1
        end)", 1) == UGEVR_OK);
    assert(s.publish(1, 3, head).status == UGEVR_OK && s.result() == 1);
    std::puts("Lua pose checks passed");
}

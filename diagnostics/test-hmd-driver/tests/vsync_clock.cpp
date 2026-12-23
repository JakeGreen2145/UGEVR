#include "vsync_clock.h"
#include "diagnostic_display.h"
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <mutex>
#include <stdexcept>
#include <system_error>
#include <vector>

namespace {
bool Near(double a, double b, double eps = 1e-9) {
    return std::fabs(a - b) <= eps;
}

int TestScheduleCadenceAndOffsets() {
    for (bool canted : {false, true}) {
        const auto base = ugevr::test_hmd::DiagnosticDisplay(false, canted);
        const auto fast = ugevr::test_hmd::DiagnosticDisplay(true, canted);
        if (base.hz != 90 || fast.hz != 120 || base.width != fast.width ||
            base.height != fast.height || base.ipdMm != fast.ipdMm ||
            base.cant != fast.cant || base.cant != (canted ? 5u : 0u)) return 12;
    }
    ugevr::test_hmd::VsyncSchedule s90(90, 10.0);
    const double p90 = 1.0 / 90.0;
    if (!Near(s90.PeriodSeconds(), p90)) return 1;
    if (!Near(s90.NextTickSeconds(), 10.0 + p90)) return 2;
    if (!Near(s90.WaitSeconds(10.0), p90)) return 3;

    // Slightly late wake produces exact negative offset and stays drift-free on ideal grid.
    const double wake1 = 10.0 + p90 + 0.0004;
    const double off1 = s90.OnWake(wake1);
    if (!Near(off1, -0.0004)) return 4;
    if (!Near(s90.NextTickSeconds(), 10.0 + 2.0 * p90)) return 5;

    // Early wake clamps offset to 0.0.
    const double wake2 = 10.0 + 2.0 * p90 - 0.0002;
    const double off2 = s90.OnWake(wake2);
    if (!Near(off2, 0.0)) return 6;
    if (!Near(s90.NextTickSeconds(), 10.0 + 3.0 * p90)) return 7;

    // Multi-period OS stall clamps offset to -period and resynchronizes without bursting.
    const double stalledWake = 10.0 + 10.0 * p90;
    const double off3 = s90.OnWake(stalledWake);
    if (!Near(off3, -p90)) return 8;
    if (!Near(s90.NextTickSeconds(), stalledWake + p90)) return 9;

    // Verify 120Hz and 144Hz profiles stay drift-free over 1000 ticks.
    for (uint32_t hz : {72u, 90u, 120u, 144u}) {
        ugevr::test_hmd::VsyncSchedule s(hz, 0.0);
        const double p = 1.0 / static_cast<double>(hz);
        for (int i = 1; i <= 1000; ++i) {
            const double off = s.OnWake(static_cast<double>(i) * p + 0.0001);
            if (off > 0.0 || off < -p) return 10;
        }
        if (!Near(s.NextTickSeconds(), 1001.0 * p, 1e-6)) return 11;
    }
    return 0;
}

int TestClockLifecycleAndRealTimer() {
    ugevr::test_hmd::VsyncClock clock;
    // Reject invalid hz == 0 or empty callback.
    if (clock.Start(0, [](double) {})) return 20;
    if (clock.Start(90, nullptr)) return 21;

    std::mutex mu;
    std::vector<double> offsets;
    const auto t0 = std::chrono::steady_clock::now();
    if (!clock.Start(90, [&](double off) {
            std::lock_guard<std::mutex> lock(mu);
            offsets.push_back(off);
        })) return 22;

    // Initial tick must be emitted synchronously before Start returns.
    {
        std::lock_guard<std::mutex> lock(mu);
        if (offsets.empty() || !Near(offsets[0], 0.0)) return 23;
    }

    Sleep(120);
    const auto stopBegin = std::chrono::steady_clock::now();
    clock.Stop();
    const auto stopMs = std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::steady_clock::now() - stopBegin).count();
    const auto totalMs = std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::steady_clock::now() - t0).count();
    if (clock.Running()) return 24;
    if (stopMs > 50) {
        std::fprintf(stderr, "Stop took too long: %lld ms\n", static_cast<long long>(stopMs));
        return 25;
    }
    // Idempotent second Stop.
    clock.Stop();

    const double p90 = 1.0 / 90.0;
    std::size_t count = 0;
    {
        std::lock_guard<std::mutex> lock(mu);
        count = offsets.size();
        for (double off : offsets) {
            if (off > 0.0 || off < -p90 - 1e-9) return 26;
        }
    }
    // In ~120ms at 90Hz (+1 initial tick), expect ~11 ticks; allow broad CI scheduler margin.
    if (count < 6 || count > 20) {
        std::fprintf(stderr, "Unexpected tick count %zu in %lld ms\n", count, static_cast<long long>(totalMs));
        return 27;
    }

    // Verify isExiting stops the worker cleanly without external Stop call.
    std::atomic<int> exitTicks{0};
    std::atomic<bool> exiting{false};
    if (!clock.Start(120,
            [&](double) {
                if (exitTicks.fetch_add(1) >= 2) exiting.store(true);
            },
            [&]() { return exiting.load(); })) return 28;
    for (int i = 0; i < 50 && !exiting.load(); ++i) Sleep(5);
    if (!exiting.load()) return 29;
    clock.Stop();
    if (clock.HasOpenHandles()) return 30;
    return 0;
}

int TestStartFailureHandlingAndCleanup() {
    auto getHandles = []() -> DWORD {
        DWORD count = 0;
        GetProcessHandleCount(GetCurrentProcess(), &count);
        return count;
    };

    // 1. Stop event creation failure must close timer handle and return false.
    {
        ugevr::test_hmd::VsyncClockHooks hooks{};
        hooks.createStopEvent = []() noexcept -> HANDLE { return nullptr; };
        ugevr::test_hmd::VsyncClock clock(hooks);
        const DWORD before = getHandles();
        int emits = 0;
        if (clock.Start(90, [&](double) { ++emits; })) return 40;
        if (emits != 0 || clock.Running() || clock.HasOpenHandles()) return 41;
        if (getHandles() != before) return 42;
    }

    // 2. Timer creation failure must close stop event handle and return false.
    {
        ugevr::test_hmd::VsyncClockHooks hooks{};
        hooks.createTimer = []() noexcept -> HANDLE { return nullptr; };
        ugevr::test_hmd::VsyncClock clock(hooks);
        const DWORD before = getHandles();
        int emits = 0;
        if (clock.Start(90, [&](double) { ++emits; })) return 43;
        if (emits != 0 || clock.Running() || clock.HasOpenHandles()) return 44;
        if (getHandles() != before) return 45;
    }

    // 3. std::thread launch exception must be caught, close handles, and return false.
    {
        ugevr::test_hmd::VsyncClockHooks hooks{};
        hooks.spawnWorker = [](std::function<void()>) -> std::thread {
            throw std::system_error(std::make_error_code(std::errc::resource_unavailable_try_again),
                                    "simulated thread failure");
        };
        ugevr::test_hmd::VsyncClock clock(hooks);
        const DWORD before = getHandles();
        int emits = 0;
        if (clock.Start(90, [&](double) { ++emits; })) return 46;
        if (emits != 0 || clock.Running() || clock.HasOpenHandles()) return 47;
        if (getHandles() != before) return 48;
    }

    // 4. Non-joinable worker returned by launcher must close handles and return false.
    {
        ugevr::test_hmd::VsyncClockHooks hooks{};
        hooks.spawnWorker = [](std::function<void()>) -> std::thread { return {}; };
        ugevr::test_hmd::VsyncClock clock(hooks);
        const DWORD before = getHandles();
        int emits = 0;
        if (clock.Start(90, [&](double) { ++emits; })) return 49;
        if (emits != 0 || clock.Running() || clock.HasOpenHandles()) return 50;
        if (getHandles() != before) return 51;
    }

    // 5. Exception in initial emit callback must unwind worker and close handles cleanly.
    {
        ugevr::test_hmd::VsyncClock clock;
        const DWORD before = getHandles();
        if (clock.Start(90, [](double) { throw std::runtime_error("simulated emit failure"); })) return 52;
        if (clock.Running() || clock.HasOpenHandles()) return 53;
        if (getHandles() != before) return 54;
    }

    return 0;
}
}

int main() {
    if (const int rc = TestScheduleCadenceAndOffsets()) {
        std::fprintf(stderr, "TestScheduleCadenceAndOffsets failed: %d\n", rc);
        return rc;
    }
    if (const int rc = TestClockLifecycleAndRealTimer()) {
        std::fprintf(stderr, "TestClockLifecycleAndRealTimer failed: %d\n", rc);
        return rc;
    }
    if (const int rc = TestStartFailureHandlingAndCleanup()) {
        std::fprintf(stderr, "TestStartFailureHandlingAndCleanup failed: %d\n", rc);
        return rc;
    }
    std::printf("vsync_clock tests passed\n");
    return 0;
}

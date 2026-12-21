#pragma once
#include <Windows.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <functional>
#include <thread>

namespace ugevr::test_hmd {

class VsyncSchedule final {
    double period_ = 0.0;
    double nextTick_ = 0.0;
public:
    VsyncSchedule(uint32_t hz, double startSeconds) noexcept
        : period_(hz > 0 ? 1.0 / static_cast<double>(hz) : 0.0),
          nextTick_(startSeconds + period_) {}

    double PeriodSeconds() const noexcept { return period_; }
    double NextTickSeconds() const noexcept { return nextTick_; }

    double WaitSeconds(double nowSeconds) const noexcept {
        return nextTick_ > nowSeconds ? nextTick_ - nowSeconds : 0.0;
    }

    // Returns the clamped vsyncTimeOffsetSeconds passed to IVRServerDriverHost::VsyncEvent
    // so vrserver locks m_nLastVsyncQpc onto the ideal display-rate edge without bursting
    // after OS scheduling stalls.
    double OnWake(double nowSeconds) noexcept {
        if (period_ <= 0.0) return 0.0;
        double offset = nextTick_ - nowSeconds;
        if (offset > 0.0) offset = 0.0;
        else if (offset < -period_) offset = -period_;
        nextTick_ += period_;
        if (nextTick_ <= nowSeconds) {
            nextTick_ = nowSeconds + period_;
        }
        return offset;
    }
};

class VsyncClock final {
    std::atomic<bool> stop_{false};
    HANDLE stopEvent_ = nullptr;
    HANDLE timer_ = nullptr;
    std::thread worker_;

    static double NowSeconds(double invFreq) noexcept {
        LARGE_INTEGER counter{};
        QueryPerformanceCounter(&counter);
        return static_cast<double>(counter.QuadPart) * invFreq;
    }

    static HANDLE CreateBestTimer() noexcept {
#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
        constexpr DWORD kHighResFlag = 0x00000002u;
#else
        constexpr DWORD kHighResFlag = CREATE_WAITABLE_TIMER_HIGH_RESOLUTION;
#endif
        HANDLE timer = CreateWaitableTimerExW(nullptr, nullptr, kHighResFlag, TIMER_ALL_ACCESS);
        if (!timer) timer = CreateWaitableTimerW(nullptr, FALSE, nullptr);
        return timer;
    }

public:
    VsyncClock() = default;
    VsyncClock(const VsyncClock&) = delete;
    VsyncClock& operator=(const VsyncClock&) = delete;
    ~VsyncClock() { Stop(); }

    bool Start(uint32_t hz, std::function<void(double)> emit, std::function<bool()> isExiting = {}) {
        Stop();
        if (hz == 0 || !emit) return false;

        LARGE_INTEGER freq{};
        if (!QueryPerformanceFrequency(&freq) || freq.QuadPart <= 0) return false;
        const double invFreq = 1.0 / static_cast<double>(freq.QuadPart);

        stopEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        timer_ = CreateBestTimer();
        if (!stopEvent_ || !timer_) {
            Stop();
            return false;
        }

        stop_.store(false, std::memory_order_release);
        const double startSeconds = NowSeconds(invFreq);
        if (!isExiting || !isExiting()) {
            emit(0.0);
        }

        worker_ = std::thread([this, hz, startSeconds, invFreq, emit = std::move(emit), isExiting = std::move(isExiting)]() {
            VsyncSchedule schedule(hz, startSeconds);
            HANDLE handles[2] = {stopEvent_, timer_};
            while (!stop_.load(std::memory_order_acquire)) {
                if (isExiting && isExiting()) break;
                const double waitSec = schedule.WaitSeconds(NowSeconds(invFreq));
                if (waitSec > 0.0) {
                    LARGE_INTEGER dueTime{};
                    const auto ticks100ns = std::max<LONGLONG>(1, static_cast<LONGLONG>(std::llround(waitSec * 10000000.0)));
                    dueTime.QuadPart = -ticks100ns;
                    if (!SetWaitableTimer(timer_, &dueTime, 0, nullptr, nullptr, FALSE)) {
                        const DWORD fallbackMs = std::max<DWORD>(1u, static_cast<DWORD>(waitSec * 1000.0));
                        if (WaitForSingleObject(stopEvent_, fallbackMs) == WAIT_OBJECT_0) break;
                    } else {
                        const DWORD waited = WaitForMultipleObjects(2, handles, FALSE, INFINITE);
                        if (waited != WAIT_OBJECT_0 + 1) break;
                    }
                }
                if (stop_.load(std::memory_order_acquire) || (isExiting && isExiting())) break;
                const double offset = schedule.OnWake(NowSeconds(invFreq));
                emit(offset);
            }
        });
        return true;
    }

    void Stop() noexcept {
        stop_.store(true, std::memory_order_release);
        if (stopEvent_) SetEvent(stopEvent_);
        if (worker_.joinable()) worker_.join();
        if (timer_) {
            CloseHandle(timer_);
            timer_ = nullptr;
        }
        if (stopEvent_) {
            CloseHandle(stopEvent_);
            stopEvent_ = nullptr;
        }
    }

    bool Running() const noexcept { return worker_.joinable(); }
};

}

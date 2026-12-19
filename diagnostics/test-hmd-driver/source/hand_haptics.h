#pragma once
#include "openvr_driver.h"
#include <cmath>
#include <cstdio>

namespace {
// One owner of the provider queue. OpenVR events carry no activation generation,
// so refuse reused pairs instead of attributing delayed events to a new hand.
class HandHaptics {
    struct Binding {
        uint64_t container, component;
        uint32_t index;
        bool right, active;
    };
    static constexpr unsigned MaxBindings=32, MaxEvents=256, FrameBudget=64;
    Binding history_[MaxBindings]{};
    unsigned count_=0;
    unsigned recorded_=0;
    uint64_t dropped_=0, unrelated_=0, budgetHits_=0, failures_=0;
    bool enabled_=false;

    static void Increment(uint64_t& value) {
        if(value!=UINT64_MAX) ++value;
    }

    const char* Classify(const vr::VREvent_t& event) const {
        const auto& h=event.data.hapticVibration;
        const auto index=event.trackedDeviceIndex;
        if(!h.containerHandle || !h.componentHandle ||
           (index!=vr::k_unTrackedDeviceIndexInvalid && index>=vr::k_unMaxTrackedDeviceCount) ||
           !std::isfinite(event.eventAgeSeconds) || event.eventAgeSeconds<0 ||
           !std::isfinite(h.fDurationSeconds) || h.fDurationSeconds<0 ||
           !std::isfinite(h.fFrequency) || h.fFrequency<0 ||
           !std::isfinite(h.fAmplitude) || h.fAmplitude<0 || h.fAmplitude>1)
            return "malformed";

        const Binding *container=nullptr, *component=nullptr, *device=nullptr;
        for(unsigned i=0;i<count_;++i) {
            const auto& b=history_[i];
            if(!b.active) {
                if(b.container==h.containerHandle && b.component==h.componentHandle) return "stale";
                continue;
            }
            if(b.container==h.containerHandle) container=&b;
            if(b.component==h.componentHandle) component=&b;
            if(b.index==index) device=&b;
        }
        if(!container || !component) return "unknown";
        if(container!=component || (device && device!=container)) return "wrong-hand";
        if(!device && index!=vr::k_unTrackedDeviceIndexInvalid) return "unknown";
        return container->right ? "right" : "left";
    }

public:
    bool Enabled() const { return enabled_; }
    void Start(bool enabled) {
        *this=HandHaptics{};
        enabled_=enabled;
    }
    void Retire(bool right) {
        for(unsigned i=0;i<count_;++i)
            if(history_[i].right==right) history_[i].active=false;
    }

    template<class Input, class Log>
    void Bind(bool right,uint32_t index,uint64_t container,Input& input,Log& log) {
        if(!enabled_) return;
        Retire(right);
        vr::VRInputComponentHandle_t component{};
        const auto error=input.CreateHapticComponent(container,"/output/haptic",&component);
        bool available=error==vr::VRInputError_None && container && component &&
                       index<vr::k_unMaxTrackedDeviceCount && count_<MaxBindings;
        for(unsigned i=0;i<count_;++i) {
            auto& b=history_[i];
            if(b.container==container && b.component==component) {
                // An identical live pair would make even index-less events ambiguous.
                if(error==vr::VRInputError_None) b.active=false;
                available=false;
            }
            if(b.active && (b.container==container || b.component==component || b.index==index))
                available=false;
        }
        if(available) history_[count_++]={container,component,index,right,true};
        else Increment(failures_);
        if(available || failures_<=MaxBindings) {
            char line[256];
            std::snprintf(line,sizeof(line),"TEST_HAPTIC bind=%s hand=%s index=%u container=%llu component=%llu error=%d",
                available?"active":"unavailable",right?"right":"left",index,container,component,static_cast<int>(error));
            log.Log(line);
        }
    }

    template<class Host, class Log, class Clock>
    void Poll(Host& host,Log& log,Clock nowMs) {
        if(!enabled_) return;
        for(unsigned i=0;i<FrameBudget;++i) {
            vr::VREvent_t event{};
            if(!host.PollNextEvent(&event,sizeof(event))) return;
            if(event.eventType!=vr::VREvent_Input_HapticVibration) {
                Increment(unrelated_);
                continue;
            }
            if(recorded_==MaxEvents) {
                if(!dropped_) log.Log("TEST_HAPTIC trace-full");
                Increment(dropped_);
                continue;
            }
            const auto& h=event.data.hapticVibration;
            char line[384];
            std::snprintf(line,sizeof(line),
                "TEST_HAPTIC seq=%u tick_ms=%llu result=%s index=%u container=%llu component=%llu age_s=%.9g duration_s=%.9g frequency_hz=%.9g amplitude=%.9g",
                ++recorded_,static_cast<uint64_t>(nowMs()),Classify(event),event.trackedDeviceIndex,
                h.containerHandle,h.componentHandle,event.eventAgeSeconds,h.fDurationSeconds,h.fFrequency,h.fAmplitude);
            log.Log(line);
        }
        Increment(budgetHits_);
    }

    template<class Log>
    void Finish(Log& log) {
        if(!enabled_) return;
        char line[256];
        std::snprintf(line,sizeof(line),
            "TEST_HAPTIC end recorded=%u dropped=%llu unrelated=%llu budget_hits=%llu bind_failures=%llu",
            recorded_,dropped_,unrelated_,budgetHits_,failures_);
        log.Log(line);
        Start(false);
    }
};
}

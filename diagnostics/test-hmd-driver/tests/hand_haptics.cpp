#include "hand_haptics.h"
#include <cassert>
#include <cstring>
#include <deque>
#include <string>
#include <vector>

struct Fake {
    std::deque<vr::VREvent_t> events;
    std::vector<std::string> lines;
    uint64_t next=101;
    unsigned creates=0, polls=0;
    vr::EVRInputError error=vr::VRInputError_None;

    vr::EVRInputError CreateHapticComponent(uint64_t container,const char* path,uint64_t* handle) {
        assert(container && std::strcmp(path,"/output/haptic")==0);
        ++creates;
        *handle=next++;
        return error;
    }
    bool PollNextEvent(vr::VREvent_t* event,uint32_t size) {
        assert(size==sizeof(*event));
        ++polls;
        if(events.empty()) return false;
        *event=events.front();
        events.pop_front();
        return true;
    }
    void Log(const char* line) { lines.emplace_back(line); }
    void Expect(const char* part) const {
        assert(!lines.empty() && lines.back().find(part)!=std::string::npos);
    }
};

vr::VREvent_t Pulse(uint32_t index,uint64_t container,uint64_t component) {
    vr::VREvent_t e{};
    e.eventType=vr::VREvent_Input_HapticVibration;
    e.trackedDeviceIndex=index;
    e.data.hapticVibration={container,component,.125f,80,.25f};
    return e;
}

int main() {
    HandHaptics trace;
    Fake f;
    auto poll=[&]{ trace.Poll(f,f,[]{return 987;}); };
    auto check=[&](vr::VREvent_t event,const char* result) {
        const auto before=f.lines.size();
        f.events.push_back(event);
        poll();
        assert(f.lines.size()==before+1);
        f.Expect(result);
    };
    trace.Bind(false,1,11,f,f);
    poll();
    trace.Finish(f);
    assert(!f.creates && !f.polls && f.lines.empty());

    trace.Start(true);
    trace.Bind(false,1,11,f,f);
    f.Expect("bind=active hand=left index=1 container=11 component=101");
    trace.Bind(true,2,22,f,f);
    f.Expect("bind=active hand=right index=2 container=22 component=102");
    f.events.push_back({});
    const auto left=Pulse(1,11,101);
    check(left,"seq=1 tick_ms=987 result=left index=1 container=11 component=101 age_s=0 duration_s=0.125 frequency_hz=80 amplitude=0.25");
    auto right=Pulse(vr::k_unTrackedDeviceIndexInvalid,22,102);
    right.data.hapticVibration={22,102,.5f,100,.75f};
    check(right,"result=right");
    f.Expect("duration_s=0.5 frequency_hz=100 amplitude=0.75");
    check(Pulse(1,11,102),"result=wrong-hand");
    check(Pulse(2,11,101),"result=wrong-hand");
    check(Pulse(1,44,101),"result=unknown");
    check(Pulse(1,11,105),"result=unknown");
    check(Pulse(3,11,101),"result=unknown");
    check(Pulse(1,11,0),"result=malformed");
    check(Pulse(64,11,101),"result=malformed");
    for(float bad:{-1.f,INFINITY,NAN}) {
        auto e=left;
        e.data.hapticVibration.fFrequency=bad;
        check(e,"result=malformed");
        e=left;
        e.data.hapticVibration.fDurationSeconds=bad;
        check(e,"result=malformed");
        e=left;
        e.eventAgeSeconds=bad;
        check(e,"result=malformed");
        e=left;
        e.data.hapticVibration.fAmplitude=bad;
        check(e,"result=malformed");
    }
    auto e=left;
    e.data.hapticVibration.fAmplitude=1.1f;
    check(e,"result=malformed");
    trace.Retire(false);
    check(left,"result=stale");
    f.next=101;
    trace.Bind(false,1,11,f,f);
    f.Expect("bind=unavailable");
    check(left,"result=stale");
    f.next=103;
    trace.Bind(false,1,11,f,f);
    check(left,"result=stale");
    check(Pulse(1,11,103),"result=left");
    f.error=vr::VRInputError_InvalidHandle;
    trace.Bind(false,1,11,f,f);
    check(Pulse(1,11,103),"result=stale");
    check(Pulse(1,11,104),"result=unknown");
    check(right,"result=right");
    trace.Finish(f);
    f.Expect("dropped=0 unrelated=1 budget_hits=0 bind_failures=2");
    const auto polls=f.polls;
    poll();
    assert(f.polls==polls);

    trace.Start(true);
    f=Fake{};
    trace.Bind(false,1,11,f,f);
    f.events.assign(259,left);
    poll();
    assert(f.polls==64 && f.events.size()==195);
    poll(); poll(); poll();
    f.Expect("seq=256 ");
    poll();
    f.Expect("trace-full");
    assert(f.lines.size()==258);
    trace.Finish(f);
    f.Expect("recorded=256 dropped=3 unrelated=0 budget_hits=4 bind_failures=0");

    trace.Start(true);
    f=Fake{};
    for(unsigned i=0;i<80;++i) trace.Bind(false,1,11,f,f);
    assert(f.lines.size()==64);
    check(Pulse(1,11,132),"result=stale");
    check(Pulse(1,11,133),"result=unknown");
    trace.Finish(f);
    f.Expect("bind_failures=48");

    trace.Start(true);
    f=Fake{};
    trace.Bind(false,1,11,f,f);
    f.next=101;
    trace.Bind(true,2,11,f,f);
    f.Expect("bind=unavailable");
    check(Pulse(vr::k_unTrackedDeviceIndexInvalid,11,101),"result=stale");
    trace.Finish(f);
    // Emit real recorder output for the independent offline log verifier.
    for(bool actions : {false,true}) {
        if(actions) std::puts("---");
        trace.Start(true);
        f=Fake{};
        trace.Bind(false,1,11,f,f);
        trace.Bind(true,2,22,f,f);
        for(int us : {1000,3000,2000}) {
            auto pulse=us==3000 ? Pulse(vr::k_unTrackedDeviceIndexInvalid,22,102) : Pulse(1,11,101);
            auto& haptic=pulse.data.hapticVibration;
            haptic.fDurationSeconds=actions ? .1f : us/1000000.f;
            if(actions) {
                haptic.fFrequency=us==3000 ? 160.f : 80.f;
                haptic.fAmplitude=us/4000.f;
            }
            f.events.push_back(pulse);
        }
        poll();
        trace.Finish(f);
        for(const auto& line : f.lines) std::puts(line.c_str());
    }
}

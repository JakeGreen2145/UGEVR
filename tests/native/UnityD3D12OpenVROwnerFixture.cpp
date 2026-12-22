#define UGEVR_BUILD_UNITY_PLUGIN
#include "../../src/UnityD3D12OpenXR.h"
#include <cstdlib>

using namespace ugevr::d3d12;
namespace {
constexpr uint64_t generation = 17;
auto* const device = reinterpret_cast<ID3D12Device*>(0x100);
auto* const queue = reinterpret_cast<ID3D12CommandQueue*>(0x200);
void* const token = reinterpret_cast<void*>(0x300);
OpenVROwner owner{};
OpenVRFrame frame{};
bool delivered, submitted, copyPending, requirePoll, polling;
unsigned pins;
auto* const pollToken = reinterpret_cast<void*>(0x301);

void UNITY_INTERFACE_API Deliver(int id, void* data) {
    if (id != 0x12345 || data != (polling ? pollToken : token) || delivered) return;
    if (!owner.current && !copyPending) return;
    delivered = true;
    if (requirePoll && !polling) return;
    submitted = owner.current && owner.current(owner.context, frame, queue) != nullptr;
}
}

OpenVRBinding UNITY_INTERFACE_API UgevrD3D12OpenVRBinding(uint64_t current) {
    return current == generation ? OpenVRBinding{device, queue} : OpenVRBinding{};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12OpenVR(
    const OpenVRFrame* request, const Stereo* pair, const OpenVROwner* callbacks) {
    if (owner.current || copyPending || !request || request->generation != generation || !pair || !callbacks ||
        !callbacks->current || !callbacks->joined || !callbacks->retired) return {};
    owner = *callbacks;
    polling = false;
    frame = *request;
    delivered = submitted = false;
    return {Deliver, 0x12345, token};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12Copy(uint64_t current, const Stereo* pair) {
    if (current != generation || !pair || owner.current || copyPending) return {};
    copyPending = true;
    delivered = false;
    return {Deliver, 0x12345, token};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12XR(uint64_t current, XRStep step,
    const ugevr::openxr::Frame*, const Texture* eyes, const XROwner* host) {
    if (step != XRStep::Start || !eyes || !host) return {};
    const Stereo placeholder{};
    return UgevrD3D12Copy(current, &placeholder);
}

PluginStatus UNITY_INTERFACE_API UgevrD3D12Status() {
    const bool inFlight = owner.current && requirePoll && delivered && !polling;
    return {generation, 0x12345, Result::Ready, (owner.current || copyPending) && !delivered,
            inFlight, false, owner.current != nullptr};
}

bool UNITY_INTERFACE_API UgevrD3D12Drain(bool) {
    if (copyPending) {
        if (!delivered) return false;
        copyPending = false;
        return true;
    }
    if (!owner.current) return true;
    if (!delivered || (requirePoll && !polling) ||
        !owner.joined(owner.context, polling ? pollToken : token) ||
        (submitted && !owner.retired(owner.context, frame))) return false;
    owner = {};
    requirePoll = polling = false;
    return true;
}

#ifdef UGEVR_FIXTURE_SCENE
bool UNITY_INTERFACE_API UgevrD3D12ParkWarmup(const OpenVRFrame* expected, void* finalToken) {
    if (!owner.current || !expected || !(*expected == frame) || !delivered || !submitted ||
        finalToken != (polling ? pollToken : token)) return false;
    owner = {};
    requirePoll = polling = false;
    return true;
}
#endif

extern "C" __declspec(dllexport) void* TestCurrent(uint64_t number, uintptr_t direct) {
    if (!owner.current) return nullptr;
    return owner.current(owner.context, {frame.generation, number, frame.revision},
                         reinterpret_cast<ID3D12CommandQueue*>(direct));
}

extern "C" __declspec(dllexport) bool TestRetired(uint64_t number) {
    return owner.retired && owner.retired(owner.context, {frame.generation, number, frame.revision});
}

extern "C" __declspec(dllexport) bool TestSubmitted() { return submitted; }

RenderRequest UNITY_INTERFACE_API UgevrD3D12Poll(uint64_t current) {
    if (current != generation || !owner.current || !requirePoll || !delivered || polling) return {};
    polling = true;
    delivered = false;
    return {Deliver, 0x12345, pollToken};
}

void* UNITY_INTERFACE_API UgevrD3D12PinTexture(uint64_t current, ID3D12Resource* texture) {
    auto address = reinterpret_cast<uintptr_t>(texture);
    if (current != generation || !address) return nullptr;
    ++pins;
    return reinterpret_cast<void*>(address == 11 ? uintptr_t{1} : address);
}


void UNITY_INTERFACE_API UgevrD3D12UnpinTexture(void* identity) {
    if (identity && pins) --pins;
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12PatternOpenVR(
    const OpenVRFrame* request, const Stereo* pair, const OpenVROwner* callbacks) {
    requirePoll = true;
    return UgevrD3D12OpenVR(request, pair, callbacks);
}

extern "C" __declspec(dllexport) unsigned TestPins() { return pins; }

namespace {
unsigned allocations;
bool badAllocation, probe;
OpenVRFrame captured{};
}

bool UNITY_INTERFACE_API UgevrD3D12AllocateFixture(uint64_t current, FixtureAllocation* output) {
    if (!output || current != generation || owner.current || copyPending || allocations) return false;
    ++allocations;
    const auto texture = [](uintptr_t id, D3D12_RESOURCE_STATES state) {
        return Texture{reinterpret_cast<ID3D12Resource*>(id), state};
    };
    constexpr auto rt = D3D12_RESOURCE_STATE_RENDER_TARGET;
    constexpr auto copy = D3D12_RESOURCE_STATE_COPY_SOURCE;
    *output = {reinterpret_cast<void*>(0x500), generation, {
        texture(21, rt), texture(22, rt), texture(23, copy), texture(24, badAllocation ? rt : copy)}};
    return true;
}

void UNITY_INTERFACE_API UgevrD3D12ReleaseFixture(void* allocation) {
    if (allocation != reinterpret_cast<void*>(0x500) || allocations != 1 || owner.current) std::abort();
    --allocations;
}

extern "C" __declspec(dllexport) unsigned TestAllocations() { return allocations; }
extern "C" __declspec(dllexport) void TestBadAllocation(bool bad) { badAllocation = bad; }

RenderRequest UNITY_INTERFACE_API UgevrD3D12PatternProbe(const OpenVRFrame* requested, const Stereo* pair) {
    if (!requested || !pair || probe || owner.current || copyPending || requested->generation != generation)
        return {};
    captured = *requested;
    probe = true;
    return UgevrD3D12Copy(requested->generation, pair);
}

bool UNITY_INTERFACE_API UgevrD3D12ReadPattern(const OpenVRFrame* requested, uint8_t* left, uint8_t* right,
    unsigned bytes, uint64_t* expected, uint64_t* observed) {
    if (!probe || !requested || !(*requested == captured) || !delivered ||
        !left || !right || !expected || !observed || bytes != 64 * 64 * 4) return false;
    left[0] = 255;
    right[1] = 255;
    *expected = 7;
    *observed = 8;
    probe = false;
    return true;
}

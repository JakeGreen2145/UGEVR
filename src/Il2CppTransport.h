#pragma once
#include "Il2CppPlayerView.h"
#include "NativeXInputFallback.h"
#include <string>

namespace ugevr::openxr { struct WarpSample; }
namespace ugevr::d3d12 { struct XRSpaceWarpFrame; }
namespace ugevr::il2cpp {
struct Il2CppStereoSubmission;
struct MotionCapture {
    void (WINAPI* callback)(int, void*){};
    void* token{};
    int tick{};
};
using IssueEvent = void (__cdecl *)(void (WINAPI*)(int), int);
enum class Backend { Invalid, OpenVR, OpenXR };
Backend SelectBackend(const std::string& preference, bool manifest, bool available);
struct Tracking {
    Il2CppMat4 head{}, eyes[2]{}, hands[2]{};
    float bounds[2][4]{};
    input::VrControllerPairState controls{};
    uint32_t width{}, height{};
    uint64_t pairs{};
    bool valid{}, accepted{};
};

// Single producer, one outstanding Unity event. Only read tracking after Join.
struct Transport {
    Backend backend{};
    Tracking tracking{};
    bool d3d12{}, bootstrap{}, failed{};
    bool Start(int graphics, IssueEvent issue, bool motion, bool spaceWarp = false);
    bool Join();
    // After Join, enqueue each signed event while its motion RTV is bound.
    MotionCapture CaptureForEye(unsigned eye) const;
    // Borrow through Join. The producer must supply verified pose continuity
    // on D3D11 or independent, encoded snapshots on D3D12.
    void Schedule(const Il2CppStereoSubmission& pair, const openxr::WarpSample* sample,
                  const d3d12::XRSpaceWarpFrame* snapshots = nullptr);
    void Schedule(void* left = nullptr, void* right = nullptr);
    void Vibrate(unsigned hand, float amplitude);
    bool Stop(bool canIssue = true);
private:
    void Enqueue(void* left, void* right, bool warp);
};
} // namespace ugevr::il2cpp

#pragma once
#include "Il2CppPlayerView.h"
#include "NativeXInputFallback.h"
#include <string>

namespace ugevr::il2cpp {
using IssueEvent = void (*)(void (WINAPI*)(int), int);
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
    bool Start(int graphics, IssueEvent issue, bool motion);
    bool Join();
    void Schedule(void* left = nullptr, void* right = nullptr);
    void Vibrate(unsigned hand, float amplitude);
    bool Stop(bool canIssue = true);
};
} // namespace ugevr::il2cpp

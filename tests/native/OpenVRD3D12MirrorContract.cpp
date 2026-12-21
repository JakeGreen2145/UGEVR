#include "../../src/OpenVRD3D12Mirror.h"
#include "../../src/OpenVRD3D12LiveOwner.h"
#include <cstdio>

int main() {
    using namespace ugevr::d3d12;
    OpenVRD3D12Mirror::Evidence exact{123, 42, {{{255, 0, 18, 255}, {0, 255, 18, 255}}}};
    if (!OpenVRD3D12Mirror::MatchPixels(18, exact) || OpenVRD3D12Mirror::MatchPixels(19, exact)) return 1;
    std::swap(exact.rgba[0], exact.rgba[1]);
    if (OpenVRD3D12Mirror::MatchPixels(18, exact)) return 2;
    OpenVRD3D12Mirror mirror;
    OpenVRD3D12ShutdownFence shutdown;
    const OpenVRFrame frame{2, 17, 1};
    if (mirror.Finish(exact) != OpenVRD3D12Mirror::Result::Refused ||
        shutdown.Retired(frame) || shutdown.AfterShutdown(frame, nullptr, nullptr)) return 3;
    OpenVRD3D12LiveOwner unbound(frame, nullptr, nullptr, nullptr, 123, {});
    const auto callbacks = unbound.Callbacks();
    if (callbacks.current(callbacks.context, frame, nullptr) ||
        callbacks.joined(callbacks.context, reinterpret_cast<void*>(1)) ||
        callbacks.retired(callbacks.context, frame) || unbound.Shutdown({}, reinterpret_cast<void*>(1)))
        return 4;
    std::puts("Mirror frame-marker and unarmed shutdown refusal controls passed.");
}

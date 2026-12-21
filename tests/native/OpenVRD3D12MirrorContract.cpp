#include "../../src/OpenVRD3D12Mirror.h"
#include "../../src/OpenVRD3D12LiveOwner.h"
#include <cstdio>

int main() {
    using namespace ugevr::d3d12;
    const OpenVRFrame frame{2, 17, 1}, stale{3, 17, 1};
    OpenVRD3D12Mirror::Evidence exact{123, 42, 42, 42, frame, 32, 32, {DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT_B8G8R8A8_UNORM}, {}, {}};
    for (unsigned eye = 0; eye < 2; ++eye)
        for (unsigned band = 0; band < 3; ++band)
            exact.rgba[eye][band] = OpenVRPatternPixel(frame, eye, band);
    if (!OpenVRD3D12Mirror::MatchPixels(frame, exact) ||
        OpenVRD3D12Mirror::MatchPixels(stale, exact)) return 1;
    auto wrong = exact;
    std::swap(wrong.rgba[0], wrong.rgba[1]);
    if (OpenVRD3D12Mirror::MatchPixels(frame, wrong)) return 2;
    wrong = exact;
    wrong.rgba[0][0] = wrong.rgba[0][1];
    if (OpenVRD3D12Mirror::MatchPixels(frame, wrong)) return 3;

    OpenVRD3D12Mirror mirror;
    OpenVRD3D12ShutdownFence shutdown;
    if (mirror.Finish(exact) != OpenVRD3D12Mirror::Result::Refused ||
        shutdown.Retired(frame) || shutdown.AfterShutdown(frame, nullptr, nullptr)) return 4;

    const auto ticket = reinterpret_cast<void*>(1);
    OpenVROutcome refused{frame, SubmissionStatus::Copy, Result::RecordingFailed, -1, -1};
    if (!OpenVRD3D12LiveOwner::Abortable(frame, &refused, ticket) ||
        !OpenVRD3D12LiveOwner::Abortable(frame, nullptr, nullptr) ||
        OpenVRD3D12LiveOwner::Abortable(frame, nullptr, ticket)) return 5;
    if (OpenVRD3D12LiveOwner::Abortable(stale, &refused, ticket)) return 6;
    for (auto transfer : {Result::Queued, Result::Pending, Result::SignalFailed, Result::DeviceLost}) {
        refused.transfer = transfer;
        if (OpenVRD3D12LiveOwner::Abortable(frame, &refused, ticket)) return 7;
    }
    refused.transfer = Result::RecordingFailed;
    refused.left = 0;
    if (OpenVRD3D12LiveOwner::Abortable(frame, &refused, ticket)) return 8;
    OpenVRD3D12LiveOwner unbound(frame, nullptr, nullptr, nullptr, 123, {});
    const auto callbacks = unbound.Callbacks();
    if (callbacks.current(callbacks.context, frame, nullptr) ||
        callbacks.joined(callbacks.context, ticket) || callbacks.retired(callbacks.context, frame) ||
        unbound.Pace() || unbound.Shutdown({}, ticket) || unbound.Abort(nullptr, nullptr))
        return 9;
    OpenVRMirrorCustody custody;
    using Result = OpenVRD3D12Mirror::Result;
    if (!custody.CanObserve()) return 10;
    custody.Started(Result::Pending);
    custody.Read(Result::Held);
    if (!custody.Observing() || !custody.Held() || custody.CanObserve()) return 11;
    custody.Reconciled(Result::Held);
    if (!custody.Observing() || custody.CanObserve()) return 12;
    custody.Reconciled(Result::Refused);
    if (custody.Observing() || custody.CanObserve()) return 13;
    custody.Started(Result::Pending);
    if (custody.Observing() || custody.CanObserve()) return 14;
    std::puts("Spatial stereo/generation markers, abort eligibility and unarmed lifecycle refusals passed.");
}

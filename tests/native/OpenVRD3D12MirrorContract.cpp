#include "../../src/OpenVRD3D12Mirror.h"
#include "../../src/OpenVRIndependentPresenter.h"
#include <cstdio>
#include <algorithm>

int main() {
    using namespace ugevr::d3d12;
    if (!(CompatibleMirrorView(DXGI_FORMAT_R8G8B8A8_TYPELESS, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB))) return 30;
    if (!(CompatibleMirrorView(DXGI_FORMAT_B8G8R8A8_TYPELESS, DXGI_FORMAT_B8G8R8A8_UNORM))) return 30;
    if (!(CompatibleMirrorView(DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM_SRGB))) return 30;
    if (!(!CompatibleMirrorView(DXGI_FORMAT_B8G8R8A8_TYPELESS, DXGI_FORMAT_R8G8B8A8_UNORM))) return 30;
    if (!(!CompatibleMirrorView(DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB))) return 30;
    if (!(!CompatibleMirrorView(DXGI_FORMAT_R8G8B8A8_TYPELESS, DXGI_FORMAT_R8G8B8A8_TYPELESS))) return 30;
    if (!(!CompatibleMirrorView(DXGI_FORMAT_R8G8B8A8_TYPELESS, DXGI_FORMAT_R8G8B8A8_UINT))) return 30;
    using MirrorResult = OpenVRD3D12Mirror::Result;
    using namespace std::chrono;
    auto now = steady_clock::time_point{};
    unsigned calls = 0;
    const auto tick = [&] { return now; };
    const auto yield = [&] { now += microseconds(500); };
    const auto complete = [&] { return ++calls == 3 ? MirrorResult::Complete : MirrorResult::Pending; };
    if (PollSameIssuer(complete, tick, yield, microseconds(2000), MirrorResult::Pending) != MirrorResult::Complete || calls != 3)
        return 31;
    calls = 0;
    const auto pending = [&] { ++calls; return MirrorResult::Pending; };
    if (PollSameIssuer(pending, tick, yield, microseconds(2000), MirrorResult::Pending) != MirrorResult::Pending || calls != 4)
        return 32;
    calls = 0;
    const auto held = [&] { ++calls; return MirrorResult::Held; };
    if (PollSameIssuer(held, tick, yield, microseconds(2000), MirrorResult::Pending) != MirrorResult::Held || calls != 1)
        return 33;
    const OpenVRFrame frame{2, 17, 1}, stale{3, 17, 1};
    OpenVRD3D12Mirror::Evidence exact{123, 42, 42, 42, 456, 1, 2, 3, 4, 10000000, frame, 32, 32, {DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT_B8G8R8A8_UNORM}, {}, {}};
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
    OpenVRD3D12LiveOwner unbound(frame, nullptr, nullptr, nullptr, {123, 456}, {});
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
    if (MirrorExtentSupported(6, 3) || !MirrorExtentSupported(6, 4) ||
        MirrorExtentSupported(2049, 4) || MirrorExtentSupported(5, 4)) return 15;
    std::array<uint8_t, 39> input{}, output{};
    for (unsigned i = 0; i < input.size(); ++i) input[i] = static_cast<uint8_t>(i);
    for (unsigned width : {1u, 4u, 9u}) {
        for (bool bgra : {false, true}) {
            output.fill(255);
            CopyMirrorRgbaRow(input.data() + 1, output.data() + 1, width, bgra);
            for (unsigned c = 0; c < width * 4; ++c) {
                const auto lane = c % 4;
                const auto expected = bgra && (lane == 0 || lane == 2)
                    ? input[1 + (c & ~3u) + (2 - lane)] : input[1 + c];
                if (output[1 + c] != expected) return 16;
            }
            if (output.front() != 255 ||
                !std::all_of(output.begin() + 1 + width * 4, output.end(),
                             [](uint8_t value) { return value == 255; })) return 17;
        }
    }
    FILETIME creation{}, exit{}, kernel{}, user{};
    if (!GetProcessTimes(GetCurrentProcess(), &creation, &exit, &kernel, &user)) return 18;
    const auto created = (uint64_t{creation.dwHighDateTime} << 32) | creation.dwLowDateTime;
    if (!MatchesLocalOpenVRScene({GetCurrentProcessId(), created}) ||
        MatchesLocalOpenVRScene({GetCurrentProcessId(), created + 1})) return 19;
    OpenVRPresentLatch associations;
    const OpenVRSceneIdentity scene{GetCurrentProcessId(), created};
    uint32_t present{};
    if (associations.Lookup(scene, frame, &present) ||
        associations.Publish(scene, frame, 0) ||
        !associations.Publish(scene, frame, UINT32_MAX) ||
        !associations.Lookup(scene, frame, &present) || present != UINT32_MAX ||
        associations.Publish(scene, frame, 42) || associations.Lookup(scene, stale, &present) ||
        associations.Lookup({scene.pid, scene.created + 1}, frame, &present)) return 20;
    OpenVRObserverTags tags;
    if (!tags.Claim(scene, frame) ||
        tags.Claim(scene, {frame.generation, frame.number, frame.revision + 1}) ||
        tags.Claim({scene.pid, scene.created + 1}, {frame.generation, frame.number + 1, frame.revision}) ||
        !tags.Claim(scene, {frame.generation, frame.number + 1, frame.revision})) return 21;
    OpenVRIndependentPresenter unadmitted(scene, scene, frame, {}, nullptr, {});
    OpenVRIndependentPresenter::Association association{};
    if (unadmitted.Arm(tags) || unadmitted.Score({}) != OpenVRIndependentPresenter::Result::Refused ||
        unadmitted.Read(association) != OpenVRIndependentPresenter::Result::Refused) return 22;
    for (unsigned path = 0; path < 4; ++path) {
        // Successful and partial submit, empty-ledger abort, prequeue refusal:
        // each terminal path runs this exact close gate before runtime shutdown.
        bool closing = false, views = path >= 2;
        unsigned releaseCalls = 0, shutdownCalls = 0;
        auto current = [] { return true; };
        auto release = [&] { ++releaseCalls; views = false; return true; };
        auto closeRuntime = [&] { ++shutdownCalls; return !views; };
        if (!CloseOpenVRPeer(closing, current, release, closeRuntime) || !closing || views ||
            releaseCalls != 1 || shutdownCalls != 1 ||
            CloseOpenVRPeer(closing, current, release, closeRuntime)) return 23;
    }
    bool closing = false;
    unsigned releases = 0, shutdowns = 0, checks = 0;
    auto release = [&] { ++releases; return false; };
    auto shutdownPeer = [&] { ++shutdowns; return true; };
    if (CloseOpenVRPeer(closing, [] { return false; }, release, shutdownPeer) || releases || shutdowns) return 24;
    if (CloseOpenVRPeer(closing, [] { return true; }, release, shutdownPeer) ||
        releases != 1 || shutdowns || closing) return 25;
    if (CloseOpenVRPeer(closing, [&] { return ++checks == 1; }, [] { return true; }, shutdownPeer) ||
        shutdowns || closing || checks != 2) return 26;
    std::puts("Spatial stereo/generation markers, abort eligibility unarmed lifecycle refusals and row conversion observer admission and prearmed close ordering passed.");
}

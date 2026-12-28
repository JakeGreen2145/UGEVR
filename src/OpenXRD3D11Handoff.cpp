#include "OpenXRD3D11Handoff.h"
#include <cmath>

namespace ugevr::openxr {
namespace {
struct CompletedEyes final : StereoSource {
    Microsoft::WRL::ComPtr<ID3D11Texture2D> left, right, depthLeft, depthRight;
    DepthPair depth{};
    WarpSample warp{};
    EyeEncoding encoding = EyeEncoding::Typed;
    EyeOrientation orientation = EyeOrientation::TopDown;
    XrExtent2Di subRectExtent{};
    Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override {
        return {left.Get(), right.Get(), encoding, depth, warp, orientation, subRectExtent};
    }
};
}

bool D3D11Handoff::Poll() {
    if (GetCurrentThreadId() != owner) return false;
    {
        std::lock_guard guard(mutex);
        if (state != State::Empty) return false;
    }
    return instance.Poll();
}

StereoReport D3D11Handoff::Predict(uint64_t generation, uint64_t number) noexcept {
    StereoReport refused{{{generation, number, 0}}, {}, {}};
    if (GetCurrentThreadId() != owner) return refused;
    {
        std::lock_guard guard(mutex);
        if (state != State::Empty || serial == INT_MAX) return refused;
    }
    auto& session = instance.session;
    if (!session || !session->frame) return refused;
    std::array<XrView, 2> views{};
    auto report = session->Predict(generation, number, views);
    if (report.outcome != Outcome::Predicted)
        return last = session->Observe({report, {}, {}});

    const auto& config = instance.Status();
    std::lock_guard guard(mutex);
    prediction = {report.frame, config.width, config.height,
        {views[0].pose, views[0].fov}, {views[1].pose, views[1].fov}};
    state = State::Available;
    return {report, {}, {}};
}

bool D3D11Handoff::Take(Prediction& output) noexcept {
    std::lock_guard guard(mutex);
    output = {};
    if (state != State::Available) return false;
    output = prediction;
    state = State::Taken;
    return true;
}

void D3D11Handoff::CaptureMotion(uint64_t number, unsigned eye) noexcept {
    if (GetCurrentThreadId() != owner) return;
    Frame frame{};
    {
        std::lock_guard guard(mutex);
        if ((state != State::Taken && state != State::Queued) || prediction.frame.number != number) return;
        frame = prediction.frame;
    }
    if (instance.session && instance.session->frame)
        instance.session->frame->CaptureMotion(frame, eye);
}

int D3D11Handoff::Queue(const Frame& id, Eyes eyes) noexcept {
    std::lock_guard guard(mutex);
    const auto& expected = prediction.frame;
    if (state != State::Taken || id.generation != expected.generation ||
        id.number != expected.number || id.displayTime != expected.displayTime ||
        (!eyes.left != !eyes.right) || (eyes.left && eyes.left == eyes.right)) return 0;
    const auto& z = eyes.depth;
    if (eyes.left && (instance.Session()->depthEnabled || instance.Session()->warpEnabled)) {
        if (!z.left || !z.right || z.left == z.right ||
            z.left == eyes.left || z.left == eyes.right || z.right == eyes.left || z.right == eyes.right) return 0;
        const bool calibrated = z.nearMeters > 0 && z.farMeters > z.nearMeters &&
            std::isfinite(z.farMeters) && z.reversed <= 1;
        if (!calibrated && !(z.verifyResolved && instance.Session()->warpEnabled)) return 0;
    } else if (z.left || z.right) return 0;
    left = eyes.left;
    right = eyes.right;
    depthLeft = z.left;
    depthRight = z.right;
    calibration = z;
    warp = eyes.warp;
    encoding = eyes.encoding;
    orientation = eyes.orientation;
    subRectExtent = eyes.subRectExtent;
    state = State::Queued;
    return ++serial;
}

bool D3D11Handoff::Resolve(int ticket) noexcept {
    if (GetCurrentThreadId() != owner) return false;
    CompletedEyes source;
    Frame id{};
    {
        std::lock_guard guard(mutex);
        if (state == State::Empty) return false;
        if (ticket && (state != State::Queued || ticket != serial)) return false;
        source.left.Swap(left);
        source.right.Swap(right);
        source.depthLeft.Swap(depthLeft);
        source.depthRight.Swap(depthRight);
        source.depth = calibration;
        source.warp = warp;
        warp = {};
        calibration = {};
        source.encoding = encoding;
        source.orientation = orientation;
        source.subRectExtent = subRectExtent;
        subRectExtent = {};
        id = prediction.frame;
        state = State::Empty;
    }
    auto& session = *instance.session;
    if (!session.frame || session.Status().generation != id.generation) return false;
    const uint32_t requestedWarp = ticket && source.left ? source.warp.continuity : 0u;
    last = session.Observe(session.frame->Finish(id, ticket && source.left ? &source : nullptr), requestedWarp);
    return true;
}

void D3D11Handoff::Stop() noexcept {
    if (GetCurrentThreadId() != owner) return;
    (void)Abandon();
    instance.Stop();
}

using RenderEvent = void (__stdcall *)(int, void*);
static void __stdcall OnRender(int ticket, void* data) noexcept {
    if (data) (void)static_cast<D3D11Handoff*>(data)->Complete(ticket);
}

extern "C" __declspec(dllexport) RenderEvent UgevrXrRenderEvent() noexcept { return OnRender; }

extern "C" __declspec(dllexport) int UgevrXrTake(D3D11Handoff* host, Prediction* output) noexcept {
    return host && output && host->Take(*output);
}

extern "C" __declspec(dllexport) int UgevrXrQueue(D3D11Handoff* host, const Frame* id,
    ID3D11Texture2D* left, ID3D11Texture2D* right) noexcept {
    return host && id ? host->Queue(*id, {left, right}) : 0;
}
}

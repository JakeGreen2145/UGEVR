#include "StagedD3D12OpenXR.h"

namespace v5xr {
namespace {
using v5copy::Result;
using Microsoft::WRL::ComPtr;

struct Completed final : xr::D3D12StagedSource {
    ComPtr<ID3D12Resource> left, right;

    Result Take(const Producer& copy, void*& token) {
        v5copy::Eyes eyes{};
        const auto state = copy.take(token, &eyes);
        left.Attach(eyes.left);
        right.Attach(eyes.right);
        if (state == Result::Ready || state == Result::Canceled || state == Result::Failed)
            token = nullptr;
        return state;
    }

    xr::D3D12Eyes Render(const xr::Frame&, const std::array<XrView, 2>&) noexcept override {
        constexpr auto state = D3D12_RESOURCE_STATE_COPY_SOURCE;
        return {nullptr, {left.Get(), state}, {right.Get(), state}};
    }
};
}

bool StagedD3D12OpenXR::Create(XrInstance instance, XrSystemId system, ID3D12Device* device,
                               uint32_t width, uint32_t height, DXGI_FORMAT color) {
    if (queue || !device || !copy.generation || !copy.stage || !copy.take || !copy.cancel) return false;
    epoch = copy.generation();
    D3D12_COMMAND_QUEUE_DESC desc{};
    desc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    if (!epoch || FAILED(device->CreateCommandQueue(&desc, IID_PPV_ARGS(&queue)))) return false;
    format = color;
    return session.Create(instance, system, device, queue.Get(), width, height, format);
}

bool StagedD3D12OpenXR::Poll() {
    if (!epoch || prediction) return false;
    if (epoch != copy.generation()) {
        (void)Stop();
        return false;
    }
    return session.Poll();
}

xr::Report StagedD3D12OpenXR::Predict(uint64_t generation, uint64_t number, uint64_t version,
                                     std::array<XrView, 2>& views) {
    using ugevr::d3d12::Result;
    if (!prediction && !token && epoch && epoch == copy.generation()) {
        const auto fence = session.Fence();
        if (fence == Result::DeviceLost) (void)Stop();
        if (fence == Result::Ready || fence == Result::Complete) {
            auto report = session.Predict(generation, number, views);
            if (report.outcome == xr::Outcome::Predicted) {
                const auto result = session.SampleInput(report.frame);
                if (result != XR_SUCCESS && result != XR_SESSION_NOT_FOCUSED) {
                    report.outcome = xr::Outcome::LossPending;
                    report.teardownRequired = true;
                    return report;
                }
                prediction = report.frame;
                revision = version;
            }
            return report;
        }
    }
    return {{generation, number, 0}};
}

v5copy::Ticket StagedD3D12OpenXR::Stage(xr::Frame frame, uint64_t version, v5copy::Eyes inputs) {
    if (!prediction || token || epoch != copy.generation() || !inputs.left || !inputs.right ||
        inputs.left == inputs.right || version != revision || frame.generation != prediction->generation ||
        frame.number != prediction->number || frame.displayTime != prediction->displayTime) return {};
    auto ticket = copy.stage(epoch, inputs, format);
    token = ticket.token;
    return ticket;
}

Progress StagedD3D12OpenXR::Finish(uint64_t currentRevision) {
    if (!prediction) return {Result::Unknown, {}};
    const auto frame = *prediction;
    if (!token) {
        prediction.reset();
        return {Result::Unknown, session.Finish(frame, nullptr)};
    }
    if (revision != currentRevision || epoch != copy.generation()) copy.cancel(token, false);
    Completed source;
    const auto state = source.Take(copy, token);
    if (state == Result::Scheduled || state == Result::Pending) return {state, {}};

    // Ready transfers unique committed textures. Transfer::Copy retains its
    // own references before Execute, even if Signal, release or end fails.
    prediction.reset();
    const bool submit = state == Result::Ready && revision == currentRevision && epoch == copy.generation();
    auto report = session.Finish(frame, submit ? &source : nullptr);
    if (token || epoch != copy.generation()) (void)session.Stop();
    return {state, report};
}

bool StagedD3D12OpenXR::Stop(bool provenDiscard) {
    if (prediction) {
        // A producer cancellation must still balance xrBeginFrame. Clear
        // ownership first so a pending GPU drain never replays xrEndFrame.
        const auto frame = *prediction;
        prediction.reset();
        (void)session.Finish(frame, nullptr);
    }
    if (token) {
        copy.cancel(token, provenDiscard);
        Completed discarded;
        discarded.Take(copy, token);
    }
    return session.Stop() && !token;
}
}

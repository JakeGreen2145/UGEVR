#include "OpenVRD3D12Submission.h"
#include <utility>

namespace ugevr::d3d12 {

bool OpenVRLease::Retire(OpenVRFrame completed) noexcept {
    if (!Held() || submitting || !(completed == frame)) return false;
    for (auto& target : targets) target.Reset();
    queue.Reset();
    return true;
}

#ifdef UGEVR_FIXTURE_SCENE
bool OpenVRLease::Park(OpenVRFrame completed, OpenVRLease& storage) noexcept {
    if (&storage == this || !Held() || submitting || !(completed == frame) || storage.Held()) return false;
    storage.frame = frame;
    storage.queue = std::move(queue);
    for (unsigned i = 0; i < 2; ++i) storage.targets[i] = std::move(targets[i]);
    return true;
}
#endif

OpenVRSubmission::OpenVRSubmission(ID3D12Device* device, ID3D12CommandQueue* direct,
                                   uint64_t generation, OpenVRLease& owner) noexcept
    : transfer(device, direct, generation), lease(owner), directQueue(direct), generationId(generation) {}

SubmissionReport OpenVRSubmission::Queue(ID3D12CommandQueue* producer, OpenVRFrame frame,
                                         const Stereo& pair, Destination destination) noexcept {
    if (failure) return {SubmissionStatus::Copy, failure};
    if (frame.generation != generationId) return {SubmissionStatus::Copy, Result::StaleGeneration};
    if (frame.number <= last.number || !frame.revision) return {SubmissionStatus::StaleFrame};
    if (lease.Held() || targets[0]) return {SubmissionStatus::Busy};
    if (!pair.secondTarget.resource) return {SubmissionStatus::Copy, Result::InvalidTexture};
    const bool shaderRead = destination == Destination::ShaderRead;
    const auto validStart = [shaderRead](D3D12_RESOURCE_STATES state) {
        return state == D3D12_RESOURCE_STATE_COPY_SOURCE ||
            (shaderRead && state == D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    };
    if (!validStart(pair.target.state) || !validStart(pair.secondTarget.state))
        return {SubmissionStatus::Copy, Result::InvalidState};

    const auto result = shaderRead ? transfer.CopyToShaderRead(producer, frame.generation, pair)
                                   : transfer.Copy(producer, frame.generation, pair);
    if (result == Result::Queued) {
        last = frame;
        targets[0] = pair.target.resource;
        targets[1] = pair.secondTarget.resource;
    } else if (result == Result::SignalFailed || result == Result::DeviceLost) {
        // A later signal can retire the commands, never authorize submission.
        failure = result;
    }
    return {SubmissionStatus::Copy, result};
}

SubmissionReport OpenVRSubmission::Poll(OpenVRFrame queued) noexcept {
    if (failure) return {SubmissionStatus::Copy, failure};
    if (!targets[0] || !(queued == last)) return {SubmissionStatus::StaleFrame};
    const auto result = transfer.Poll();
    if (result == Result::DeviceLost || result == Result::SignalFailed) {
        failure = result;
    }
    return {SubmissionStatus::Copy, result};
}

SubmissionReport OpenVRSubmission::Discard(OpenVRFrame queued) noexcept {
    const auto report = Poll(queued);
    if (report.transfer == Result::Complete) {
        for (auto& target : targets) target.Reset();
    }
    return report;
}

SubmissionReport OpenVRSubmission::Prepare(OpenVRFrame current) noexcept {
    const auto report = Poll(current);
    if (report.transfer != Result::Complete) return report;
    if (lease.Held()) return {SubmissionStatus::Busy};
    // Consume before either foreign call, including a partial rejection.
    lease.frame = last;
    lease.submitting = true;
    lease.queue = directQueue;
    lease.targets[0] = std::move(targets[0]);
    lease.targets[1] = std::move(targets[1]);
    return report;
}

SubmissionReport OpenVRSubmission::Submit(OpenVRFrame current, vr::IVRCompositor* runtime) noexcept {
    return Submit<vr::IVRCompositor>(current, runtime);
}

}

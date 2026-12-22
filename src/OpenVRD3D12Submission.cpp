#include "OpenVRD3D12Submission.h"
#include <atomic>
#include <utility>

namespace ugevr::d3d12 {

namespace {

// Private-data GUID stamping each submitted ID3D12Resource with a process-wide
// monotonic non-zero 64-bit token. Prevents address-reuse aliasing when an old
// texture is destroyed and a new texture is allocated at the same address,
// without holding an extra COM reference past OpenVRLease::Retire().
// {9B4E7C12-4F8A-4D2B-A319-7E6C5B01D842}
constexpr GUID kAppQueueTextureTokenGuid = {
    0x9b4e7c12, 0x4f8a, 0x4d2b, {0xa3, 0x19, 0x7e, 0x6c, 0x5b, 0x01, 0xd8, 0x42}
};

std::atomic<uint64_t> g_nextAppQueueTextureToken{1};

bool ReadTextureToken(ID3D12Resource* texture, uint64_t& outToken) noexcept {
    outToken = 0;
    if (!texture) return false;
    UINT size = sizeof(outToken);
    if (FAILED(texture->GetPrivateData(kAppQueueTextureTokenGuid, &size, &outToken)) ||
        size != sizeof(outToken) || outToken == 0) {
        outToken = 0;
        return false;
    }
    return true;
}

bool EnsureTextureToken(ID3D12Resource* texture, uint64_t& outToken) noexcept {
    if (ReadTextureToken(texture, outToken)) return true;
    const uint64_t assigned = g_nextAppQueueTextureToken.fetch_add(1, std::memory_order_relaxed);
    if (assigned == 0 || FAILED(texture->SetPrivateData(kAppQueueTextureTokenGuid, sizeof(assigned), &assigned))) {
        outToken = 0;
        return false;
    }
    outToken = assigned;
    return true;
}

} // namespace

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
    : transfer(device, direct, generation), lease(owner), directQueue(direct), generationId(generation) {
    if (device && direct) {
        (void)device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&appQueueFence));
        (void)direct->QueryInterface(IID_PPV_ARGS(&submitQueueIdentity));
    }
}

AppQueueCopyReceipt OpenVRSubmission::RecordAppQueueSubmit(
    ID3D12Resource* texture,
    ID3D12CommandQueue* submittedQueue,
    uint64_t frameIndex) noexcept {
    AppQueueCopyReceipt out{};
    out.texture = texture;
    out.frameIndex = frameIndex;
    if (!texture || !submittedQueue || !appQueueFence) return out;

    // Fast path: directQueue is retained for the lifetime of OpenVRSubmission and its
    // canonical IUnknown identity is cached at construction.
    Microsoft::WRL::ComPtr<IUnknown> queueId;
    IUnknown* queueIdentityPtr = nullptr;
    if (submittedQueue == directQueue && submitQueueIdentity) {
        queueIdentityPtr = submitQueueIdentity.Get();
    } else {
        if (FAILED(submittedQueue->QueryInterface(IID_PPV_ARGS(&queueId))) || !queueId) {
            return out;
        }
        queueIdentityPtr = queueId.Get();
    }

    // Bind strictly to the canonical IUnknown identity of the submitting queue.
    if (submitQueueIdentity && queueIdentityPtr != submitQueueIdentity.Get()) {
        return out;
    }

    Microsoft::WRL::ComPtr<IUnknown> texId;
    uint64_t texToken = 0;
    if (!EnsureTextureToken(texture, texToken) ||
        FAILED(texture->QueryInterface(IID_PPV_ARGS(&texId))) || !texId) {
        return out;
    }

    if (!submitQueueIdentity) {
        submitQueueIdentity = queueId;
    }

    out.textureToken = texToken;
    out.queueIdentity = queueIdentityPtr;
    const uint64_t nextVal = appQueueFenceValue + 1;
    if (SUCCEEDED(submittedQueue->Signal(appQueueFence.Get(), nextVal))) {
        appQueueFenceValue = nextVal;
        out.fenceValue = nextVal;
        out.signalSucceeded = true;
        const uint64_t completed = appQueueFence->GetCompletedValue();
        out.appQueueCopyRetired = (completed != UINT64_MAX && completed >= nextVal);
    }

    // Always append to the fixed-capacity ring (even on Signal failure) so a
    // failed Signal for a reused texture supersedes any older completed receipt.
    receipts[receiptWriteCursor] = StoredReceipt{
        texture, texId.Get(), texToken, queueIdentityPtr, frameIndex, out.fenceValue, out.signalSucceeded
    };
    receiptWriteCursor = (receiptWriteCursor + 1u) % kMaxStoredReceipts;
    if (receiptCount < kMaxStoredReceipts) receiptCount++;
    return out;
}

AppQueueCopyReceipt OpenVRSubmission::QueryAppQueueCopyRetirement(
    ID3D12Resource* texture,
    ID3D12CommandQueue* queue) const noexcept {
    AppQueueCopyReceipt out{};
    if (!texture || !queue || !appQueueFence || receiptCount == 0) return out;

    uint64_t texToken = 0;
    if (!ReadTextureToken(texture, texToken)) {
        return out;
    }

    Microsoft::WRL::ComPtr<IUnknown> texId;
    if (FAILED(texture->QueryInterface(IID_PPV_ARGS(&texId))) || !texId) {
        return out;
    }

    Microsoft::WRL::ComPtr<IUnknown> queueId;
    IUnknown* queueIdentityPtr = nullptr;
    if (queue == directQueue && submitQueueIdentity) {
        queueIdentityPtr = submitQueueIdentity.Get();
    } else {
        if (FAILED(queue->QueryInterface(IID_PPV_ARGS(&queueId))) || !queueId) {
            return out;
        }
        queueIdentityPtr = queueId.Get();
    }

    // Search newest-to-oldest so reused destination textures always evaluate
    // against their latest submission receipt. Requires BOTH canonical IUnknown
    // identity AND non-aliasing private-data token to match.
    for (size_t offset = 0; offset < receiptCount; ++offset) {
        const size_t idx = (receiptWriteCursor + kMaxStoredReceipts - 1u - offset) % kMaxStoredReceipts;
        const auto& entry = receipts[idx];
        if (entry.textureIdentity != texId.Get() || entry.textureToken != texToken) continue;

        out.texture = entry.texture;
        out.textureToken = entry.textureToken;
        out.frameIndex = entry.frameIndex;
        out.fenceValue = entry.fenceValue;
        out.queueIdentity = entry.queueIdentity;
        out.signalSucceeded = entry.signalSucceeded;

        // Wrong queue refused: canonical IUnknown identity must match.
        if (entry.queueIdentity != queueIdentityPtr) {
            out.appQueueCopyRetired = false;
            return out;
        }
        if (!entry.signalSucceeded || entry.fenceValue == 0) {
            out.appQueueCopyRetired = false;
            return out;
        }
        const uint64_t completed = appQueueFence->GetCompletedValue();
        out.appQueueCopyRetired = (completed != UINT64_MAX && completed >= entry.fenceValue);
        return out;
    }
    return out;
}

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

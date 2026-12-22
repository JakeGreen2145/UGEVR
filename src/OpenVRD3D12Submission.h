#pragma once
#include "D3D12Transfer.h"
#include "../vendor/openvr.h"
#include <wrl/client.h>
#include <array>
#include <optional>

namespace ugevr::d3d12 {

// Receipt for a single IVRCompositor::Submit() call on the app's D3D12 queue.
// Proves ONLY that work queued on D3D12TextureData_t::m_pCommandQueue prior to
// the post-Submit fence signal (including vrclient_x64.dll's copy out of
// `texture`) has retired on the GPU. Makes no claim about compositor release.
struct AppQueueCopyReceipt {
    ID3D12Resource* texture = nullptr;
    uint64_t textureToken = 0;
    uint64_t frameIndex = 0;
    uint64_t fenceValue = 0;
    IUnknown* queueIdentity = nullptr;
    bool signalSucceeded = false;
    bool appQueueCopyRetired = false;
};

struct OpenVRFrame {
    uint64_t generation, number, revision;
    bool operator==(const OpenVRFrame& other) const noexcept {
        return generation == other.generation && number == other.number && revision == other.revision;
    }
};

// The frame owner keeps this alive across adapter teardown until runtime and GPU release.
class OpenVRLease final {
public:
    OpenVRLease() = default;
    OpenVRLease(const OpenVRLease&) = delete;
    OpenVRLease& operator=(const OpenVRLease&) = delete;
    bool Held() const noexcept { return queue.Get() != nullptr; }
    [[nodiscard]] bool Retire(OpenVRFrame completed) noexcept;
#ifdef UGEVR_FIXTURE_SCENE
    // Transfer custody only. This does not establish consumer retirement.
    [[nodiscard]] bool Park(OpenVRFrame completed, OpenVRLease& storage) noexcept;
#endif
private:
    friend class OpenVRSubmission;
    OpenVRFrame frame{};
    bool submitting = false;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> queue;
    Microsoft::WRL::ComPtr<ID3D12Resource> targets[2];
};

enum class SubmissionStatus { Copy, StaleFrame, Busy, Unavailable, Submitted, Rejected };

struct SubmissionReport {
    SubmissionStatus status;
    std::optional<Result> transfer{};
    std::optional<vr::EVRCompositorError> left{}, right{};
    AppQueueCopyReceipt leftReceipt{}, rightReceipt{};
};

// Serialized with the existing frame owner. No runtime lookup or pose wait.
class OpenVRSubmission final {
public:
    OpenVRSubmission(ID3D12Device* device, ID3D12CommandQueue* direct,
                     uint64_t generation, OpenVRLease& lease) noexcept;
    enum class Destination { CopySource, ShaderRead };
    // The default restores COPY_SOURCE. The fixture opt-in leaves both
    // destinations in PIXEL_SHADER_RESOURCE after the copy fence, even on
    // discard. Reuse after Submit still requires proven consumer retirement.
    [[nodiscard]] SubmissionReport Queue(ID3D12CommandQueue* producer, OpenVRFrame frame,
                                         const Stereo& pair, Destination destination = Destination::CopySource) noexcept;
    [[nodiscard]] SubmissionReport Submit(OpenVRFrame current, vr::IVRCompositor* runtime) noexcept;
    // Abandon a superseded pair without resetting the frame high-water mark.
    [[nodiscard]] SubmissionReport Discard(OpenVRFrame queued) noexcept;

    template<class Compositor>
    [[nodiscard]] SubmissionReport Submit(OpenVRFrame current, Compositor* runtime) noexcept {
        if (!runtime) return {SubmissionStatus::Unavailable};
        auto report = Prepare(current);
        if (report.transfer != Result::Complete) return report;

        const vr::VRTextureBounds_t bounds{0.f, 1.f, 1.f, 0.f};
        const auto submit = [&](vr::EVREye eye, unsigned index, AppQueueCopyReceipt& receipt) {
            ID3D12Resource* tex = lease.targets[index].Get();
            ID3D12CommandQueue* submittedQueue = lease.queue.Get();
            vr::D3D12TextureData_t data{tex, submittedQueue, 0};
            const vr::Texture_t texture{&data, vr::TextureType_DirectX12, vr::ColorSpace_Auto};
            const auto error = runtime->Submit(eye, &texture, &bounds, vr::Submit_Default);
            receipt = RecordAppQueueSubmit(tex, data.m_pCommandQueue, current.number);
            return error;
        };
        report.left = submit(vr::Eye_Left, 0, report.leftReceipt);
        report.right = submit(vr::Eye_Right, 1, report.rightReceipt);
        lease.submitting = false;
        report.status = *report.left || *report.right ? SubmissionStatus::Rejected : SubmissionStatus::Submitted;
        return report;
    }

    // Queries whether the latest post-Submit app-queue fence for `texture` has
    // completed on the GPU. Bound to the submitting queue's canonical IUnknown
    // identity; passing any other queue returns appQueueCopyRetired == false.
    [[nodiscard]] AppQueueCopyReceipt QueryAppQueueCopyRetirement(
        ID3D12Resource* texture,
        ID3D12CommandQueue* queue) const noexcept;

private:
    struct StoredReceipt {
        ID3D12Resource* texture = nullptr;
        IUnknown* textureIdentity = nullptr;
        uint64_t textureToken = 0;
        IUnknown* queueIdentity = nullptr;
        uint64_t frameIndex = 0;
        uint64_t fenceValue = 0;
        bool signalSucceeded = false;
    };

    static constexpr size_t kMaxStoredReceipts = 32;

    AppQueueCopyReceipt RecordAppQueueSubmit(
        ID3D12Resource* texture,
        ID3D12CommandQueue* submittedQueue,
        uint64_t frameIndex) noexcept;
    SubmissionReport Poll(OpenVRFrame current) noexcept;
    SubmissionReport Prepare(OpenVRFrame current) noexcept;
    Transfer transfer;
    OpenVRLease& lease;
    ID3D12CommandQueue* const directQueue; // retained by a valid Transfer
    const uint64_t generationId;
    OpenVRFrame last{};
    Microsoft::WRL::ComPtr<ID3D12Resource> targets[2];
    Microsoft::WRL::ComPtr<ID3D12Fence> appQueueFence;
    Microsoft::WRL::ComPtr<IUnknown> submitQueueIdentity;
    uint64_t appQueueFenceValue = 0;
    std::array<StoredReceipt, kMaxStoredReceipts> receipts{};
    size_t receiptWriteCursor = 0;
    size_t receiptCount = 0;
    std::optional<Result> failure;
};

}

#pragma once
#include "D3D12Transfer.h"
#include "../vendor/openvr.h"
#include <wrl/client.h>
#include <optional>

namespace ugevr::d3d12 {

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
        const auto submit = [&](vr::EVREye eye, unsigned index) {
            vr::D3D12TextureData_t data{lease.targets[index].Get(), lease.queue.Get(), 0};
            const vr::Texture_t texture{&data, vr::TextureType_DirectX12, vr::ColorSpace_Auto};
            return runtime->Submit(eye, &texture, &bounds, vr::Submit_Default);
        };
        report.left = submit(vr::Eye_Left, 0);
        report.right = submit(vr::Eye_Right, 1);
        lease.submitting = false;
        report.status = *report.left || *report.right ? SubmissionStatus::Rejected : SubmissionStatus::Submitted;
        return report;
    }

private:
    SubmissionReport Poll(OpenVRFrame current) noexcept;
    SubmissionReport Prepare(OpenVRFrame current) noexcept;
    Transfer transfer;
    OpenVRLease& lease;
    ID3D12CommandQueue* const directQueue; // retained by a valid Transfer
    const uint64_t generationId;
    OpenVRFrame last{};
    Microsoft::WRL::ComPtr<ID3D12Resource> targets[2];
    std::optional<Result> failure;
};

}

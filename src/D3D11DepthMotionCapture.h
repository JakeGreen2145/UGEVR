#pragma once

#include "D3DDepthMotionCapture.h"
#include <cstdint>
#include <d3d11.h>
#include <wrl/client.h>

namespace ugevr::d3d11 {

using depth::DepthMotionCaptureConfig;
using depth::SubresourceSlice;

struct CapturedD3D11Snapshot {
    Microsoft::WRL::ComPtr<ID3D11Texture2D> depthTexture;
    D3D11_TEXTURE2D_DESC depthDesc{};
    SubresourceSlice depthSubresource{};
    bool depthReversedZ = false;
    uint32_t depthSceneDraws = 0;
    bool depthCapturedBeforeClear = false;

    Microsoft::WRL::ComPtr<ID3D11Texture2D> motionVectorTexture;
    D3D11_TEXTURE2D_DESC motionDesc{};
    SubresourceSlice motionSubresource{};
    uint32_t motionDraws = 0;

    bool HasDepth() const noexcept { return depthTexture != nullptr; }
    bool HasMotionVectors() const noexcept { return motionVectorTexture != nullptr; }
};

// D3D11 graphics-API boundary observer and snapshot capturer for scene depth
// and motion-vector targets. Pipeline-agnostic across Built-in, URP, HDRP, and
// Custom SRPs. All methods must be called on the D3D11 immediate-context owner.
class D3D11DepthMotionCapture final {
public:
    static constexpr size_t kMaxCandidates = 32;
    static constexpr size_t kMaxBoundRtvs = 8;

    D3D11DepthMotionCapture(ID3D11Device* device, const DepthMotionCaptureConfig& config = {}) noexcept;
    ~D3D11DepthMotionCapture() = default;
    D3D11DepthMotionCapture(const D3D11DepthMotionCapture&) = delete;
    D3D11DepthMotionCapture& operator=(const D3D11DepthMotionCapture&) = delete;

    void Configure(const DepthMotionCaptureConfig& config) noexcept;
    void Reset() noexcept;

    void BeginEye(uint64_t frameNumber, uint32_t eyeIndex = 0) noexcept;

    // Hook callbacks invoked at the ID3D11DeviceContext boundary.
    void OnOMSetRenderTargets(
        ID3D11DeviceContext* context,
        UINT numViews,
        ID3D11RenderTargetView* const* rtvs,
        ID3D11DepthStencilView* dsv) noexcept;
    void OnOMSetDepthStencilState(ID3D11DepthStencilState* state) noexcept;
    void OnClearDepthStencilView(
        ID3D11DeviceContext* context,
        ID3D11DepthStencilView* dsv,
        UINT clearFlags,
        FLOAT depth) noexcept;
    void OnDraw(ID3D11DeviceContext* context, UINT vertexOrIndexCount, UINT instanceCount = 1) noexcept;

    [[nodiscard]] CapturedD3D11Snapshot EndEye(ID3D11DeviceContext* context) noexcept;

private:
    struct BoundView {
        Microsoft::WRL::ComPtr<ID3D11Texture2D> resource;
        D3D11_TEXTURE2D_DESC desc{};
        SubresourceSlice slice{};
    };

    struct DepthEntry : BoundView, depth::DepthEvidence {};
    struct MotionEntry : BoundView, depth::MotionEvidence {};

    void ClearEyeState() noexcept;

    int32_t FindOrAddDepthIndex(const BoundView& view) noexcept;

    bool EnsureSnapshotTexture(
        const D3D11_TEXTURE2D_DESC& sourceDesc,
        const SubresourceSlice& slice,
        Microsoft::WRL::ComPtr<ID3D11Texture2D>& cache,
        D3D11_TEXTURE2D_DESC& cacheDesc) noexcept;
    bool CopyToSnapshot(
        ID3D11DeviceContext* context,
        ID3D11Texture2D* source,
        const D3D11_TEXTURE2D_DESC& sourceDesc,
        const SubresourceSlice& slice,
        Microsoft::WRL::ComPtr<ID3D11Texture2D>& cache,
        D3D11_TEXTURE2D_DESC& cacheDesc) noexcept;

    Microsoft::WRL::ComPtr<ID3D11Device> device_;
    DepthMotionCaptureConfig config_{};
    bool inEye_ = false;
    uint64_t frameNumber_ = 0;
    uint32_t eyeIndex_ = 0;

    std::array<DepthEntry, kMaxCandidates> depthEntries_{};
    size_t depthCount_ = 0;
    std::array<MotionEntry, kMaxCandidates> motionEntries_{};
    size_t motionCount_ = 0;

    static constexpr int32_t kInvalidEntryIndex = -1;
    static constexpr int32_t kUnresolvedEntryIndex = -2;

    std::array<BoundView, kMaxBoundRtvs> boundMotionRtvs_{};
    std::array<int32_t, kMaxBoundRtvs> boundMotionEntryIndices_{};
    uint32_t boundRtvCount_ = 0;
    uint32_t boundMotionRtvCount_ = 0;
    Microsoft::WRL::ComPtr<ID3D11DepthStencilView> boundDsvView_;
    BoundView boundDsv_{};
    int32_t boundDepthIndex_ = kInvalidEntryIndex;
    uintptr_t boundDepthCookie_ = 0;
    Microsoft::WRL::ComPtr<ID3D11DepthStencilState> boundDepthStencilState_;
    D3D11_COMPARISON_FUNC currentDepthFunc_ = D3D11_COMPARISON_LESS;
    bool hasDepthFunc_ = false;

    // Pre-allocated per-eye snapshot buffers (reused across frames).
    Microsoft::WRL::ComPtr<ID3D11Texture2D> depthSnapshot_[2];
    D3D11_TEXTURE2D_DESC depthSnapshotDesc_[2]{};
    Microsoft::WRL::ComPtr<ID3D11Texture2D> motionSnapshot_[2];
    D3D11_TEXTURE2D_DESC motionSnapshotDesc_[2]{};

    bool earlyDepthSnapshotted_ = false;
    uintptr_t earlyDepthCookie_ = 0;
    uintptr_t prevWinningDepth_[2]{0, 0};
    uintptr_t prevWinningMotion_[2]{0, 0};
};

} // namespace ugevr::d3d11

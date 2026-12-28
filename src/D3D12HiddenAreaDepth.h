#pragma once
#include "D3D12SpatialUpscaler.h"
#include "HiddenAreaMesh.h"

namespace ugevr::d3d12 {

class D3D12HiddenAreaDepth final : public RasterPass {
public:
    D3D12HiddenAreaDepth(ID3D12Device* owner, ID3D12Fence* completion) noexcept : RasterPass(owner, completion) {}
    bool Upload(UINT eye, const HiddenAreaMesh& mesh) noexcept;
    bool Upload(UINT eye, const float* xy, UINT vertexCount, uint64_t generation) noexcept;
    uint64_t Generation(UINT eye) const noexcept { return eye < 2 ? masks[eye].generation : 0; }
    void Clear() noexcept;
    bool Ready(UINT eye, ID3D12Resource* depth, bool reversedZ, UINT queued) noexcept;
    // Full single-eye attachment in DEPTH_WRITE before and after. Record
    // between the eye's depth clear and its first scene draw.
    bool Record(ID3D12GraphicsCommandList*, UINT eye, ID3D12Resource* depth,
                bool reversedZ, uint64_t next) noexcept;
private:
    struct Mask {
        Ptr<ID3D12Resource> vertices;
        UINT count{};
        uint64_t generation{};
    } masks[2];
    Ptr<ID3D12DescriptorHeap> heap;
    Ptr<ID3DBlob> vs[2];
    struct Pipeline {
        DXGI_FORMAT format{};
        UINT samples{};
        bool reversed{};
        Ptr<ID3D12PipelineState> state;
    } pipelines[4 * 6 * 2]; // Four depth formats, 1..32 samples, two depth conventions.
    ID3D12PipelineState* Prepare(UINT, ID3D12Resource*, bool) noexcept;
};

}

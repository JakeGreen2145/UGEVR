#pragma once
#include "D3D12Transfer.h"
#include <wrl/client.h>

namespace ugevr::d3d12 {

// Serialized recording on one direct queue. The owner must retain the pass
// until Drained() and rebind graphics state after recording. Unity does this
// via the ModifiesCommandBuffersState event flag.
class RasterPass {
    HMODULE compiler{};
protected:
    template<class T> using Ptr = Microsoft::WRL::ComPtr<T>;
    Ptr<ID3D12Device> device;
    Ptr<ID3D12Fence> fence;
    Ptr<ID3D12RootSignature> root;
    static constexpr UINT Capacity = 32;
    struct Flight {
        Ptr<ID3D12Resource> first, second;
        uint64_t retire{};
        uint64_t tag{};
    } flights[Capacity];
    uint64_t lastTag{};

    RasterPass(ID3D12Device*, ID3D12Fence*) noexcept;
    ~RasterPass() { if (compiler) FreeLibrary(compiler); }
    bool Owns(ID3D12DeviceChild*) const noexcept;
    bool CanRecord(ID3D12GraphicsCommandList*, uint64_t next) const noexcept;
    UINT Collect() noexcept;
    UINT Hold(ID3D12Resource*, ID3D12Resource*, uint64_t next) noexcept;
    bool Compile(const char*, const char*, const char*, ID3DBlob**) noexcept;
    bool CreateRoot(const D3D12_ROOT_SIGNATURE_DESC&) noexcept;
    void Bind(ID3D12GraphicsCommandList*, ID3D12PipelineState*, const D3D12_RESOURCE_DESC&) const noexcept;
public:
    RasterPass(const RasterPass&) = delete;
    RasterPass& operator=(const RasterPass&) = delete;
    bool Drained() noexcept { return Collect() == Capacity; }
    uint64_t LastTag() const noexcept { return lastTag; }
    void AdvanceSince(uint64_t tagBefore, uint64_t receipt) noexcept {
        for (auto& flight : flights)
            if (flight.retire && flight.tag > tagBefore && receipt > flight.retire)
                flight.retire = receipt;
    }
    void DiscardSince(uint64_t tagBefore) noexcept {
        for (auto& flight : flights)
            if (flight.retire && flight.tag > tagBefore) flight = {};
    }
};

class D3D12SpatialUpscaler final : public RasterPass {
public:
    D3D12SpatialUpscaler(ID3D12Device* owner, ID3D12Fence* completion) noexcept : RasterPass(owner, completion) {}
    bool Initialize() noexcept;
    // Bit 0 selects an sRGB source, bit 1 an sRGB destination for typeless storage.
    // Both resources return to their supplied states. Signal next after submission.
    bool RecordUpscale(ID3D12GraphicsCommandList*, Texture source, Texture destination,
                       float sharpness, UINT flags, uint64_t next) noexcept;
    bool PreparePair(const Stereo&, UINT leftFlags, UINT rightFlags, UINT queuedPairs) noexcept;
    bool RecordPair(ID3D12GraphicsCommandList*, const Stereo&, float sharpness,
                    UINT leftFlags, UINT rightFlags, uint64_t next) noexcept;
private:
    Ptr<ID3DBlob> vs, ps;
    Ptr<ID3D12DescriptorHeap> srv, rtv;
    UINT stride{};
    struct Pipeline {
        DXGI_FORMAT format{};
        Ptr<ID3D12PipelineState> state;
    } pipelines[12];
    ID3D12PipelineState* Prepare(Texture, Texture, UINT) noexcept;
    void Draw(ID3D12GraphicsCommandList*, Texture, Texture, float, UINT, uint64_t, ID3D12PipelineState*) noexcept;
};

}

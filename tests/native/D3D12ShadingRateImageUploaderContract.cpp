#include "../../src/D3D12ShadingRateImageUploader.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dxgi1_4.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::vrs;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

ULONG RefCount(IUnknown* obj) {
    obj->AddRef();
    return obj->Release();
}

struct WarpD3D12 {
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;

    WarpD3D12() {
        ComPtr<IDXGIFactory4> factory;
        ComPtr<IDXGIAdapter> adapter;
        Check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))), "DXGI factory");
        Check(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&adapter))), "WARP adapter");
        Check(SUCCEEDED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device))), "D3D12 WARP device");
        D3D12_COMMAND_QUEUE_DESC qd{};
        qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        Check(SUCCEEDED(device->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue))), "Direct queue");
    }

    void ExecuteAndWait(ID3D12GraphicsCommandList* list) {
        Check(SUCCEEDED(list->Close()), "Close cmdList");
        ID3D12CommandList* lists[] = {list};
        queue->ExecuteCommandLists(1, lists);
        ComPtr<ID3D12Fence> fence;
        Check(SUCCEEDED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))), "CreateFence");
        Check(SUCCEEDED(queue->Signal(fence.Get(), 1)), "Signal fence");
        const auto start = GetTickCount64();
        while (fence->GetCompletedValue() == 0) {
            Check(GetTickCount64() - start < 5000, "GPU fence timeout");
            Sleep(1);
        }
    }
};

void TestD3D12SriUploadReadbackAndFenceRetirement() {
    WarpD3D12 warp;

    // QueryCapabilities succeeds cleanly without crashing regardless of WARP tier.
    const auto caps = D3D12ShadingRateImageUploader::QueryCapabilities(warp.device.Get());
    (void)caps;

    const XrFovf symFov{-0.8f, 0.8f, 0.8f, -0.8f};
    GazeSample centerGaze{};
    centerGaze.valid = true;
    centerGaze.pose.orientation = {0.0f, 0.0f, 0.0f, 1.0f};

    FoveationConfig cfg{};
    cfg.preset = FoveationPreset::Balanced;
    cfg.tileSize = 16;
    cfg.allow4x4Outer = true;
    ShadingRateImagePlan plan{};
    Check(GenerateShadingRateImage(512, 512, symFov, centerGaze, cfg, plan), "Generate 32x32 SRI plan");

    D3D12ShadingRateImageUploader uploader(warp.device.Get());
    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "cmd");

    // 1. Reject completionFenceValue == 0.
    ComPtr<ID3D12Resource> sri;
    Check(!uploader.Upload(cmd.Get(), plan, 0, 0, sri) && !sri, "Reject zero completionFenceValue");

    // 2. Upload 32x32 R8_UINT SRI at fence 7.
    Check(uploader.Upload(cmd.Get(), plan, 0, 7, sri) && sri, "Upload 32x32 SRI at fence 7");
    Check(uploader.InFlightResourceCount() == 2, "Retains staging + destination resources");

    // 3. Replace SRI with a 16x16 resolution BEFORE retiring fence 7 -> earlier SRI stays alive!
    ShadingRateImagePlan smallerPlan{};
    Check(GenerateShadingRateImage(256, 256, symFov, centerGaze, cfg, smallerPlan), "Generate 16x16 SRI plan");
    ComPtr<ID3D12Resource> sri2;
    Check(uploader.Upload(cmd.Get(), smallerPlan, 0, 8, sri2) && sri2 && sri2.Get() != sri.Get(),
          "Upload 16x16 replacement SRI at fence 8");
    Check(RefCount(sri.Get()) > 1, "Earlier 32x32 SRI stays alive in retirement queue before fence 7");

    // Execute GPU upload and read back the 32x32 SRI texture from SHADING_RATE_SOURCE!
    const auto desc = sri->GetDesc();
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT fp{};
    UINT64 rbBytes = 0;
    warp.device->GetCopyableFootprints(&desc, 0, 1, 0, &fp, nullptr, nullptr, &rbBytes);
    D3D12_HEAP_PROPERTIES rbHeap{};
    rbHeap.Type = D3D12_HEAP_TYPE_READBACK;
    D3D12_RESOURCE_DESC rbBuf{};
    rbBuf.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    rbBuf.Width = rbBytes;
    rbBuf.Height = rbBuf.DepthOrArraySize = rbBuf.MipLevels = 1;
    rbBuf.SampleDesc.Count = 1;
    rbBuf.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    ComPtr<ID3D12Resource> readback;
    Check(SUCCEEDED(warp.device->CreateCommittedResource(&rbHeap, D3D12_HEAP_FLAG_NONE, &rbBuf,
        D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&readback))), "readback buf");

    D3D12_RESOURCE_BARRIER toCopy{};
    toCopy.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    toCopy.Transition = {sri.Get(), 0, D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE, D3D12_RESOURCE_STATE_COPY_SOURCE};
    cmd->ResourceBarrier(1, &toCopy);
    D3D12_TEXTURE_COPY_LOCATION dst{readback.Get(), D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT};
    dst.PlacedFootprint = fp;
    D3D12_TEXTURE_COPY_LOCATION src{sri.Get(), D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX};
    src.SubresourceIndex = 0;
    cmd->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);

    warp.ExecuteAndWait(cmd.Get());

    void* mapped = nullptr;
    Check(SUCCEEDED(readback->Map(0, nullptr, &mapped)), "Map readback");
    const auto* bytes = static_cast<const uint8_t*>(mapped);
    for (uint32_t y = 0; y < plan.tilesHeight; ++y) {
        const auto* row = bytes + static_cast<size_t>(y) * fp.Footprint.RowPitch;
        for (uint32_t x = 0; x < plan.tilesWidth; ++x) {
            Check(row[x] == plan.tiles[static_cast<size_t>(y) * plan.tilesWidth + x],
                  "GPU SRI byte matches CPU plan");
        }
    }
    const D3D12_RANGE written{};
    readback->Unmap(0, &written);

    // 4. Retire fence 7 -> releases earlier 32x32 SRI; fence 8 -> empties queue.
    Check(uploader.RetireCompleted(6) == 4, "Fence 6 keeps fence 7 and 8 resources alive");
    Check(uploader.RetireCompleted(7) == 2, "Fence 7 retires earlier 32x32 SRI + staging");
    Check(RefCount(sri.Get()) == 1, "Earlier 32x32 SRI has only caller ref after fence 7");
    Check(uploader.RetireCompleted(8) == 0, "Fence 8 retires all remaining resources");
}

} // namespace

int main() {
    TestD3D12SriUploadReadbackAndFenceRetirement();
    std::printf("D3D12ShadingRateImageUploaderContract: ALL PASSED\n");
    return 0;
}

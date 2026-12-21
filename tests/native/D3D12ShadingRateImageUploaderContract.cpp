#include "../../src/D3D12ShadingRateImageUploader.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dxgi1_4.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::vrs;
using ugevr::depth::CapturePassKind;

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

struct SinkSpy {
    int setRateCalls = 0;
    int setImageCalls = 0;
    ID3D12Resource* lastImage = nullptr;
};

VrsCommandSink MakeSpySink(SinkSpy& spy) {
    VrsCommandSink s{};
    s.context = &spy;
    s.setShadingRate = [](void* ctx, D3D12_SHADING_RATE, const D3D12_SHADING_RATE_COMBINER*) {
        static_cast<SinkSpy*>(ctx)->setRateCalls++;
    };
    s.setShadingRateImage = [](void* ctx, ID3D12Resource* img) {
        auto* sp = static_cast<SinkSpy*>(ctx);
        sp->setImageCalls++;
        sp->lastImage = img;
    };
    return s;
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

void TestD3D12SriUploadCapabilityGatingAndDrawFenceLifetime() {
    WarpD3D12 warp;

    // QueryCapabilities succeeds cleanly without crashing regardless of WARP tier.
    const auto realCaps = D3D12ShadingRateImageUploader::QueryCapabilities(warp.device.Get());
    (void)realCaps;

    const XrFovf symFov{-0.8f, 0.8f, 0.8f, -0.8f};
    GazeSample centerGaze{};
    centerGaze.valid = true;
    centerGaze.pose.orientation = {0.0f, 0.0f, 0.0f, 1.0f};

    FoveationConfig cfg4x4{};
    cfg4x4.preset = FoveationPreset::Balanced;
    cfg4x4.tileSize = 16;
    cfg4x4.allow4x4Outer = true;
    ShadingRateImagePlan plan4x4{};
    Check(GenerateShadingRateImage(512, 512, symFov, centerGaze, cfg4x4, plan4x4), "Generate 32x32 4x4 SRI plan");

    FoveationConfig cfg2x2 = cfg4x4;
    cfg2x2.allow4x4Outer = false;
    ShadingRateImagePlan plan2x2{};
    Check(GenerateShadingRateImage(512, 512, symFov, centerGaze, cfg2x2, plan2x2), "Generate 32x32 2x2 SRI plan");

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "cmd");

    // 1. Capability gating when Tier-2 VRS is unsupported:
    //    - Upload MUST fail closed BEFORE recording any GPU commands or transitions!
    //    - ApplyForPass MUST return false with ZERO VRS commands even on UI reset!
    D3D12VrsCapabilities noTier2Caps{};
    noTier2Caps.tier = D3D12_VARIABLE_SHADING_RATE_TIER_NOT_SUPPORTED;
    noTier2Caps.tileSize = 0;
    noTier2Caps.additionalShadingRatesSupported = false;
    noTier2Caps.tier2Supported = false;
    D3D12ShadingRateImageUploader unsupportedUploader(warp.device.Get(), &noTier2Caps);

    ComPtr<ID3D12Resource> tmpSri;
    Check(!unsupportedUploader.Upload(cmd.Get(), plan4x4, 0, 1, tmpSri) && !tmpSri &&
          unsupportedUploader.InFlightResourceCount() == 0,
          "Reject 4x4 Upload on unsupported Tier-2 device before recording commands");
    Check(!unsupportedUploader.Upload(cmd.Get(), plan2x2, 0, 1, tmpSri) && !tmpSri &&
          unsupportedUploader.InFlightResourceCount() == 0,
          "Reject 2x2 Upload on unsupported Tier-2 device before recording commands");

    SinkSpy unsupportedSpy{};
    auto unsupportedSink = MakeSpySink(unsupportedSpy);
    Check(!unsupportedUploader.ApplyForPass(nullptr, tmpSri.Get(), CapturePassKind::SceneOpaque,
                                            FoveationPreset::Balanced, 2, &unsupportedSink),
          "ApplyForPass SceneOpaque returns false when Tier-2 unsupported");
    Check(!unsupportedUploader.ApplyForPass(nullptr, nullptr, CapturePassKind::UiOverlay,
                                            FoveationPreset::Balanced, 0, &unsupportedSink),
          "ApplyForPass UiOverlay reset returns false when Tier-2 unsupported");
    Check(unsupportedSpy.setRateCalls == 0 && unsupportedSpy.setImageCalls == 0,
          "Zero VRS commands issued when Tier-2 unsupported");

    // 1b. Tier-2 VRS supported WITHOUT AdditionalShadingRatesSupported (2x2 max) and tileSize=16:
    //     - Reject 4x4 rates, reject mismatched plan.tileSize (e.g. 8 != 16), accept matching 2x2 plan!
    D3D12VrsCapabilities tier2No4x4Caps{};
    tier2No4x4Caps.tier = D3D12_VARIABLE_SHADING_RATE_TIER_2;
    tier2No4x4Caps.tileSize = 16;
    tier2No4x4Caps.additionalShadingRatesSupported = false;
    tier2No4x4Caps.tier2Supported = true;
    D3D12ShadingRateImageUploader tier2No4x4Uploader(warp.device.Get(), &tier2No4x4Caps);

    Check(!tier2No4x4Uploader.Upload(cmd.Get(), plan4x4, 0, 1, tmpSri) && !tmpSri,
          "Reject 4x4 SRI when additionalShadingRatesSupported == false");
    FoveationConfig cfgWrongTile = cfg2x2;
    cfgWrongTile.tileSize = 8; // device reports tileSize == 16
    ShadingRateImagePlan wrongTilePlan{};
    Check(GenerateShadingRateImage(256, 256, symFov, centerGaze, cfgWrongTile, wrongTilePlan), "Generate 8px-tile plan");
    Check(!tier2No4x4Uploader.Upload(cmd.Get(), wrongTilePlan, 0, 1, tmpSri) && !tmpSri,
          "Reject Upload when plan.tileSize (8) != device tileSize (16)");
    Check(tier2No4x4Uploader.Upload(cmd.Get(), plan2x2, 0, 1, tmpSri) && tmpSri,
          "Accept 2x2-only SRI matching device tileSize == 16");

    // 2. Full Tier-2 VRS + 4x4 uploader: upload, bind at draw fence 12, then resize BEFORE draw fence 12 retires!
    D3D12VrsCapabilities fullCaps{};
    fullCaps.tier = D3D12_VARIABLE_SHADING_RATE_TIER_2;
    fullCaps.tileSize = 16;
    fullCaps.additionalShadingRatesSupported = true;
    fullCaps.tier2Supported = true;
    D3D12ShadingRateImageUploader uploader(warp.device.Get(), &fullCaps);

    // Reject completionFenceValue == 0 on Upload and drawCompletionFenceValue == 0 on ApplyForPass bind.
    ComPtr<ID3D12Resource> sri;
    Check(!uploader.Upload(cmd.Get(), plan4x4, 0, 0, sri) && !sri, "Reject zero upload completionFenceValue");
    Check(uploader.Upload(cmd.Get(), plan4x4, 0, 7, sri) && sri, "Upload 32x32 4x4 SRI at upload fence 7");

    SinkSpy spy{};
    auto sink = MakeSpySink(spy);
    Check(!uploader.ApplyForPass(nullptr, sri.Get(), CapturePassKind::SceneOpaque,
                                 FoveationPreset::Balanced, 0, &sink),
          "Reject zero drawCompletionFenceValue when binding SRI");
    Check(uploader.ApplyForPass(nullptr, sri.Get(), CapturePassKind::SceneOpaque,
                                FoveationPreset::Balanced, 12, &sink) &&
          spy.lastImage == sri.Get(),
          "Bind 32x32 SRI for SceneOpaque at draw fence 12");
    Check(uploader.ApplyForPass(nullptr, sri.Get(), CapturePassKind::UiOverlay,
                                FoveationPreset::Balanced, 0, &sink) &&
          spy.lastImage == nullptr,
          "Reset VRS to 1x1 (null SRI) on UiOverlay pass");

    // Execute GPU upload for fence 7 and verify exact byte-for-byte readback of 32x32 4x4 SRI!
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
    for (uint32_t y = 0; y < plan4x4.tilesHeight; ++y) {
        const auto* row = bytes + static_cast<size_t>(y) * fp.Footprint.RowPitch;
        for (uint32_t x = 0; x < plan4x4.tilesWidth; ++x) {
            Check(row[x] == plan4x4.tiles[static_cast<size_t>(y) * plan4x4.tilesWidth + x],
                  "GPU SRI byte matches CPU plan");
        }
    }
    const D3D12_RANGE written{};
    readback->Unmap(0, &written);

    // Now simulate upload fence 7 completed, then a resize replaces the cached eye SRI at
    // upload fence 8 on a fresh command list, and fence 8 completes — sri MUST STILL stay
    // alive because draw fence 12 has not retired yet!
    uploader.RetireCompleted(7);
    ComPtr<ID3D12CommandAllocator> alloc2;
    ComPtr<ID3D12GraphicsCommandList> cmd2;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc2))), "alloc2");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc2.Get(), nullptr, IID_PPV_ARGS(&cmd2))), "cmd2");

    ShadingRateImagePlan smallerPlan{};
    Check(GenerateShadingRateImage(256, 256, symFov, centerGaze, cfg4x4, smallerPlan), "Generate 16x16 SRI plan");
    ComPtr<ID3D12Resource> sri2;
    Check(uploader.Upload(cmd2.Get(), smallerPlan, 0, 8, sri2) && sri2 && sri2.Get() != sri.Get(),
          "Replace cached eye SRI with 16x16 resize at fence 8");
    warp.ExecuteAndWait(cmd2.Get());
    uploader.RetireCompleted(8);
    Check(RefCount(sri.Get()) > 1, "Bound 32x32 SRI stays alive after upload fence 7 + resize fence 8 until draw fence 12");

    // Retire draw fence 12 -> releases bound 32x32 SRI cleanly!
    Check(uploader.RetireCompleted(11) == 1, "Fence 11 still keeps draw-fence-12 SRI alive");
    Check(uploader.RetireCompleted(12) == 0, "Fence 12 retires draw-bound SRI cleanly");
    Check(RefCount(sri.Get()) == 1, "Earlier 32x32 SRI has only caller ref after draw fence 12");
}

void TestStagingPoolReuseAndResetAfterGpuDrain() {
    WarpD3D12 warp;

    D3D12VrsCapabilities fullCaps{};
    fullCaps.tier = D3D12_VARIABLE_SHADING_RATE_TIER_2;
    fullCaps.tileSize = 16;
    fullCaps.additionalShadingRatesSupported = true;
    fullCaps.tier2Supported = true;
    D3D12ShadingRateImageUploader uploader(warp.device.Get(), &fullCaps);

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

    // 1. Upload at fence 20, execute & wait, retire -> staging buffer recycled into pool.
    ComPtr<ID3D12CommandAllocator> alloc1;
    ComPtr<ID3D12GraphicsCommandList> cmd1;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc1))), "alloc1");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc1.Get(), nullptr, IID_PPV_ARGS(&cmd1))), "cmd1");
    ComPtr<ID3D12Resource> sri1;
    Check(uploader.Upload(cmd1.Get(), plan, 0, 20, sri1) && sri1, "Initial upload at fence 20");
    warp.ExecuteAndWait(cmd1.Get());
    Check(uploader.RetireCompleted(20) == 0, "Retire fence 20 clears in-flight list");
    Check(uploader.PooledStagingBufferCount() == 1, "Completed staging buffer recycled into pool");

    // 2. Second upload at fence 21 reuses the pooled staging buffer; drain GPU without
    //    calling RetireCompleted(21), then Reset() with pending work.
    ComPtr<ID3D12CommandAllocator> alloc2;
    ComPtr<ID3D12GraphicsCommandList> cmd2;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc2))), "alloc2");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc2.Get(), nullptr, IID_PPV_ARGS(&cmd2))), "cmd2");
    ComPtr<ID3D12Resource> sri2;
    Check(uploader.Upload(cmd2.Get(), plan, 0, 21, sri2) && sri2, "Second upload at fence 21 reuses pooled staging buffer");
    Check(uploader.PooledStagingBufferCount() == 0 && uploader.PendingRetirementCount() > 0,
          "Pooled staging buffer checked out into in-flight queue");
    warp.ExecuteAndWait(cmd2.Get());

    sri1.Reset();
    uploader.Reset();
    Check(uploader.PendingRetirementCount() == 0 && uploader.PooledStagingBufferCount() == 0,
          "Reset after GPU drain clears all pending and pooled resources");
    Check(RefCount(sri2.Get()) == 1, "Reset releases all internal references to prior SRI without leaks");

    // 3. Clean re-upload after Reset succeeds and produces a fresh eye SRI texture.
    ComPtr<ID3D12CommandAllocator> alloc3;
    ComPtr<ID3D12GraphicsCommandList> cmd3;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc3))), "alloc3");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc3.Get(), nullptr, IID_PPV_ARGS(&cmd3))), "cmd3");
    ComPtr<ID3D12Resource> sri3;
    Check(uploader.Upload(cmd3.Get(), plan, 0, 22, sri3) && sri3 && sri3.Get() != sri2.Get(),
          "Clean re-upload after Reset allocates fresh SRI");
    warp.ExecuteAndWait(cmd3.Get());
    Check(uploader.RetireCompleted(22) == 0 && uploader.PooledStagingBufferCount() == 1,
          "Post-Reset upload retires and recycles cleanly");
}

} // namespace

int main() {
    TestD3D12SriUploadCapabilityGatingAndDrawFenceLifetime();
    TestStagingPoolReuseAndResetAfterGpuDrain();
    std::printf("D3D12ShadingRateImageUploaderContract: ALL PASSED\n");
    return 0;
}

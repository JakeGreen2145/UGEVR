#include "../../src/D3D12DepthMotionCapture.h"
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dxgi1_4.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::d3d12;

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

float HalfToFloat(uint16_t h) {
    const uint32_t sign = (h & 0x8000u) << 16;
    const uint32_t exp = (h >> 10) & 0x1Fu;
    const uint32_t mant = h & 0x03FFu;
    uint32_t bits = 0;
    if (exp == 0) bits = sign;
    else if (exp == 31) bits = sign | 0x7F800000u | (mant << 13);
    else bits = sign | ((exp + 112u) << 23) | (mant << 13);
    float out = 0.0f;
    std::memcpy(&out, &bits, sizeof(out));
    return out;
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

ComPtr<ID3D12Resource> CreateTex2D(
    ID3D12Device* device,
    UINT w,
    UINT h,
    DXGI_FORMAT fmt,
    D3D12_RESOURCE_FLAGS flags,
    D3D12_RESOURCE_STATES initialState,
    const D3D12_CLEAR_VALUE* clearVal = nullptr) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = w;
    desc.Height = h;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.Format = fmt;
    desc.SampleDesc.Count = 1;
    desc.Flags = flags;
    ComPtr<ID3D12Resource> res;
    Check(SUCCEEDED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, initialState, clearVal, IID_PPV_ARGS(&res))), "CreateTex2D");
    return res;
}

void ReadbackTexture(
    WarpD3D12& warp,
    ID3D12Resource* tex,
    D3D12_RESOURCE_STATES currentState,
    void* outCenterPixel,
    size_t pixelBytes,
    UINT cx,
    UINT cy) {
    const auto desc = tex->GetDesc();
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT fp{};
    UINT64 bytes = 0;
    warp.device->GetCopyableFootprints(&desc, 0, 1, 0, &fp, nullptr, nullptr, &bytes);

    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_READBACK;
    D3D12_RESOURCE_DESC buf{};
    buf.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    buf.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    buf.Width = bytes;
    buf.Height = buf.DepthOrArraySize = buf.MipLevels = 1;
    buf.SampleDesc.Count = 1;
    ComPtr<ID3D12Resource> staging;
    Check(SUCCEEDED(warp.device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buf, D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&staging))), "Readback staging");

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> list;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "rb alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&list))), "rb list");

    if (currentState != D3D12_RESOURCE_STATE_COPY_SOURCE) {
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition = {tex, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, currentState, D3D12_RESOURCE_STATE_COPY_SOURCE};
        list->ResourceBarrier(1, &b);
    }
    D3D12_TEXTURE_COPY_LOCATION dst{staging.Get(), D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT};
    dst.PlacedFootprint = fp;
    D3D12_TEXTURE_COPY_LOCATION src{tex, D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX};
    src.SubresourceIndex = 0;
    list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    if (currentState != D3D12_RESOURCE_STATE_COPY_SOURCE) {
        D3D12_RESOURCE_BARRIER b{};
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition = {tex, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, D3D12_RESOURCE_STATE_COPY_SOURCE, currentState};
        list->ResourceBarrier(1, &b);
    }
    warp.ExecuteAndWait(list.Get());

    void* mapped = nullptr;
    Check(SUCCEEDED(staging->Map(0, nullptr, &mapped)), "Map staging");
    const auto* row = static_cast<const BYTE*>(mapped) + cy * fp.Footprint.RowPitch;
    std::memcpy(outCenterPixel, row + cx * pixelBytes, pixelBytes);
    const D3D12_RANGE written{};
    staging->Unmap(0, &written);
}

void TestD3D12PreClearDepthAndMotionCapture() {
    WarpD3D12 warp;
    constexpr UINT kW = 64, kH = 48;

    D3D12_CLEAR_VALUE depthClear{};
    depthClear.Format = DXGI_FORMAT_D32_FLOAT;
    depthClear.DepthStencil.Depth = 0.0f;

    auto shadowTex = CreateTex2D(warp.device.Get(), 128, 128, DXGI_FORMAT_R32_TYPELESS,
                                 D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear);
    auto colorTex = CreateTex2D(warp.device.Get(), kW, kH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
    auto depthTex = CreateTex2D(warp.device.Get(), kW, kH, DXGI_FORMAT_R32_TYPELESS,
                                D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear);
    auto mvTex = CreateTex2D(warp.device.Get(), kW, kH, DXGI_FORMAT_R16G16_FLOAT,
                             D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);

    const ULONG depthRefsBefore = RefCount(depthTex.Get());
    const ULONG mvRefsBefore = RefCount(mvTex.Get());

    // Descriptor heaps
    D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 2, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    D3D12_DESCRIPTOR_HEAP_DESC dsvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 2, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    ComPtr<ID3D12DescriptorHeap> rtvHeap, dsvHeap;
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap))), "rtvHeap");
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&dsvHeapDesc, IID_PPV_ARGS(&dsvHeap))), "dsvHeap");

    const UINT rtvInc = warp.device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    const UINT dsvInc = warp.device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
    D3D12_CPU_DESCRIPTOR_HANDLE colorRtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE mvRtv{colorRtv.ptr + rtvInc};
    D3D12_CPU_DESCRIPTOR_HANDLE shadowDsv = dsvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE sceneDsv{shadowDsv.ptr + dsvInc};

    D3D12_DEPTH_STENCIL_VIEW_DESC dsv32{};
    dsv32.Format = DXGI_FORMAT_D32_FLOAT;
    dsv32.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;

    warp.device->CreateRenderTargetView(colorTex.Get(), nullptr, colorRtv);
    warp.device->CreateRenderTargetView(mvTex.Get(), nullptr, mvRtv);
    warp.device->CreateDepthStencilView(shadowTex.Get(), &dsv32, shadowDsv);
    warp.device->CreateDepthStencilView(depthTex.Get(), &dsv32, sceneDsv);

    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = kW;
    cfg.expectedHeight = kH;
    cfg.minSceneDimension = 32;
    cfg.minSceneDrawCalls = 2;
    D3D12DepthMotionCapture capture(warp.device.Get(), cfg);

    // Register initial resource states and descriptors via device hooks
    capture.OnCreateResourceState(shadowTex.Get(), D3D12_RESOURCE_STATE_DEPTH_WRITE);
    capture.OnCreateResourceState(colorTex.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET);
    capture.OnCreateResourceState(depthTex.Get(), D3D12_RESOURCE_STATE_DEPTH_WRITE);
    capture.OnCreateResourceState(mvTex.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET);
    capture.OnCreateRenderTargetView(colorTex.Get(), nullptr, colorRtv);
    capture.OnCreateRenderTargetView(mvTex.Get(), nullptr, mvRtv);
    capture.OnCreateDepthStencilView(shadowTex.Get(), &dsv32, shadowDsv);
    capture.OnCreateDepthStencilView(depthTex.Get(), &dsv32, sceneDsv);

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "cmd");

    capture.BeginEye(1, 0);

    // 1. Shadow pass (128x128 depth-only -> must be ignored)
    capture.OnClearDepthStencilView(cmd.Get(), shadowDsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f);
    cmd->ClearDepthStencilView(shadowDsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f, 0, 0, nullptr);
    capture.OnOMSetRenderTargets(0, nullptr, FALSE, &shadowDsv);
    for (int i = 0; i < 6; ++i) capture.OnDraw(300, 1);

    // 2. Scene opaque pass (reverse-Z clear to 0.0f, then write 0.625f into center rect via ClearDepthStencilView rect to test exact GPU pixel fidelity without PSO boilerplate)
    capture.OnClearDepthStencilView(cmd.Get(), sceneDsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f);
    cmd->ClearDepthStencilView(sceneDsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f, 0, 0, nullptr);
    const D3D12_RECT centerRect{16, 12, 48, 36};
    cmd->ClearDepthStencilView(sceneDsv, D3D12_CLEAR_FLAG_DEPTH, 0.625f, 0, 1, &centerRect);
    capture.OnOMSetRenderTargets(1, &colorRtv, FALSE, &sceneDsv);
    for (int i = 0; i < 4; ++i) capture.OnDraw(120, 1);

    // 3. Motion vector pass (RG16F paired with scene depth, clear to (0.25f, -0.5f))
    const float mvVal[4] = {0.25f, -0.5f, 0.0f, 0.0f};
    cmd->ClearRenderTargetView(mvRtv, mvVal, 0, nullptr);
    capture.OnOMSetRenderTargets(1, &mvRtv, FALSE, &sceneDsv);
    capture.OnDraw(3, 1);

    // 4. UI overlay clears scene depth to 0.0f -> capture MUST snapshot scene depth BEFORE this clear!
    capture.OnClearDepthStencilView(cmd.Get(), sceneDsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f);
    cmd->ClearDepthStencilView(sceneDsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f, 0, 0, nullptr);

    auto snap = capture.EndEye(cmd.Get(), 1);
    Check(snap.HasDepth(), "D3D12 depth snapshot recorded");
    Check(snap.HasMotionVectors(), "D3D12 motion vector snapshot recorded");
    Check(snap.depthReversedZ, "D3D12 reverse-Z detected");
    Check(snap.depthCapturedBeforeClear, "D3D12 depth snapshotted before UI clear");
    Check(snap.depthDesc.Width == kW && snap.depthDesc.Height == kH, "D3D12 depth dimensions");
    Check(snap.motionViewFormat == DXGI_FORMAT_R16G16_FLOAT, "D3D12 RG16F motion format");
    Check(capture.InFlightResourceCount() == 4, "Both source and destination refs retained until GPU fence retirement");

    warp.ExecuteAndWait(cmd.Get());
    Check(capture.RetireCompleted(0) == 4, "Earlier fence value does not retire fence-1 copies");
    Check(capture.RetireCompleted(1) == 0, "Fence-1 completion retires all copied source and destination refs");

    // Readback captured depth snapshot -> must be 0.625f at center!
    float capturedDepth = 0.0f;
    ReadbackTexture(warp, snap.depthResource.Get(), D3D12_RESOURCE_STATE_COPY_DEST, &capturedDepth, sizeof(float), kW / 2, kH / 2);
    Check(std::fabs(capturedDepth - 0.625f) < 1e-4f, "D3D12 captured depth pixel equals 0.625f despite UI clear");

    // Verify original depthTex really was cleared to 0.0f
    float originalDepth = -1.0f;
    ReadbackTexture(warp, depthTex.Get(), D3D12_RESOURCE_STATE_DEPTH_WRITE, &originalDepth, sizeof(float), kW / 2, kH / 2);
    Check(std::fabs(originalDepth - 0.0f) < 1e-4f, "D3D12 original depthTex was cleared to 0.0f");

    // Readback captured motion vector snapshot -> must be (0.25f, -0.5f)
    uint16_t mvHalf[2]{};
    ReadbackTexture(warp, snap.motionVectorResource.Get(), D3D12_RESOURCE_STATE_COPY_DEST, mvHalf, sizeof(mvHalf), kW / 2, kH / 2);
    Check(std::fabs(HalfToFloat(mvHalf[0]) - 0.25f) < 1e-3f &&
          std::fabs(HalfToFloat(mvHalf[1]) - (-0.5f)) < 1e-3f,
          "D3D12 captured motion vector pixel equals (0.25, -0.5)");

    // Zero COM ref leaks on Unity's resources
    snap = {};
    capture.Reset();
    cmd.Reset();
    alloc.Reset();
    Check(RefCount(depthTex.Get()) == depthRefsBefore, "Zero COM ref leaks on D3D12 depthTex");
    Check(RefCount(mvTex.Get()) == mvRefsBefore, "Zero COM ref leaks on D3D12 mvTex");
}

void TestD3D12SubresourceSliceAndReleasedOwnerBeforeEndEye() {
    WarpD3D12 warp;
    constexpr UINT kBaseW = 64, kBaseH = 48;
    constexpr UINT kMipW = 32, kMipH = 24;

    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;

    auto makeArr = [&](DXGI_FORMAT fmt, D3D12_RESOURCE_FLAGS flags, D3D12_RESOURCE_STATES state, const D3D12_CLEAR_VALUE* cv) {
        D3D12_RESOURCE_DESC d{};
        d.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        d.Width = kBaseW;
        d.Height = kBaseH;
        d.DepthOrArraySize = 2;
        d.MipLevels = 2;
        d.Format = fmt;
        d.SampleDesc.Count = 1;
        d.Flags = flags;
        ComPtr<ID3D12Resource> r;
        Check(SUCCEEDED(warp.device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &d, state, cv, IID_PPV_ARGS(&r))), "makeArr");
        return r;
    };

    D3D12_CLEAR_VALUE depthClear{};
    depthClear.Format = DXGI_FORMAT_D32_FLOAT;
    depthClear.DepthStencil.Depth = 0.0f;

    auto colorTex = CreateTex2D(warp.device.Get(), kMipW, kMipH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
    auto depthArr = makeArr(DXGI_FORMAT_R32_TYPELESS, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL,
                            D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear);
    auto mvArr = makeArr(DXGI_FORMAT_R16G16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
                         D3D12_RESOURCE_STATE_RENDER_TARGET, nullptr);

    D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 3, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    D3D12_DESCRIPTOR_HEAP_DESC dsvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 2, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    ComPtr<ID3D12DescriptorHeap> rtvHeap, dsvHeap;
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap))), "sub rtvHeap");
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&dsvHeapDesc, IID_PPV_ARGS(&dsvHeap))), "sub dsvHeap");

    const UINT rtvInc = warp.device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    const UINT dsvInc = warp.device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
    D3D12_CPU_DESCRIPTOR_HANDLE colorRtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE mv0Rtv{colorRtv.ptr + rtvInc};
    D3D12_CPU_DESCRIPTOR_HANDLE mv1Rtv{colorRtv.ptr + 2 * rtvInc};
    D3D12_CPU_DESCRIPTOR_HANDLE dsv0Handle = dsvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE dsv1Handle{dsv0Handle.ptr + dsvInc};

    D3D12_DEPTH_STENCIL_VIEW_DESC dsv0{};
    dsv0.Format = DXGI_FORMAT_D32_FLOAT;
    dsv0.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2DARRAY;
    dsv0.Texture2DArray = {0, 0, 1};
    D3D12_DEPTH_STENCIL_VIEW_DESC dsv1 = dsv0;
    dsv1.Texture2DArray = {1, 1, 1}; // mip 1, slice 1

    D3D12_RENDER_TARGET_VIEW_DESC rtv0{};
    rtv0.Format = DXGI_FORMAT_R16G16_FLOAT;
    rtv0.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2DARRAY;
    rtv0.Texture2DArray = {0, 0, 1, 0};
    D3D12_RENDER_TARGET_VIEW_DESC rtv1 = rtv0;
    rtv1.Texture2DArray = {1, 1, 1, 0}; // mip 1, slice 1

    warp.device->CreateRenderTargetView(colorTex.Get(), nullptr, colorRtv);
    warp.device->CreateRenderTargetView(mvArr.Get(), &rtv0, mv0Rtv);
    warp.device->CreateRenderTargetView(mvArr.Get(), &rtv1, mv1Rtv);
    warp.device->CreateDepthStencilView(depthArr.Get(), &dsv0, dsv0Handle);
    warp.device->CreateDepthStencilView(depthArr.Get(), &dsv1, dsv1Handle);

    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = kMipW;
    cfg.expectedHeight = kMipH;
    cfg.minSceneDimension = 16;
    cfg.minSceneDrawCalls = 2;
    D3D12DepthMotionCapture capture(warp.device.Get(), cfg);

    capture.OnCreateResourceState(colorTex.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET);
    capture.OnCreateResourceState(depthArr.Get(), D3D12_RESOURCE_STATE_DEPTH_WRITE);
    capture.OnCreateResourceState(mvArr.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET);
    capture.OnCreateRenderTargetView(colorTex.Get(), nullptr, colorRtv);
    capture.OnCreateRenderTargetView(mvArr.Get(), &rtv0, mv0Rtv);
    capture.OnCreateRenderTargetView(mvArr.Get(), &rtv1, mv1Rtv);
    capture.OnCreateDepthStencilView(depthArr.Get(), &dsv0, dsv0Handle);
    capture.OnCreateDepthStencilView(depthArr.Get(), &dsv1, dsv1Handle);

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "sub alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "sub cmd");

    // Paint sentinel values into slice 0 mip 0, target values into slice 1 mip 1.
    cmd->ClearDepthStencilView(dsv0Handle, D3D12_CLEAR_FLAG_DEPTH, 0.1f, 0, 0, nullptr);
    const float sentinelMv[4] = {-0.75f, 0.125f, 0.0f, 0.0f};
    cmd->ClearRenderTargetView(mv0Rtv, sentinelMv, 0, nullptr);

    cmd->ClearDepthStencilView(dsv1Handle, D3D12_CLEAR_FLAG_DEPTH, 0.875f, 0, 0, nullptr);
    const float targetMv[4] = {0.5f, 0.75f, 0.0f, 0.0f};
    cmd->ClearRenderTargetView(mv1Rtv, targetMv, 0, nullptr);

    capture.BeginEye(2, 1);
    capture.OnOMSetRenderTargets(1, &colorRtv, FALSE, &dsv1Handle);
    for (int i = 0; i < 3; ++i) capture.OnDraw(12, 1);
    capture.OnOMSetRenderTargets(1, &mv1Rtv, FALSE, &dsv1Handle);
    capture.OnDraw(3, 1);

    // Unbind and release owner's LAST ComPtrs before EndEye() and BEFORE GPU execution!
    // Capture's per-eye retention + GPU in-flight retirement queue must keep both sources
    // alive all the way through command-list execution and fence completion.
    capture.OnOMSetRenderTargets(0, nullptr, FALSE, nullptr);
    capture.OnDestroyResource(depthArr.Get());
    capture.OnDestroyResource(mvArr.Get());
    depthArr.Reset();
    mvArr.Reset();

    auto snap = capture.EndEye(cmd.Get(), 42);
    Check(snap.HasDepth() && snap.HasMotionVectors(), "D3D12 captured slice 1 mip 1 after owner released sources");
    Check(capture.InFlightResourceCount() == 4, "In-flight queue retains released sources and destinations through GPU execution");
    Check(snap.depthDesc.Width == kMipW && snap.depthDesc.Height == kMipH, "D3D12 snapshot depth matches mip 1 (32x24)");
    Check(snap.depthSubresource.mipSlice == 1 && snap.depthSubresource.firstArraySlice == 1, "D3D12 depth subresource metadata");
    Check(snap.motionDesc.Width == kMipW && snap.motionDesc.Height == kMipH, "D3D12 snapshot motion matches mip 1 (32x24)");
    Check(snap.motionSubresource.mipSlice == 1 && snap.motionSubresource.firstArraySlice == 1, "D3D12 motion subresource metadata");

    warp.ExecuteAndWait(cmd.Get());
    Check(capture.RetireCompleted(41) == 4, "Fence 41 keeps fence-42 resources alive");
    Check(capture.RetireCompleted(42) == 0, "Fence 42 retires released sources and destinations cleanly");

    float depthVal = 0.0f;
    ReadbackTexture(warp, snap.depthResource.Get(), D3D12_RESOURCE_STATE_COPY_DEST, &depthVal, sizeof(float), kMipW / 2, kMipH / 2);
    Check(std::fabs(depthVal - 0.875f) < 1e-4f, "D3D12 copied exact slice 1 mip 1 depth (0.875f)");

    uint16_t mvHalf[2]{};
    ReadbackTexture(warp, snap.motionVectorResource.Get(), D3D12_RESOURCE_STATE_COPY_DEST, mvHalf, sizeof(mvHalf), kMipW / 2, kMipH / 2);
    Check(std::fabs(HalfToFloat(mvHalf[0]) - 0.5f) < 1e-3f &&
          std::fabs(HalfToFloat(mvHalf[1]) - 0.75f) < 1e-3f,
          "D3D12 copied exact slice 1 mip 1 motion (0.5, 0.75)");
}

void TestD3D12PerSubresourceBarriersAndSplitRefusal() {
    WarpD3D12 warp;
    constexpr UINT kBaseW = 64, kBaseH = 48;
    constexpr UINT kMipW = 32, kMipH = 24;

    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_CLEAR_VALUE depthClear{};
    depthClear.Format = DXGI_FORMAT_D32_FLOAT;
    depthClear.DepthStencil.Depth = 0.0f;

    D3D12_RESOURCE_DESC arrDesc{};
    arrDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    arrDesc.Width = kBaseW;
    arrDesc.Height = kBaseH;
    arrDesc.DepthOrArraySize = 2;
    arrDesc.MipLevels = 2;
    arrDesc.Format = DXGI_FORMAT_R32_TYPELESS;
    arrDesc.SampleDesc.Count = 1;
    arrDesc.Flags = D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;

    ComPtr<ID3D12Resource> depthArr, unknownDepth;
    Check(SUCCEEDED(warp.device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &arrDesc,
        D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear, IID_PPV_ARGS(&depthArr))), "barrier depthArr");
    Check(SUCCEEDED(warp.device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &arrDesc,
        D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear, IID_PPV_ARGS(&unknownDepth))), "unknownDepth");

    auto colorTex = CreateTex2D(warp.device.Get(), kMipW, kMipH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);

    D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    D3D12_DESCRIPTOR_HEAP_DESC dsvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 2, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    ComPtr<ID3D12DescriptorHeap> rtvHeap, dsvHeap;
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap))), "b rtvHeap");
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&dsvHeapDesc, IID_PPV_ARGS(&dsvHeap))), "b dsvHeap");
    const UINT dsvInc = warp.device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
    D3D12_CPU_DESCRIPTOR_HANDLE colorRtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE dsvSlice1Mip1 = dsvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE dsvUnknown{dsvSlice1Mip1.ptr + dsvInc};

    D3D12_DEPTH_STENCIL_VIEW_DESC dsv1{};
    dsv1.Format = DXGI_FORMAT_D32_FLOAT;
    dsv1.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2DARRAY;
    dsv1.Texture2DArray = {1, 1, 1}; // subresource 3 (mip 1, slice 1)

    warp.device->CreateRenderTargetView(colorTex.Get(), nullptr, colorRtv);
    warp.device->CreateDepthStencilView(depthArr.Get(), &dsv1, dsvSlice1Mip1);
    warp.device->CreateDepthStencilView(unknownDepth.Get(), &dsv1, dsvUnknown);

    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = kMipW;
    cfg.expectedHeight = kMipH;
    cfg.minSceneDimension = 16;
    cfg.minSceneDrawCalls = 2;
    D3D12DepthMotionCapture capture(warp.device.Get(), cfg);

    // Note: intentionally DO NOT call OnCreateResourceState(unknownDepth) to test unknown-state refusal.
    capture.OnCreateResourceState(colorTex.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET);
    capture.OnCreateResourceState(depthArr.Get(), D3D12_RESOURCE_STATE_DEPTH_WRITE);
    capture.OnCreateRenderTargetView(colorTex.Get(), nullptr, colorRtv);
    capture.OnCreateDepthStencilView(depthArr.Get(), &dsv1, dsvSlice1Mip1);
    capture.OnCreateDepthStencilView(unknownDepth.Get(), &dsv1, dsvUnknown);

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "b alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "b cmd");

    // 1. Unknown resource state -> capture MUST refuse cleanly (no invalid barriers emitted).
    capture.BeginEye(10, 0);
    capture.OnOMSetRenderTargets(1, &colorRtv, FALSE, &dsvUnknown);
    for (int i = 0; i < 3; ++i) capture.OnDraw(12, 1);
    auto unknownSnap = capture.EndEye(cmd.Get(), 100);
    Check(!unknownSnap.HasDepth(), "Refuse capture when subresource state is unknown");

    // 1b. Zero completionFenceValue -> MUST be rejected!
    capture.BeginEye(10, 0);
    capture.OnOMSetRenderTargets(1, &colorRtv, FALSE, &dsvSlice1Mip1);
    for (int i = 0; i < 3; ++i) capture.OnDraw(12, 1);
    auto zeroFenceSnap = capture.EndEye(cmd.Get(), 0);
    Check(!zeroFenceSnap.HasDepth(), "Reject EndEye with completionFenceValue == 0");

    // 2. Transition ONLY subresource 0 (slice 0 mip 0) to PIXEL_SHADER_RESOURCE;
    //    subresource 3 (slice 1 mip 1) stays in DEPTH_WRITE and must still capture cleanly!
    D3D12_RESOURCE_BARRIER sub0Barrier{};
    sub0Barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    sub0Barrier.Transition = {depthArr.Get(), 0, D3D12_RESOURCE_STATE_DEPTH_WRITE, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE};
    cmd->ResourceBarrier(1, &sub0Barrier);
    capture.OnResourceBarriers(1, &sub0Barrier);

    cmd->ClearDepthStencilView(dsvSlice1Mip1, D3D12_CLEAR_FLAG_DEPTH, 0.5f, 0, 0, nullptr);
    capture.BeginEye(11, 0);
    capture.OnOMSetRenderTargets(1, &colorRtv, FALSE, &dsvSlice1Mip1);
    for (int i = 0; i < 3; ++i) capture.OnDraw(12, 1);
    auto perSubSnap = capture.EndEye(cmd.Get(), 101);
    Check(perSubSnap.HasDepth(), "Per-subresource tracking keeps subresource 3 in DEPTH_WRITE despite subresource 0 transition");

    // 3. Pending split barrier (BEGIN_ONLY) on subresource 3 -> capture MUST refuse!
    D3D12_RESOURCE_BARRIER splitBegin{};
    splitBegin.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    splitBegin.Flags = D3D12_RESOURCE_BARRIER_FLAG_BEGIN_ONLY;
    splitBegin.Transition = {depthArr.Get(), 3, D3D12_RESOURCE_STATE_DEPTH_WRITE, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE};
    cmd->ResourceBarrier(1, &splitBegin);
    capture.OnResourceBarriers(1, &splitBegin);

    capture.BeginEye(12, 0);
    capture.OnOMSetRenderTargets(1, &colorRtv, FALSE, &dsvSlice1Mip1);
    for (int i = 0; i < 3; ++i) capture.OnDraw(12, 1);
    auto splitSnap = capture.EndEye(cmd.Get(), 102);
    Check(!splitSnap.HasDepth(), "Refuse capture while split barrier (BEGIN_ONLY) is pending on subresource");

    // 4. Complete split barrier (END_ONLY) -> capture succeeds again!
    D3D12_RESOURCE_BARRIER splitEnd = splitBegin;
    splitEnd.Flags = D3D12_RESOURCE_BARRIER_FLAG_END_ONLY;
    cmd->ResourceBarrier(1, &splitEnd);
    capture.OnResourceBarriers(1, &splitEnd);

    capture.BeginEye(13, 0);
    capture.OnOMSetRenderTargets(1, &colorRtv, FALSE, &dsvSlice1Mip1);
    for (int i = 0; i < 3; ++i) capture.OnDraw(12, 1);
    auto afterSplitSnap = capture.EndEye(cmd.Get(), 103);
    Check(afterSplitSnap.HasDepth(), "Capture resumes after split barrier END_ONLY completes");

    // 5. Destination replacement regression: record a larger-resolution eye capture on the
    //    same eye slot BEFORE retiring fence 103 -> earlier destination resource MUST stay
    //    alive in the retirement queue until RetireCompleted(103)!
    ComPtr<ID3D12Resource> earlierDest = afterSplitSnap.depthResource;
    afterSplitSnap = {};
    perSubSnap = {};
    auto bigColor = CreateTex2D(warp.device.Get(), kBaseW, kBaseH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
    auto bigDepth = CreateTex2D(warp.device.Get(), kBaseW, kBaseH, DXGI_FORMAT_R32_TYPELESS,
                                D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear);
    D3D12_DESCRIPTOR_HEAP_DESC bigRtvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    D3D12_DESCRIPTOR_HEAP_DESC bigDsvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    ComPtr<ID3D12DescriptorHeap> bigRtvHeap, bigDsvHeap;
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&bigRtvHeapDesc, IID_PPV_ARGS(&bigRtvHeap))), "bigRtvHeap");
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&bigDsvHeapDesc, IID_PPV_ARGS(&bigDsvHeap))), "bigDsvHeap");
    D3D12_CPU_DESCRIPTOR_HANDLE bigColorRtv = bigRtvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE bigDepthDsv = bigDsvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_DEPTH_STENCIL_VIEW_DESC bigDsvDesc{};
    bigDsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
    bigDsvDesc.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
    warp.device->CreateRenderTargetView(bigColor.Get(), nullptr, bigColorRtv);
    warp.device->CreateDepthStencilView(bigDepth.Get(), &bigDsvDesc, bigDepthDsv);

    cfg.expectedWidth = kBaseW;
    cfg.expectedHeight = kBaseH;
    capture.Configure(cfg);
    capture.OnCreateResourceState(bigColor.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET);
    capture.OnCreateResourceState(bigDepth.Get(), D3D12_RESOURCE_STATE_DEPTH_WRITE);
    capture.OnCreateRenderTargetView(bigColor.Get(), nullptr, bigColorRtv);
    capture.OnCreateDepthStencilView(bigDepth.Get(), &bigDsvDesc, bigDepthDsv);

    capture.BeginEye(14, 0);
    capture.OnOMSetRenderTargets(1, &bigColorRtv, FALSE, &bigDepthDsv);
    for (int i = 0; i < 3; ++i) capture.OnDraw(12, 1);
    auto replacedSnap = capture.EndEye(cmd.Get(), 104);
    Check(replacedSnap.HasDepth() && replacedSnap.depthResource.Get() != earlierDest.Get(),
          "Cached destination texture replaced on resolution change");
    // Even though cached destination was replaced and local snap cleared, earlierDest is
    // still retained by the retirement queue (refCount > 1) until fence 103 retires!
    Check(RefCount(earlierDest.Get()) > 1, "Replaced destination stays alive in retirement queue before RetireCompleted(103)");

    warp.ExecuteAndWait(cmd.Get());
    float depthVal = 0.0f;
    ReadbackTexture(warp, earlierDest.Get(), D3D12_RESOURCE_STATE_COPY_DEST, &depthVal, sizeof(float), kMipW / 2, kMipH / 2);
    Check(std::fabs(depthVal - 0.5f) < 1e-4f, "Readback after per-subresource + split-barrier + replacement equals 0.5f");

    capture.RetireCompleted(103);
    Check(RefCount(earlierDest.Get()) == 1, "Replaced destination released once fence 103 retires");
    capture.RetireCompleted(104);
    Check(capture.InFlightResourceCount() == 0, "All in-flight resources retired at fence 104");
}

void TestD3D12MidEyeMotionCaptureEnable() {
    WarpD3D12 warp;
    constexpr UINT kW = 64, kH = 48;

    auto mvTex = CreateTex2D(warp.device.Get(), kW, kH, DXGI_FORMAT_R16G16_FLOAT,
                             D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
    D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    ComPtr<ID3D12DescriptorHeap> rtvHeap;
    Check(SUCCEEDED(warp.device->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap))), "mid-eye rtvHeap");
    D3D12_CPU_DESCRIPTOR_HANDLE mvRtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
    warp.device->CreateRenderTargetView(mvTex.Get(), nullptr, mvRtv);

    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = kW;
    cfg.expectedHeight = kH;
    cfg.captureDepth = false;
    cfg.captureMotionVectors = false;
    D3D12DepthMotionCapture capture(warp.device.Get(), cfg);
    capture.OnCreateResourceState(mvTex.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET);
    capture.OnCreateRenderTargetView(mvTex.Get(), nullptr, mvRtv);

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "mid-eye alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "mid-eye cmd");

    capture.BeginEye(20, 0);
    // Bind motion RTV while motion capture is still disabled.
    capture.OnOMSetRenderTargets(1, &mvRtv, FALSE, nullptr);
    // Enable motion capture mid-eye without rebinding render targets.
    cfg.captureMotionVectors = true;
    capture.Configure(cfg);
    capture.OnDraw(3, 1);

    auto snap = capture.EndEye(cmd.Get(), 200);
    Check(snap.HasMotionVectors(), "Mid-eye Configure(captureMotionVectors=true) captures already-bound motion RTV");
    Check(snap.motionViewFormat == DXGI_FORMAT_R16G16_FLOAT, "Mid-eye motion format matches RG16F");
    warp.ExecuteAndWait(cmd.Get());
    Check(capture.RetireCompleted(200) == 0, "Mid-eye motion resources retired cleanly");
}

} // namespace

int main() {
    TestD3D12PreClearDepthAndMotionCapture();
    TestD3D12SubresourceSliceAndReleasedOwnerBeforeEndEye();
    TestD3D12PerSubresourceBarriersAndSplitRefusal();
    TestD3D12MidEyeMotionCaptureEnable();
    std::printf("D3D12DepthMotionCaptureContract: ALL PASSED\n");
    return 0;
}

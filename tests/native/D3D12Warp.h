#pragma once
#include "../../src/D3D12Transfer.h"
#include <dxgi1_4.h>
#include <wrl/client.h>
#include <cstdio>
#include <initializer_list>

using Microsoft::WRL::ComPtr;
using namespace ugevr::d3d12;
using Resource = ComPtr<ID3D12Resource>;
constexpr auto rt = D3D12_RESOURCE_STATE_RENDER_TARGET;
constexpr UINT width = 13, height = 7;

#define CHECK(condition) do { if (!(condition)) { \
    std::fprintf(stderr, "Check failed at line %d: %s\n", __LINE__, #condition); \
    ExitProcess(1); } } while (false)
#define OK(call) CHECK(SUCCEEDED(call))

static ComPtr<ID3D12CommandQueue> Queue(ID3D12Device* device,
    D3D12_COMMAND_LIST_TYPE type = D3D12_COMMAND_LIST_TYPE_DIRECT) {
    D3D12_COMMAND_QUEUE_DESC desc{};
    desc.Type = type;
    ComPtr<ID3D12CommandQueue> queue;
    OK(device->CreateCommandQueue(&desc, IID_PPV_ARGS(&queue)));
    return queue;
}

static Resource Texture2D(ID3D12Device* device, UINT16 slices = 1, UINT w = width,
                          DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = w;
    desc.Height = height;
    desc.DepthOrArraySize = slices;
    desc.MipLevels = 1;
    desc.Format = format;
    desc.SampleDesc.Count = 1;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    Resource resource;
    OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, rt, nullptr,
                                        IID_PPV_ARGS(&resource)));
    return resource;
}

struct Commands {
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    Commands(ID3D12Device* device) {
        OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)));
        OK(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)));
        OK(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr,
                                     IID_PPV_ARGS(&list)));
    }
    void Run(ID3D12CommandQueue* queue) {
        OK(list->Close());
        ID3D12CommandList* commands[] = {list.Get()};
        queue->ExecuteCommandLists(1, commands);
        OK(queue->Signal(fence.Get(), 1));
        const auto start = GetTickCount64();
        while (fence->GetCompletedValue() == 0) {
            CHECK(GetTickCount64() - start < 5000);
            Sleep(1);
        }
        CHECK(fence->GetCompletedValue() == 1);
    }
};

static void Paint(ID3D12Device* device, ID3D12CommandQueue* queue, ID3D12Resource* texture, UINT channel) {
    Commands commands(device);
    ComPtr<ID3D12DescriptorHeap> views;
    D3D12_DESCRIPTOR_HEAP_DESC desc{};
    desc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    desc.NumDescriptors = 1;
    OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&views)));
    const auto handle = views->GetCPUDescriptorHandleForHeapStart();
    device->CreateRenderTargetView(texture, nullptr, handle);
    float color[] = {0, 0, 0, 1};
    commands.list->ClearRenderTargetView(handle, color, 0, nullptr);
    color[channel] = 1;
    const D3D12_RECT rect{2, 1, 9, 4};
    commands.list->ClearRenderTargetView(handle, color, 1, &rect);
    commands.Run(queue);
}

static void Verify(ID3D12Device* device, ID3D12CommandQueue* queue, ID3D12Resource* texture,
                   UINT slice, UINT channel, D3D12_RESOURCE_STATES state = rt) {
    Commands commands(device);
    D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
    dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
    const auto desc = texture->GetDesc();
    UINT64 bytes = 0;
    device->GetCopyableFootprints(&desc, slice, 1, 0, &dst.PlacedFootprint, nullptr, nullptr, &bytes);
    D3D12_RESOURCE_DESC buffer{};
    buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    buffer.Width = bytes;
    buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
    buffer.SampleDesc.Count = 1;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_READBACK;
    Resource staging;
    OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
        D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&staging)));
    dst.pResource = staging.Get();
    src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
    src.pResource = texture;
    src.SubresourceIndex = slice;
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition = {texture, slice, state, D3D12_RESOURCE_STATE_COPY_SOURCE};
    if (state != D3D12_RESOURCE_STATE_COPY_SOURCE) commands.list->ResourceBarrier(1, &barrier);
    commands.list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    barrier.Transition = {texture, slice, D3D12_RESOURCE_STATE_COPY_SOURCE, state};
    if (state != D3D12_RESOURCE_STATE_COPY_SOURCE) commands.list->ResourceBarrier(1, &barrier);
    commands.Run(queue);
    void* mapped = nullptr;
    OK(staging->Map(0, nullptr, &mapped));
    for (UINT y = 0; y < height; ++y) {
        auto* row = static_cast<const BYTE*>(mapped) + y * dst.PlacedFootprint.Footprint.RowPitch;
        for (UINT x = 0; x < width; ++x) {
            const bool inside = x >= 2 && x < 9 && y >= 1 && y < 4;
            for (UINT c = 0; c < 4; ++c)
                CHECK(row[4 * x + c] == ((c == 3 || (c == channel && inside)) ? 255 : 0));
        }
    }
    const D3D12_RANGE written{};
    staging->Unmap(0, &written);
}

static ULONG References(ID3D12Resource* texture) {
    texture->AddRef();
    return texture->Release();
}

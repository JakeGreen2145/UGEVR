#pragma once
#include "../../src/D3D12Transfer.h"
#include <wrl/client.h>
#include <optional>

namespace probe {
using Microsoft::WRL::ComPtr;
using namespace ugevr::d3d12;

// One module, one pair. The direct queue only sees plugin-owned resources.
struct Flight {
    static constexpr UINT width = 13, height = 7;
    static constexpr auto rt = D3D12_RESOURCE_STATE_RENDER_TARGET;
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Resource> eyes[2], target, buffer;
    ComPtr<ID3D12DescriptorHeap> views;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> draw, read;
    ComPtr<ID3D12Fence> fence;
    std::optional<Transfer> transfer;
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout[2]{};
    UINT64 size{};
    bool staged{};
    bool issued{}, signaled{}, queued{}, uncertain{};

    bool Prepare(ID3D12Device* d, ID3D12CommandQueue* q, bool bands = false) {
        device = d;
        queue = q;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;
        heap.CreationNodeMask = heap.VisibleNodeMask = 1;
        D3D12_RESOURCE_DESC desc{};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        desc.Width = width;
        desc.Height = height;
        desc.DepthOrArraySize = desc.MipLevels = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        D3D12_DESCRIPTOR_HEAP_DESC rtv{};
        rtv.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
        rtv.NumDescriptors = 2;
        constexpr auto direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
        if (FAILED(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))) ||
            FAILED(d->CreateDescriptorHeap(&rtv, IID_PPV_ARGS(&views))) ||
            FAILED(d->CreateCommandAllocator(direct, IID_PPV_ARGS(&allocator))) ||
            FAILED(d->CreateCommandList(0, direct, allocator.Get(), nullptr, IID_PPV_ARGS(&draw)))) return false;
        auto handle = views->GetCPUDescriptorHandleForHeapStart();
        for (UINT eye = 0; eye < 2; ++eye) {
            if (FAILED(d->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, rt, nullptr,
                                                  IID_PPV_ARGS(&eyes[eye])))) return false;
            d->CreateRenderTargetView(eyes[eye].Get(), nullptr, handle);
            float color[] = {0, 0, 0, 1};
            draw->ClearRenderTargetView(handle, color, 0, nullptr);
            color[eye] = 1;
            D3D12_RECT patch = eye ? D3D12_RECT{6, 4, 12, 7} : D3D12_RECT{1, 0, 5, 2};
            if (bands) { patch.top = 0; patch.bottom = height; }
            draw->ClearRenderTargetView(handle, color, 1, &patch);
            handle.ptr += d->GetDescriptorHandleIncrementSize(rtv.Type);
        }
        desc.DepthOrArraySize = 2;
        if (FAILED(draw->Close()) ||
            FAILED(d->CreateCommandList(0, direct, allocator.Get(), nullptr, IID_PPV_ARGS(&read))) ||
            FAILED(d->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, rt, nullptr,
                                              IID_PPV_ARGS(&target)))) return false;
        d->GetCopyableFootprints(&desc, 0, 2, 0, layout, nullptr, nullptr, &size);
        if (!size || size > 65536) return false;
        heap.Type = D3D12_HEAP_TYPE_READBACK;
        desc = {};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        desc.Width = size;
        desc.Height = desc.SampleDesc.Count = 1;
        desc.DepthOrArraySize = desc.MipLevels = 1;
        if (FAILED(d->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
                D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&buffer)))) return false;
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition = {target.Get(), D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, rt,
                              D3D12_RESOURCE_STATE_COPY_SOURCE};
        read->ResourceBarrier(1, &barrier);
        for (UINT i = 0; i < 2; ++i) {
            D3D12_TEXTURE_COPY_LOCATION src{}, dst{};
            src.pResource = target.Get();
            src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            src.SubresourceIndex = i;
            dst.pResource = buffer.Get();
            dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            dst.PlacedFootprint = layout[i];
            read->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
        }
        barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_COPY_SOURCE;
        barrier.Transition.StateAfter = rt;
        read->ResourceBarrier(1, &barrier);
        transfer.emplace(d, q, 1);
        return SUCCEEDED(read->Close()) && transfer->Poll() == Result::Ready;
    }

    bool Submit() {
        if (issued) return false;
        issued = true;
        ID3D12CommandList* commands[] = {draw.Get()};
        if (!staged) queue->ExecuteCommandLists(1, commands);
        const Stereo pair{{eyes[0].Get(), rt}, {eyes[1].Get(), rt}, {target.Get(), rt}};
        const Result result = transfer->Copy(queue.Get(), 1, pair);
        queued = result == Result::Queued;
        // Failed Signal could make Poll/destruction re-signal. Never move such
        // a flight into the passive collector or call its destructor on unload.
        uncertain = result == Result::SignalFailed;
        if (queued) {
            transfer.reset(); // Retire if still busy. Its signal succeeded.
            commands[0] = read.Get();
            queue->ExecuteCommandLists(1, commands);
        }
        signaled = SUCCEEDED(queue->Signal(fence.Get(), 1));
        return queued && signaled;
    }

    bool Retired() const {
        if (!issued) return true;
        // Only successfully signaled transfers can enter this DLL's private
        // retirement list. Even after reset never submit to an old queue.
        return signaled && !uncertain && fence->GetCompletedValue() == 1 &&
               SUCCEEDED(device->GetDeviceRemovedReason()) && Transfer::Collect() == 0;
    }

    bool Verify(UINT (&matches)[2], UINT frame = 0) const {
        if (!queued || !Retired()) return false;
        void* bytes = nullptr;
        const D3D12_RANGE range{0, size};
        if (FAILED(buffer->Map(0, &range, &bytes))) return false;
        for (UINT eye = 0; eye < 2; ++eye) {
            matches[eye] = 0;
            for (UINT y = 0; y < height; ++y) {
                const BYTE* row = static_cast<BYTE*>(bytes) + layout[eye].Offset + y * layout[eye].Footprint.RowPitch;
                for (UINT x = 0; x < width; ++x) {
                    const BYTE* p = row + x * 4;
                    if (frame) {
                        const UINT stripe = (frame + 5 * eye) % width;
                        if (p[0] == (eye ? 0 : frame) && p[1] == (eye ? frame : 0) &&
                            p[2] == (x == stripe ? 255 : 0) && p[3] == 255) ++matches[eye];
                        continue;
                    }
                    const bool red = !eye && x >= 1 && x <= 4 && (staged || y <= 1);
                    const bool green = eye && x >= 6 && x <= 11 && (staged || y >= 4);
                    if (p[0] == 255 * red && p[1] == 255 * green && !p[2] && p[3] == 255)
                        ++matches[eye];
                }
            }
        }
        const D3D12_RANGE none{};
        buffer->Unmap(0, &none);
        return matches[0] == width * height && matches[1] == width * height;
    }
};
}

struct Readback {
    ComPtr<ID3D12Resource> eyes[2], buffers[2];
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    UINT pitch[2]{};
    bool started = false;

    bool Start(v5copy::Eyes pair, ID3D12CommandQueue* binding = nullptr) {
        if (binding) {
            queue = binding;
            eyes[0] = pair.left;
            eyes[1] = pair.right;
        } else {
            eyes[0].Attach(pair.left);
            eyes[1].Attach(pair.right);
        }
        if (!eyes[0] || !eyes[1] || (!binding && eyes[0].Get() == eyes[1].Get()) ||
            FAILED(eyes[0]->GetDevice(IID_PPV_ARGS(&device)))) return false;
        D3D12_COMMAND_QUEUE_DESC desc{};
        desc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        if ((!binding && FAILED(device->CreateCommandQueue(&desc, IID_PPV_ARGS(&queue)))) ||
            FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))) ||
            FAILED(device->CreateCommandAllocator(desc.Type, IID_PPV_ARGS(&allocator))) ||
            FAILED(device->CreateCommandList(0, desc.Type, allocator.Get(), nullptr, IID_PPV_ARGS(&list))))
            return false;
        for (int i = 0; i < 2; ++i) {
            auto eye = eyes[i]->GetDesc();
            if (eye.Width != width || eye.Height != height || eye.Format != format ||
                eye.DepthOrArraySize != (binding ? 2 : 1) ||
                eye.Flags != (binding ? D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET : D3D12_RESOURCE_FLAG_NONE)) return false;
            D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
            dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            D3D12_RESOURCE_DESC buffer{};
            src.SubresourceIndex = binding ? i : 0;
            device->GetCopyableFootprints(&eye, src.SubresourceIndex, 1, 0, &dst.PlacedFootprint, nullptr, nullptr, &buffer.Width);
            pitch[i] = dst.PlacedFootprint.Footprint.RowPitch;
            buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
            buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
            buffer.Height = 1;
            buffer.SampleDesc.Count = 1;
            buffer.DepthOrArraySize = 1;
            buffer.MipLevels = 1;
            D3D12_HEAP_PROPERTIES heap{};
            heap.Type = D3D12_HEAP_TYPE_READBACK;
            heap.CreationNodeMask = heap.VisibleNodeMask = 1;
            if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
                       D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&buffers[i])))) return false;
            dst.pResource = buffers[i].Get();
            src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            src.pResource = eyes[i].Get();
            D3D12_RESOURCE_BARRIER barrier{};
            barrier.Transition = {src.pResource, src.SubresourceIndex, D3D12_RESOURCE_STATE_RENDER_TARGET,
                                  D3D12_RESOURCE_STATE_COPY_SOURCE};
            if (binding) list->ResourceBarrier(1, &barrier);
            list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
            std::swap(barrier.Transition.StateBefore, barrier.Transition.StateAfter);
            if (binding) list->ResourceBarrier(1, &barrier);
        }
        if (FAILED(list->Close())) return false;
        ID3D12CommandList* work[] = {list.Get()};
        started = true;
        queue->ExecuteCommandLists(1, work);
        return SUCCEEDED(queue->Signal(fence.Get(), 1));
    }

    int Check() {
        privateDone = fence->GetCompletedValue();
        if (privateDone == UINT64_MAX || FAILED(device->GetDeviceRemovedReason())) return -1;
        if (!privateDone) return 0;
        for (UINT i = 0; i < 2; ++i) {
            void* mapped = nullptr;
            if (FAILED(buffers[i]->Map(0, nullptr, &mapped))) return -2;
            for (UINT y = 0; y < height; ++y) {
                auto* row = static_cast<const BYTE*>(mapped) + y * pitch[i];
                for (UINT x = 0; x < width; ++x) {
#ifdef UGEVR_V5_CAMERA
                    bool match = Match(row + x * 4, x, y, i);
#else
                    bool match = true;
                    for (UINT c = 0; c < 4; ++c)
                        if (row[x * 4 + c] != ((c == i || c == 3) ? 255 : 0)) match = false;
#endif
                    if (match) ++pixels[i];
                }
            }
            const D3D12_RANGE written{};
            buffers[i]->Unmap(0, &written);
        }
        return pixels[0] == width * height && pixels[1] == width * height ? 1 : -3;
    }
} flight;

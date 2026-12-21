#include "D3D12Transfer.h"
#include <wrl/client.h>
#include <new>

namespace ugevr::d3d12 {
using Microsoft::WRL::ComPtr;

static bool OnDevice(ID3D12DeviceChild* child, ID3D12Device* expected) noexcept {
    ComPtr<ID3D12Device> owner;
    return SUCCEEDED(child->GetDevice(IID_PPV_ARGS(&owner))) && owner.Get() == expected;
}

static Result Validate(ID3D12Device* device, const Texture* textures, unsigned count, bool staged) noexcept {
    D3D12_RESOURCE_DESC first{};
    for (unsigned i = 0; i < count; ++i) {
        auto* resource = textures[i].resource;
        if (!resource) return Result::InvalidTexture;
        for (unsigned j = 0; j < i; ++j)
            if (resource == textures[j].resource) return Result::InvalidTexture;
        if (!OnDevice(resource, device)) return Result::WrongDevice;

        const auto desc = resource->GetDesc();
        const bool input = staged && i < 2;
        if (input && textures[i].state != D3D12_RESOURCE_STATE_COPY_SOURCE) return Result::InvalidState;
        if (i == 0) first = desc;
        if (desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D ||
            desc.DepthOrArraySize != (i == 2 && count == 3 ? 2 : 1) ||
            desc.MipLevels != 1 || desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality ||
            desc.Layout != D3D12_TEXTURE_LAYOUT_UNKNOWN ||
            desc.Flags != (input ? D3D12_RESOURCE_FLAG_NONE : D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) ||
            desc.Width != first.Width || desc.Height != first.Height || desc.Format != first.Format ||
            (desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM_SRGB &&
             desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM && desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM_SRGB))
            return Result::InvalidTexture;

        switch (textures[i].state) {
        case D3D12_RESOURCE_STATE_COMMON:
        case D3D12_RESOURCE_STATE_RENDER_TARGET:
        case D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE:
        case D3D12_RESOURCE_STATE_COPY_SOURCE:
        case D3D12_RESOURCE_STATE_COPY_DEST:
            break;
        default: return Result::InvalidState;
        }
    }
    return Result::Ready;
}

static void Transition(ID3D12GraphicsCommandList* list, Texture texture,
                       D3D12_RESOURCE_STATES copyState, bool restore) noexcept {
    if (texture.state == copyState) return;
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition = {texture.resource, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
        restore ? copyState : texture.state, restore ? texture.state : copyState};
    list->ResourceBarrier(1, &barrier);
}

struct Transfer::Flight {
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Fence> fence;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Resource> resources[4];
    uint64_t value = 0;
    bool signalFailed = false;
    Flight* next = nullptr;

    Result Status() noexcept {
        const auto done = fence->GetCompletedValue();
        if (done == UINT64_MAX || FAILED(device->GetDeviceRemovedReason())) return Result::DeviceLost;
        if (!value) return Result::Ready;
        if (done >= value) {
            for (auto& resource : resources) resource.Reset();
            return Result::Complete;
        }
        // Execute has no return value. A failed signal cannot undo either copy.
        if (signalFailed) {
            signalFailed = FAILED(queue->Signal(fence.Get(), value));
            if (signalFailed) return Result::SignalFailed;
        }
        return Result::Pending;
    }
};

Transfer::Transfer(ID3D12Device* device, ID3D12CommandQueue* direct, uint64_t generation) noexcept
    : generationId(generation) {
    if (!generation || !device || !direct || direct->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT ||
        device->GetNodeCount() != 1 || !OnDevice(direct, device)) return;
    auto* f = new (std::nothrow) Flight;
    if (!f) return;
    f->device = device;
    f->queue = direct;
    if (FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&f->fence))) ||
        FAILED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&f->allocator)))) {
        delete f;
        return;
    }
    flight = f;
}

Result Transfer::Poll() noexcept {
    return flight ? flight->Status() : Result::InvalidBinding;
}

Result Transfer::Copy(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair) noexcept {
    return Record(producer, generation, pair, false, false);
}

Result Transfer::CopyToShaderRead(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair) noexcept {
    if (!pair.secondTarget.resource) return Result::InvalidTexture;
    return Record(producer, generation, pair, false, true);
}

Result Transfer::CopyStaged(uint64_t generation, const Stereo& pair) noexcept {
    return Record(nullptr, generation, pair, true, false);
}

Result Transfer::Record(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair, bool staged, bool shaderRead) noexcept {
    if (!flight) return Result::InvalidBinding;
    if (generation != generationId) return Result::StaleGeneration;
    auto& f = *flight;
    if (!staged && producer != f.queue.Get()) return Result::WrongQueue;
    const auto status = Poll();
    if (status != Result::Ready && status != Result::Complete) return status;
    const Texture textures[] = {pair.left, pair.right, pair.target, pair.secondTarget};
    const unsigned count = pair.secondTarget.resource ? 4 : 3;
    const auto valid = Validate(f.device.Get(), textures, count, staged);
    if (valid != Result::Ready) return valid;

    // Poll has proved that the previous commands no longer use this allocator.
    if (f.value >= UINT64_MAX - 1 || FAILED(f.allocator->Reset()))
        return Result::RecordingFailed;
    if (f.list) {
        if (FAILED(f.list->Reset(f.allocator.Get(), nullptr))) {
            f.list.Reset();
            return Result::RecordingFailed;
        }
    } else if (FAILED(f.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, f.allocator.Get(),
                                                   nullptr, IID_PPV_ARGS(&f.list)))) {
        return Result::RecordingFailed;
    }
    auto* list = f.list.Get();
    const auto barriers = [&](bool restore) {
        for (unsigned i = 0; i < count; ++i) {
            auto texture = textures[i];
            if (restore && shaderRead && i >= 2) texture.state = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
            Transition(list, texture, i < 2 ? D3D12_RESOURCE_STATE_COPY_SOURCE :
                D3D12_RESOURCE_STATE_COPY_DEST, restore);
        }
    };
    barriers(false);
    for (unsigned eye = 0; eye < 2; ++eye) {
        D3D12_TEXTURE_COPY_LOCATION src{}, dst{};
        src.Type = dst.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        src.pResource = textures[eye].resource;
        dst.pResource = textures[count == 3 ? 2 : 2 + eye].resource;
        dst.SubresourceIndex = count == 3 ? eye : 0;
        list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    }
    barriers(true);
    if (FAILED(list->Close())) {
        // A list that failed Close cannot be reset.
        f.list.Reset();
        return Result::RecordingFailed;
    }
    for (unsigned i = 0; i < count; ++i) f.resources[i] = textures[i].resource;
    ID3D12CommandList* commands[] = {list};
    f.queue->ExecuteCommandLists(1, commands);
    f.signalFailed = FAILED(f.queue->Signal(f.fence.Get(), ++f.value));
    return f.signalFailed ? Result::SignalFailed : Result::Queued;
}

// No callbacks into an unloaded plugin and no wait in the owner's destructor.
static SRWLOCK retirementLock = SRWLOCK_INIT;
Transfer::Flight* Transfer::retired = nullptr;

Transfer::~Transfer() {
    const auto status = Poll();
    if (status == Result::Pending || status == Result::SignalFailed) {
        AcquireSRWLockExclusive(&retirementLock);
        flight->next = retired;
        retired = flight;
        ReleaseSRWLockExclusive(&retirementLock);
    } else {
        delete flight;
    }
}

unsigned Transfer::Collect() noexcept {
    unsigned pending = 0;
    AcquireSRWLockExclusive(&retirementLock);
    auto** link = &retired;
    while (*link) {
        auto* f = *link;
        const auto status = f->Status();
        if (status == Result::Pending || status == Result::SignalFailed) {
            ++pending;
            link = &f->next;
        } else {
            *link = f->next;
            delete f;
        }
    }
    ReleaseSRWLockExclusive(&retirementLock);
    return pending;
}

}

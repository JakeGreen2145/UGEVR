#include "D3D12Transfer.h"
#include <atomic>
#include <wrl/client.h>
#include <new>

namespace ugevr::d3d12 {
using Microsoft::WRL::ComPtr;

static bool OnDevice(ID3D12DeviceChild* child, ID3D12Device* expected) noexcept {
    ComPtr<ID3D12Device> owner;
    return SUCCEEDED(child->GetDevice(IID_PPV_ARGS(&owner))) && owner.Get() == expected;
}

static Result Validate(ID3D12Device* device, const Texture* textures, unsigned count, bool staged, DXGI_FORMAT runtimeFormat) noexcept {
    const bool runtimeCopy = runtimeFormat != DXGI_FORMAT_UNKNOWN && count == 3 && !staged;
    const bool rgba = runtimeFormat == DXGI_FORMAT_R8G8B8A8_UNORM || runtimeFormat == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    const auto typeless = rgba ? DXGI_FORMAT_R8G8B8A8_TYPELESS : DXGI_FORMAT_B8G8R8A8_TYPELESS;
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
        if (i == 0) {
            first = desc;
            if (runtimeCopy) first.Format = runtimeFormat;
        }
        const bool matchesFormat = runtimeCopy
            ? desc.Format == runtimeFormat || desc.Format == typeless
            : desc.Format == first.Format;
        const auto flags = input ? D3D12_RESOURCE_FLAG_NONE : D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        const bool matchesFlags = desc.Flags == flags ||
            (runtimeCopy && desc.Flags == (flags | D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS));
        if (desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D ||
            desc.DepthOrArraySize != (i == 2 && count == 3 ? 2 : 1) ||
            desc.MipLevels != 1 || desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality ||
            desc.Layout != D3D12_TEXTURE_LAYOUT_UNKNOWN ||
            !matchesFlags || !matchesFormat || desc.Width != first.Width || desc.Height != first.Height ||
            (first.Format != DXGI_FORMAT_R8G8B8A8_UNORM && first.Format != DXGI_FORMAT_R8G8B8A8_UNORM_SRGB &&
             first.Format != DXGI_FORMAT_B8G8R8A8_UNORM && first.Format != DXGI_FORMAT_B8G8R8A8_UNORM_SRGB))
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

static void TransitionBatch(ID3D12GraphicsCommandList* list, const Texture* textures,
                            unsigned count, bool restore, bool shaderRead = false) noexcept {
    D3D12_RESOURCE_BARRIER batch[4];
    unsigned n = 0;
    for (unsigned i = 0; i < count; ++i) {
        const auto copyState = i < 2 ? D3D12_RESOURCE_STATE_COPY_SOURCE : D3D12_RESOURCE_STATE_COPY_DEST;
        const auto resourceState = restore && shaderRead && i >= 2
            ? D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE : textures[i].state;
        if (resourceState == copyState) continue;
        auto& barrier = batch[n++];
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Flags = D3D12_RESOURCE_BARRIER_FLAG_NONE;
        barrier.Transition = {textures[i].resource, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
            restore ? copyState : resourceState, restore ? resourceState : copyState};
    }
    if (n) list->ResourceBarrier(n, batch);
}

struct Transfer::Flight {
    static constexpr unsigned MaxSlots = 2;
    struct Slot {
        ComPtr<ID3D12CommandAllocator> allocator;
        ComPtr<ID3D12GraphicsCommandList> list;
        ComPtr<ID3D12Resource> resources[4];
        uint64_t value = 0;
        bool hasRetainedResources = false;
    };

    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Fence> fence;
    Slot slots[MaxSlots];
    unsigned slotCount = 1;
    unsigned nextSlot = 0;
    unsigned retainedSlotCount = 0;
    uint64_t lastValue = 0;
    bool signalFailed = false;
    Flight* next = nullptr;

    void ReapCompleted(uint64_t done) noexcept {
        if (!retainedSlotCount) return;
        for (unsigned i = 0; i < slotCount; ++i) {
            auto& slot = slots[i];
            if (slot.hasRetainedResources && done >= slot.value) {
                for (auto& resource : slot.resources) resource.Reset();
                slot.hasRetainedResources = false;
                --retainedSlotCount;
            }
        }
    }

    Result Status() noexcept {
        const auto done = fence->GetCompletedValue();
        if (done == UINT64_MAX || FAILED(device->GetDeviceRemovedReason())) return Result::DeviceLost;
        if (!lastValue) return Result::Ready;
        ReapCompleted(done);
        if (done >= lastValue) return Result::Complete;
        // Execute has no return value. A failed signal cannot undo either copy.
        if (signalFailed) {
            signalFailed = FAILED(queue->Signal(fence.Get(), lastValue));
            if (signalFailed) return Result::SignalFailed;
        }
        return Result::Pending;
    }

    Result CanAcquireSlot() noexcept {
        const auto done = fence->GetCompletedValue();
        if (done == UINT64_MAX || FAILED(device->GetDeviceRemovedReason())) return Result::DeviceLost;
        ReapCompleted(done);
        if (signalFailed) {
            signalFailed = FAILED(queue->Signal(fence.Get(), lastValue));
            return signalFailed ? Result::SignalFailed : Result::Pending;
        }
        const auto& slot = slots[nextSlot];
        if (!slot.value) return Result::Ready;
        return done >= slot.value ? Result::Complete : Result::Pending;
    }
};

Transfer::Transfer(ID3D12Device* device, ID3D12CommandQueue* direct, uint64_t generation, unsigned flightSlots) noexcept
    : generationId(generation) {
    if (!generation || !device || !direct || !flightSlots || flightSlots > Flight::MaxSlots ||
        direct->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT ||
        device->GetNodeCount() != 1 || !OnDevice(direct, device)) return;
    auto* f = new (std::nothrow) Flight;
    if (!f) return;
    f->device = device;
    f->queue = direct;
    f->slotCount = flightSlots;
    if (FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&f->fence)))) {
        delete f;
        return;
    }
    for (unsigned i = 0; i < flightSlots; ++i) {
        if (FAILED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&f->slots[i].allocator)))) {
            delete f;
            return;
        }
    }
    flight = f;
}

Result Transfer::Poll() noexcept {
    return flight ? flight->Status() : Result::InvalidBinding;
}

Result Transfer::SlotReady() noexcept {
    return flight ? flight->CanAcquireSlot() : Result::InvalidBinding;
}

Result Transfer::Copy(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair) noexcept {
    return Record(producer, generation, pair, false);
}

Result Transfer::CopyToShaderRead(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair) noexcept {
    if (!pair.secondTarget.resource) return Result::InvalidTexture;
    return Record(producer, generation, pair, false, DXGI_FORMAT_UNKNOWN, true);
}

Result Transfer::CopyXR(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair,
                        DXGI_FORMAT runtimeFormat) noexcept {
    return Record(producer, generation, pair, false, runtimeFormat);
}

Result Transfer::CopyStaged(uint64_t generation, const Stereo& pair) noexcept {
    return Record(nullptr, generation, pair, true);
}

Result Transfer::Record(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair, bool staged,
                        DXGI_FORMAT runtimeFormat, bool shaderRead) noexcept {
    if (!flight) return Result::InvalidBinding;
    if (generation != generationId) return Result::StaleGeneration;
    auto& f = *flight;
    if (!staged && producer != f.queue.Get()) return Result::WrongQueue;
    const auto status = SlotReady();
    if (status != Result::Ready && status != Result::Complete) return status;
    const Texture textures[] = {pair.left, pair.right, pair.target, pair.secondTarget};
    const unsigned count = pair.secondTarget.resource ? 4 : 3;
    const auto valid = Validate(f.device.Get(), textures, count, staged, runtimeFormat);
    if (valid != Result::Ready) return valid;

    auto& slot = f.slots[f.nextSlot];
    // SlotReady has proved that the previous commands on this slot have retired.
    if (f.lastValue >= UINT64_MAX - 1 || FAILED(slot.allocator->Reset()))
        return Result::RecordingFailed;
    if (slot.list) {
        if (FAILED(slot.list->Reset(slot.allocator.Get(), nullptr))) {
            slot.list.Reset();
            return Result::RecordingFailed;
        }
    } else if (FAILED(f.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, slot.allocator.Get(),
                                                   nullptr, IID_PPV_ARGS(&slot.list)))) {
        return Result::RecordingFailed;
    }
    auto* list = slot.list.Get();
    TransitionBatch(list, textures, count, false);
    for (unsigned eye = 0; eye < 2; ++eye) {
        D3D12_TEXTURE_COPY_LOCATION src{}, dst{};
        src.Type = dst.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        src.pResource = textures[eye].resource;
        dst.pResource = textures[count == 3 ? 2 : 2 + eye].resource;
        dst.SubresourceIndex = count == 3 ? eye : 0;
        list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    }
    TransitionBatch(list, textures, count, true, shaderRead);
    if (FAILED(list->Close())) {
        // A list that failed Close cannot be reset.
        slot.list.Reset();
        return Result::RecordingFailed;
    }
    for (unsigned i = 0; i < count; ++i) slot.resources[i] = textures[i].resource;
    if (!slot.hasRetainedResources) {
        slot.hasRetainedResources = true;
        ++f.retainedSlotCount;
    }
    ID3D12CommandList* commands[] = {list};
    f.queue->ExecuteCommandLists(1, commands);
    const uint64_t nextVal = ++f.lastValue;
    slot.value = nextVal;
    f.nextSlot = (f.nextSlot + 1) % f.slotCount;
    f.signalFailed = FAILED(f.queue->Signal(f.fence.Get(), nextVal));
    return f.signalFailed ? Result::SignalFailed : Result::Queued;
}

// No callbacks into an unloaded plugin and no wait in the owner's destructor.
static SRWLOCK retirementLock = SRWLOCK_INIT;
static std::atomic<uint32_t> retiredCount{0u};
Transfer::Flight* Transfer::retired = nullptr;

Transfer::~Transfer() {
    const auto status = Poll();
    if (status == Result::Pending || status == Result::SignalFailed) {
        AcquireSRWLockExclusive(&retirementLock);
        flight->next = retired;
        retired = flight;
        retiredCount.fetch_add(1u, std::memory_order_release);
        ReleaseSRWLockExclusive(&retirementLock);
    } else {
        delete flight;
    }
}

unsigned Transfer::Collect() noexcept {
    if (retiredCount.load(std::memory_order_acquire) == 0u) {
        return 0u;
    }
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
            retiredCount.fetch_sub(1u, std::memory_order_release);
        }
    }
    ReleaseSRWLockExclusive(&retirementLock);
    return pending;
}

}

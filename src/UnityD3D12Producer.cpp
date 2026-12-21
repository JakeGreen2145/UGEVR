#include "UnityD3D12Producer.h"
#include <new>

namespace ugevr::d3d12 {
using Microsoft::WRL::ComPtr;

namespace {
struct Recorder {
    IUnityGraphicsD3D12v7* api{};
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Fence> fence;
    ComPtr<ID3D12Resource> textures[4];
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> commands;
    ComPtr<ID3D12DescriptorHeap> descriptors;
    UnityGraphicsD3D12ResourceState states[2]{};
    OpenVRFrame frame{};
    Stereo pair{};

    bool Prepare(const Stereo& input) noexcept {
        if (!api || !device || !queue || device->GetNodeCount() != 1 ||
            queue->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT ||
            !api->GetDevice || !api->GetCommandQueue || !api->GetFrameFence ||
            !api->GetNextFrameFenceValue || !api->ExecuteCommandList) return false;
        fence = api->GetFrameFence();
        if (!Current() || !OnDevice(queue.Get()) || !OnDevice(fence.Get())) return false;
        const Texture all[] = {input.left, input.right, input.target, input.secondTarget};
        ComPtr<IUnknown> identities[4];
        D3D12_RESOURCE_DESC first{};
        for (unsigned i = 0; i < 4; ++i) {
            auto* texture = all[i].resource;
            if (!OnDevice(texture) || FAILED(texture->QueryInterface(IID_PPV_ARGS(&identities[i]))) ||
                all[i].state != (i < 2 ? D3D12_RESOURCE_STATE_RENDER_TARGET : D3D12_RESOURCE_STATE_COPY_SOURCE))
                return false;
            for (unsigned j = 0; j < i; ++j)
                if (identities[i].Get() == identities[j].Get()) return false;
            const auto desc = texture->GetDesc();
            if (i == 0) first = desc;
            if (desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || !desc.Width || !desc.Height ||
                desc.Width != first.Width || desc.Height != first.Height || desc.DepthOrArraySize != 1 ||
                desc.MipLevels != 1 || desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality ||
                desc.Layout != D3D12_TEXTURE_LAYOUT_UNKNOWN || desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM ||
                desc.Flags != D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) return false;
            textures[i] = texture;
        }
        pair = input;
        return true;
    }

    bool OnDevice(ID3D12DeviceChild* child) const noexcept {
        ComPtr<ID3D12Device> owner;
        return child && SUCCEEDED(child->GetDevice(IID_PPV_ARGS(&owner))) && owner.Get() == device.Get();
    }

    bool Current() const noexcept {
        return fence && api->GetDevice() == device.Get() && api->GetCommandQueue() == queue.Get() &&
            api->GetFrameFence() == fence.Get() && SUCCEEDED(device->GetDeviceRemovedReason());
    }

    uint64_t Completed() const noexcept {
        return !fence || FAILED(device->GetDeviceRemovedReason()) ? UINT64_MAX : fence->GetCompletedValue();
    }

    uint64_t Next() const noexcept { return api->GetNextFrameFenceValue(); }

    bool Record() noexcept {
        constexpr auto direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
        const D3D12_DESCRIPTOR_HEAP_DESC heap{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 2,
                                             D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
        if (FAILED(device->CreateDescriptorHeap(&heap, IID_PPV_ARGS(&descriptors))) ||
            FAILED(device->CreateCommandAllocator(direct, IID_PPV_ARGS(&allocator))) ||
            FAILED(device->CreateCommandList(0, direct, allocator.Get(), nullptr, IID_PPV_ARGS(&commands))))
            return false;

        auto rtv = descriptors->GetCPUDescriptorHandleForHeapStart();
        const auto increment = device->GetDescriptorHandleIncrementSize(heap.Type);
        const auto fiducial = static_cast<float>(frame.number % 251 + 1) / 255.f;
        const float colors[2][4] = {{1.f, 0.f, fiducial, 1.f}, {0.f, 1.f, fiducial, 1.f}};
        for (unsigned eye = 0; eye < 2; ++eye) {
            auto* texture = textures[eye].Get();
            states[eye] = {texture, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET};
            device->CreateRenderTargetView(texture, nullptr, rtv);
            commands->ClearRenderTargetView(rtv, colors[eye], 0, nullptr);
            rtv.ptr += increment;
        }
        // Open or failed-close lists never cross the Unity execute boundary.
        return SUCCEEDED(commands->Close());
    }

    uint64_t Execute() noexcept {
        return api->ExecuteCommandList(commands.Get(), 2, states);
    }
};
}

struct UnityD3D12Producer::Pending {
    ProducerFlight<Recorder> flight;
    bool invalidated = false;
};

UnityD3D12Producer::UnityD3D12Producer() noexcept = default;

UnityD3D12Producer::~UnityD3D12Producer() {
    Invalidate();
    // No fence receipt or proven device retirement means custody is unresolved.
    // Keep all COM storage alive until process teardown.
    if (!Collect()) (void)pending.release();
}

ProducerState UnityD3D12Producer::Start(IUnityGraphicsD3D12v7* api, ID3D12Device* device,
                                       ID3D12CommandQueue* queue, OpenVRFrame frame, const Stereo& pair) noexcept {
    if (pending || !frame.generation || !frame.number || !frame.revision) return ProducerState::Refused;
    pending.reset(new (std::nothrow) Pending);
    if (!pending) return ProducerState::Refused;
    auto& flight = pending->flight;
    flight.driver.api = api;
    flight.driver.device = device;
    flight.driver.queue = queue;
    flight.driver.frame = frame;
    if (!flight.driver.Prepare(pair)) {
        pending.reset();
        return ProducerState::Refused;
    }
    const auto result = flight.Start();
    if (result == ProducerState::Refused) pending.reset();
    return result;
}

ProducerState UnityD3D12Producer::Poll(IUnityGraphicsD3D12v7* api, ID3D12Device* device,
                                      ID3D12CommandQueue* queue, OpenVRFrame frame, Stereo* ready) noexcept {
    if (!pending || !ready) return ProducerState::Refused;
    auto& flight = pending->flight;
    const auto& recorder = flight.driver;
    const bool current = !pending->invalidated && recorder.api == api &&
        recorder.device.Get() == device && recorder.queue.Get() == queue &&
        recorder.frame == frame && recorder.Current();
    const auto state = flight.Poll(current);
    if (state != ProducerState::Ready) return state;
    if (!current) return ProducerState::Stale;
    *ready = recorder.pair;
    return state;
}

void UnityD3D12Producer::Invalidate() noexcept {
    if (pending) pending->invalidated = true;
}

bool UnityD3D12Producer::Collect() noexcept {
    if (pending) {
        // Destruction is never a successful produce/submit transition.
        pending->flight.Poll(false);
        if (!pending->flight.Releasable()) return false;
        pending.reset();
    }
    return true;
}
}

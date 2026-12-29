#include "UnityD3D12Producer.h"
#include "OpenVRD3D12Pattern.h"
#ifdef UGEVR_FIXTURE_SCENE
#include "OpenVRD3D12SceneInteraction.h"
#endif
#include <new>
#include <cstring>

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
    bool readback = false;
    ComPtr<ID3D12Resource> readbacks[2];
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprints[2]{};
    uint64_t readbackBytes[2]{};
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

#ifdef UGEVR_FIXTURE_GEOMETRY
    bool RecordGeometry(D3D12_CPU_DESCRIPTOR_HANDLE rtv, unsigned eye) noexcept {
        const auto desc = textures[eye]->GetDesc();
        if (desc.Width != 64 || desc.Height != 64 || !ValidOpenVRPattern(frame)) return false;

        constexpr float background[] = {0.f, 0.f, 0.f, 1.f};
        commands->ClearRenderTargetView(rtv, background, 0, nullptr);
        for (unsigned band = 0; band < 3; ++band) {
            const auto pixel = OpenVRPatternPixel(frame, eye, band);
            const float color[] = {pixel[0] / 255.f, pixel[1] / 255.f, pixel[2] / 255.f, 1.f};
            const LONG x = static_cast<LONG>((2 * band + 1) * 64 / 6);
            const D3D12_RECT tag{x - 1, 31, x + 2, 34};
            commands->ClearRenderTargetView(rtv, color, 1, &tag);
        }

        int poseShift = 0;
#ifdef UGEVR_FIXTURE_SCENE
        const int visual = sceneVisual.load(std::memory_order_acquire);
        if (visual) {
            poseShift = (visual & 31) - 13;
            const float hud[] = {visual & 32 ? 0.f : 1.f, visual & 32 ? 1.f : 0.f, 0.f, 1.f};
            const D3D12_RECT hudRect{25, 5, 39, 13};
            commands->ClearRenderTargetView(rtv, hud, 1, &hudRect);
        }
#endif

        // Parallel pinhole cameras at x = +/- 1/4, with a 32 px focal length.
        // Rasterize four-pixel fiducials from two world points at depths 2 and 4.
        constexpr float points[][3] = {{0.f, .75f, 2.f}, {0.f, -1.5f, 4.f}};
        constexpr float colors[][4] = {{1.f, 0.f, 1.f, 1.f}, {0.f, 1.f, 1.f, 1.f}};
        const float eyeX = eye ? .25f : -.25f;
        for (unsigned marker = 0; marker < 2; ++marker) {
            const auto& point = points[marker];
            const auto x = static_cast<LONG>(32.f + 32.f * (point[0] - eyeX) / point[2]) - poseShift;
            const auto y = static_cast<LONG>(32.f - 32.f * point[1] / point[2]);
            const D3D12_RECT rect{x - 1, y - 1, x + 1, y + 1};
            commands->ClearRenderTargetView(rtv, colors[marker], 1, &rect);
        }
        return true;
    }
#endif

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
#ifndef UGEVR_FIXTURE_GEOMETRY
        const auto fiducial = static_cast<float>(frame.number % 251 + 1) / 255.f;
        const float colors[2][4] = {{1.f, 0.f, fiducial, 1.f}, {0.f, 1.f, fiducial, 1.f}};
#endif
        for (unsigned eye = 0; eye < 2; ++eye) {
            auto* texture = textures[eye].Get();
            states[eye] = {texture, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET};
            device->CreateRenderTargetView(texture, nullptr, rtv);
#ifdef UGEVR_FIXTURE_GEOMETRY
            if (!RecordGeometry(rtv, eye)) return false;
#else
            if (readback) {
                commands->ClearRenderTargetView(rtv, colors[eye], 0, nullptr);
            } else {
                const auto desc = texture->GetDesc();
                if (desc.Width < 3 || desc.Width > LONG_MAX || desc.Height > LONG_MAX) return false;
                const auto width = static_cast<LONG>(desc.Width);
                const auto height = static_cast<LONG>(desc.Height);
                for (unsigned band = 0; band < 3; ++band) {
                    const auto pixel = OpenVRPatternPixel(frame, eye, band);
                    const float color[] = {pixel[0] / 255.f, pixel[1] / 255.f, pixel[2] / 255.f, 1.f};
                    const auto left = static_cast<LONG>(uint64_t{band} * width / 3);
                    const auto right = static_cast<LONG>(uint64_t{band + 1} * width / 3);
                    const D3D12_RECT rect{left, 0, right, height};
                    commands->ClearRenderTargetView(rtv, color, 1, &rect);
                }
            }
#endif
            rtv.ptr += increment;
            if (readback && !RecordReadback(eye)) return false;
        }
        // Open or failed-close lists never cross the Unity execute boundary.
        return SUCCEEDED(commands->Close());
    }

    bool RecordReadback(unsigned eye) noexcept {
        const auto source = textures[eye]->GetDesc();
        UINT rows{};
        UINT64 rowBytes{};
        device->GetCopyableFootprints(&source, 0, 1, 0, &footprints[eye], &rows, &rowBytes, &readbackBytes[eye]);
        if (!readbackBytes[eye] || readbackBytes[eye] >= SIZE_MAX || rows != source.Height ||
            rowBytes != source.Width * 4) return false;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_READBACK;
        heap.CreationNodeMask = heap.VisibleNodeMask = 1;
        D3D12_RESOURCE_DESC buffer{};
        buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        buffer.Width = readbackBytes[eye];
        buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
        buffer.SampleDesc.Count = 1;
        buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
            D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&readbacks[eye])))) return false;

        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition = {textures[eye].Get(), 0, D3D12_RESOURCE_STATE_RENDER_TARGET,
                              D3D12_RESOURCE_STATE_COPY_SOURCE};
        commands->ResourceBarrier(1, &barrier);
        D3D12_TEXTURE_COPY_LOCATION from{}, to{};
        from.pResource = textures[eye].Get();
        from.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        to.pResource = readbacks[eye].Get();
        to.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        to.PlacedFootprint = footprints[eye];
        commands->CopyTextureRegion(&to, 0, 0, 0, &from, nullptr);
        std::swap(barrier.Transition.StateBefore, barrier.Transition.StateAfter);
        commands->ResourceBarrier(1, &barrier);
        return true;
    }

    bool ReadEye(unsigned eye, uint8_t* output, unsigned bytes) noexcept {
        const auto& layout = footprints[eye];
        const auto row = uint64_t{layout.Footprint.Width} * 4;
        if (!output || !readbacks[eye] || row > bytes || row * layout.Footprint.Height != bytes) return false;
        const D3D12_RANGE range{0, static_cast<SIZE_T>(readbackBytes[eye])};
        void* mapped{};
        if (FAILED(readbacks[eye]->Map(0, &range, &mapped)) || !mapped) return false;
        const auto* data = static_cast<const uint8_t*>(mapped) + layout.Offset;
        for (unsigned y = 0; y < layout.Footprint.Height; ++y)
            std::memcpy(output + y * row, data + y * uint64_t{layout.Footprint.RowPitch}, static_cast<size_t>(row));
        const D3D12_RANGE noWrite{0, 0};
        readbacks[eye]->Unmap(0, &noWrite);
        return true;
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
                                       ID3D12CommandQueue* queue, OpenVRFrame frame, const Stereo& pair, bool readback,
                                       vr::IVRCompositor* explicitTiming, int* timingCode) noexcept {
    if (pending || !frame.generation || !frame.number || !frame.revision || (!readback && !ValidOpenVRPattern(frame))) return ProducerState::Refused;
    pending.reset(new (std::nothrow) Pending);
    if (!pending) return ProducerState::Refused;
    auto& flight = pending->flight;
    flight.driver.api = api;
    flight.driver.device = device;
    flight.driver.queue = queue;
    flight.driver.frame = frame;
    flight.driver.readback = readback;
    if (!flight.driver.Prepare(pair)) {
        pending.reset();
        return ProducerState::Refused;
    }
    const auto result = flight.Start([&] {
        if (!explicitTiming) return true;
        const auto code = explicitTiming->SubmitExplicitTimingData();
        if (timingCode) *timingCode = static_cast<int>(code);
        return code == vr::VRCompositorError_None;
    });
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

bool UnityD3D12Producer::Read(OpenVRFrame frame, uint8_t* left, uint8_t* right, unsigned bytes,
                                 uint64_t& expected, uint64_t& observed) noexcept {
    if (!pending || pending->invalidated) return false;
    auto& flight = pending->flight;
    if (!flight.Readable() || !(flight.driver.frame == frame) ||
        !flight.driver.ReadEye(0, left, bytes) || !flight.driver.ReadEye(1, right, bytes)) return false;
    expected = flight.Expected();
    observed = flight.Observed();
    return true;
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

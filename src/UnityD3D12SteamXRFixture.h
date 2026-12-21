#pragma once
#include "UnityD3D12OpenXR.h"
#include "UnityD3D12Adapter.h"
#include "OpenXRActionMailbox.h"
#include "../diagnostics/UnityDirectSimulator/Projection.h"

namespace ugevr::d3d12 {

// Unity frame-fence accounting shared with the separately authored v7 fixture.
enum class ProducerState { Empty, Refused, Pending, Ready, Stale, Uncertain };

// The native recorder and inert contract share this state machine. Driver
// storage owns the exact command list, state declarations and texture refs.
template<class Driver>
class ProducerFlight final {
public:
    ProducerState Start() noexcept {
        if (state != ProducerState::Empty) return state;
        if (!driver.Current()) return state = ProducerState::Refused;
        const auto before = driver.Completed();
        if (before == UINT64_MAX) return state = ProducerState::Refused;
        const auto next = driver.Next();
        if (!next || next == UINT64_MAX || next <= before || !driver.Record() || !driver.Current())
            return state = ProducerState::Refused;

        // ExecuteCommandList may have accepted work even if its receipt is invalid.
        state = ProducerState::Uncertain;
        const auto value = driver.Execute();
        if (value < next || value == UINT64_MAX) return state;
        expected = value;
        return state = ProducerState::Pending;
    }

    ProducerState Poll(bool current) noexcept {
        if (state != ProducerState::Pending) return state;
        invalidated |= !current;
        const auto done = observed = driver.Completed();
        if (done == UINT64_MAX) return state = ProducerState::Uncertain;
        if (done < expected) return state;
        return state = invalidated ? ProducerState::Stale : ProducerState::Ready;
    }

    bool Releasable() const noexcept {
        return state != ProducerState::Pending && state != ProducerState::Uncertain;
    }

    bool Readable() const noexcept { return state == ProducerState::Ready; }
    uint64_t Expected() const noexcept { return expected; }
    uint64_t Observed() const noexcept { return observed; }
    Driver driver;
private:
    ProducerState state = ProducerState::Empty;
    uint64_t expected = 0, observed = 0;
    bool invalidated = false;
};


struct SteamXRRecorder {
    IUnityGraphicsD3D12v7* api{};
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> queue;
    Microsoft::WRL::ComPtr<ID3D12Fence> fence;
    Microsoft::WRL::ComPtr<ID3D12CommandAllocator> allocator;
    Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> list;
    Microsoft::WRL::ComPtr<ID3D12DescriptorHeap> rtvs;
    Microsoft::WRL::ComPtr<ID3D12Resource> eyes[2];
    UnityGraphicsD3D12ResourceState states[2]{};
    XRStatus frame{};
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    XrVector3f origin{};
    bool green{}, external{};

    bool Current() const noexcept {
        return api && fence && api->GetDevice() == device.Get() && api->GetCommandQueue() == queue.Get() &&
            api->GetFrameFence() == fence.Get() && SUCCEEDED(device->GetDeviceRemovedReason());
    }
    uint64_t Completed() const noexcept {
        return fence && SUCCEEDED(device->GetDeviceRemovedReason()) ? fence->GetCompletedValue() : UINT64_MAX;
    }
    uint64_t Next() const noexcept { return api->GetNextFrameFenceValue(); }
    uint64_t Execute() noexcept { return api->ExecuteCommandList(list.Get(), 2, states); }

    bool Record() noexcept {
        using namespace openxr::direct;
        const auto w = frame.width, h = frame.height;
        if (w < 128 || h < 128 || w > 2048 || h > 2048 || format == DXGI_FORMAT_UNKNOWN) return false;
        constexpr auto type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        auto prepareList = [&]() noexcept -> bool {
            if (allocator) {
                if (FAILED(allocator->Reset())) { allocator.Reset(); list.Reset(); return false; }
            } else if (FAILED(device->CreateCommandAllocator(type, IID_PPV_ARGS(&allocator)))) {
                return false;
            }
            if (list) {
                if (FAILED(list->Reset(allocator.Get(), nullptr))) { list.Reset(); return false; }
            } else if (FAILED(device->CreateCommandList(0, type, allocator.Get(), nullptr, IID_PPV_ARGS(&list)))) {
                return false;
            }
            return true;
        };
        if (external) {
            if (!prepareList()) return false;
            const bool rgba = format == DXGI_FORMAT_R8G8B8A8_UNORM || format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
            const auto typeless = rgba ? DXGI_FORMAT_R8G8B8A8_TYPELESS : DXGI_FORMAT_B8G8R8A8_TYPELESS;
            if (!eyes[0] || !eyes[1] || eyes[0].Get() == eyes[1].Get()) return false;
            for (unsigned i = 0; i < 2; ++i) {
                Microsoft::WRL::ComPtr<ID3D12Device> owner;
                const auto desc = eyes[i]->GetDesc();
                if (FAILED(eyes[i]->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != device.Get() ||
                    desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || desc.Width != w || desc.Height != h ||
                    desc.DepthOrArraySize != 1 || desc.MipLevels != 1 || desc.SampleDesc.Count != 1 ||
                    desc.SampleDesc.Quality != 0 || !(desc.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) ||
                    (desc.Format != format && desc.Format != typeless)) return false;
                constexpr auto state = D3D12_RESOURCE_STATE_RENDER_TARGET;
                states[i] = {eyes[i].Get(), state, state};
            }
            // Unity reconciles the SRP render requests' texture states before
            // it executes this list; the returned frame fence covers the handoff.
            if (FAILED(list->Close())) { list.Reset(); return false; }
            return true;
        }
        const XrVector3f points[]{{origin.x, origin.y + .13f, origin.z - .6f},
                                 {origin.x, origin.y - .52f, origin.z - 2.4f}};
        D3D12_RECT rectangles[2][2]{};
        for (unsigned eye = 0; eye < 2; ++eye) {
            XrView view{XR_TYPE_VIEW};
            view.pose = frame.views[eye].pose;
            view.fov = frame.views[eye].fov;
            for (unsigned i = 0; i < 2; ++i) {
                Position projected{};
                if (!Project(view, points[i], projected)) return false;
                const LONG x = LONG(projected[0] * w), y = LONG(projected[1] * h);
                const LONG dx = LONG(w / 32), dy = LONG(h / 32);
                rectangles[eye][i] = {x - dx, y - dy, x + dx + 1, y + dy + 1};
            }
        }
        const D3D12_DESCRIPTOR_HEAP_DESC heap{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 2, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
        if (!rtvs && FAILED(device->CreateDescriptorHeap(&heap, IID_PPV_ARGS(&rtvs)))) return false;
        if (!prepareList()) return false;
        D3D12_HEAP_PROPERTIES memory{};
        memory.Type = D3D12_HEAP_TYPE_DEFAULT;
        memory.CreationNodeMask = memory.VisibleNodeMask = 1;
        D3D12_RESOURCE_DESC desc{};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        desc.Width = w;
        desc.Height = h;
        desc.DepthOrArraySize = desc.MipLevels = 1;
        desc.Format = format;
        desc.SampleDesc.Count = 1;
        desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        auto rtv = rtvs->GetCPUDescriptorHandleForHeapStart();
        const auto rtvStep = device->GetDescriptorHandleIncrementSize(heap.Type);
        constexpr auto state = D3D12_RESOURCE_STATE_RENDER_TARGET;
        const D3D12_RECT hud{LONG(w * 3 / 8), LONG(h / 16), LONG(w * 5 / 8), LONG(h / 8)};
        const auto clear = [&](Pixel pixel, const D3D12_RECT* rectangle = nullptr) {
            const float rgba[]{pixel.r / 255.f, pixel.g / 255.f, pixel.b / 255.f, pixel.a / 255.f};
            list->ClearRenderTargetView(rtv, rgba, rectangle ? 1 : 0, rectangle);
        };
        for (unsigned eye = 0; eye < 2; ++eye) {
            if (!eyes[eye]) {
                if (FAILED(device->CreateCommittedResource(&memory, D3D12_HEAP_FLAG_NONE, &desc, state,
                    nullptr, IID_PPV_ARGS(&eyes[eye])))) return false;
                device->CreateRenderTargetView(eyes[eye].Get(), nullptr, rtv);
            }
            states[eye] = {eyes[eye].Get(), state, state};
            clear(Background(unsigned(frame.frame.number), eye));
            clear(green ? Pixel{0, 255, 0, 255} : Pixel{0, 0, 255, 255}, &hud);
            for (unsigned i = 0; i < 2; ++i) clear(markers[i], &rectangles[eye][i]);
            rtv.ptr += rtvStep;
        }
        if (FAILED(list->Close())) { list.Reset(); return false; }
        return true;
    }
};

struct SteamXRResourceCache {
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12CommandAllocator> allocator;
    Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> list;
    Microsoft::WRL::ComPtr<ID3D12DescriptorHeap> rtvs;
    Microsoft::WRL::ComPtr<ID3D12Resource> eyes[2];
    uint32_t width{}, height{};
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    bool external{};

    void Reset() noexcept {
        device.Reset();
        allocator.Reset();
        list.Reset();
        rtvs.Reset();
        eyes[0].Reset();
        eyes[1].Reset();
        width = height = 0;
        format = DXGI_FORMAT_UNKNOWN;
        external = false;
    }

    void TakeInto(SteamXRRecorder& recorder) noexcept {
        if (device.Get() != recorder.device.Get() || width != recorder.frame.width ||
            height != recorder.frame.height || format != recorder.format || external != recorder.external) {
            Reset();
            return;
        }
        recorder.allocator = std::move(allocator);
        recorder.list = std::move(list);
        if (!external) {
            recorder.rtvs = std::move(rtvs);
            recorder.eyes[0] = std::move(eyes[0]);
            recorder.eyes[1] = std::move(eyes[1]);
        }
        Reset();
    }

    void StoreFrom(SteamXRRecorder& recorder) noexcept {
        Reset();
        if (!recorder.device || !recorder.allocator || !recorder.list) return;
        device = recorder.device;
        allocator = std::move(recorder.allocator);
        list = std::move(recorder.list);
        width = recorder.frame.width;
        height = recorder.frame.height;
        format = recorder.format;
        external = recorder.external;
        if (!external) {
            rtvs = std::move(recorder.rtvs);
            eyes[0] = std::move(recorder.eyes[0]);
            eyes[1] = std::move(recorder.eyes[1]);
        }
    }
};

struct SteamXRFixture {
    openxr::ActionMailbox actions;
    SteamXRStatus status{};
    XrVector3f anchor{};
    bool anchored{}, armed{}, held{}, focused{}, srp{};
    std::optional<ProducerFlight<SteamXRRecorder>> producer;
    SteamXRResourceCache cache;

    XrVector3f Locate(const XRStatus& frame) noexcept {
        const auto& a = frame.views[0].pose.position;
        const auto& b = frame.views[1].pose.position;
        const XrVector3f center{(a.x+b.x)/2, (a.y+b.y)/2, (a.z+b.z)/2};
        if (!focused) return center;
        const bool tracked = status.positionTracked != 0;
        if (tracked && !anchored) { anchor = center; anchored = true; }
        status.head = center.x;
        status.relative = anchored ? center.x - anchor.x : 0.f;
        status.active = openxr::ActionMailbox::Same(actions.active.frame, frame.frame);
        status.trigger = status.active ? actions.active.hands[1].trigger : 0.f;
        status.moved |= tracked && std::abs(status.relative) >= .05f;
        if (status.active && status.trigger < .25f) {
            armed = tracked;
            if (held && status.recentered) status.released = 1;
            held = false;
        }
        if (status.active && tracked && armed && !held && status.trigger > .65f) {
            held = true;
            armed = false;
            if (status.moved) {
                status.recentered = 1;
                status.released = 0;
                anchor = center;
                status.relative = 0;
            }
        }
        if (!status.active || !tracked) armed = false;
        if (!status.active) held = false;
        return anchored ? anchor : center;
    }
};
}

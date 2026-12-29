#pragma once
#include "UnityD3D12OpenXRState.h"
#include "UnityD3D12MonoWarp.h"

namespace ugevr::d3d12 {

// Only the render event touches Unity's command table. On v5 there is no
// configured flush, so retain the frame fence returned by ExecuteCommandList.
struct MonoInput {
    ID3D12Resource* color[2];
    ID3D12Resource* depth[2];
    ID3D12Resource* motion[2];
    uint32_t width, height, history;
};

struct MonoOutput {
    Stereo eyes{};
    ID3D12Resource* depth[2]{};
    ID3D12Resource* motion[2]{};
    vr::HmdMatrix34_t head{};
    int tracked{};
};

struct MonoSession {
    template<class T> using Ptr = Microsoft::WRL::ComPtr<T>;
    uint64_t generation{}, signal{}, pending{}, unityValue{};
    Ptr<ID3D12CommandQueue> queue;
    Ptr<ID3D12Fence> fence, unityFence;
    Ptr<ID3D12CommandAllocator> allocator;
    Ptr<ID3D12GraphicsCommandList> list;
    Ptr<ID3D12Resource> sources[6], colors[2], targets[2];
    MonoInput input{};
    MonoOutput output{};
    MonoWarp compute;
    DXGI_FORMAT colorFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
    bool warp{}, staged{}, failed{}, waiting{}, submitted{};
    OpenVRFrame consumed{};
    vr::IVRCompositor* compositor{};
    OpenVROwner vrHost{};
    XROwner xrHost{};

    static bool Joined(void* p, void* token) {
        // Drain holds the render callback mutex and checked outstanding first.
        return p && token && static_cast<MonoSession*>(p)->Idle();
    }
    static bool Access(void* p, ID3D12CommandQueue* q, const openxr::Frame&, const Texture* eyes) {
        auto& m = *static_cast<MonoSession*>(p);
        const auto& pair = m.output.eyes;
        return m.queue.Get() == q && (!eyes || (m.staged && m.Idle() &&
            eyes[0].resource == pair.left.resource && eyes[1].resource == pair.right.resource &&
            eyes[0].state == pair.left.state && eyes[1].state == pair.right.state));
    }
    static vr::IVRCompositor* Current(void* p, OpenVRFrame frame, ID3D12CommandQueue* q) {
        auto& m = *static_cast<MonoSession*>(p);
        return m.generation == frame.generation && m.queue.Get() == q && m.staged && m.Idle()
            ? m.compositor : nullptr;
    }
    static bool Retired(void* p, OpenVRFrame frame) {
        auto& m = *static_cast<MonoSession*>(p);
        return m.consumed == frame && m.Idle();
    }
    bool Idle() noexcept {
        if (pending) {
            auto done = fence->GetCompletedValue();
            if (done == UINT64_MAX || done < pending) return false;
            pending = 0;
        }
        if (unityValue) {
            auto done = unityFence->GetCompletedValue();
            if (done == UINT64_MAX || done < unityValue) return false;
            unityValue = 0;
        }
        return true;
    }
    bool Signal() noexcept {
        if (FAILED(queue->Signal(fence.Get(), ++signal))) { failed = true; return false; }
        pending = signal;
        unityValue = 0;
        return true;
    }
    bool Pose(OpenVRFrame frame) noexcept {
        vr::TrackedDevicePose_t pose{};
        output.tracked = 0;
        const auto error = compositor->WaitGetPoses(&pose, 1, nullptr, 0);
        if (error != vr::VRCompositorError_None && error != vr::VRCompositorError_DoNotHaveFocus)
            return false;
        if (error == vr::VRCompositorError_None) {
            output.head = pose.mDeviceToAbsoluteTracking;
            output.tracked = pose.bPoseIsValid && pose.bDeviceIsConnected;
            if (submitted) {
                // Advance the compositor frame, then fence all work on the
                // exact queue supplied to both Submit calls (even on rejection).
                if (!Signal()) return false;
                consumed = frame;
                submitted = false;
            }
        }
        return true;
    }

    bool Stage(UnityAdapter& adapter) noexcept {
        const auto& api = adapter.Commands();
        auto* device = adapter.Device();
        if (!api.GetFrameFence || !api.GetNextFrameFenceValue || !api.ExecuteCommandList ||
            !input.width || !input.height || !Idle()) return false;
        unityFence = api.GetFrameFence();
        const auto next = api.GetNextFrameFenceValue();
        Ptr<ID3D12Device> fenceDevice;
        if (!unityFence || !next || next == UINT64_MAX || next <= unityFence->GetCompletedValue() ||
            FAILED(unityFence->GetDevice(IID_PPV_ARGS(&fenceDevice))) || fenceDevice.Get() != device) return false;
        const auto type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        if (!allocator) {
            if (FAILED(device->CreateCommandAllocator(type, IID_PPV_ARGS(&allocator))) ||
                FAILED(device->CreateCommandList(0, type, allocator.Get(), nullptr, IID_PPV_ARGS(&list)))) return false;
        } else if (FAILED(allocator->Reset()) || FAILED(list->Reset(allocator.Get(), nullptr))) return false;

        UnityGraphicsD3D12ResourceState states[6]{};
        unsigned count = input.depth[0] ? 6 : 2;
        if (count == 6) {
            // Depth attachments can be render-only. Keep stereo color live
            // when no shader view is available.
            for (unsigned i = 2; i < 6; ++i) {
                if (!sources[i]) return false;
                const auto d = sources[i]->GetDesc();
                const bool compatible = i < 4 ? (d.Format == DXGI_FORMAT_R24G8_TYPELESS ||
                    d.Format == DXGI_FORMAT_R32G8X24_TYPELESS || d.Format == DXGI_FORMAT_R32_TYPELESS) :
                    (d.Format == DXGI_FORMAT_R16G16_FLOAT || d.Format == DXGI_FORMAT_R16G16_TYPELESS);
                if (!compatible || (d.Flags & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE)) count = 2;
            }
        }
        if (count == 2) compute.seeded = false;
        for (unsigned i = 0; i < count; ++i) {
            auto* src = sources[i].Get();
            Ptr<ID3D12Device> owner;
            if (!src || FAILED(src->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != device) return false;
            for (unsigned j = 0; j < i; ++j) if (src == sources[j].Get()) return false;
            const auto d = src->GetDesc();
            if (d.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || d.Width != input.width ||
                d.Height != input.height || d.MipLevels != 1 || d.DepthOrArraySize != 1 ||
                d.SampleDesc.Count != 1 || d.SampleDesc.Quality) return false;
            const auto state = i < 2 ? D3D12_RESOURCE_STATE_COPY_SOURCE : D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            states[i] = {src, state, state};
            if (i >= 2) continue;
            if (!MatchesStorage(d.Format, DXGI_FORMAT_R8G8B8A8_UNORM) ||
                !(d.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET)) return false;
            constexpr auto rt = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
            constexpr auto copy = D3D12_RESOURCE_STATE_COPY_SOURCE;
            if (!MonoTexture(device, colors[i], input.width, input.height, colorFormat, rt, copy) ||
                (compositor && !MonoTexture(device, targets[i], input.width, input.height,
                    colorFormat, rt, copy))) return false;
            MonoBarrier(list.Get(), colors[i].Get(), copy, D3D12_RESOURCE_STATE_COPY_DEST);
            list->CopyResource(colors[i].Get(), src);
            MonoBarrier(list.Get(), colors[i].Get(), D3D12_RESOURCE_STATE_COPY_DEST, copy);
        }
        output.eyes = {{colors[0].Get(), D3D12_RESOURCE_STATE_COPY_SOURCE},
                       {colors[1].Get(), D3D12_RESOURCE_STATE_COPY_SOURCE},
                       {targets[0].Get(), D3D12_RESOURCE_STATE_COPY_SOURCE},
                       {targets[1].Get(), D3D12_RESOURCE_STATE_COPY_SOURCE}};
        for (unsigned i = 0; i < 2; ++i) output.depth[i] = output.motion[i] = nullptr;
        if (count == 6 && !compute.Record(device, list.Get(), input, output)) return false;
        if (FAILED(list->Close())) return false;
        unityValue = UINT64_MAX;
        const auto receipt = api.ExecuteCommandList(list.Get(), static_cast<int>(count), states);
        if (receipt < next || receipt == UINT64_MAX) return false;
        unityValue = receipt;
        return true;
    }
};
#ifdef _WIN64
static_assert(sizeof(MonoInput) == 64 && sizeof(MonoOutput) == 152);
#else
static_assert(sizeof(MonoInput) == 36 && sizeof(MonoOutput) == 100);
#endif
}

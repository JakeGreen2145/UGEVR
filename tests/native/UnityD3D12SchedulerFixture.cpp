#include "D3D12Warp.h"
#include "../../src/UnityD3D12Plugin.h"
#include <IUnityGraphicsD3D12.h>
#include <cstddef>

static_assert(sizeof(PluginStatus) == 24 && offsetof(PluginStatus, callbackOutstanding) == 16);
static_assert(sizeof(RenderRequest) == 24 && offsetof(RenderRequest, token) == 16);
static_assert(sizeof(Stereo) == 64 && offsetof(Texture, state) == 8);

namespace {
IUnityInterfaces registry{};
IUnityGraphics graphics{};
IUnityGraphicsD3D12v7 api{};
IUnityGraphicsDeviceEventCallback notify;
ComPtr<ID3D12Device> device;
ComPtr<ID3D12CommandQueue> queue;
ComPtr<ID3D12Fence> gate;
Resource left, right, arrayTarget, first, second;
ULONG baseline;
constexpr int eventId = 0x12345;
}

#define FIXTURE extern "C" __declspec(dllexport)
FIXTURE IUnityInterfaces* Setup(ID3D12Resource** resources) {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    queue = Queue(device.Get());
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    left = Texture2D(device.Get());
    right = Texture2D(device.Get());
    arrayTarget = Texture2D(device.Get(), 2);
    first = Texture2D(device.Get());
    second = Texture2D(device.Get());
    Paint(device.Get(), queue.Get(), left.Get(), 0);
    Paint(device.Get(), queue.Get(), right.Get(), 2);
    Paint(device.Get(), queue.Get(), arrayTarget.Get(), 1);
    baseline = References(left.Get());
    unsigned index = 0;
    for (auto* resource : {left.Get(), right.Get(), arrayTarget.Get(), first.Get(), second.Get()})
        resources[index++] = resource;

    registry.GetInterface = [](UnityInterfaceGUID guid) -> IUnityInterface* {
        if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
        if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v7>()) return &api;
        return nullptr;
    };
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.ReserveEventIDRange = [](int count) { CHECK(count == 1); return eventId; };
    graphics.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback callback) {
        CHECK(!notify);
        notify = callback;
    };
    graphics.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback callback) {
        CHECK(notify && notify == callback);
        notify = nullptr;
    };
    api.GetDevice = [] { return device.Get(); };
    api.GetCommandQueue = [] { return queue.Get(); };
    api.ConfigureEvent = [](int id, const UnityD3D12PluginEventConfig* config) {
        CHECK(id == eventId && config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_Allow);
    };
    return &registry;
}

FIXTURE void ResetDevice() {
    CHECK(notify);
    notify(kUnityGfxDeviceEventBeforeReset);
    notify(kUnityGfxDeviceEventAfterReset);
}

FIXTURE void Block(unsigned value) { OK(queue->Wait(gate.Get(), value)); }
FIXTURE void Unblock(unsigned value) { OK(gate->Signal(value)); }

FIXTURE void CheckPixels(int targets) {
    if (targets == 2) {
        Verify(device.Get(), queue.Get(), first.Get(), 0, 0);
        Verify(device.Get(), queue.Get(), second.Get(), 0, 2);
    } else {
        Verify(device.Get(), queue.Get(), arrayTarget.Get(), 0, targets ? 0 : 1);
        Verify(device.Get(), queue.Get(), arrayTarget.Get(), 1, targets ? 2 : 1);
    }
}

FIXTURE void CheckUnload() {
    CHECK(!notify && References(left.Get()) == baseline);
}

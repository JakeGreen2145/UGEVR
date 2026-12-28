#include "D3D12Warp.h"
#include "../../src/UnityD3D12Adapter.h"
#include <IUnityGraphicsD3D12.h>

namespace {
constexpr int eventId = 81;
IUnityGraphics graphics{};
IUnityGraphicsD3D12v7 api{};
IUnityGraphicsD3D12v6 older{};
IUnityGraphicsD3D12v5 legacy{};
bool exposeV6 = true;
ID3D12GraphicsCommandList* activeList;
ID3D12Fence* frameFence;
IUnityGraphicsD3D12v7* published = &api;
UnityGfxRenderer renderer = kUnityGfxRendererD3D12;
ID3D12Device* current;
ID3D12CommandQueue* direct;
unsigned lookups, configured, fallback;

IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID guid) {
    ++lookups;
    if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
    if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v7>()) return published;
    ++fallback;
    if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v6>() && exposeV6) return &older;
    if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v5>()) return &legacy;
    return nullptr;
}

void UNITY_INTERFACE_API Configure(int id, const UnityD3D12PluginEventConfig* config) {
    CHECK(id == eventId && config);
    CHECK(config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_Allow);
    CHECK(config->flags == (kUnityD3D12EventConfigFlag_FlushCommandBuffers |
                            kUnityD3D12EventConfigFlag_SyncWorkerThreads));
    CHECK(!config->ensureActiveRenderTextureIsBound);
    ++configured;
}
}

int main() {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    current = device.Get();
    auto first = Queue(current), second = Queue(current);
    auto copy = Queue(current, D3D12_COMMAND_LIST_TYPE_COPY);
    direct = first.Get();

    IUnityInterfaces unity{};
    unity.GetInterface = Lookup;
    graphics.GetRenderer = [] { return renderer; };
    api.GetDevice = [] { return current; };
    api.ConfigureEvent = Configure;
    UnityAdapter owner(eventId);
    const auto bind = [&](uint64_t gen) {
        return owner.DeviceEvent(kUnityGfxDeviceEventInitialize, &unity, gen);
    };
    CHECK(bind(0) == Result::StaleGeneration);
    renderer = kUnityGfxRendererD3D11;
    CHECK(bind(1) == Result::InvalidBinding);
    renderer = kUnityGfxRendererD3D12;
    published = nullptr;
    CHECK(bind(2) == Result::InvalidBinding && fallback == 1);
    fallback = 0;
    published = &api;
    CHECK(bind(3) == Result::InvalidBinding); // missing queue getter
    api.GetCommandQueue = [] { return direct; };
    direct = copy.Get();
    CHECK(bind(4) == Result::WrongQueue && !configured);
    direct = first.Get();
    CHECK(bind(5) == Result::Ready && configured == 1);

    auto left = Texture2D(current), right = Texture2D(current), target = Texture2D(current, 2);
    const Stereo pair{{left.Get(), rt}, {right.Get(), rt}, {target.Get(), rt}};
    Paint(current, direct, left.Get(), 0);
    Paint(current, direct, right.Get(), 2);
    Paint(current, direct, target.Get(), 1);
    const auto before = lookups;
    CHECK(owner.Copy(eventId, 4, pair) == Result::StaleGeneration);
    CHECK(owner.Copy(eventId + 1, 5, pair) == Result::InvalidBinding && lookups == before);
    direct = second.Get();
    CHECK(owner.Copy(eventId, 5, pair) == Result::WrongQueue);
    direct = first.Get();
    CHECK(owner.Poll(eventId, 5) == Result::InvalidBinding);
    Verify(current, direct, target.Get(), 0, 1);
    Verify(current, second.Get(), target.Get(), 1, 1);
    CHECK(bind(5) == Result::StaleGeneration);
    CHECK(bind(6) == Result::Ready);
    current = nullptr;
    CHECK(owner.Poll(eventId, 6) == Result::DeviceLost);
    current = device.Get();
    CHECK(owner.Copy(eventId, 6, pair) == Result::InvalidBinding);
    CHECK(bind(7) == Result::Ready);
    IUnityGraphicsD3D12v7 replacement = api;
    published = &replacement;
    CHECK(owner.Copy(eventId, 7, pair) == Result::InvalidBinding);
    published = &api;
    CHECK(bind(8) == Result::Ready);

    ComPtr<ID3D12Fence> gate;
    OK(current->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    OK(direct->Wait(gate.Get(), 1));
    const auto refs = References(left.Get());
    CHECK(owner.Copy(eventId, 8, pair) == Result::Queued);
    CHECK(owner.Poll(eventId, 8) == Result::Pending);
    CHECK(owner.DeviceEvent(kUnityGfxDeviceEventBeforeReset, nullptr, 0) == Result::InvalidBinding);
    CHECK(owner.Copy(eventId, 8, pair) == Result::InvalidBinding);
    CHECK(Transfer::Collect() == 1 && References(left.Get()) > refs);
    OK(gate->Signal(1));
    Verify(current, direct, target.Get(), 0, 0);
    Verify(current, direct, target.Get(), 1, 2);
    CHECK(Transfer::Collect() == 0 && References(left.Get()) == refs);

    direct = second.Get();
    CHECK(owner.DeviceEvent(kUnityGfxDeviceEventAfterReset, &unity, 8) == Result::StaleGeneration);
    CHECK(owner.DeviceEvent(kUnityGfxDeviceEventAfterReset, &unity, 9) == Result::Ready);
    CHECK(owner.Copy(eventId, 8, pair) == Result::StaleGeneration);
    Paint(current, direct, right.Get(), 1);
    CHECK(owner.Copy(eventId, 9, pair) == Result::Queued);
    Verify(current, direct, target.Get(), 1, 1);
    CHECK(owner.Poll(eventId, 9) == Result::Complete);
    const auto end = lookups;
    CHECK(owner.DeviceEvent(kUnityGfxDeviceEventShutdown, nullptr, 0) == Result::InvalidBinding);
    CHECK(owner.Poll(eventId, 9) == Result::InvalidBinding && lookups == end && !fallback);
    published = nullptr;
    older.GetDevice = legacy.GetDevice = api.GetDevice;
    older.GetCommandQueue = legacy.GetCommandQueue = api.GetCommandQueue;
    older.ConfigureEvent = Configure;
    const auto configuredV7 = configured;
    CHECK(bind(10) == Result::Ready && !owner.V7() && configured == configuredV7 + 1);
    CHECK(owner.Copy(eventId, 10, pair) == Result::Queued);
    Verify(current, direct, target.Get(), 1, 1);
    CHECK(owner.Poll(eventId, 10) == Result::Complete);
    exposeV6 = false;
    CHECK(owner.Check(eventId, 10) == Result::InvalidBinding);
    CHECK(bind(11) == Result::Ready && !owner.V7() && configured == configuredV7 + 1);
    CHECK(!owner.Commands().ConfigureEvent && owner.Queue() == direct && owner.Device() == current);
    Paint(current, direct, right.Get(), 2);
    CHECK(owner.Copy(eventId, 11, pair) == Result::Queued);
    Verify(current, direct, target.Get(), 1, 2);
    CHECK(owner.Poll(eventId, 11) == Result::Complete);
    UnityRecording unsupported;
    CHECK(!unsupported.Configure(&unity, eventId + 1));
    exposeV6 = true;
    published = &api;
    CHECK(owner.Check(eventId, 11) == Result::InvalidBinding);
    Commands scene(current);
    frameFence = scene.fence.Get();
    const auto exercise = [&](auto& table) {
        table.GetDevice = [] { return current; };
        table.GetFrameFence = [] { return frameFence; };
        table.GetNextFrameFenceValue = [] { return UINT64{42}; };
        table.CommandRecordingState = [](UnityGraphicsD3D12RecordingState* state) {
            state->commandList = activeList;
            return activeList != nullptr;
        };
        table.ConfigureEvent = [](int id, const UnityD3D12PluginEventConfig* config) {
            CHECK(id == eventId + 1 && config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_DontCare);
            CHECK(config->flags == kUnityD3D12EventConfigFlag_ModifiesCommandBuffersState);
        };
        UnityRecording recording;
        CHECK(recording.Configure(&unity, eventId + 1));
        ComPtr<ID3D12GraphicsCommandList5> list;
        uint64_t next{};
        activeList = nullptr;
        CHECK(!recording.Current(list, next) && !list && !next);
        activeList = scene.list.Get();
        CHECK(recording.Current(list, next) && list && next == 42);
        frameFence = gate.Get();
        CHECK(recording.Current(list, next) && list && !next); // restore only
        frameFence = scene.fence.Get();
        renderer = kUnityGfxRendererD3D11;
        CHECK(!recording.Current(list, next) && !list && !next);
        renderer = kUnityGfxRendererD3D12;
    };
    exercise(api);
    published = nullptr;
    exercise(older);
    scene.Run(direct);
    std::puts("Unity D3D12 v5/v6/v7 scripted registry + WARP passed: refusals, reset, retirement, stereo bytes");
}

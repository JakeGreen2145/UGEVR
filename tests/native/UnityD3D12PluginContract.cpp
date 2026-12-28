#include "D3D12Warp.h"
#include "../../src/UnityD3D12Plugin.h"
#include <IUnityGraphicsD3D12.h>
#include <d3d12sdklayers.h>
#include <cstring>

namespace {
IUnityGraphics graphics{};
IUnityGraphicsD3D12v7 api{};
ID3D12Fence* frameFence;
ID3D12GraphicsCommandList* activeList;
unsigned recordingConfigured;
bool exposeV7 = true;
IUnityGraphicsDeviceEventCallback deviceEvent;
ID3D12Device* device;
ID3D12CommandQueue* direct;
int reserved = -1;
unsigned configured, lookups, registrations, removals;

IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID guid) {
    ++lookups;
    if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
    if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v7>() && exposeV7) return &api;
    return nullptr;
}

template<class T>
T Export(HMODULE dll, const char* name) {
    auto address = GetProcAddress(dll, name);
    CHECK(address);
    T function;
    static_assert(sizeof(function) == sizeof(address));
    std::memcpy(&function, &address, sizeof(function));
    return function;
}

void Deliver(RenderRequest request) {
    CHECK(request.callback && request.token);
    request.callback(request.eventId, request.token);
}
}

int main() {
    ComPtr<ID3D12Debug> debug;
    OK(D3D12GetDebugInterface(IID_PPV_ARGS(&debug)));
    debug->EnableDebugLayer();
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> owner;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&owner)));
    device = owner.Get();
    ComPtr<ID3D12InfoQueue> messages;
    OK(owner.As(&messages));
    D3D12_MESSAGE_SEVERITY failures[] = {D3D12_MESSAGE_SEVERITY_CORRUPTION,
        D3D12_MESSAGE_SEVERITY_ERROR, D3D12_MESSAGE_SEVERITY_WARNING};
    D3D12_INFO_QUEUE_FILTER filter{};
    filter.AllowList.NumSeverities = static_cast<UINT>(std::size(failures));
    filter.AllowList.pSeverityList = failures;
    OK(messages->PushRetrievalFilter(&filter));
    auto first = Queue(device), second = Queue(device);
    direct = first.Get();
    IUnityInterfaces unity{};
    unity.GetInterface = Lookup;
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback callback) {
        CHECK(!deviceEvent);
        deviceEvent = callback;
        ++registrations;
    };
    graphics.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback callback) {
        CHECK(deviceEvent && deviceEvent == callback);
        deviceEvent = nullptr;
        ++removals;
    };
    api.GetDevice = [] { return device; };
    api.GetCommandQueue = [] { return direct; };
    api.ConfigureEvent = [](int id, const UnityD3D12PluginEventConfig* config) {
        if (id == reserved + 1) {
            CHECK(config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_DontCare &&
                  config->flags == kUnityD3D12EventConfigFlag_ModifiesCommandBuffersState);
            ++recordingConfigured;
            return;
        }
        CHECK(id == reserved && config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_Allow);
        ++configured;
    };

    constexpr auto name = L"UgevrUnityD3D12.dll";
    auto dll = LoadLibraryW(name);
    CHECK(dll);
#define RESOLVE(symbol) Export<decltype(&symbol)>(dll, #symbol)
    auto load = RESOLVE(UnityPluginLoad);
    auto unload = RESOLVE(UnityPluginUnload);
    auto status = RESOLVE(UgevrD3D12Status);
    auto copy = RESOLVE(UgevrD3D12Copy);
    auto poll = RESOLVE(UgevrD3D12Poll);
    auto cancel = RESOLVE(UgevrD3D12Cancel);
    auto drain = RESOLVE(UgevrD3D12Drain);
    auto available = RESOLVE(UgevrD3D12VrsAvailable);
    auto vrs = RESOLVE(UgevrD3D12VrsQueue);
    auto vrsGaze = RESOLVE(UgevrD3D12VrsQueueGaze);
    auto vrsStatus = RESOLVE(UgevrD3D12VrsStatus);
#undef RESOLVE
    load(nullptr);
    load(&unity);
    graphics.ReserveEventIDRange = [](int count) { CHECK(count == 2); return reserved; };
    load(&unity);
    CHECK(!registrations && !status().generation);
    reserved = 347;
    load(&unity);
    load(&unity);
    auto gen = status().generation;
    CHECK(gen && configured == 1 && registrations == 1 && status().eventId == reserved);
    CHECK(!poll(gen).callback && !copy(gen, nullptr).callback);
    VrsEye eye{0, 1024, 1024, 2, -0.8f, 0.8f, 0.8f, -0.8f};
    VrsEyeGaze gazeEye{eye, 0.7f, 0.4f, 0.02f, 1u, 1u, 0u};
    uint32_t tileSize = 99u, etfrActive = 99u;
    CHECK(!available() && !vrs(&eye).callback && !vrsGaze(&gazeEye).callback &&
          vrsStatus(&tileSize, &etfrActive) == 0 && !tileSize && !etfrActive && !recordingConfigured);
    exposeV7 = false;
    deviceEvent(kUnityGfxDeviceEventAfterReset);
    CHECK(!available() && !vrs(&eye).callback && !vrsGaze(&gazeEye).callback &&
          vrsStatus(&tileSize, &etfrActive) == 0 && !status().generation);
    exposeV7 = true;
    Commands scene(device);
    frameFence = scene.fence.Get();
    activeList = scene.list.Get();
    api.GetFrameFence = [] { return frameFence; };
    api.GetNextFrameFenceValue = [] { return UINT64{1}; };
    api.CommandRecordingState = [](UnityGraphicsD3D12RecordingState* state) {
        state->commandList = activeList;
        return activeList != nullptr;
    };
    deviceEvent(kUnityGfxDeviceEventAfterReset);
    gen = status().generation;
    CHECK(gen && recordingConfigured == 1 && !vrs(nullptr).callback && !vrsGaze(nullptr).callback);
    D3D12_FEATURE_DATA_D3D12_OPTIONS6 caps{};
    const bool supported = SUCCEEDED(device->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS6, &caps, sizeof(caps))) &&
        caps.VariableShadingRateTier >= D3D12_VARIABLE_SHADING_RATE_TIER_2 && caps.ShadingRateImageTileSize >= 4;
    CHECK(available() == supported);
    tileSize = 99u;
    etfrActive = 99u;
    CHECK(vrsStatus(&tileSize, &etfrActive) == (supported ? 1 : 0));
    CHECK(vrsStatus(nullptr, nullptr) == (supported ? 1 : 0));
    if (supported) CHECK(tileSize == caps.ShadingRateImageTileSize && etfrActive == 0u);
    else CHECK(tileSize == 0u && etfrActive == 0u);
    std::puts(supported ? "WARP Tier 2 recording enabled" : "WARP Tier 2 unavailable, event refused");
    auto bracket = vrs(&eye);
    if (supported) {
        CHECK(bracket.eventId == reserved + 1 && !drain(false));
        Deliver(bracket);
        const auto token = reinterpret_cast<uintptr_t>(bracket.token);
        bracket.callback(bracket.eventId, reinterpret_cast<void*>(token + 1));
        Deliver(bracket);
        bracket.callback(bracket.eventId, reinterpret_cast<void*>(token + 2));
        Deliver(bracket); // stale
        CHECK(!drain(false));

        // Verify ETFR gaze queue + status transitions and invalid-gaze FFR fallback.
        auto gazeBracket = vrsGaze(&gazeEye);
        CHECK(gazeBracket.callback && gazeBracket.eventId == reserved + 1);
        Deliver(gazeBracket);
        CHECK(vrsStatus(&tileSize, &etfrActive) == 1 && tileSize == caps.ShadingRateImageTileSize && etfrActive == 1u);
        gazeBracket.callback(gazeBracket.eventId, reinterpret_cast<void*>(reinterpret_cast<uintptr_t>(gazeBracket.token) + 2));

        VrsEyeGaze fallbackEye{eye, 0.5f, 0.5f, 0.02f, 0u, 1u, 0u};
        auto ffrBracket = vrsGaze(&fallbackEye);
        CHECK(ffrBracket.callback && ffrBracket.eventId == reserved + 1);
        Deliver(ffrBracket);
        CHECK(vrsStatus(&tileSize, &etfrActive) == 1 && etfrActive == 0u);
        ffrBracket.callback(ffrBracket.eventId, reinterpret_cast<void*>(reinterpret_cast<uintptr_t>(ffrBracket.token) + 2));
    } else CHECK(!bracket.callback && !vrsGaze(&gazeEye).callback);
    scene.Run(direct);
    CHECK(drain(false));
    CHECK(messages->GetNumStoredMessagesAllowedByRetrievalFilter() == 0);
    messages->PopRetrievalFilter();
    activeList = nullptr;

    auto left = Texture2D(device), right = Texture2D(device), target = Texture2D(device, 2);
    Stereo pair{{left.Get(), rt}, {right.Get(), rt}, {target.Get(), rt}};
    Paint(device, direct, left.Get(), 0);
    Paint(device, direct, right.Get(), 2);
    Paint(device, direct, target.Get(), 1);
    auto refs = References(left.Get());
    auto stale = copy(gen, &pair);
    CHECK(stale.callback && stale.eventId == reserved && References(left.Get()) > refs);
    CHECK(!copy(gen, &pair).callback);
    auto before = lookups;
    stale.callback(reserved + 1, stale.token);
    stale.callback(reserved, nullptr);
    CHECK(status().callbackOutstanding && lookups == before);
    deviceEvent(kUnityGfxDeviceEventBeforeReset);
    CHECK(!status().generation && References(left.Get()) == refs);
    deviceEvent(kUnityGfxDeviceEventAfterReset);
    CHECK(status().generation > gen && !copy(gen, &pair).callback);
    gen = status().generation;
    CHECK(!drain(false) && !cancel(nullptr));
    CHECK(cancel(stale.token) && !cancel(stale.token) && drain(false));
    auto invalid = pair;
    invalid.target.state = D3D12_RESOURCE_STATE_DEPTH_WRITE;
    auto refused = copy(gen, &invalid);
    before = lookups;
    Deliver(stale);
    CHECK(lookups == before && status().callbackOutstanding);
    Deliver(refused);
    CHECK(status().result == Result::InvalidState);
    Verify(device, direct, target.Get(), 0, 1);

    ComPtr<ID3D12Fence> gate;
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    OK(direct->Wait(gate.Get(), 1));
    auto request = copy(gen, &pair);
    pair.left.resource = nullptr; // The request owns a snapshot.
    Deliver(request);
    pair.left.resource = left.Get();
    CHECK(status().result == Result::Queued && status().inFlight && !copy(gen, &pair).callback);
    auto pending = poll(gen);
    before = lookups;
    Deliver(request);
    CHECK(status().callbackOutstanding && lookups == before);
    Deliver(pending);
    CHECK(status().result == Result::Pending);
    deviceEvent(kUnityGfxDeviceEventBeforeReset);
    direct = second.Get();
    deviceEvent(kUnityGfxDeviceEventAfterReset);
    gen = status().generation;
    CHECK(!drain(false) && status().retirementRequired && !copy(gen, &pair).callback);
    CHECK(References(left.Get()) > refs);
    OK(gate->Signal(1));
    Verify(device, first.Get(), target.Get(), 0, 0);
    Verify(device, first.Get(), target.Get(), 1, 2);
    CHECK(drain(false) && References(left.Get()) == refs);

    Paint(device, direct, right.Get(), 1);
    Deliver(copy(gen, &pair));
    Verify(device, direct, target.Get(), 1, 1);
    Deliver(poll(gen));
    CHECK(status().result == Result::Complete && !status().inFlight);
    OK(direct->Wait(gate.Get(), 2));
    Deliver(copy(gen, &pair));
    deviceEvent(kUnityGfxDeviceEventShutdown);
    CHECK(!status().generation && !poll(gen).callback && !drain(true));
    before = lookups;
    deviceEvent(kUnityGfxDeviceEventInitialize);
    Deliver(pending);
    CHECK(lookups == before);
    OK(gate->Signal(2));
    Verify(device, direct, target.Get(), 0, 0);
    CHECK(drain(true) && References(left.Get()) == refs);
    auto oldDeviceEvent = deviceEvent;
    unload();
    unload();
    CHECK(removals == 1 && !deviceEvent);
    oldDeviceEvent(kUnityGfxDeviceEventInitialize);
    CHECK(lookups == before && !status().generation);
    CHECK(FreeLibrary(dll) && !GetModuleHandleW(name));

    // The XR loader supplies the registry before the graphics device exists.
    dll = LoadLibraryW(name);
    CHECK(dll);
    auto preInit = Export<decltype(load)>(dll, "XRSDKPreInit");
    load = Export<decltype(load)>(dll, "UnityPluginLoad");
    unload = Export<decltype(unload)>(dll, "UnityPluginUnload");
    status = Export<decltype(status)>(dll, "UgevrD3D12Status");
    preInit(&unity);
    CHECK(deviceEvent && registrations == 2 && !status().generation);
    deviceEvent(kUnityGfxDeviceEventInitialize);
    gen = status().generation;
    load(&unity);
    CHECK(gen && status().generation == gen && registrations == 2);
    unload();
    CHECK(removals == 2 && FreeLibrary(dll) && !GetModuleHandleW(name));

    // Simulate a host violating the drain protocol, including dropping its DLL reference.
    dll = LoadLibraryW(name);
    CHECK(dll);
    load = Export<decltype(load)>(dll, "UnityPluginLoad");
    unload = Export<decltype(unload)>(dll, "UnityPluginUnload");
    copy = Export<decltype(copy)>(dll, "UgevrD3D12Copy");
    status = Export<decltype(status)>(dll, "UgevrD3D12Status");
    load(&unity);
    poll = Export<decltype(poll)>(dll, "UgevrD3D12Poll");
    drain = Export<decltype(drain)>(dll, "UgevrD3D12Drain");
    OK(direct->Wait(gate.Get(), 3));
    Deliver(copy(status().generation, &pair));
    auto late = poll(status().generation);
    CHECK(late.callback);
    unload();
    CHECK(removals == 3 && References(left.Get()) > refs);
    CHECK(FreeLibrary(dll) && GetModuleHandleW(name));
    before = lookups;
    Deliver(late);
    CHECK(lookups == before);
    OK(gate->Signal(3));
    Verify(device, direct, target.Get(), 1, 1);
    CHECK(!drain(true) && !status().retirementRequired && References(left.Get()) == refs);
    std::puts("Unity DLL exports + WARP passed: tickets, reset, stereo bytes, poll, retirement, shutdown, unload guards");
}

#include "../../tests/native/OpenXRD3D12SessionScript.h"
#include "StagedD3D12OpenXR.h"
#include <IUnityGraphicsD3D12.h>
#include <cstring>

using v5copy::Eyes;
using v5copy::Ticket;
using ProducerResult = v5copy::Result;

namespace {
IUnityGraphics graphics{};
IUnityGraphicsD3D12v5 api{};
IUnityGraphicsDeviceEventCallback notify;
ID3D12Device* device;
ID3D12Fence* frame;
ID3D12GraphicsCommandList* submitted;
UnityGraphicsD3D12ResourceState* states;
UINT64 returned = 17;
constexpr auto source = D3D12_RESOURCE_STATE_COPY_SOURCE;
constexpr auto rgba = DXGI_FORMAT_R8G8B8A8_UNORM;

IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID guid) {
    if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
    if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v5>()) return &api;
    return nullptr;
}

template<class T>
T Symbol(HMODULE dll, const char* name) {
    auto address = GetProcAddress(dll, name);
    CHECK(address);
    T fn;
    static_assert(sizeof(fn) == sizeof(address));
    std::memcpy(&fn, &address, sizeof(fn));
    return fn;
}

void Deliver(Ticket ticket) {
    CHECK(ticket.callback && ticket.token && ticket.eventId == 91);
    ticket.callback(ticket.eventId, ticket.token);
}

void Transition(ID3D12CommandQueue* queue, ID3D12Resource* texture,
                D3D12_RESOURCE_STATES from, D3D12_RESOURCE_STATES to) {
    Commands cmd(device);
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Transition = {texture, 0, from, to};
    cmd.list->ResourceBarrier(1, &barrier);
    cmd.Run(queue);
}

// Model Unity's state tracker and worker. Neither the list nor the declarations
// are copied by the registry. Read both only after returning from the callback.
void Worker(ID3D12CommandQueue* queue, Eyes inputs) {
    CHECK(submitted && states && states[0].resource == inputs.left && states[1].resource == inputs.right);
    for (int i = 0; i < 2; ++i) CHECK(states[i].expected == source && states[i].current == source);
    constexpr auto shader = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    Transition(queue, inputs.right, rt, shader);
    Transition(queue, inputs.left, rt, states[0].expected);
    Transition(queue, inputs.right, shader, states[1].expected);
    ID3D12CommandList* lists[] = {submitted};
    queue->ExecuteCommandLists(1, lists);
    for (int i = 0; i < 2; ++i) Transition(queue, states[i].resource, states[i].current, rt);
    submitted = nullptr;
    states = nullptr;
}

void Complete(ID3D12CommandQueue* queue, ID3D12Fence* fence, UINT64 value) {
    OK(queue->Signal(fence, value));
    Commands flush(device);
    flush.Run(queue);
    CHECK(fence->GetCompletedValue() == value);
}

ID3D12CommandQueue* engineQueue;
XrResult XRAPI_CALL Capture(XrInstance i, const XrSessionCreateInfo* info, XrSession* out) {
    expectedQueue = static_cast<const XrGraphicsBindingD3D12KHR*>(info->next)->queue;
    CHECK(expectedQueue != engineQueue && expectedQueue->GetDesc().Type == D3D12_COMMAND_LIST_TYPE_DIRECT);
    return CreateSession(i, info, out);
}

Resource observed[2];
Resource target;
decltype(&V5Take) realTake;
ProducerResult Observe(void* token, Eyes* eyes) {
    auto result = realTake(token, eyes);
    if (result == ProducerResult::Ready) {
        observed[0] = eyes->left;
        observed[1] = eyes->right;
        Transfer ordinary(device, expectedQueue, 1);
        Stereo pair{{eyes->left, source}, {eyes->right, source}, {target.Get(), rt}};
        CHECK(ordinary.Copy(expectedQueue, 1, pair) == Result::InvalidTexture);
        pair.left.state = rt;
        CHECK(ordinary.CopyStaged(1, pair) == Result::InvalidState);
    }
    return result;
}
}

int main(int argc, char** argv) {
    CHECK(argc == 2);
    const std::string mode = argv[1];
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> owner;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&owner)));
    device = owner.Get();
    auto engine = Queue(device);

    ComPtr<ID3D12Fence> first, second;
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&first)));
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&second)));
    frame = first.Get();
    IUnityInterfaces registry{};
    registry.GetInterface = Lookup;
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.ReserveEventIDRange = [](int n) { CHECK(n == 1); return 91; };
    graphics.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) { notify = fn; };
    graphics.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) {
        CHECK(fn && fn == notify);
        notify = nullptr;
    };
    api.GetDevice = [] { return device; };
    api.GetFrameFence = [] { return frame; };
    // Queue access and next-frame prediction intentionally unavailable.
    constexpr auto name = L"V5Copy.dll";
    auto dll = LoadLibraryW(name);
    CHECK(dll);
#define GET(fn) Symbol<decltype(&fn)>(dll, #fn)
    auto load = GET(UnityPluginLoad);
    auto unload = GET(UnityPluginUnload);
    auto generation = GET(V5Generation);
    auto stage = GET(V5Stage);
    auto take = GET(V5Take);
    auto cancel = GET(V5Cancel);
    auto drain = GET(V5Drain);
#undef GET
    load(&registry);
    CHECK(notify && !generation());
    api.ExecuteCommandList = [](ID3D12GraphicsCommandList* list, int count,
                                 UnityGraphicsD3D12ResourceState* entries) {
        CHECK(!submitted && list && count == 2 && entries);
        submitted = list;
        states = entries;
        return returned;
    };
    notify(kUnityGfxDeviceEventInitialize);
    CHECK(generation());
    expectedDevice = device;
    engineQueue = engine.Get();
    realTake = take;
    v5xr::Producer producer{generation, stage, Observe, cancel};
    auto left = Texture2D(device), right = Texture2D(device), firstImage = Texture2D(device, 2);
    target = Texture2D(device, 2);
    script.images[0] = firstImage.Get();
    script.images[1] = target.Get();
    Eyes inputs{left.Get(), right.Get()};
    D3D12Dispatch frames{Enumerate, Wait, Begin, Locate, Acquire, WaitImage, Release, End};
    D3D12SessionDispatch dispatch{Requirements, Capture, Local, Color, Poll, Start, Stop,
        DestroyColor, DestroySpace, Destroy, frames, Formats};
    uint64_t counter = 0;
    std::array<XrView, 2> views{};
    auto start = [&](auto& route) {
        CHECK(route.Create(instance, 9, device, width, height, rgba));
        nextState = XR_SESSION_STATE_READY;
        CHECK(route.Poll());
        script.Expect("QSHKVGCI");
    };
    auto schedule = [&](auto& route, uint64_t number) {
        auto report = route.Predict(counter, number, 8, views);
        CHECK(report.outcome == Outcome::Predicted);
        auto stale = report.frame;
        ++stale.displayTime;
        CHECK(!route.Stage(stale, 8, inputs).token && !route.Stage(report.frame, 9, inputs).token);
        Paint(device, engine.Get(), left.Get(), 0);
        Paint(device, engine.Get(), right.Get(), 1);
        auto ticket = route.Stage(report.frame, 8, inputs);
        CHECK(ticket.token && !route.Stage(report.frame, 8, inputs).token);
        CHECK(route.Finish(8).producer == ProducerResult::Scheduled);
        return ticket;
    };
    auto produce = [&](auto& route, uint64_t number) {
        ++returned;
        Deliver(schedule(route, number));
        Worker(engine.Get(), inputs);
        Complete(engine.Get(), frame, returned - 1);
        auto pending = route.Finish(8);
        CHECK(pending.producer == ProducerResult::Pending && !pending.finished && script.calls == "WBL");
        Complete(engine.Get(), frame, returned);
        Paint(device, engine.Get(), left.Get(), 2);
        Paint(device, engine.Get(), right.Get(), 2);
    };
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        start(route);
        produce(route, 1);
        script.verifyDevice = device;
        script.verifyQueue = expectedQueue;
        auto result = route.Finish(8);
        CHECK(result.producer == ProducerResult::Ready && result.finished &&
              result.finished->protocol.outcome == Outcome::Submitted && result.finished->transfer == Result::Queued);
        CHECK(!route.Finish(8).finished);
        script.Expect("WBLATRP");
        script.verifyDevice = nullptr;
        produce(route, 2);
        auto stale = route.Finish(9);
        CHECK(stale.producer == ProducerResult::Canceled && stale.finished->protocol.outcome == Outcome::Skipped);
        script.Expect("WBLE");
        produce(route, 3);
        OK(expectedQueue->Wait(second.Get(), 1));
        CHECK(route.Finish(8).finished->protocol.outcome == Outcome::Submitted);
        CHECK(route.Predict(counter, 4, 8, views).outcome == Outcome::Inactive);
        for (auto& eye : observed) CHECK(References(eye.Get()) > 1);
        OK(second->Signal(1));
        Commands(device).Run(expectedQueue);
        script.Expect("WBLATRP");
        auto ticket = schedule(route, 4);
        for (auto& eye : observed) CHECK(References(eye.Get()) == 1);
        CHECK(!route.Stop());
        Deliver(ticket);
        CHECK(route.Stop() && drain(false));
        script.Expect("WBLEkhs");
    }
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        start(route);
        ++returned;
        Deliver(schedule(route, 1));
        notify(kUnityGfxDeviceEventBeforeReset);
        notify(kUnityGfxDeviceEventAfterReset);
        CHECK(!route.Stop());
        Worker(engine.Get(), inputs);
        Complete(engine.Get(), frame, returned);
        CHECK(route.Stop());
        script.Expect("WBLEkhs");
    }
    ComPtr<ID3D12CommandQueue> retained;
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        start(route);
        retained = expectedQueue;
        produce(route, 1);
        Paint(device, expectedQueue, target.Get(), 2);
        OK(expectedQueue->Wait(second.Get(), 2));
        script.end = XR_ERROR_RUNTIME_FAILURE;
        auto result = route.Finish(8);
        CHECK(result.finished->protocol.outcome == Outcome::EndFailed && route.Status().draining);
        notify(kUnityGfxDeviceEventBeforeReset);
        notify(kUnityGfxDeviceEventAfterReset);
        CHECK(!route.Stop());
        script.Expect("WBLATRP");
    }
    D3D12SessionStatus status{};
    CHECK(!D3D12Session::Collect(instance, status));
    for (auto& eye : observed) CHECK(References(eye.Get()) > 1);
    OK(second->Signal(2));
    for (UINT i = 0; i < 2; ++i) Verify(device, retained.Get(), target.Get(), i, i);
    CHECK(D3D12Session::Collect(instance, status) && status.destroySession == XR_SUCCESS);
    for (auto& eye : observed) CHECK(References(eye.Get()) == 1);
    script.Expect("khs");
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        script.end = XR_SUCCESS;
        start(route);
        if (mode == "zero") returned = 0;
        else if (mode == "max") returned = UINT64_MAX;
        else ++returned;
        Deliver(schedule(route, 1));
        Worker(engine.Get(), inputs);
        if (mode == "removed") OK(frame->Signal(UINT64_MAX));
        auto refused = route.Finish(8);
        CHECK(refused.producer == ProducerResult::Uncertain && refused.finished->protocol.outcome == Outcome::Skipped);
        CHECK(!route.Stop() && !drain(true));
        script.Expect("WBLEkhs");
    }
    unload();
    CHECK(FreeLibrary(dll));
    std::printf("PASS v5 DLL to private OpenXR WARP queue: stereo bytes, identity, retirement, reset, %s quarantine\n",
                mode.c_str());
}

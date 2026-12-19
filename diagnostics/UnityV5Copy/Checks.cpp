#include "../../tests/native/D3D12Warp.h"
#include "Copy.h"
#include <IUnityGraphicsD3D12.h>
#include <cstring>

using v5copy::Eyes;
using v5copy::Ticket;
using Outcome = v5copy::Result;

namespace {
IUnityGraphics graphics{};
IUnityGraphicsD3D12v5 api{};
IUnityGraphicsDeviceEventCallback notify;
ID3D12Device* device;
ID3D12Fence* frame;
ID3D12GraphicsCommandList* submitted;
UnityGraphicsD3D12ResourceState* states;
UINT64 returned = 17;
unsigned calls;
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
}

int main() {
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> owner;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&owner)));
    device = owner.Get();
    auto engine = Queue(device), consumer = Queue(device);
    CHECK(engine.Get() != consumer.Get());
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
        ++calls;
        submitted = list;
        states = entries;
        return returned;
    };
    notify(kUnityGfxDeviceEventInitialize);
    auto gen = generation();
    CHECK(gen);
    auto left = Texture2D(device), right = Texture2D(device);
    Eyes pair{left.Get(), right.Get()}, out{};
    Paint(device, engine.Get(), pair.left, 0);
    Paint(device, engine.Get(), pair.right, 2);
    const auto refs = References(pair.left);
    CHECK(!stage(0, pair, rgba).callback && !stage(gen, {}, rgba).callback);
    CHECK(!stage(gen, {pair.left, pair.left}, rgba).callback);
    CHECK(!stage(gen, pair, DXGI_FORMAT_R8G8B8A8_TYPELESS).callback);
    CHECK(!stage(gen, pair, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB).callback);
    CHECK(!stage(gen, {pair.left, Texture2D(device, 2).Get()}, rgba).callback);
    CHECK(!stage(gen, {pair.left, Texture2D(device, 1, width + 1).Get()}, rgba).callback);
    CHECK(!stage(gen, pair, DXGI_FORMAT_B8G8R8A8_UNORM).callback);
    auto discarded = stage(gen, pair, rgba);
    CHECK(discarded.token && cancel(discarded.token, true) && drain(false));
    auto late = stage(gen, pair, rgba);
    CHECK(cancel(late.token, false) && !drain(false));
    Deliver(late);
    CHECK(take(late.token, &out) == Outcome::Canceled && !calls);
    auto ticket = stage(gen, pair, rgba);
    CHECK(References(pair.left) > refs && !stage(gen, pair, rgba).callback);
    Deliver(late);
    ticket.callback(92, ticket.token);
    CHECK(!calls && take(ticket.token, &out) == Outcome::Scheduled && !out.left && !out.right);
    Deliver(ticket);
    Deliver(ticket);
    CHECK(calls == 1 && take(ticket.token, &out) == Outcome::Pending);
    Worker(engine.Get(), pair);
    Complete(engine.Get(), frame, returned - 1);
    CHECK(take(ticket.token, &out) == Outcome::Pending && !out.left && !out.right);
    Complete(engine.Get(), frame, returned);
    CHECK(take(ticket.token, &out) == Outcome::Ready && References(pair.left) == refs);
    CHECK(out.left && out.right && out.left != out.right && out.left != pair.left && out.right != pair.right);
    CHECK(out.left->GetDesc().Format == rgba && out.right->GetDesc().Format == rgba);
    Resource a, b;
    a.Attach(out.left);
    b.Attach(out.right);
    CHECK(take(ticket.token, &out) == Outcome::Unknown && !out.left && !out.right);
    Paint(device, engine.Get(), pair.left, 1);
    Paint(device, engine.Get(), pair.right, 1);
    Verify(device, consumer.Get(), a.Get(), 0, 0, source);
    Verify(device, consumer.Get(), b.Get(), 0, 2, source);

    ++returned;
    ticket = stage(gen, pair, rgba);
    Deliver(ticket);
    CHECK(!cancel(ticket.token, true) && cancel(ticket.token, false) && !drain(false));
    Worker(engine.Get(), pair);
    Complete(engine.Get(), frame, returned);
    CHECK(drain(false) && References(pair.left) == refs);

    ++returned;
    ticket = stage(gen, pair, rgba);
    Deliver(ticket);
    notify(kUnityGfxDeviceEventBeforeReset);
    CHECK(!generation());
    frame = second.Get();
    notify(kUnityGfxDeviceEventAfterReset);
    CHECK(generation() > gen && !stage(gen, pair, rgba).callback);
    Complete(engine.Get(), frame, 100);
    CHECK(!drain(false) && References(pair.left) > refs);
    Worker(engine.Get(), pair);
    Complete(engine.Get(), first.Get(), returned);
    CHECK(take(ticket.token, &out) == Outcome::Canceled && !out.left && !out.right);
    CHECK(drain(false) && References(pair.left) == refs);

    ticket = stage(generation(), pair, rgba);
    frame = first.Get();
    Deliver(ticket);
    CHECK(!generation() && calls == 3 && drain(false));
    notify(kUnityGfxDeviceEventAfterReset);
    CHECK(!stage(gen, pair, rgba).callback);
    ticket = stage(generation(), pair, rgba);
    notify(kUnityGfxDeviceEventBeforeReset);
    notify(kUnityGfxDeviceEventAfterReset);
    CHECK(!drain(false));
    Deliver(ticket);
    CHECK(calls == 3 && drain(false));

    // Seed typeless render targets without relying on an implicit typed RTV.
    auto rawLeft = Texture2D(device, 1, width, DXGI_FORMAT_R8G8B8A8_TYPELESS);
    auto rawRight = Texture2D(device, 1, width, DXGI_FORMAT_R8G8B8A8_TYPELESS);
    Eyes raw{rawLeft.Get(), rawRight.Get()};
    CHECK(!stage(generation(), raw, DXGI_FORMAT_B8G8R8A8_UNORM).callback);
    CHECK(!stage(generation(), {raw.left, pair.right}, rgba).callback);
    for (auto* texture : {raw.left, raw.right})
        Transition(engine.Get(), texture, rt, D3D12_RESOURCE_STATE_COPY_DEST);
    Commands seed(device);
    seed.list->CopyResource(raw.left, a.Get());
    seed.list->CopyResource(raw.right, b.Get());
    seed.Run(engine.Get());
    for (auto* texture : {raw.left, raw.right})
        Transition(engine.Get(), texture, D3D12_RESOURCE_STATE_COPY_DEST, rt);
    ++returned;
    ticket = stage(generation(), raw, rgba);
    Deliver(ticket);
    Worker(engine.Get(), raw);
    Complete(engine.Get(), frame, returned);
    CHECK(take(ticket.token, &out) == Outcome::Ready);
    CHECK(out.left->GetDesc().Format == rgba && out.right->GetDesc().Format == rgba);
    Verify(device, consumer.Get(), out.left, 0, 0, source);
    Verify(device, consumer.Get(), out.right, 0, 2, source);
    out.left->Release();
    out.right->Release();
    CHECK(drain(true) && !generation());
    unload();
    CHECK(!notify);

    load(&registry);
    returned = 0;
    ticket = stage(generation(), pair, rgba);
    Deliver(ticket);
    Worker(engine.Get(), pair);
    Complete(engine.Get(), frame, 200);
    CHECK(take(ticket.token, &out) == Outcome::Uncertain && !out.left && !out.right);
    CHECK(!generation() && !drain(true) && References(pair.left) > refs);
    unload();
    CHECK(!notify && FreeLibrary(dll) && GetModuleHandleW(name));
    std::puts("PASS v5 DLL: deferred worker, stereo WARP bytes on second queue, cancellation, reset, quarantine");
}

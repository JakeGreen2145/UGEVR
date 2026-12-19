#include "../../tests/native/D3D12Warp.h"
#include "Hooks.h"
#ifdef UGEVR_V5_FIXTURE
#include "../UnityV5Transport/Fixture.h"
#endif
#ifdef UGEVR_V5_CAMERA
#include "../UnityV5Camera/Camera.h"
#endif
#ifdef UGEVR_SCRIPTED_XR
#include "../UnityV5Scripted/Script.h"
#endif
#include <IUnityGraphicsD3D12.h>
#include <string>
#include <thread>
#include <future>

extern "C" {
UnityRenderingEvent ProbeBootstrap();
int ProbeInitialized();
UnityRenderingEvent ProbeStage(ID3D12Resource*, ID3D12Resource*, int*);
int ProbePoll();
UnityRenderingEvent ProbeSeal();
int ProbeFinished();
const char* ProbeReport();
}

namespace {
IUnityGraphics graphics{};
IUnityGraphicsD3D12v5 api{};
IUnityGraphicsDeviceEventCallback notify;
ID3D12Device* device;
ID3D12Fence* completion;
ID3D12GraphicsCommandList* work;
UINT64 submission = 8;
unsigned lookups;
DWORD registeredOn;
unsigned unregistered;
bool delayBoot;
std::promise<void> entered;
std::promise<void> resume;

// Keep the host, one render owner and an optional rogue worker alive
// concurrently. A completed dispatch publishes all the callback's writes.
class RenderThread {
    HANDLE ready = CreateEvent(nullptr, FALSE, FALSE, nullptr);
    HANDLE complete = CreateEvent(nullptr, FALSE, FALSE, nullptr);
    UnityRenderingEvent callback{};
    int id{};
    std::thread worker{[this] {
        for (;;) {
            CHECK(WaitForSingleObject(ready, 10000) == WAIT_OBJECT_0);
            if (!callback) return;
            callback(id);
            CHECK(SetEvent(complete));
        }
    }};
public:
    void Issue(UnityRenderingEvent fn, int eventId = 0) {
        callback = fn;
        id = eventId;
        CHECK(SetEvent(ready) && WaitForSingleObject(complete, 5000) == WAIT_OBJECT_0);
    }
    ~RenderThread() {
        callback = nullptr;
        CHECK(SetEvent(ready));
        worker.join();
        CloseHandle(ready);
        CloseHandle(complete);
    }
};

IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID guid) {
    ++lookups;
    if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
    if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v5>()) return &api;
    return nullptr;
}

void Prepare(ID3D12CommandQueue* engine, ID3D12Resource* texture, unsigned channel) {
    Commands commands(device);
    ComPtr<ID3D12DescriptorHeap> heap;
    D3D12_DESCRIPTOR_HEAP_DESC desc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1};
    OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap)));
    auto handle = heap->GetCPUDescriptorHandleForHeapStart();
    device->CreateRenderTargetView(texture, nullptr, handle);
    float color[] = {0, 0, 0, 1};
    color[channel] = 1;
    commands.list->ClearRenderTargetView(handle, color, 0, nullptr);
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Transition = {texture, 0, rt, D3D12_RESOURCE_STATE_COPY_SOURCE};
    commands.list->ResourceBarrier(1, &barrier);
    commands.Run(engine);
}
}

static ComPtr<ID3D12Device> owner;
static ComPtr<ID3D12Fence> fence;
static ComPtr<ID3D12CommandQueue> engine;
struct WarpLifetime {
    ~WarpLifetime() { engine.Reset(); fence.Reset(); owner.Reset(); }
};
static void LoadWarp() {
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&owner)));
    device = owner.Get();
    engine = Queue(device);
    OK(device->CreateFence(2, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)));
    completion = fence.Get();
    static IUnityInterfaces registry{};
    registry.GetInterface = Lookup;
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.ReserveEventIDRange = [](int n) {
        CHECK(n == 1);
        if (delayBoot) {
            entered.set_value();
            resume.get_future().wait();
        }
        return 91;
    };
    graphics.RegisterDeviceEventCallback = [](auto fn) {
        registeredOn = GetCurrentThreadId();
        notify = fn;
    };
    graphics.UnregisterDeviceEventCallback = [](auto fn) {
        CHECK(fn == notify && registeredOn == GetCurrentThreadId() && !unregistered);
        ++unregistered;
        notify = nullptr;
    };
    api.GetDevice = [] { return device; };
    api.GetFrameFence = [] { return completion; };
    api.ExecuteCommandList = [](ID3D12GraphicsCommandList* list, int n, UnityGraphicsD3D12ResourceState* states) {
        CHECK(GetCurrentThreadId() == registeredOn && !work && list && n == 2);
        for (int i = 0; i < n; ++i)
            CHECK(states[i].expected == D3D12_RESOURCE_STATE_COPY_SOURCE && states[i].current == states[i].expected);
        work = list;
        return submission;
    };
    UnityPluginLoad(&registry);
}

#ifdef UGEVR_V5_FIXTURE
#include "../UnityV5Transport/Checks.inl"
#else
int main(int argc, char** argv) {
    CHECK(argc == 2);
    const std::string mode = argv[1];
    WarpLifetime lifetime;
    LoadWarp();
    auto boot = ProbeBootstrap();
    CHECK(boot && !lookups && !notify && !ProbeInitialized());
    if (mode == "late") {
        auto marker = ProbeSeal();
        CHECK(marker);
        boot(0);
        marker(0);
        UnityPluginUnload();
        CHECK(!lookups && !notify && !unregistered && ProbeFinished() == -1);
        return 0;
    }
    if (mode == "boot") {
        delayBoot = true;
        UnityRenderingEvent marker{};
        std::thread renderer([&] {
            boot(0);
            CHECK(notify && !unregistered);
            marker(0);
        });
        entered.get_future().wait();
        CHECK(!ProbeInitialized());
        marker = ProbeSeal();
        CHECK(marker && !ProbeFinished() && !unregistered);
        resume.set_value();
        renderer.join();
        UnityPluginUnload();
        CHECK(!notify && unregistered == 1 && ProbeFinished() == -1);
        return 0;
    }
    if (mode == "issuer") {
        boot(0);
        CHECK(!lookups && !notify && ProbeInitialized() == -1);
        UnityPluginUnload();
        return 0;
    }
    RenderThread ownerThread;
    ownerThread.Issue(boot);
    CHECK(registeredOn != GetCurrentThreadId());
    CHECK(notify && ProbeInitialized() == 1 && !ProbeBootstrap());
#ifdef UGEVR_V5_CAMERA
#include "../UnityV5Camera/CameraChecks.inl"
#else
    auto left = Texture2D(device), right = Texture2D(device);
#ifdef UGEVR_SCRIPTED_XR
    scripted::Identity identity{};
    constexpr int resetStatus = -9;
    CHECK(ProbePredict(left.Get(), right.Get(), 42, &identity));
    CHECK(identity.generation == 1 && identity.number == 1 && identity.time == 123456789 &&
          identity.revision == 42 && identity.epoch == 1);
#else
    constexpr int resetStatus = -5;
#endif
    int eventId{};
    CHECK(!ProbeStage(left.Get(), left.Get(), &eventId));
    auto copy = ProbeStage(left.Get(), right.Get(), &eventId);
    CHECK(copy && eventId == 91 && !ProbeStage(left.Get(), right.Get(), &eventId));
    auto poll = [&] {
#ifdef UGEVR_SCRIPTED_XR
        if (!ProbeValidate(&identity, 42)) return -9;
#endif
        return ProbePoll();
    };
    CHECK(!poll() && !work);
    Prepare(engine.Get(), left.Get(), 0);
    Prepare(engine.Get(), right.Get(), mode == "pixels" ? 2 : 1);
    if (mode == "max") submission = UINT64_MAX;
    if (mode == "thread") {
        std::thread other(copy, eventId);
        other.join();
        CHECK(!work && poll() == -5);
        auto marker = ProbeSeal();
        CHECK(marker);
        ownerThread.Issue(marker);
        CHECK(ProbeFinished() == -1);
        std::puts(ProbeReport());
        UnityPluginUnload();
        return 0;
    }
    if (mode == "wrongId" || mode == "sealed") {
        auto marker = mode == "sealed" ? ProbeSeal() : nullptr;
        ownerThread.Issue(copy, mode == "wrongId" ? eventId + 1 : eventId);
        CHECK(!work && ProbePoll() == -4);
        ownerThread.Issue(marker ? marker : ProbeSeal());
#ifdef UGEVR_SCRIPTED_XR
        // A wrong ID never delivers the reserved ticket. Keep the lease.
        CHECK(!notify && ProbeFinished() == (mode == "wrongId" ? 0 : -1));
#else
        CHECK(!notify && ProbeFinished() == -1);
#endif
        UnityPluginUnload();
        return 0;
    }
    ownerThread.Issue(copy, eventId);
    CHECK(work);
    if (mode == "duplicate") {
        ownerThread.Issue(copy, eventId);
        CHECK(poll() == -4);
    }
    ID3D12CommandList* commands[] = {work};
    engine->ExecuteCommandLists(1, commands);
    OK(engine->Signal(completion, 7));
    Commands(device).Run(engine.Get());
    if (mode == "duplicate") {
        OK(engine->Signal(completion, submission));
        Commands(device).Run(engine.Get());
        ownerThread.Issue(ProbeSeal());
        CHECK(!notify && unregistered == 1 && ProbeFinished() == -1);
    } else if (mode == "max" || mode == "pending") {
        CHECK(poll() == (mode == "max" ? resetStatus : 0));
        auto marker = ProbeSeal();
        CHECK(marker && notify && !unregistered);
        ownerThread.Issue(marker);
        CHECK(!notify && unregistered == 1);
#ifdef UGEVR_SCRIPTED_XR
        CHECK(ProbeFinished() == 0);
        if (mode == "pending") {
            CHECK(References(left.Get()) > 1 && References(right.Get()) > 1);
            OK(engine->Signal(completion, submission));
            Commands(device).Run(engine.Get());
            CHECK(ProbeFinished() == -1 && References(left.Get()) == 1 && References(right.Get()) == 1);
            CHECK(std::string(ProbeReport()).find("phase=8 projection=0 closed=1") != std::string::npos);
            UnityPluginUnload();
            return 0;
        }
#else
        CHECK(ProbeFinished() == -1);
#endif
        CHECK(std::string(ProbeReport()).find("drained=0") != std::string::npos);
        std::thread unload(UnityPluginUnload);
        unload.join();
        CHECK(References(left.Get()) > 1 && References(right.Get()) > 1);
    } else {
        CHECK(!poll());
        if (mode == "reset") ownerThread.Issue([](int) { notify(kUnityGfxDeviceEventBeforeReset); });
        OK(engine->Signal(completion, submission));
        Commands(device).Run(engine.Get());
        auto deadline = GetTickCount64() + 5000;
#ifdef UGEVR_SCRIPTED_XR
        CHECK(std::string(ProbeReport()).find("phase=3 projection=0") != std::string::npos);
        if (mode == "generation") ++identity.generation;
        if (mode == "number") ++identity.number;
        if (mode == "time") ++identity.time;
        if (mode == "epoch") ++identity.epoch;
        if (mode == "revision" || mode == "generation" || mode == "number" || mode == "time" || mode == "epoch") {
            CHECK(!ProbeValidate(&identity, mode == "revision" ? 43 : 42));
            auto marker = ProbeSeal();
            ownerThread.Issue(marker);
            CHECK(ProbeFinished() == -1 && !notify);
            CHECK(std::string(ProbeReport()).find("phase=8 projection=0 closed=1") != std::string::npos);
            UnityPluginUnload();
            return 0;
        }
#endif
        int status = poll();
        while (!status) {
            CHECK(GetTickCount64() < deadline);
            Sleep(1);
            status = poll();
        }
        CHECK(status == (mode == "pixels" ? -3 : mode == "reset" ? resetStatus : 1));
        auto marker = ProbeSeal();
        CHECK(marker && !ProbeFinished());
        if (mode == "marker") {
            std::thread wrong(marker, 0);
            wrong.join();
            CHECK(ProbeFinished() == -1 && notify && !unregistered);
            std::thread unload(UnityPluginUnload);
            unload.join();
            ownerThread.Issue(marker);
            CHECK(notify && !unregistered && ProbeFinished() == -1);
            return 0;
        }
        ownerThread.Issue(marker);
        CHECK(!notify && unregistered == 1 && ProbeFinished() == (mode == "pass" ? 1 : -1));
    }
    std::printf("%s %s\n", mode.c_str(), ProbeReport());
    UnityPluginUnload();
#endif
}
#endif

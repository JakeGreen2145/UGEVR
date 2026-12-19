// One process per case. Only the callbacks are simulated, all GPU work is CPU WARP.
#include <dxgi1_4.h>
#include "Probe.cpp"
#include <thread>
#include <cstdio>
#include <cstring>

#define REQUIRE(x) do { if (!(x)) { std::fprintf(stderr, "line %d\n", __LINE__); ExitProcess(1); } } while (0)
namespace {
IUnityGraphics gfx{};
IUnityGraphicsD3D12v7 v7{};
IUnityGraphicsDeviceEventCallback changed;
ID3D12Device* device;
ID3D12CommandQueue* current;
int configured, reads, unexpectedCalls;
bool duringRegister, duringConfig, duringRemoval;
IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID guid) {
    if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &gfx;
    if (guid == UnityInterfaceGUID(0x4624B0DA41B64AACULL, 0x915AABCB9BC3F0D3ULL)) return &v7;
    ++unexpectedCalls;
    return nullptr;
}
void UNITY_INTERFACE_API Configure(int id, const UnityD3D12PluginEventConfig* config) {
    if (id != 71 + configured || config->graphicsQueueAccess != kUnityD3D12GraphicsQueueAccess_Allow ||
        config->flags != 6 || config->ensureActiveRenderTextureIsBound || !changed) ++unexpectedCalls;
    ++configured;
    if (duringConfig) std::thread(changed, kUnityGfxDeviceEventBeforeReset).join();
}
}

int main(int argc, char** argv) {
    REQUIRE(argc == 2);
    auto mode = [&](const char* name) { return !std::strcmp(argv[1], name); };
    duringRegister = mode("register");
    duringConfig = mode("configure");
    duringRemoval = mode("unregister");
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> d;
    REQUIRE(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))));
    REQUIRE(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))));
    REQUIRE(SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&d))));
    device = d.Get();
    ComPtr<ID3D12CommandQueue> first, other;
    D3D12_COMMAND_QUEUE_DESC desc{};
    REQUIRE(SUCCEEDED(d->CreateCommandQueue(&desc, IID_PPV_ARGS(&first))));
    if (mode("type")) desc.Type = D3D12_COMMAND_LIST_TYPE_COPY;
    REQUIRE(SUCCEEDED(d->CreateCommandQueue(&desc, IID_PPV_ARGS(&other))));
    current = mode("type") ? other.Get() : first.Get();
    ComPtr<ID3D12Fence> wait;
    REQUIRE(SUCCEEDED(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&wait))));
    REQUIRE(SUCCEEDED(first->Wait(wait.Get(), 1)));
    IUnityInterfaces unity{};
    unity.GetInterface = Lookup;
    gfx.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    gfx.ReserveEventIDRange = [](int count) { return count == 2 ? 71 : -1; };
    gfx.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) {
        changed = fn;
        if (duringRegister) fn(kUnityGfxDeviceEventBeforeReset);
    };
    gfx.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) {
        if (changed != fn || report.boot != GetCurrentThreadId()) ++unexpectedCalls;
        if (duringRemoval) std::thread(fn, kUnityGfxDeviceEventShutdown).join();
        changed = nullptr;
    };
    v7.GetDevice = [] { return device; };
    if (!mode("missing")) v7.ConfigureEvent = Configure;
    v7.GetCommandQueue = [] {
        if (step != Bind && step != Submit) ++unexpectedCalls;
        ++reads;
        return current;
    };
    UnityPluginLoad(&unity);
    // Main test thread emulates render and submission. A persistent issuer
    // thread calls the exported polling API, using events to avoid races.
    UnityRenderingEvent cb{};
    int id{}, result{};
    Receipt r{};
    HANDLE wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    HANDLE done = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    REQUIRE(wake && done);
    bool stop = false;
    std::thread issuer([&] {
        for (;;) {
            // A deadlocked inline or joined callback cannot reach next().
            if (WaitForSingleObject(wake, 10000) != WAIT_OBJECT_0) ExitProcess(3);
            if (stop) break;
            result = V7Next(&cb, &id, &r);
            SetEvent(done);
        }
    });
    auto next = [&] {
        SetEvent(wake);
        if (WaitForSingleObject(done, 5000) != WAIT_OBJECT_0) ExitProcess(2);
        return result;
    };
    REQUIRE(next() == 1 && id == 0 && cb);
    cb(id);
    REQUIRE(!reads && !unexpectedCalls);
    if (duringRegister || duringConfig) {
        REQUIRE(registered && configured == (duringConfig ? 1 : 0) && !flight);
    } else if (!mode("missing")) {
        REQUIRE(configured == 2 && next() == 1 && id == 71);
        const auto stale = cb;
        cb(id);
        REQUIRE(reads == 1 && !unexpectedCalls);
        if (!mode("type")) {
            REQUIRE(next() == 1 && id == 72);
            if (mode("swap")) current = other.Get();
            if (mode("stale")) stale(71);
            if (mode("reset")) changed(kUnityGfxDeviceEventBeforeReset);
            if (mode("foreign")) std::thread(cb, id).join();
            else cb(id);
            if (mode("pass") || mode("old") || duringRemoval) {
                REQUIRE(reads == 2 && flight && flight->issued && flight->signaled);
                REQUIRE(next() == 0 && flight && !verified && Transfer::Collect() == 1);
                if (mode("old")) {
                    changed(kUnityGfxDeviceEventBeforeReset);
                    current = other.Get();
                    changed(kUnityGfxDeviceEventAfterReset);
                    REQUIRE(next() == 0 && flight && Transfer::Collect() == 1 && reads == 2);
                }
            } else {
                REQUIRE(mode("swap") || mode("reset") || mode("stale") || mode("foreign"));
                REQUIRE(flight && !flight->issued);
            }
        }
    }
    REQUIRE(SUCCEEDED(wait->Signal(1)));
    const auto start = GetTickCount64();
    while (next() == 0) REQUIRE(GetTickCount64() - start < 5000);
    REQUIRE(result == 1 && cb && id == 0 && step == Marker);
    if (duringRemoval) REQUIRE(verified && flight && flight->Retired());
    cb(id);
    REQUIRE(next() == (mode("pass") ? 2 : -1));
    REQUIRE(!changed && !flight && !unexpectedCalls && !Transfer::Collect() && r.marker == r.boot);
    if (mode("pass")) REQUIRE(r.matches[0] == 91 && r.matches[1] == 91 && r.events == 3);
    if (mode("old")) REQUIRE(r.resets == 2 && reads == 2 && !r.matches[0] && !r.matches[1]);
    if (duringRegister || duringConfig || duringRemoval) REQUIRE(r.resets == 1 && failed);
    stop = true;
    SetEvent(wake);
    issuer.join();
    CloseHandle(wake);
    CloseHandle(done);
    UnityPluginUnload();
    std::printf("PASS V7Queue %s drained\n", argv[1]);
}

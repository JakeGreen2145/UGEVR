#include "D3D12Warp.h"
#include "../../src/UnitySrpD3D12.h"
#include <IUnityGraphicsD3D12.h>
#include <thread>
#include <string>

extern "C" void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces*);
extern "C" void UNITY_INTERFACE_API UnityPluginUnload();

namespace {
IUnityGraphics graphics{};
IUnityGraphicsD3D12v7 api{};
IUnityGraphicsDeviceEventCallback notify;
ID3D12Device* device;
ID3D12CommandQueue *writer, *queue;
ID3D12Fence* frame;
DWORD issuer;
bool aborting;
thread_local bool configured;
Commands* transition;

IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID id) {
    if (id == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
    if (id == GetUnityInterfaceGUID<IUnityGraphicsD3D12v7>()) return &api;
    return nullptr;
}
class Lane {
    HANDLE ready = CreateEvent(nullptr, FALSE, FALSE, nullptr);
    HANDLE done = CreateEvent(nullptr, FALSE, FALSE, nullptr);
    SrpRequest request{};
    std::thread worker{[this] {
        while (WaitForSingleObject(ready, INFINITE) == WAIT_OBJECT_0 && request.callback) {
            configured = request.id == 777;
            request.callback(request.id, request.token);
            CHECK(SetEvent(done));
        }
    }};
public:
    void Run(SrpRequest next) {
        request = next;
        CHECK(SetEvent(ready) && WaitForSingleObject(done, 5000) == WAIT_OBJECT_0);
    }
    ~Lane() {
        request = {};
        CHECK(SetEvent(ready));
        worker.join();
        CloseHandle(ready);
        CloseHandle(done);
    }
};

void Deliver(Lane& lane, SrpStep step, bool wrongThread = false) {
    const auto r = SrpPost(step);
    CHECK(r.callback && r.token);
    if (wrongThread) r.callback(r.id, r.token);
    else lane.Run(r);
}
UINT64 UNITY_INTERFACE_API Execute(ID3D12GraphicsCommandList* list, int n, UnityGraphicsD3D12ResourceState* states) {
    CHECK(!configured && GetCurrentThreadId() != issuer);
    CHECK(aborting ? n == 0 && !states : n == 2 && states);
    if (n) {
        transition = new Commands(device);
        for (int i = 0; i < n; ++i) {
            CHECK(states[i].resource && states[i].expected == D3D12_RESOURCE_STATE_COPY_SOURCE &&
                  states[i].expected == states[i].current);
            D3D12_RESOURCE_BARRIER barrier{};
            barrier.Transition = {states[i].resource, 0, rt, states[i].expected};
            transition->list->ResourceBarrier(1, &barrier);
        }
        OK(transition->list->Close());
        ID3D12CommandList* commands[]{transition->list.Get()};
        writer->ExecuteCommandLists(1, commands);
    }
    ID3D12CommandList* commands[]{list};
    writer->ExecuteCommandLists(1, commands);
    OK(writer->Signal(frame, 1));
    return 1;
}
void WaitFor(SrpStatus wanted) {
    const auto start = GetTickCount64();
    while (SrpRead(nullptr) != wanted) { CHECK(GetTickCount64() - start < 5000); Sleep(1); }
}
void VerifyPixels(UINT eye, UINT channel) {
    BYTE bytes[width * height * 4]{};
    CHECK(SrpPixels(eye, bytes, sizeof bytes));
    for (UINT y = 0; y < height; ++y)
        for (UINT x = 0; x < width; ++x)
            for (UINT c = 0; c < 4; ++c) {
                const bool inside = x >= 2 && x < 9 && y >= 1 && y < 4;
                CHECK(bytes[(y * width + x) * 4 + c] == ((c == 3 || (c == channel && inside)) ? 255 : 0));
            }
}
}

int main(int argc, char** argv) {
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    std::setvbuf(stderr, nullptr, _IONBF, 0);
    CHECK(argc == 2);
    const std::string mode = argv[1];
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> owner;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&owner)));
    auto unity = Queue(owner.Get()), direct = Queue(owner.Get()), alternate = Queue(owner.Get());
    device = owner.Get();
    writer = unity.Get();
    queue = direct.Get();
    issuer = GetCurrentThreadId();
    ComPtr<ID3D12Fence> completion, writerGate, directGate;
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&completion)));
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&writerGate)));
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&directGate)));
    frame = completion.Get();
    IUnityInterfaces registry{};
    registry.GetInterface = Lookup;
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.ReserveEventIDRange = [](int n) { CHECK(n == 1); return 777; };
    graphics.RegisterDeviceEventCallback = [](auto cb) { CHECK(!notify); notify = cb; };
    graphics.UnregisterDeviceEventCallback = [](auto cb) { CHECK(notify == cb); notify = nullptr; };
    api.ConfigureEvent = [](int id, const UnityD3D12PluginEventConfig* config) {
        CHECK(id == 777 && config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_Allow && !configured);
    };
    api.GetDevice = [] { return device; };
    api.GetCommandQueue = [] { CHECK(configured && GetCurrentThreadId() != issuer); return queue; };
    api.GetFrameFence = [] { return frame; };
    api.ExecuteCommandList = Execute;
    Lane render, submit;
    UnityPluginLoad(&registry);
    CHECK(!notify && !SrpCanBind() && !SrpPost(SrpStep::Bind).callback);
    Deliver(render, SrpStep::Boot, mode == "issuer");
    if (mode == "issuer") {
        CHECK(SrpRead(nullptr) == SrpStatus::Failed && !notify);
        UnityPluginUnload();
        std::puts("PASS SRP issuer refusal");
        return 0;
    }
    CHECK(SrpCanBind());
    Deliver(submit, SrpStep::Bind);
    CHECK(SrpRead(nullptr) == SrpStatus::Ready);
    auto a = Texture2D(device), b = Texture2D(device);
    CHECK(!SrpOffer(a.Get(), a.Get(), width, height) && !SrpOffer(a.Get(), b.Get(), width + 1, height));
    aborting = mode == "abort";
    CHECK(References(a.Get()) == 1);
    if (!aborting) {
        Paint(device, unity.Get(), a.Get(), 0);
        Paint(device, unity.Get(), b.Get(), 1);
    }
    CHECK(SrpOffer(a.Get(), b.Get(), width, height));
    CHECK(!SrpOffer(a.Get(), b.Get(), width, height));
    CHECK(!SrpPost(SrpStep::Stage).callback && !SrpPost(SrpStep::Abort).callback);
    CHECK(SrpCancelOffer() && !SrpCancelOffer() && References(a.Get()) == 1 && References(b.Get()) == 1);
    CHECK(SrpOffer(a.Get(), b.Get(), width, height));
    CHECK(SrpConfirmOffer() && !SrpConfirmOffer() && !SrpCancelOffer());
    OK(unity->Wait(writerGate.Get(), 1));
    Commands leftWrite(device);
    ComPtr<ID3D12DescriptorHeap> leftView;
    if (aborting) {
        const D3D12_DESCRIPTOR_HEAP_DESC desc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1};
        OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&leftView)));
        const auto view = leftView->GetCPUDescriptorHandleForHeapStart();
        device->CreateRenderTargetView(a.Get(), nullptr, view);
        const float red[]{1, 0, 0, 1};
        leftWrite.list->ClearRenderTargetView(view, red, 0, nullptr);
        OK(leftWrite.list->Close());
        ID3D12CommandList* commands[]{leftWrite.list.Get()};
        unity->ExecuteCommandLists(1, commands);
        OK(unity->Signal(leftWrite.fence.Get(), 1));
    }
    const auto request = SrpPost(aborting ? SrpStep::Abort : SrpStep::Stage);
    CHECK(request.callback && request.token);
    auto stale = request;
    stale.token = reinterpret_cast<void*>(reinterpret_cast<uintptr_t>(request.token) - 1);
    render.Run(stale);
    CHECK(SrpRead(nullptr) == SrpStatus::Pending && !SrpPost(SrpStep::Abort).callback);
    render.Run(request);
    CHECK(SrpRead(nullptr) == SrpStatus::Pending && !SrpRelease() && !SrpPost(SrpStep::Direct).callback);
    OK(writerGate->Signal(1));
    WaitFor(aborting ? SrpStatus::Aborted : SrpStatus::FramePending);
    SrpProof proof{};
    if (aborting) {
        CHECK(SrpRead(&proof) == SrpStatus::Aborted && proof.offer == 2 && proof.operation == 4 &&
              proof.unityValue == 1 && proof.unityCompleted == 1 &&
              !proof.directFence && !proof.directValue && !proof.directCompleted);
        CHECK(!SrpCancelOffer());
        CHECK(leftWrite.fence->GetCompletedValue() == 1);
        CHECK(!SrpPost(SrpStep::Direct).callback && SrpRelease());
        std::puts("PASS SRP left-eye abort and original Unity fence");
    } else if (mode == "queue" || mode == "fence" || mode == "reset") {
        if (mode == "queue") queue = alternate.Get();
        if (mode == "fence") frame = writerGate.Get();
        if (mode == "reset") notify(kUnityGfxDeviceEventBeforeReset);
        else Deliver(submit, SrpStep::Direct);
        CHECK(SrpRead(&proof) == SrpStatus::Failed && !proof.directFence && !SrpRelease());
        std::printf("PASS SRP %s identity refusal and retained custody\n", mode.c_str());
    } else {
        CHECK(mode == "stereo");
        OK(direct->Wait(directGate.Get(), 1));
        Deliver(submit, SrpStep::Direct);
        CHECK(SrpRead(nullptr) == SrpStatus::Pending && !SrpRelease());
        OK(directGate->Signal(1));
        WaitFor(SrpStatus::Pixels);
        CHECK(SrpRead(&proof) == SrpStatus::Pixels && proof.queue == reinterpret_cast<UINT64>(direct.Get()) &&
              proof.luid && proof.unityFence == reinterpret_cast<UINT64>(frame) && proof.unityValue == 1 &&
              proof.offer == 2 && proof.operation == 3 && proof.unityCompleted == 1 &&
              proof.directFence && proof.directValue == 1 && proof.directCompleted == 1);
        CHECK(!SrpCancelOffer());
        VerifyPixels(0, 0);
        VerifyPixels(1, 1);
        CHECK(SrpRelease() && !SrpRelease() && SrpRead(nullptr) == SrpStatus::Ready);
        std::puts("PASS SRP stereo 91/91 and both original retirements");
    }
    if (mode == "abort" || mode == "stereo") {
        Deliver(render, SrpStep::Close);
        CHECK(SrpRead(nullptr) == SrpStatus::Closed && !notify && !SrpPost(SrpStep::Boot).callback);
    }
    UnityPluginUnload();
    CHECK(!notify);
    delete transition;
}

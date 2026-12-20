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
int configured, reads, unexpectedCalls, executed;
bool swapped;
ID3D12Fence* activeFrame;
ID3D12CommandQueue* producer;
Flight* fixture;
ID3D12CommandList* transition;
UINT64 UNITY_INTERFACE_API Execute(ID3D12GraphicsCommandList* commands, int count,
                                   UnityGraphicsD3D12ResourceState* states) {
    REQUIRE(step == Stage && GetCurrentThreadId() == report.boot && count == 2 && ++executed == 1);
    for (int i = 0; i < count; ++i) {
        REQUIRE(states[i].resource == fixture->eyes[swapped ? 1 - i : i].Get());
        REQUIRE(states[i].expected == D3D12_RESOURCE_STATE_COPY_SOURCE &&
                states[i].current == D3D12_RESOURCE_STATE_COPY_SOURCE);
    }
    ID3D12CommandList* lists[] = {fixture->draw.Get(), transition, commands};
    producer->ExecuteCommandLists(3, lists);
    REQUIRE(SUCCEEDED(producer->Signal(activeFrame, 8)));
    return 8;
}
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

// Exercise the same staging and DIRECT primitives repeatedly. The player ABI
// is bypassed here. The driver below owns the sequence and the replacement gate.
UINT serial;
ID3D12GraphicsCommandList* paint;
UINT64 UNITY_INTERFACE_API StagePaint(ID3D12GraphicsCommandList* list, int count,
                                      UnityGraphicsD3D12ResourceState* states) {
    REQUIRE(step == Stage && count == 2 && UINT(++executed) == serial);
    for (UINT i = 0; i < 2; ++i) {
        REQUIRE(states[i].resource == fixture->eyes[i].Get());
        REQUIRE(states[i].expected == D3D12_RESOURCE_STATE_COPY_SOURCE &&
                states[i].current == D3D12_RESOURCE_STATE_COPY_SOURCE);
    }
    ID3D12CommandList* lists[] = {paint, list};
    producer->ExecuteCommandLists(2, lists);
    REQUIRE(SUCCEEDED(producer->Signal(activeFrame, serial)));
    return serial;
}

void PaintEyes(bool first, bool stale = false) {
    const UINT pattern = stale ? serial - 1 : serial;
    auto handle = fixture->views->GetCPUDescriptorHandleForHeapStart();
    for (UINT eye = 0; eye < 2; ++eye) {
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition = {fixture->eyes[eye].Get(), 0, D3D12_RESOURCE_STATE_COPY_SOURCE, Flight::rt};
        if (!first) paint->ResourceBarrier(1, &barrier);
        // A unique red/green value on every draw, and a moving blue stripe.
        float color[] = {0, 0, 0, 1};
        color[eye] = float(pattern) / 255.f;
        paint->ClearRenderTargetView(handle, color, 0, nullptr);
        color[2] = 1;
        const LONG x = LONG((pattern + eye * 5) % Flight::width);
        const D3D12_RECT stripe{x, 0, x + 1, Flight::height};
        paint->ClearRenderTargetView(handle, color, 1, &stripe);
        barrier.Transition.StateBefore = Flight::rt;
        barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;
        paint->ResourceBarrier(1, &barrier);
        handle.ptr += device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    }
    REQUIRE(SUCCEEDED(paint->Close()));
}

bool Matches(UINT expected) {
    void* bytes{};
    const D3D12_RANGE range{0, flight->size};
    REQUIRE(SUCCEEDED(flight->buffer->Map(0, &range, &bytes)));
    bool ok = true;
    for (UINT eye = 0; eye < 2; ++eye) {
        const auto& layout = flight->layout[eye];
        for (UINT y = 0; y < 7; ++y) {
            auto row = static_cast<const BYTE*>(bytes) + layout.Offset + y * layout.Footprint.RowPitch;
            for (UINT x = 0; x < 13; ++x) {
                const BYTE* p = row + 4 * x;
                ok &= p[0] == (eye ? 0 : expected) && p[1] == (eye ? expected : 0) &&
                      p[2] == (x == (expected + (eye ? 5 : 0)) % 13 ? 255 : 0) && p[3] == 255;
            }
        }
    }
    const D3D12_RANGE none{};
    flight->buffer->Unmap(0, &none);
    return ok;
}

// Drive the exported issuer and actual render handlers on separate threads.
void RunSeries(ID3D12CommandQueue* writer, ID3D12Fence* gate, const char* mode) {
    ComPtr<ID3D12Fence> frame;
    REQUIRE(SUCCEEDED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&frame))));
    producer = writer;
    activeFrame = frame.Get();
    v7.GetFrameFence = [] { return activeFrame; };
    v7.ExecuteCommandList = StagePaint;
    Flight banks[2];
    for (auto& bank : banks) REQUIRE(bank.Prepare(device, writer));
    const bool late = !std::strcmp(mode, "series-late");
    const bool stale = !std::strcmp(mode, "series-pixels");
    HANDLE wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    HANDLE done = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    REQUIRE(wake && done);
    UnityRenderingEvent cb{}, oldStage{};
    int id{};
    std::thread render([&] {
        for (;;) {
            REQUIRE(WaitForSingleObject(wake, 5000) == WAIT_OBJECT_0);
            if (!cb) break;
            if (step == Stage && serial == 2 && late) oldStage(0);
            cb(id);
            SetEvent(done);
        }
    });
    const UINT limit = late || stale ? 2 : 6;
    for (serial = 1; serial <= limit; ++serial) {
        fixture = &banks[(serial - 1) / 3];
        ComPtr<ID3D12CommandAllocator> alloc;
        ComPtr<ID3D12GraphicsCommandList> commands;
        constexpr auto direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
        REQUIRE(SUCCEEDED(device->CreateCommandAllocator(direct, IID_PPV_ARGS(&alloc))));
        REQUIRE(SUCCEEDED(device->CreateCommandList(0, direct, alloc.Get(), nullptr, IID_PPV_ARGS(&commands))));
        paint = commands.Get();
        PaintEyes(serial == 1 || serial == 4, stale && serial == 2);
        auto* l = fixture->eyes[0].Get();
        auto* r = fixture->eyes[1].Get();
        REQUIRE(!V7Series(serial + 1, l, r));
        if (serial == 4) REQUIRE(!V7Series(4, banks[0].eyes[0].Get(), r));
        REQUIRE(V7Series(serial, l, r) && !V7Series(serial, l, r));
        REQUIRE(SUCCEEDED(current->Wait(gate, serial)));
        Receipt row{};
        const auto start = GetTickCount64();
        bool blocked = false;
        for (;;) {
            REQUIRE(GetTickCount64() - start < 5000);
            int result = V7Next(&cb, &id, &row);
            if (result == 0) {
                if (!blocked && step == Marker && flight->issued) {
                    REQUIRE(!V7Series(serial + 1, l, r) && !flight->Retired());
                    REQUIRE(SUCCEEDED(gate->Signal(serial)));
                    blocked = true;
                }
                SwitchToThread();
                continue;
            }
            if (result == 1) {
                if (serial == 1 && step == Stage) oldStage = cb;
                SetEvent(wake);
                REQUIRE(WaitForSingleObject(done, 5000) == WAIT_OBJECT_0);
                continue;
            }
            REQUIRE(!flight && !sources && step == Closed);
            if (serial == 2 && (late || stale)) {
                REQUIRE(result == -1 && failed && executed == (late ? 1 : 2));
                if (late) REQUIRE(SUCCEEDED(gate->Signal(serial)));
                else REQUIRE(blocked && !row.matches[0] && !row.matches[1]);
                break;
            }
            REQUIRE(result == 2 && blocked && row.matches[0] == 91 && row.matches[1] == 91);
            REQUIRE(!V7Series(serial + 1, l, r));
            UINT64 before{}, value{}, completed{};
            REQUIRE(V7Completion(&before, &value, &completed));
            REQUIRE(before == serial - 1 && value == serial && completed == serial);
            break;
        }
    }
    cb = nullptr;
    SetEvent(wake);
    render.join();
    CloseHandle(wake);
    CloseHandle(done);
    REQUIRE(!registered && !changed && !lease && !unexpectedCalls && Transfer::Collect() == 0);
    std::printf("PASS V7Queue %s drained\n", mode);
}

void Sustain(ID3D12CommandQueue* writer, ID3D12Fence* queueGate) {
    ComPtr<ID3D12Fence> frame, writerGate;
    REQUIRE(SUCCEEDED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&frame))));
    REQUIRE(SUCCEEDED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&writerGate))));
    producer = writer;
    activeFrame = frame.Get();
    v7.GetFrameFence = [] { return activeFrame; };
    v7.ExecuteCommandList = StagePaint;
    report.boot = report.bind = report.submit = GetCurrentThreadId();
    REQUIRE(Initialize() && configured == 2);
    const auto start = GetTickCount64();
    UINT generations{}, retired{}, offerRefusals{}, previousRejected{};
    Flight* pending = nullptr;
    for (serial = 1; serial <= 180; ++serial) {
        REQUIRE(!sources && !flight && Transfer::Collect() == 0);
        const bool replace = (serial - 1) % 60 == 0;
        if (replace) {
            if (!fixture) {
                fixture = new Flight;
                REQUIRE(fixture->Prepare(device, producer));
            } else {
                REQUIRE(pending && retired == serial - 1);
                delete fixture;
                fixture = pending;
                pending = nullptr;
            }
            ++generations;
        }
        ComPtr<ID3D12CommandAllocator> alloc;
        ComPtr<ID3D12GraphicsCommandList> commands;
        constexpr auto direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
        REQUIRE(SUCCEEDED(device->CreateCommandAllocator(direct, IID_PPV_ARGS(&alloc))));
        REQUIRE(SUCCEEDED(device->CreateCommandList(0, direct, alloc.Get(), nullptr, IID_PPV_ARGS(&commands))));
        paint = commands.Get();
        PaintEyes(replace);
        sources = new Sources;
        for (UINT i = 0; i < 2; ++i) sources->input[i] = fixture->eyes[i];
        step = Bind;
        REQUIRE(Direct(Bind));
        step = Stage;
        REQUIRE(SUCCEEDED(writer->Wait(writerGate.Get(), serial)));
        REQUIRE(StageInputs() && sources->before == serial - 1 && sources->value == serial);
        REQUIRE(!sources->Retired() && !flight->issued);
        if (serial == 60 || serial == 120) {
            pending = new Flight;
            REQUIRE(pending->Prepare(device, producer));
            REQUIRE(pending->eyes[0] != fixture->eyes[0] && pending->eyes[1] != fixture->eyes[1]);
        }
        auto refused = [&] {
            auto* candidate = pending ? pending : fixture;
            REQUIRE(!V7Offer(candidate->eyes[0].Get(), candidate->eyes[1].Get()));
            ++offerRefusals;
            REQUIRE(sources->input[0] == fixture->eyes[0] && sources->input[1] == fixture->eyes[1]);
        };
        refused();
        REQUIRE(SUCCEEDED(writerGate->Signal(serial)));
        while (!sources->Retired()) REQUIRE(GetTickCount64() - start < 30000);
        if (serial > 1) REQUIRE(SUCCEEDED(current->Wait(queueGate, serial)));
        step = Submit;
        REQUIRE(Direct(Submit) && !flight->Retired() && Transfer::Collect() == 1);
        refused();
        REQUIRE(SUCCEEDED(queueGate->Signal(serial)));
        while (!flight->Retired()) REQUIRE(GetTickCount64() - start < 30000);
        REQUIRE(Matches(serial) && !Matches(serial - 1));
        ++previousRejected;
        REQUIRE(sources->completed == serial && Transfer::Collect() == 0);
        delete sources;
        sources = nullptr;
        delete flight;
        flight = nullptr;
        ++retired;
    }
    delete fixture;
    fixture = nullptr;
    graphics->UnregisterDeviceEventCallback(Changed);
    REQUIRE(!changed && !unexpectedCalls && reads == 360 && executed == 180 &&
            retired == 180 && generations == 3 && !pending && !Transfer::Collect());
    UnityPluginUnload();
    REQUIRE(offerRefusals == 360 && previousRejected == 180);
    std::printf("PASS V7 sustained pairs=%u generations=%u retired=%u offerRefusals=%u "
                "previousRejected=%u pixels=%u\n", UINT(executed), generations, retired,
                offerRefusals, previousRejected, retired * Flight::width * Flight::height * 2);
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
    if (mode("series") || mode("series-late") || mode("series-pixels")) {
        RunSeries(other.Get(), wait.Get(), argv[1]);
        return 0;
    }
    if (mode("sustain")) {
        Sustain(other.Get(), wait.Get());
        return 0;
    }
    const bool targets = !std::strncmp(argv[1], "target", 6);
    swapped = mode("target-pixels");
    Flight draw;
    ComPtr<ID3D12Resource> wrongFormat;
    ComPtr<ID3D12Fence> original, gate, replacement;
    ComPtr<ID3D12CommandQueue> writer;
    ComPtr<ID3D12GraphicsCommandList> barrierList;
    if (targets) {
        REQUIRE(SUCCEEDED(d->CreateCommandQueue(&desc, IID_PPV_ARGS(&writer))));
        REQUIRE(!Sources::Complete(7, 0, 8) && !Sources::Complete(7, 7, 8) &&
                !Sources::Complete(7, 8, 7) && !Sources::Complete(7, 8, UINT64_MAX) &&
                !Sources::Complete(7, UINT64_MAX, UINT64_MAX));
        producer = writer.Get();
        fixture = &draw;
        REQUIRE(draw.Prepare(d.Get(), producer, true));
        if (mode("target-format")) {
            auto bad = draw.eyes[0]->GetDesc();
            bad.Format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
            D3D12_HEAP_PROPERTIES heap{};
            heap.Type = D3D12_HEAP_TYPE_DEFAULT;
            heap.CreationNodeMask = heap.VisibleNodeMask = 1;
            REQUIRE(SUCCEEDED(d->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &bad, Flight::rt,
                                                          nullptr, IID_PPV_ARGS(&wrongFormat))));
        }
        REQUIRE(SUCCEEDED(d->CreateFence(7, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&original))));
        REQUIRE(SUCCEEDED(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate))));
        REQUIRE(SUCCEEDED(d->CreateFence(80, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&replacement))));
        activeFrame = original.Get();
        v7.GetFrameFence = [] { return activeFrame; };
        v7.ExecuteCommandList = Execute;
        REQUIRE(SUCCEEDED(d->CreateCommandList(0, desc.Type, draw.allocator.Get(), nullptr,
                                               IID_PPV_ARGS(&barrierList))));
        for (auto& eye : draw.eyes) {
            D3D12_RESOURCE_BARRIER b{};
            b.Transition = {eye.Get(), 0, Flight::rt, D3D12_RESOURCE_STATE_COPY_SOURCE};
            barrierList->ResourceBarrier(1, &b);
        }
        REQUIRE(SUCCEEDED(barrierList->Close()));
        transition = barrierList.Get();
        REQUIRE(SUCCEEDED(writer->Wait(gate.Get(), 1)));
    }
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
            if (targets && !report.issuer) {
                auto* l = draw.eyes[0].Get();
                auto* right = draw.eyes[1].Get();
                REQUIRE(!V7Offer(nullptr, right) && !V7Offer(l, l));
                REQUIRE(V7Offer(swapped ? right : l, swapped ? l : wrongFormat ? wrongFormat.Get() : right));
                REQUIRE(!V7Offer(l, right));
            }
            result = V7Next(&cb, &id, &r);
            if (targets && result == 2) {
                UINT64 before{}, value{}, completed{};
                REQUIRE(V7Completion(&before, &value, &completed));
                REQUIRE(before == 7 && value == 8 && completed == 8);
            }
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
    if (targets) {
        REQUIRE(next() == 1 && id == 71);
        cb(id);
        REQUIRE(reads == 1 && next() == 1 && id == 0 && step == Stage);
        auto stage = cb;
        if (mode("target-thread")) std::thread(cb, id).join();
        else cb(id);
        if (mode("target-format") || mode("target-thread")) {
            REQUIRE(!executed && failed && !flight->issued);
            REQUIRE(SUCCEEDED(gate->Signal(1)));
        } else {
            REQUIRE(executed == 1 && next() == 0 && !flight->issued && reads == 1);
            if (mode("target-reset")) {
                changed(kUnityGfxDeviceEventBeforeReset);
                current = other.Get();
            }
            if (mode("target-fence") || mode("target-reset")) activeFrame = replacement.Get();
            REQUIRE(next() == 0 && sources && !flight->issued && reads == 1);
            REQUIRE(SUCCEEDED(gate->Signal(1)));
            const auto start = GetTickCount64();
            while (original->GetCompletedValue() != 8) REQUIRE(GetTickCount64() - start < 5000);
            if (!mode("target-reset")) {
                REQUIRE(next() == 1 && id == 72);
                if (mode("target-stale")) stage(0);
                if (mode("target-queue")) current = other.Get();
                cb(id);
                if (mode("target-pass") || mode("target-old") || swapped) {
                    REQUIRE(next() == 0 && sources && flight->issued && Transfer::Collect() == 1);
                    if (mode("target-old")) {
                        changed(kUnityGfxDeviceEventBeforeReset);
                        current = other.Get();
                        REQUIRE(next() == 0 && reads == 2 && sources);
                    }
                } else REQUIRE(failed && !flight->issued);
            }
        }
    } else if (duringRegister || duringConfig) {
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
    if (targets) REQUIRE(sources && flight && flight->Retired());
    if (duringRemoval) REQUIRE(verified && flight && flight->Retired());
    cb(id);
    REQUIRE(next() == (mode("pass") || mode("target-pass") ? 2 : -1));
    REQUIRE(!sources);
    if (swapped) REQUIRE(r.events == 4 && r.matches[0] == 21 && r.matches[1] == 21);
    if (mode("target-pass")) REQUIRE(r.events == 4 && r.matches[0] == 91 && r.matches[1] == 91);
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

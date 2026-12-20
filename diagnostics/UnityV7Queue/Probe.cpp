#include "Flight.h"
#include <dxgi.h>
#include <IUnityInterface.h>
#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D12.h>
#include <array>
#include <atomic>
#include <mutex>
#include <new>

namespace probe {
struct Receipt {
    UINT issuer, boot, bind, submit, marker, events, matches[2];
    int first;
    UINT resets;
    UINT64 luid, device, queue;
};
static_assert(sizeof(Receipt) == 64);
std::mutex guard;
IUnityInterfaces* registry;
IUnityGraphics* graphics;
IUnityGraphicsD3D12v7* api;
Flight* flight; // Process lifetime on uncertain retirement. No DLL destructor.
Receipt report{};
enum Step { Boot, Bind, Stage, Submit, Marker, Closed };

// One outstanding offer. Managed ownership lasts through the final render marker.
// Unity tracks both source states. Only private textures go to the DIRECT callback.
struct Sources {
    ComPtr<ID3D12Resource> input[2];
    ComPtr<ID3D12Fence> frame;
    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> list;
    UnityGraphicsD3D12ResourceState states[2]{};
    UINT64 before{}, value{}, completed{};
    bool sent{};

    bool Record() {
        auto* d = flight->device.Get();
        if (!api->ExecuteCommandList || !api->GetFrameFence || !(frame = api->GetFrameFence())) return false;
        ComPtr<ID3D12Device> owner;
        if (FAILED(frame->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != d ||
            FAILED(d->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))) ||
            FAILED(d->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr,
                                        IID_PPV_ARGS(&list)))) return false;
        constexpr auto src = D3D12_RESOURCE_STATE_COPY_SOURCE;
        constexpr auto dst = D3D12_RESOURCE_STATE_COPY_DEST;
        for (UINT i = 0; i < 2; ++i) {
            auto* in = input[i].Get();
            const auto desc = in->GetDesc();
            if (FAILED(in->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != d ||
                desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D ||
                desc.Width != Flight::width || desc.Height != Flight::height ||
                desc.DepthOrArraySize != 1 || desc.MipLevels != 1 ||
                desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality ||
                !(desc.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) ||
                (desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format != DXGI_FORMAT_R8G8B8A8_TYPELESS))
                return false;
            states[i] = {in, src, src};
            auto* out = flight->eyes[i].Get();
            D3D12_RESOURCE_BARRIER barrier{};
            barrier.Transition = {out, 0, Flight::rt, dst};
            list->ResourceBarrier(1, &barrier);
            list->CopyResource(out, in);
            barrier.Transition = {out, 0, dst, Flight::rt};
            list->ResourceBarrier(1, &barrier);
        }
        return SUCCEEDED(list->Close());
    }

    static bool Complete(UINT64 start, UINT64 required, UINT64 observed) {
        return start < required && required <= observed && observed != UINT64_MAX;
    }

    bool Retired() {
        if (!sent) return true;
        if (FAILED(flight->device->GetDeviceRemovedReason())) return false;
        completed = frame->GetCompletedValue();
        return Complete(before, value, completed);
    }
};
Sources* sources; // Never release unconfirmed GPU work during DLL teardown.
UINT64 observation[3]{};
Step step = Boot;
// Keep original identities alive between markers. Never release on DLL detach.
struct Series {
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Fence> frame;
    UINT64 pair[2]{};
    UINT thread{};
};
Series* lease;
UINT ordinal;
bool acknowledged;
bool armed, failed, registered, unloaded, verified;
static_assert(std::atomic<UINT>::is_always_lock_free);
std::atomic<UINT> notifications{};

void UNITY_INTERFACE_API Changed(UnityGfxDeviceEventType) {
    // Unity may deliver inline or join a notifier while holding our caller.
    // No lock, queue access or release here. Saturate at two (two or more).
    UINT count = notifications.load();
    while (count < 2 && !notifications.compare_exchange_strong(count, count + 1)) {}
}

bool Initialize() {
    graphics = registry->Get<IUnityGraphics>();
    api = registry->Get<IUnityGraphicsD3D12v7>();
    if (!graphics || !graphics->GetRenderer || graphics->GetRenderer() != kUnityGfxRendererD3D12 ||
        !graphics->ReserveEventIDRange || !graphics->RegisterDeviceEventCallback ||
        !graphics->UnregisterDeviceEventCallback || !api || !api->ConfigureEvent ||
        !api->GetDevice || !api->GetCommandQueue) return false;
    report.first = graphics->ReserveEventIDRange(2);
    if (report.first <= 0 || report.first == INT_MAX) return false; // zero is the unconfigured GL event
    const UnityD3D12PluginEventConfig config{
        kUnityD3D12GraphicsQueueAccess_Allow,
        kUnityD3D12EventConfigFlag_FlushCommandBuffers | kUnityD3D12EventConfigFlag_SyncWorkerThreads,
        false};
    graphics->RegisterDeviceEventCallback(Changed);
    registered = true;
    if (notifications.load()) return false;
    api->ConfigureEvent(report.first, &config);
    if (notifications.load()) return false;
    api->ConfigureEvent(report.first + 1, &config);
    return !notifications.load();
}

bool StageInputs() {
    if (!sources || !flight || sources->sent || report.boot != GetCurrentThreadId() ||
        registry->Get<IUnityGraphics>() != graphics || graphics->GetRenderer() != kUnityGfxRendererD3D12 ||
        registry->Get<IUnityGraphicsD3D12v7>() != api || !api->GetDevice ||
        api->GetDevice() != flight->device.Get() || FAILED(flight->device->GetDeviceRemovedReason()) ||
        notifications.load() || !sources->Record()) return false;
    sources->before = sources->frame->GetCompletedValue();
    if (sources->before == UINT64_MAX || api->GetFrameFence() != sources->frame.Get() ||
        notifications.load()) return false;
    if (lease) {
        if (ordinal == 1) lease->frame = sources->frame;
        else if (lease->frame.Get() != sources->frame.Get() || sources->before < observation[2]) return false;
    }
    sources->sent = true;
    sources->value = api->ExecuteCommandList(sources->list.Get(), 2, sources->states);
    return !notifications.load() && api->GetFrameFence() == sources->frame.Get() &&
           sources->value > sources->before && sources->value != UINT64_MAX;
}

bool Direct(Step action) {
    if (registry->Get<IUnityGraphics>() != graphics || graphics->GetRenderer() != kUnityGfxRendererD3D12 ||
        registry->Get<IUnityGraphicsD3D12v7>() != api || notifications.load() ||
        !api->GetDevice || !api->GetCommandQueue) return false;
    auto* d = api->GetDevice();
    if (!d || notifications.load()) return false;
    auto* q = api->GetCommandQueue();
    ComPtr<ID3D12Device> owner;
    if (!q || notifications.load() || FAILED(d->GetDeviceRemovedReason()) || d->GetNodeCount() != 1 ||
        q->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT ||
        FAILED(q->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != d) return false;
    const auto id = d->GetAdapterLuid();
    const UINT64 luid = (UINT64(UINT(id.HighPart)) << 32) | id.LowPart;
    if (!luid || notifications.load()) return false;
    if (action == Bind) {
        if (lease) {
            if (ordinal == 1) {
                lease->queue = q;
                lease->thread = report.bind;
            } else if (q != lease->queue.Get() || report.device != reinterpret_cast<UINT64>(d) ||
                       report.luid != luid || report.bind != lease->thread) return false;
        }
        report.luid = luid;
        report.device = reinterpret_cast<UINT64>(d);
        report.queue = reinterpret_cast<UINT64>(q);
        flight = new (std::nothrow) Flight;
        return flight && flight->Prepare(d, q);
    }
    if (sources) {
        if (!sources->sent || !sources->Retired() || !api->GetFrameFence ||
            api->GetFrameFence() != sources->frame.Get()) return false;
        flight->staged = true;
    }
    return flight && d == flight->device.Get() && q == flight->queue.Get() &&
           report.luid == luid && report.submit == report.bind && !notifications.load() && flight->Submit();
}

int Event(Step action) {
    return action == Bind ? report.first : action == Submit ? report.first + 1 : 0;
}

template<Step action, UINT sequence>
void UNITY_INTERFACE_API Deliver(int id) {
    std::lock_guard lock(guard);
    if (unloaded || !armed || ordinal != sequence || step != action || id != Event(action)) {
        failed = true;
        return;
    }
    armed = false;
    const DWORD tid = GetCurrentThreadId();
    if (tid == report.issuer || notifications.load()) failed = true;
    if constexpr (action == Marker) {
        if (tid != report.boot || tid == report.issuer || (sources && !sources->Retired()) || (flight && !flight->Retired())) {
            failed = true;
            return;
        }
        if (notifications.load()) failed = true;
        if (!lease || failed || ordinal == 6) {
            if (registered) graphics->UnregisterDeviceEventCallback(Changed);
            registered = false;
            if (notifications.load()) failed = true;
            delete lease;
            lease = nullptr;
        }
        if (sources) {
            observation[0] = sources->before;
            observation[1] = sources->value;
            observation[2] = sources->completed;
            delete sources;
            sources = nullptr;
        }
        delete flight;
        flight = nullptr;
        report.marker = tid;
        step = Closed;
        return;
    }
    if constexpr (action == Boot) report.boot = tid;
    if constexpr (action == Bind) report.bind = tid;
    if constexpr (action == Submit) report.submit = tid;
    if (!failed && !(action == Boot ? Initialize() : action == Stage ? StageInputs() : Direct(action))) failed = true;
    if (notifications.load()) failed = true;
    ++report.events;
    step = failed || action == Submit ? Marker : action == Boot ? Bind :
           action == Bind && sources ? Stage : Submit;
}
}

using namespace probe;
void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
    std::lock_guard lock(guard);
    HMODULE pin{};
    if (!registry && !unloaded && unity && unity->GetInterface &&
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                           reinterpret_cast<LPCWSTR>(&registry), &pin)) registry = unity;
}

void UNITY_INTERFACE_API UnityPluginUnload() {
    std::lock_guard lock(guard);
    unloaded = failed = true; // No render-thread calls and no resource destruction.
}

#define EXPORT extern "C" UNITY_INTERFACE_EXPORT
// A rejected offer never transfers ownership. No queue or Unity APIs on the issuer.
EXPORT int V7Offer(ID3D12Resource* left, ID3D12Resource* right) {
    std::lock_guard lock(guard);
    if (!left || !right || left == right || !registry || unloaded || failed || armed ||
        report.issuer || step != Boot || sources) return 0;
    sources = new (std::nothrow) Sources;
    if (!sources) return 0;
    report.issuer = GetCurrentThreadId();
    sources->input[0] = left;
    sources->input[1] = right;
    return 1;
}

EXPORT int V7Completion(UINT64* before, UINT64* value, UINT64* completed) {
    std::lock_guard lock(guard);
    if (!before || !value || !completed || unloaded || failed || !verified || notifications.load() ||
        report.issuer != GetCurrentThreadId() || step != Closed || !observation[1]) return 0;
    acknowledged = true;
    *before = observation[0];
    *value = observation[1];
    *completed = observation[2];
    return 1;
}

// Each new offer follows both retirements, the marker and the issuer receipt.
// The issuer preallocates both pairs and keeps their addresses disjoint.
EXPORT int V7Series(UINT frame, ID3D12Resource* left, ID3D12Resource* right) {
    std::lock_guard lock(guard);
    if (!left || !right || left == right || !registry || unloaded || failed || armed ||
        notifications.load() || sources || flight || frame != ordinal + 1 || frame > 6) return 0;
    if (frame == 1) {
        if (step != Boot || report.issuer || lease) return 0;
        lease = new (std::nothrow) Series;
        if (!lease) return 0;
        report.issuer = GetCurrentThreadId();
    } else {
        if (!lease || !registered || step != Closed || !verified || !acknowledged ||
            report.issuer != GetCurrentThreadId()) return 0;
        auto* l = reinterpret_cast<ID3D12Resource*>(lease->pair[0]);
        auto* r = reinterpret_cast<ID3D12Resource*>(lease->pair[1]);
        if (frame == 4 ? (left == l || left == r || right == l || right == r)
                       : (left != l || right != r)) return 0;
    }
    sources = new (std::nothrow) Sources;
    if (!sources) { failed = true; return 0; }
    sources->input[0] = left;
    sources->input[1] = right;
    lease->pair[0] = reinterpret_cast<UINT64>(left);
    lease->pair[1] = reinterpret_cast<UINT64>(right);
    acknowledged = verified = false;
    ordinal = frame;
    report.events = report.marker = report.bind = report.submit = 0;
    report.matches[0] = report.matches[1] = 0;
    if (frame > 1) step = Bind;
    return 1;
}

// Unconfigured stage/marker IDs must remain zero. Distinct callback addresses
// bind those events to their original pair even after the next offer is armed.
template<UINT index>
UnityRenderingEvent Handler(Step action) {
    const UnityRenderingEvent callbacks[]{Deliver<Boot,index>, Deliver<Bind,index>, Deliver<Stage,index>,
                                         Deliver<Submit,index>, Deliver<Marker,index>};
    return callbacks[action];
}

// -2 unresolved, -1 clean refusal, 0 waiting, 1 issue callback, 2 verified.
EXPORT int V7Next(UnityRenderingEvent* callback, int* id, Receipt* receipt) {
    std::lock_guard lock(guard);
    if (!callback || !id || !receipt || unloaded) return -2;
    if (!report.issuer) report.issuer = GetCurrentThreadId();
    if (report.issuer != GetCurrentThreadId()) return -2;
    report.resets = notifications.load();
    if (report.resets) failed = true;
    *receipt = report;
    *callback = nullptr;
    *id = 0;
    if (!registry) return -1;
    if (armed) return 0;
    if (step == Closed) return verified && !failed ? 2 : -1;
    if (failed && step != Boot) step = Marker;
    if (sources && sources->sent && !sources->Retired()) return 0;
    if (step == Marker && flight) {
        if (!flight->Retired()) return 0;
        if (!failed && !verified) {
            verified = flight->Verify(report.matches, ordinal);
            if (!verified) failed = true;
        }
    }
    static constexpr auto handlers = std::array{Handler<0>, Handler<1>, Handler<2>, Handler<3>, Handler<4>, Handler<5>, Handler<6>};
    *id = Event(step);
    *callback = handlers[ordinal](step);
    armed = true;
    return 1;
}

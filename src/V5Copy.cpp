#include "V5Copy.h"
#ifdef UGEVR_V5_MONO
#include "D3D12FoveatedVrsAbi.h"
#endif
#include "StereoColor.h"
#include <IUnityGraphicsD3D12.h>
#include <wrl/client.h>
#include <mutex>
#ifdef UGEVR_V5_PLAYER
#include "V5Hooks.h"
#endif

using Microsoft::WRL::ComPtr;
using namespace v5copy;

namespace {
std::mutex guard;
HMODULE module;
IUnityInterfaces* registry;
IUnityGraphics* graphics;
int eventId;
bool stopped = true;
UINT64 epoch, generation, serial;
ComPtr<ID3D12Device> device;
ComPtr<ID3D12Fence> fence;
IUnityGraphicsD3D12v5* binding;

// The worker may still be reading the list and state array after Execute returns.
// Never move or recycle this storage while submission is outstanding.
struct Flight {
    void* token;
    bool outstanding, canceled;
    Result result;
    DXGI_FORMAT format;
    ComPtr<ID3D12Device> owner;
    ComPtr<ID3D12Fence> completion;
    UINT64 value;
    ComPtr<ID3D12Resource> inputs[2], outputs[2];
    UnityGraphicsD3D12ResourceState states[2];
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
} job{};

bool Owned(ID3D12DeviceChild* child) {
    ComPtr<ID3D12Device> owner;
    return child && SUCCEEDED(child->GetDevice(IID_PPV_ARGS(&owner))) && owner.Get() == device.Get();
}

void Invalidate() {
    if (job.token) job.canceled = true;
    binding = nullptr;
    generation = 0;
    fence.Reset();
    device.Reset();
}

void UNITY_INTERFACE_API DeviceEvent(UnityGfxDeviceEventType event) {
    std::lock_guard lock(guard);
    if (stopped) return;
    Invalidate();
    if (event != kUnityGfxDeviceEventInitialize && event != kUnityGfxDeviceEventAfterReset) return;
    if (epoch == UINT64_MAX || graphics->GetRenderer() != kUnityGfxRendererD3D12) return;
    auto* api = registry->Get<IUnityGraphicsD3D12v5>();
    if (!api || !api->GetDevice || !api->GetFrameFence || !api->ExecuteCommandList) return;
    device = api->GetDevice();
    fence = api->GetFrameFence();
    if (!device || device->GetNodeCount() != 1 || !Owned(fence.Get()) ||
        FAILED(device->GetDeviceRemovedReason()) || fence->GetCompletedValue() == UINT64_MAX) {
        Invalidate();
        return;
    }
    binding = api;
    generation = ++epoch;
}

bool Current() {
    return graphics->GetRenderer() == kUnityGfxRendererD3D12 &&
        registry->Get<IUnityGraphicsD3D12v5>() == binding &&
        binding->GetDevice && binding->GetDevice() == device.Get() &&
        binding->GetFrameFence && binding->GetFrameFence() == fence.Get() &&
        binding->ExecuteCommandList && SUCCEEDED(device->GetDeviceRemovedReason());
}

enum class Operation { Copy, Typed4x, Unity4x };

bool CanResolve4x(DXGI_FORMAT target, Operation op) {
    // Unity validates only a linear RGBA view. BGRA requires the standalone typed export.
    if (target != DXGI_FORMAT_R8G8B8A8_UNORM &&
        !(op == Operation::Typed4x && target == DXGI_FORMAT_B8G8R8A8_UNORM)) return false;
    D3D12_FEATURE_DATA_FORMAT_SUPPORT support{target};
    constexpr auto required = D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RESOLVE |
                              D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RENDERTARGET;
    D3D12_FEATURE_DATA_MULTISAMPLE_QUALITY_LEVELS levels{target, 4};
    return SUCCEEDED(device->CheckFeatureSupport(D3D12_FEATURE_FORMAT_SUPPORT, &support, sizeof(support))) &&
        (support.Support1 & required) == required &&
        SUCCEEDED(device->CheckFeatureSupport(D3D12_FEATURE_MULTISAMPLE_QUALITY_LEVELS, &levels, sizeof(levels))) &&
        levels.NumQualityLevels != 0;
}

bool Valid(Eyes inputs, DXGI_FORMAT target, Operation op = Operation::Copy) {
    const bool resolve = op != Operation::Copy;
    if (inputs.left == inputs.right || !Owned(inputs.left) || !Owned(inputs.right)) return false;
    const auto a = inputs.left->GetDesc(), b = inputs.right->GetDesc();
    return a.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D && b.Dimension == a.Dimension &&
        a.Width == b.Width && a.Height == b.Height && a.Format == b.Format &&
        ugevr::MatchesStorage(a.Format, target) && a.DepthOrArraySize == 1 && b.DepthOrArraySize == 1 &&
        a.MipLevels == 1 && b.MipLevels == 1 && a.SampleDesc.Count == (resolve ? 4u : 1u) &&
        b.SampleDesc.Count == a.SampleDesc.Count &&
        !a.SampleDesc.Quality && !b.SampleDesc.Quality &&
        a.Layout == D3D12_TEXTURE_LAYOUT_UNKNOWN && b.Layout == a.Layout &&
        a.Flags == D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET && b.Flags == a.Flags &&
        (!resolve || ((op == Operation::Unity4x || a.Format == target) && CanResolve4x(target, op)));
}

bool Record() {
    constexpr auto direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
    if (FAILED(device->CreateCommandAllocator(direct, IID_PPV_ARGS(&job.allocator))) ||
        FAILED(device->CreateCommandList(0, direct, job.allocator.Get(), nullptr,
                                         IID_PPV_ARGS(&job.list)))) return false;
    auto desc = job.inputs[0]->GetDesc();
    const bool resolve = desc.SampleDesc.Count == 4;
    desc.SampleDesc = {1, 0};
    desc.Format = job.format;
    desc.Alignment = 0;
    desc.Flags = D3D12_RESOURCE_FLAG_NONE;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    heap.CreationNodeMask = heap.VisibleNodeMask = 1;
    const auto src = resolve ? D3D12_RESOURCE_STATE_RESOLVE_SOURCE : D3D12_RESOURCE_STATE_COPY_SOURCE;
    const auto dst = resolve ? D3D12_RESOURCE_STATE_RESOLVE_DEST : D3D12_RESOURCE_STATE_COPY_DEST;
    for (int i = 0; i < 2; ++i) {
        if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
            dst, nullptr, IID_PPV_ARGS(&job.outputs[i])))) return false;
        auto* eye = job.outputs[i].Get();
        job.states[i] = {job.inputs[i].Get(), src, src};
        if (resolve) job.list->ResolveSubresource(eye, 0, job.inputs[i].Get(), 0, job.format);
        else job.list->CopyResource(eye, job.inputs[i].Get());
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition = {eye, 0, dst, D3D12_RESOURCE_STATE_COPY_SOURCE};
        job.list->ResourceBarrier(1, &barrier);
    }
    return SUCCEEDED(job.list->Close());
}

void UNITY_INTERFACE_API Render(int id, void* token) {
    std::lock_guard lock(guard);
#ifdef UGEVR_V5_PLAYER
    const bool accepted = probe::Delivered();
#endif
    if (!job.outstanding || id != eventId || token != job.token) return;
    job.outstanding = false;
    job.result = Result::Failed;
#ifdef UGEVR_V5_PLAYER
    if (!accepted) return;
#endif
    if (job.canceled || stopped) return;
    if (!Current()) {
        Invalidate();
        return;
    }
    if (!Record()) return;
    const auto before = fence->GetCompletedValue();
    if (before == UINT64_MAX) {
        Invalidate();
        return;
    }
    job.completion = fence;
    job.result = Result::Uncertain;
    job.value = binding->ExecuteCommandList(job.list.Get(), 2, job.states);
#ifdef UGEVR_V5_PLAYER
    probe::Submitted(before, job.value);
#endif
    if (job.value <= before || job.value == UINT64_MAX || !Current()) {
        Invalidate();
        return;
    }
    job.result = Result::Pending;
}

Result Collect(Eyes* output) {
    if (job.outstanding) return Result::Scheduled;
    if (job.result == Result::Uncertain) return Result::Uncertain;
    if (job.result == Result::Pending) {
        const auto done = job.completion->GetCompletedValue();
#ifdef UGEVR_V5_PLAYER
        probe::Observed(done);
#endif
        if (done == UINT64_MAX || FAILED(job.owner->GetDeviceRemovedReason())) {
            job.result = Result::Uncertain;
            Invalidate();
            return job.result;
        }
        if (done < job.value) return Result::Pending;
        if (!job.canceled) {
            *output = {job.outputs[0].Detach(), job.outputs[1].Detach()};
            job.result = Result::Ready;
        }
    }
    const auto result = job.canceled ? Result::Canceled : job.result;
    job = {};
    return result;
}
}

#ifdef UGEVR_V5_MONO
// Retain the original device-only export for earlier managed clients.
extern "C" __declspec(dllexport) ID3D12Device* __cdecl V5AcquireVrsDevice() {
    std::lock_guard lock(guard);
    if (!generation || stopped || !device || FAILED(device->GetDeviceRemovedReason())) return nullptr;
    device->AddRef();
    return device.Get();
}

// Only the render event may use the Unity D3D12 interface. The bridge owns
// its upload list until the returned fence is complete.
static uint64_t __cdecl VrsFrame(void* owner, void* completion, void* upload) {
    std::lock_guard lock(guard);
    if (!generation || stopped || owner != device.Get() || completion != fence.Get() ||
        !Current() || !binding->GetNextFrameFenceValue) return 0;
    return upload ? binding->ExecuteCommandList(static_cast<ID3D12GraphicsCommandList*>(upload), 0, nullptr)
                  : binding->GetNextFrameFenceValue();
}

// Transfer both references under the lock used for device invalidation.
extern "C" __declspec(dllexport) ID3D12Device* __cdecl V5AcquireVrsBinding(UgevrVrsUnityBinding* output) {
    std::lock_guard lock(guard);
    if (!output || !generation || stopped || !device || !binding->GetNextFrameFenceValue ||
        FAILED(device->GetDeviceRemovedReason())) return nullptr;
    *output = {fence.Get(), VrsFrame, eventId + 1};
    fence->AddRef();
    device->AddRef();
    return device.Get();
}
#endif

UINT64 V5Generation() {
    std::lock_guard lock(guard);
#ifdef UGEVR_V5_MONO
    // A device notification may lag removal. Never confirm a replacement
    // epoch on a poisoned frame fence, even during an unrelated rebind.
    // Invalidate leaves any pending ticket's original COM references intact.
    if (generation && (FAILED(device->GetDeviceRemovedReason()) || fence->GetCompletedValue() == UINT64_MAX))
        Invalidate();
#endif
    return generation;
}

static Ticket Schedule(UINT64 gen, Eyes inputs, DXGI_FORMAT format, Operation op) {
    std::lock_guard lock(guard);
    if (!gen || gen != generation || job.token || serial == UINT64_MAX || !Valid(inputs, format, op))
        return {};
    job.token = reinterpret_cast<void*>(++serial);
    job.outstanding = true;
    job.owner = device;
    job.format = format;
    job.inputs[0] = inputs.left;
    job.inputs[1] = inputs.right;
    return {Render, eventId, job.token};
}

Ticket V5Stage(UINT64 gen, Eyes inputs, DXGI_FORMAT format) {
    return Schedule(gen, inputs, format, Operation::Copy);
}

#ifndef UGEVR_V5_PLAYER
Ticket V5Resolve4x(UINT64 gen, Eyes inputs, DXGI_FORMAT format) {
    return Schedule(gen, inputs, format, Operation::Typed4x);
}
#endif

#ifdef UGEVR_V5_MONO
bool v5copy::AcceptsUnity4x(UINT64 gen, Eyes inputs, DXGI_FORMAT format) {
    std::lock_guard lock(guard);
    return gen && gen == generation && !job.token && Valid(inputs, format, Operation::Unity4x);
}

Ticket v5copy::StageUnity4x(UINT64 gen, Eyes inputs, DXGI_FORMAT format) {
    return Schedule(gen, inputs, format, Operation::Unity4x);
}
#endif

Result V5Take(void* token, Eyes* output) {
    std::lock_guard lock(guard);
    if (!output) return Result::Unknown;
    *output = {};
    if (!token || token != job.token) return Result::Unknown;
    return Collect(output);
}

bool V5Cancel(void* token, bool provenDiscard) {
    std::lock_guard lock(guard);
    if (!token || token != job.token || (provenDiscard && !job.outstanding)) return false;
    job.canceled = true;
    if (provenDiscard) job.outstanding = false;
    return true;
}

bool V5Drain(bool shutdown) {
    std::lock_guard lock(guard);
    if (shutdown) {
        stopped = true;
        Invalidate();
    }
    if (job.token && job.canceled) Collect(nullptr);
    return !job.token;
}

#ifdef UGEVR_V5_PLAYER
void probe::Initialize(IUnityInterfaces* unity) {
#else
void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
#endif
    if (module || !unity || !unity->GetInterface) return;
    auto* gfx = unity->Get<IUnityGraphics>();
    if (!gfx || !gfx->GetRenderer || !gfx->RegisterDeviceEventCallback ||
        !gfx->UnregisterDeviceEventCallback || !gfx->ReserveEventIDRange) return;
#ifdef UGEVR_V5_MONO
    const int id = gfx->ReserveEventIDRange(2);
    if (id == INT_MAX) return;
#else
    const int id = gfx->ReserveEventIDRange(1);
#endif
    if (id < 0 || !GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
        reinterpret_cast<LPCWSTR>(&module), &module)) return;
    registry = unity;
    graphics = gfx;
    eventId = id;
    stopped = false;
    gfx->RegisterDeviceEventCallback(DeviceEvent);
    DeviceEvent(kUnityGfxDeviceEventInitialize);
}

#ifdef UGEVR_V5_PLAYER
bool probe::Accepts(UINT64 gen, Eyes inputs, DXGI_FORMAT format) {
    std::lock_guard lock(guard);
    return gen && gen == generation && !job.token && Valid(inputs, format);
}

bool probe::Shutdown() {
#ifdef UGEVR_V5_MONO
    if (!graphics) return !module && V5Drain(true); // no callback was registered
#else
    if (!graphics) return false;
#endif
#else
void UNITY_INTERFACE_API UnityPluginUnload() {
    if (!graphics) return;
#endif
    const bool safe = V5Drain(true);
    graphics->UnregisterDeviceEventCallback(DeviceEvent);
    graphics = nullptr;
    registry = nullptr;
    if (safe) {
        FreeLibrary(module);
        module = nullptr;
    }
    // Otherwise keep our loader reference and refuse reload for process lifetime.
#ifdef UGEVR_V5_PLAYER
    return safe;
#endif
}

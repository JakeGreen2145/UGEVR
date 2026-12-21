#define UGEVR_SRP_BUILD
#include "UnitySrpD3D12.h"
#include <dxgi.h>
#include <IUnityGraphicsD3D12.h>
#include <wrl/client.h>
#include <atomic>
#include <cstring>
#include <mutex>
#include <new>

namespace {
using Microsoft::WRL::ComPtr;
std::mutex guard;
std::atomic<bool> changed{};
IUnityInterfaces* interfaces;
IUnityGraphics* graphics;
IUnityGraphicsD3D12v7* api;
bool registered, failed, closed, closing;
DWORD issuer, renderer, submitter;
int directEvent;
uintptr_t serial;
UINT64 lastOffer;
SrpStep outstanding{};
HMODULE module;

// Keep ownership through unresolved failure, including DLL unload.
struct Binding {
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    UINT64 luid{};
};
Binding* binding;

struct Pair {
    ComPtr<ID3D12Resource> input[2], staged[2], readback[2];
    ComPtr<ID3D12CommandAllocator> stageAlloc, directAlloc;
    ComPtr<ID3D12GraphicsCommandList> stageList, directList;
    ComPtr<ID3D12Fence> unityFence, directFence;
    UnityGraphicsD3D12ResourceState states[2]{};
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprints[2]{};
    UINT64 unityValue{}, offer{};
    SrpStep operation{};
    UINT width{}, height{};
    bool armed{}, stagedAttempted{}, abort{}, directAttempted{}, signaled{};
};
Pair* pair;

void UNITY_INTERFACE_API Changed(UnityGfxDeviceEventType) { changed.store(true); }

bool Current() {
    return interfaces && !changed.load() &&
        interfaces->Get<IUnityGraphics>() == graphics &&
        graphics->GetRenderer() == kUnityGfxRendererD3D12 &&
        interfaces->Get<IUnityGraphicsD3D12v7>() == api && !changed.load();
}

bool Bootstrap() {
    graphics = interfaces->Get<IUnityGraphics>();
    api = interfaces->Get<IUnityGraphicsD3D12v7>();
    if (!graphics || !graphics->GetRenderer || graphics->GetRenderer() != kUnityGfxRendererD3D12 ||
        !graphics->ReserveEventIDRange || !graphics->RegisterDeviceEventCallback ||
        !graphics->UnregisterDeviceEventCallback || !api || !api->ConfigureEvent || !api->GetDevice ||
        !api->GetCommandQueue || !api->GetFrameFence || !api->ExecuteCommandList) return false;
    directEvent = graphics->ReserveEventIDRange(1);
    if (directEvent <= 0) return false;
    const UnityD3D12PluginEventConfig config{kUnityD3D12GraphicsQueueAccess_Allow,
        kUnityD3D12EventConfigFlag_FlushCommandBuffers | kUnityD3D12EventConfigFlag_SyncWorkerThreads, false};
    graphics->RegisterDeviceEventCallback(Changed);
    registered = true;
    api->ConfigureEvent(directEvent, &config);
    return Current();
}

bool DirectIdentity(bool bind) {
    if (!Current()) return false;
    auto* d = api->GetDevice();
    auto* q = api->GetCommandQueue(); // configured callback only
    ComPtr<ID3D12Device> owner;
    if (!d || !q || d->GetNodeCount() != 1 || FAILED(d->GetDeviceRemovedReason()) ||
        q->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT ||
        FAILED(q->GetDevice(IID_PPV_ARGS(&owner))) || d != owner.Get() || changed.load()) return false;
    const auto id = d->GetAdapterLuid();
    const UINT64 luid = (UINT64(UINT(id.HighPart)) << 32) | id.LowPart;
    if (!luid) return false;
    if (!bind) return d == binding->device.Get() && q == binding->queue.Get() &&
        luid == binding->luid && GetCurrentThreadId() == submitter;
    binding = new (std::nothrow) Binding{d, q, luid};
    submitter = GetCurrentThreadId();
    return binding != nullptr;
}

bool Owned(ID3D12DeviceChild* value) {
    ComPtr<ID3D12Device> owner;
    return value && SUCCEEDED(value->GetDevice(IID_PPV_ARGS(&owner))) && owner.Get() == binding->device.Get();
}

bool ValidEye(ID3D12Resource* eye, UINT width, UINT height) {
    if (!Owned(eye)) return false;
    const auto desc = eye->GetDesc();
    return desc.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D && desc.Width == width &&
        desc.Height == height && desc.DepthOrArraySize == 1 && desc.MipLevels == 1 &&
        desc.SampleDesc.Count == 1 && !desc.SampleDesc.Quality &&
        (desc.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) &&
        (desc.Format == DXGI_FORMAT_R8G8B8A8_UNORM || desc.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS);
}

bool CommandList(ComPtr<ID3D12CommandAllocator>& alloc, ComPtr<ID3D12GraphicsCommandList>& list) {
    auto* device = binding->device.Get();
    return SUCCEEDED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))) &&
        SUCCEEDED(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr,
                                            IID_PPV_ARGS(&list)));
}

bool Stage(bool abort) {
    if (!Current() || api->GetDevice() != binding->device.Get() || GetCurrentThreadId() != renderer ||
        FAILED(binding->device->GetDeviceRemovedReason())) return false;
    pair->unityFence = api->GetFrameFence();
    if (!Owned(pair->unityFence.Get()) || !CommandList(pair->stageAlloc, pair->stageList)) return false;
    const auto baseline = pair->unityFence->GetCompletedValue();
    if (baseline == UINT64_MAX) return false;
    pair->abort = abort;
    pair->operation = abort ? SrpStep::Abort : SrpStep::Stage;
    if (!abort) {
        const D3D12_HEAP_PROPERTIES heap{D3D12_HEAP_TYPE_DEFAULT};
        D3D12_RESOURCE_BARRIER barriers[2]{};
        for (UINT i = 0; i < 2; ++i) {
            auto desc = pair->input[i]->GetDesc();
            desc.Flags = D3D12_RESOURCE_FLAG_NONE;
            if (FAILED(binding->device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
                D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&pair->staged[i])))) return false;
            constexpr auto source = D3D12_RESOURCE_STATE_COPY_SOURCE;
            pair->states[i] = {pair->input[i].Get(), source, source};
            pair->stageList->CopyResource(pair->staged[i].Get(), pair->input[i].Get());
            barriers[i].Transition = {pair->staged[i].Get(), 0, D3D12_RESOURCE_STATE_COPY_DEST, source};
        }
        pair->stageList->ResourceBarrier(2, barriers);
    }
    if (FAILED(pair->stageList->Close()) || changed.load() || api->GetFrameFence() != pair->unityFence.Get())
        return false;
    // Even the abort submits an ordered empty list. Its returned fence must cover
    // the previously submitted camera commands in the same Unity stream.
    pair->stagedAttempted = true;
    pair->unityValue = api->ExecuteCommandList(pair->stageList.Get(), abort ? 0 : 2,
                                              abort ? nullptr : pair->states);
    return pair->unityValue > baseline && pair->unityValue != UINT64_MAX &&
        Current() && api->GetFrameFence() == pair->unityFence.Get();
}

bool UnityComplete() {
    if (!pair->stagedAttempted || !pair->unityValue || pair->unityValue == UINT64_MAX ||
        FAILED(binding->device->GetDeviceRemovedReason())) return false;
    const auto completed = pair->unityFence->GetCompletedValue();
    return completed != UINT64_MAX && completed >= pair->unityValue;
}

bool Direct() {
    if (!UnityComplete() || !DirectIdentity(false) || api->GetFrameFence() != pair->unityFence.Get() ||
        !CommandList(pair->directAlloc, pair->directList)) return false;
    auto* device = binding->device.Get();
    if (FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&pair->directFence)))) return false;
    const D3D12_HEAP_PROPERTIES heap{D3D12_HEAP_TYPE_READBACK};
    for (UINT i = 0; i < 2; ++i) {
        const auto desc = pair->staged[i]->GetDesc();
        UINT64 bytes{};
        device->GetCopyableFootprints(&desc, 0, 1, 0, &pair->footprints[i], nullptr, nullptr, &bytes);
        const D3D12_RESOURCE_DESC buffer{D3D12_RESOURCE_DIMENSION_BUFFER, 0, bytes, 1, 1, 1,
            DXGI_FORMAT_UNKNOWN, {1, 0}, D3D12_TEXTURE_LAYOUT_ROW_MAJOR, D3D12_RESOURCE_FLAG_NONE};
        if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
            D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&pair->readback[i])))) return false;
        D3D12_TEXTURE_COPY_LOCATION src{}, dst{};
        src.pResource = pair->staged[i].Get();
        src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        dst.pResource = pair->readback[i].Get();
        dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        dst.PlacedFootprint = pair->footprints[i];
        pair->directList->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    }
    if (FAILED(pair->directList->Close()) || !DirectIdentity(false) ||
        api->GetFrameFence() != pair->unityFence.Get()) return false;
    pair->directAttempted = true;
    ID3D12CommandList* commands[]{pair->directList.Get()};
    binding->queue->ExecuteCommandLists(1, commands);
    pair->signaled = SUCCEEDED(binding->queue->Signal(pair->directFence.Get(), 1));
    return pair->signaled;
}

int Event(SrpStep step) { return step == SrpStep::Bind || step == SrpStep::Direct ? directEvent : 0; }

void UNITY_INTERFACE_API Deliver(int id, void* token) {
    std::unique_lock lock(guard);
    if (closing || reinterpret_cast<uintptr_t>(token) != serial || outstanding == SrpStep{} || id != Event(outstanding))
        return;
    const auto step = outstanding;
    outstanding = {};
    if (failed || changed.load() || GetCurrentThreadId() == issuer) { failed = true; return; }
    bool ok = false;
    switch (step) {
    case SrpStep::Boot: renderer = GetCurrentThreadId(); ok = Bootstrap(); break;
    case SrpStep::Bind: ok = DirectIdentity(true); break;
    case SrpStep::Stage: ok = Stage(false); break;
    case SrpStep::Abort: ok = Stage(true); break;
    case SrpStep::Direct: ok = Direct(); break;
    case SrpStep::Close: {
        if (pair || GetCurrentThreadId() != renderer || !registered) break;
        registered = false;
        auto* owner = graphics;
        closing = true;
        lock.unlock();
        owner->UnregisterDeviceEventCallback(Changed);
        lock.lock();
        closing = false;
        delete binding;
        binding = nullptr;
        closed = true;
        return;
    }
    }
    if (!ok || changed.load()) failed = true;
}

SrpStatus Read() {
    if (closed) return SrpStatus::Closed;
    if (failed || changed.load() || (binding && FAILED(binding->device->GetDeviceRemovedReason())))
        return SrpStatus::Failed;
    if (closing || outstanding != SrpStep{} || !binding) return SrpStatus::Pending;
    if (!pair) return SrpStatus::Ready;
    if (!UnityComplete()) return SrpStatus::Pending;
    if (pair->abort) return SrpStatus::Aborted;
    if (!pair->directAttempted) return SrpStatus::FramePending;
    return pair->signaled && pair->directFence->GetCompletedValue() == 1 ? SrpStatus::Pixels : SrpStatus::Pending;
}
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* registry) {
    std::lock_guard lock(guard);
    if (!interfaces && !issuer && registry && registry->GetInterface) interfaces = registry;
}

extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API UnityPluginUnload() {
    IUnityGraphics* owner{};
    {
        std::lock_guard lock(guard);
        failed = true;
        interfaces = nullptr;
        if (registered) owner = graphics;
        registered = false;
        if (!pair && !closing && outstanding == SrpStep{}) {
            delete binding;
            binding = nullptr;
            if (module) FreeLibrary(module); // Unity still owns its loader reference here.
            module = nullptr;
        }
    }
    if (owner) owner->UnregisterDeviceEventCallback(Changed);
}

SrpRequest UNITY_INTERFACE_API SrpPost(SrpStep step) {
    std::lock_guard lock(guard);
    if (!interfaces || failed || changed.load() || closed || closing || outstanding != SrpStep{} || serial == UINTPTR_MAX)
        return {};
    if (!issuer && step == SrpStep::Boot) {
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
            reinterpret_cast<LPCWSTR>(&module), &module)) return {};
        issuer = GetCurrentThreadId();
    }
    if (issuer != GetCurrentThreadId()) return {};
    switch (step) {
    case SrpStep::Boot: if (renderer) return {}; break;
    case SrpStep::Bind: if (!registered || binding) return {}; break;
    case SrpStep::Stage:
    case SrpStep::Abort: if (!pair || !pair->armed || pair->stagedAttempted) return {}; break;
    case SrpStep::Direct: if (Read() != SrpStatus::FramePending) return {}; break;
    case SrpStep::Close: if (Read() != SrpStatus::Ready) return {}; break;
    default: return {};
    }
    outstanding = step;
    return {Deliver, Event(step), reinterpret_cast<void*>(++serial)};
}

bool UNITY_INTERFACE_API SrpOffer(ID3D12Resource* left, ID3D12Resource* right, UINT width, UINT height) {
    std::lock_guard lock(guard);
    if (issuer != GetCurrentThreadId() || Read() != SrpStatus::Ready || !width || !height ||
        width > D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION || height > D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION ||
        lastOffer == UINT64_MAX || left == right || !ValidEye(left, width, height) || !ValidEye(right, width, height)) return false;
    pair = new (std::nothrow) Pair;
    if (!pair) return false;
    pair->offer = ++lastOffer;
    pair->input[0] = left;
    pair->input[1] = right;
    pair->width = width;
    pair->height = height;
    return true;
}

bool UNITY_INTERFACE_API SrpConfirmOffer() {
    std::lock_guard lock(guard);
    if (issuer != GetCurrentThreadId() || !pair || pair->armed || outstanding != SrpStep{} ||
        failed || changed.load() || FAILED(binding->device->GetDeviceRemovedReason())) return false;
    pair->armed = true;
    return true;
}

bool UNITY_INTERFACE_API SrpCancelOffer() {
    std::lock_guard lock(guard);
    if (issuer != GetCurrentThreadId() || !pair || pair->armed || pair->stagedAttempted ||
        outstanding != SrpStep{}) return false;
    delete pair;
    pair = nullptr;
    return true;
}

SrpStatus UNITY_INTERFACE_API SrpRead(SrpProof* proof) {
    std::lock_guard lock(guard);
    if (proof) {
        *proof = {};
        if (binding) {
            proof->device = reinterpret_cast<UINT64>(binding->device.Get());
            proof->queue = reinterpret_cast<UINT64>(binding->queue.Get());
            proof->luid = binding->luid;
        }
        if (pair) {
            proof->unityFence = reinterpret_cast<UINT64>(pair->unityFence.Get());
            proof->unityValue = pair->unityValue;
            proof->directFence = reinterpret_cast<UINT64>(pair->directFence.Get());
            proof->directValue = pair->signaled ? 1 : 0;
            proof->offer = pair->offer;
            proof->operation = static_cast<UINT64>(pair->operation);
            proof->unityCompleted = pair->unityFence ? pair->unityFence->GetCompletedValue() : 0;
            proof->directCompleted = pair->directFence ? pair->directFence->GetCompletedValue() : 0;
        }
    }
    const auto state = Read();
    // Caller may use the proof for final retirement only when all sampled
    // fence observations already show the corresponding completion.
    if (proof && (state == SrpStatus::Pixels || state == SrpStatus::Aborted) &&
        (proof->unityCompleted < proof->unityValue || proof->unityCompleted == UINT64_MAX ||
         (state == SrpStatus::Pixels && proof->directCompleted != proof->directValue))) return SrpStatus::Pending;
    return state;
}

bool UNITY_INTERFACE_API SrpPixels(UINT eye, void* packed, UINT bytes) {
    std::lock_guard lock(guard);
    if (issuer != GetCurrentThreadId() || Read() != SrpStatus::Pixels || eye >= 2 || !packed ||
        bytes != pair->width * pair->height * 4) return false;
    const auto& footprint = pair->footprints[eye];
    const D3D12_RANGE range{0, SIZE_T(footprint.Footprint.RowPitch) * (pair->height - 1) + SIZE_T(pair->width) * 4};
    void* mapped;
    if (FAILED(pair->readback[eye]->Map(0, &range, &mapped))) return false;
    for (UINT row = 0; row < pair->height; ++row)
        std::memcpy(static_cast<char*>(packed) + SIZE_T(row) * pair->width * 4,
            static_cast<const char*>(mapped) + SIZE_T(row) * footprint.Footprint.RowPitch, SIZE_T(pair->width) * 4);
    const D3D12_RANGE none{};
    pair->readback[eye]->Unmap(0, &none);
    return true;
}

bool UNITY_INTERFACE_API SrpRelease() {
    std::lock_guard lock(guard);
    const auto status = Read();
    if (issuer != GetCurrentThreadId() || (status != SrpStatus::Pixels && status != SrpStatus::Aborted)) return false;
    delete pair;
    pair = nullptr;
    return true;
}

uint32_t UNITY_INTERFACE_API SrpImage(wchar_t* path, uint32_t length) {
    HMODULE image{};
    if (!path || !length || !GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
        GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(&module), &image)) return 0;
    return GetModuleFileNameW(image, path, length);
}

bool UNITY_INTERFACE_API SrpCanBind() {
    std::lock_guard lock(guard);
    return issuer == GetCurrentThreadId() && !failed && !changed.load() && registered &&
        !binding && outstanding == SrpStep{};
}

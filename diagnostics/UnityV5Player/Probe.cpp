#include "Hooks.h"
#ifdef UGEVR_SCRIPTED_XR
#include "../UnityV5Scripted/Script.h"
#endif
#include <atomic>
#include <utility>
#include <cstdio>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace v5copy;

namespace {
#ifdef UGEVR_V5_CAMERA
#include "../UnityV5Camera/Chart.inl"
#else
constexpr UINT width = 13, height = 7;
constexpr unsigned pairNumber = 1;
#endif
constexpr auto format = DXGI_FORMAT_R8G8B8A8_UNORM;
std::atomic<IUnityInterfaces*> registry{};
std::atomic<DWORD> issuer{}, bootstrap{}, render{}, marker{};
std::atomic<bool> invalidEvent{};
std::atomic<unsigned> armed{};
std::atomic<unsigned> deliveries{};
std::atomic<UINT64> before{}, submitted{}, observed{};
UINT64 epoch;
Ticket ticket{};
Result result = Result::Unknown;
std::atomic<bool> sealed{}, unloaded{}, markerStarted{}, drained{};
bool verified, sameEpoch;
UINT64 privateDone;
UINT pixels[2];
D3D12_RESOURCE_DESC descriptors[2]{};

// One flight per process. Never drop references on an ambiguous Signal or
// timed-out poll. The probe pins its module until this disposable player exits.
struct Readback {
    ComPtr<ID3D12Resource> eyes[2], buffers[2];
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    UINT pitch[2]{};
    bool started = false;

    bool Start(Eyes pair, ID3D12CommandQueue* binding = nullptr) {
        if (binding) {
            queue = binding;
            eyes[0] = pair.left;
            eyes[1] = pair.right;
        } else {
            eyes[0].Attach(pair.left);
            eyes[1].Attach(pair.right);
        }
        if (!eyes[0] || !eyes[1] || (!binding && eyes[0].Get() == eyes[1].Get()) ||
            FAILED(eyes[0]->GetDevice(IID_PPV_ARGS(&device)))) return false;
        D3D12_COMMAND_QUEUE_DESC desc{};
        desc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        if ((!binding && FAILED(device->CreateCommandQueue(&desc, IID_PPV_ARGS(&queue)))) ||
            FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))) ||
            FAILED(device->CreateCommandAllocator(desc.Type, IID_PPV_ARGS(&allocator))) ||
            FAILED(device->CreateCommandList(0, desc.Type, allocator.Get(), nullptr, IID_PPV_ARGS(&list))))
            return false;
        for (int i = 0; i < 2; ++i) {
            auto eye = eyes[i]->GetDesc();
            if (eye.Width != width || eye.Height != height || eye.Format != format ||
                eye.DepthOrArraySize != (binding ? 2 : 1) ||
                eye.Flags != (binding ? D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET : D3D12_RESOURCE_FLAG_NONE)) return false;
            D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
            dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            D3D12_RESOURCE_DESC buffer{};
            src.SubresourceIndex = binding ? i : 0;
            device->GetCopyableFootprints(&eye, src.SubresourceIndex, 1, 0, &dst.PlacedFootprint, nullptr, nullptr, &buffer.Width);
            pitch[i] = dst.PlacedFootprint.Footprint.RowPitch;
            buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
            buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
            buffer.Height = 1;
            buffer.SampleDesc.Count = 1;
            buffer.DepthOrArraySize = 1;
            buffer.MipLevels = 1;
            D3D12_HEAP_PROPERTIES heap{};
            heap.Type = D3D12_HEAP_TYPE_READBACK;
            heap.CreationNodeMask = heap.VisibleNodeMask = 1;
            if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
                       D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&buffers[i])))) return false;
            dst.pResource = buffers[i].Get();
            src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            src.pResource = eyes[i].Get();
            D3D12_RESOURCE_BARRIER barrier{};
            barrier.Transition = {src.pResource, src.SubresourceIndex, D3D12_RESOURCE_STATE_RENDER_TARGET,
                                  D3D12_RESOURCE_STATE_COPY_SOURCE};
            if (binding) list->ResourceBarrier(1, &barrier);
            list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
            std::swap(barrier.Transition.StateBefore, barrier.Transition.StateAfter);
            if (binding) list->ResourceBarrier(1, &barrier);
        }
        if (FAILED(list->Close())) return false;
        ID3D12CommandList* work[] = {list.Get()};
        started = true;
        queue->ExecuteCommandLists(1, work);
        return SUCCEEDED(queue->Signal(fence.Get(), 1));
    }

    int Check() {
        privateDone = fence->GetCompletedValue();
        if (privateDone == UINT64_MAX || FAILED(device->GetDeviceRemovedReason())) return -1;
        if (!privateDone) return 0;
        for (UINT i = 0; i < 2; ++i) {
            void* mapped = nullptr;
            if (FAILED(buffers[i]->Map(0, nullptr, &mapped))) return -2;
            for (UINT y = 0; y < height; ++y) {
                auto* row = static_cast<const BYTE*>(mapped) + y * pitch[i];
                for (UINT x = 0; x < width; ++x) {
#ifdef UGEVR_V5_CAMERA
                    bool match = Match(row + x * 4, x, y, i);
#else
                    bool match = true;
                    for (UINT c = 0; c < 4; ++c)
                        if (row[x * 4 + c] != ((c == i || c == 3) ? 255 : 0)) match = false;
#endif
                    if (match) ++pixels[i];
                }
            }
            const D3D12_RANGE written{};
            buffers[i]->Unmap(0, &written);
        }
        return pixels[0] == width * height && pixels[1] == width * height ? 1 : -3;
    }
} flight;

void UNITY_INTERFACE_API Bootstrap(int) {
    auto* unity = registry.exchange(nullptr);
    if (!unity || sealed || unloaded) return;
    if (GetCurrentThreadId() != issuer.load()) probe::Initialize(unity);
    bootstrap = GetCurrentThreadId();
}

// GL.IssuePluginEvent has no data parameter. Publish one immutable ticket,
// then forward the reserved ID and original token exactly once.
template<unsigned Number>
void UNITY_INTERFACE_API Copy(int id) {
    unsigned expected = Number;
    if (!armed.compare_exchange_strong(expected, 0) || id != ticket.eventId) {
        invalidEvent = true;
        return;
    }
    ticket.callback(id, ticket.token);
}

void UNITY_INTERFACE_API Marker(int) {
    if (!sealed || markerStarted.exchange(true)) return;
    const auto thread = GetCurrentThreadId();
    // Only this render event may touch registration. The thread must have
    // returned from Initialize, even when the host timed out during boot.
    if (!unloaded && thread == bootstrap.load()) {
        sameEpoch = epoch && epoch == V5Generation();
        drained = probe::Shutdown();
    }
    marker = thread;
}
}

#ifdef UGEVR_SCRIPTED_XR
bool scripted::Read(ID3D12CommandQueue* queue, ID3D12Resource* image) {
    return !flight.started && flight.Start({image, image}, queue);
}
#endif

bool probe::Delivered() {
    render = GetCurrentThreadId();
    return ++deliveries == pairNumber && !sealed && !unloaded && render.load() == bootstrap.load();
}
void probe::Submitted(UINT64 prior, UINT64 value) { before = prior; submitted = value; }
void probe::Observed(UINT64 value) { observed = value; }

void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
    HMODULE pin{};
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                           reinterpret_cast<LPCWSTR>(&registry), &pin)) registry = unity;
}

// Unity can unload on an unrelated thread. The one-shot module is pinned.
// Leave any unresolved registration and leases intact until process exit.
void UNITY_INTERFACE_API UnityPluginUnload() {
    unloaded = true;
    registry = nullptr;
}

#define EXPORT extern "C" UNITY_INTERFACE_EXPORT
EXPORT UnityRenderingEvent ProbeBootstrap() {
    DWORD initial = 0;
    if (!registry.load() || !issuer.compare_exchange_strong(initial, GetCurrentThreadId())) return nullptr;
    return Bootstrap;
}
EXPORT int ProbeInitialized() {
    if (sealed || unloaded) return -1;
    if (!bootstrap) return 0;
    if (!epoch) epoch = V5Generation();
    return epoch ? 1 : -1;
}

EXPORT UnityRenderingEvent ProbeStage(ID3D12Resource* left, ID3D12Resource* right, int* eventId) {
    if (GetCurrentThreadId() != issuer.load()) return nullptr;
    if (!eventId || !epoch || ticket.token || sealed || unloaded || !left || !right) return nullptr;
    descriptors[0] = left->GetDesc();
    descriptors[1] = right->GetDesc();
    if (descriptors[0].Width != width || descriptors[0].Height != height) return nullptr;
#ifdef UGEVR_SCRIPTED_XR
    ticket = scripted::Stage(epoch, {left, right});
#else
    ticket = V5Stage(epoch, {left, right}, format);
#endif
    if (!ticket.token || !ticket.callback) return nullptr;
    *eventId = ticket.eventId;
    const unsigned number = pairNumber;
    armed = number;
#ifdef UGEVR_V5_CAMERA
    if (number == 2) return Copy<2>;
    if (number == 3) return Copy<3>;
#endif
    return Copy<1>;
}

#ifdef UGEVR_V5_CAMERA
EXPORT int CameraAdvance(UINT64 number) {
    if (GetCurrentThreadId() != issuer || sealed || unloaded || invalidEvent || !verified ||
        number != pairNumber || number >= 3 || deliveries != number || V5Generation() != epoch ||
        privateDone != 1 || armed) return 0;
    flight = {};
    ticket = {};
    result = Result::Unknown;
    verified = false;
    pixels[0] = pixels[1] = 0;
    privateDone = 0;
    before = submitted = observed = 0;
    ++pairNumber;
    return 1;
}
#endif

EXPORT int ProbePoll() {
    if (!ticket.token || sealed || verified || invalidEvent) return -4;
    if (!flight.started) {
#ifdef UGEVR_SCRIPTED_XR
        const int status = scripted::Finish(result);
        if (status <= 0) return status;
#else
        Eyes eyes{};
        result = V5Take(ticket.token, &eyes);
        if (result == Result::Scheduled || result == Result::Pending) return 0;
        if (result != Result::Ready) return -5;
        if (V5Generation() != epoch || deliveries != 1 || render.load() != bootstrap.load()) {
            eyes.left->Release();
            eyes.right->Release();
            return -6;
        }
        if (!flight.Start(eyes)) return -7;
#endif
    }
    if (V5Generation() != epoch) return -8;
    const int status = flight.Check();
    verified = status == 1;
    return status;
}

EXPORT UnityRenderingEvent ProbeSeal() {
    // Cancel an unclaimed bootstrap. If already claimed, enqueue behind it.
    // Do not drain or unregister here, even when no generation is visible.
    if (sealed.exchange(true)) return nullptr;
    registry = nullptr;
#ifdef UGEVR_SCRIPTED_XR
    (void)scripted::Stop();
#endif
    if (verified) flight = {};
    return Marker;
}

EXPORT int ProbeFinished() {
    if (!marker) return 0;
#ifdef UGEVR_SCRIPTED_XR
    if (!scripted::Stop()) return 0;
    if (marker.load() == bootstrap.load() && !unloaded && !drained) {
        // The matching marker has unregistered and canceled staging. Only
        // collect the captured fence here, under the managed cleanup deadline.
        drained = V5Drain(false);
        if (!drained) return 0;
    }
    if (flight.started) {
        privateDone = flight.fence->GetCompletedValue();
        if (!privateDone || privateDone == UINT64_MAX) return 0;
        flight = {};
    }
#endif
    return verified && sameEpoch && drained && !invalidEvent && deliveries == pairNumber &&
           marker.load() == bootstrap.load() ? 1 : -1;
}

EXPORT const char* ProbeReport() {
    static char text[768];
    const auto& a = descriptors[0];
    const auto& b = descriptors[1];
    sprintf_s(text, "route=GL issuer=%lu epoch=%llu boot=%lu render=%lu marker=%lu callbacks=%u invalid=%d "
        "left=%llux%u,%u,%u right=%llux%u,%u,%u before=%llu submitted=%llu completed=%llu "
        "take=%d privateFence=%llu matched=%u,%u drained=%d",
        issuer.load(), epoch, bootstrap.load(), render.load(), marker.load(), deliveries.load(), int(invalidEvent.load()),
        a.Width, a.Height, unsigned(a.Format), unsigned(a.Flags),
        b.Width, b.Height, unsigned(b.Format), unsigned(b.Flags),
        before.load(), submitted.load(), observed.load(), int(result), privateDone,
        pixels[0], pixels[1], int(drained.load()));
#ifdef UGEVR_SCRIPTED_XR
    strcat_s(text, scripted::Evidence());
#endif
    return text;
}

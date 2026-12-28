#include "D3D11NvapiVrsAbi.h"
#include "D3D11NvapiVrs.h"
#include <mutex>
#include <new>

using namespace ugevr::vrs;
using namespace ugevr::vrs::nv;

namespace {
// Unity can record several eyes before the render thread catches up. Keep a
// snapshot until the final GL event retires it, including skipped camera passes.
struct Slot { int ticket; UgevrNvEye input; };
constexpr unsigned capacity = 32;
Slot slots[capacity]{};
std::mutex guard;
uint32_t sequence{}, owner{};
int current{};
D3D11NvapiVrs* renderer{};
Status fault{};
bool restorePending{};

void Release() noexcept {
    if (renderer && !renderer->TryShutdown()) {
        restorePending = true;
        return;
    }
    delete renderer;
    renderer = nullptr;
    for (auto& slot : slots) slot = {};
    owner = 0;
    current = 0;
    restorePending = false;
}

void __stdcall Render(int event) noexcept {
    std::lock_guard lock(guard);
    if (!renderer || event <= 0) return;
    if (event == kUgevrNvCleanupEvent) {
        if (restorePending || current) {
            const Status retry = renderer->End();
            if (retry == Status::Ok || renderer->IsDeviceRemoved()) {
                restorePending = false;
                current = 0;
            } else {
                fault = retry;
                restorePending = true;
            }
        }
        if (!owner && !current && !restorePending) Release();
        return;
    }
    const int ticket = event & ~3;
    auto& slot = slots[(ticket >> 2) % capacity];
    if (!ticket || slot.ticket != ticket) {
        if (restorePending) {
            const Status retry = renderer->End();
            if (retry == Status::Ok || renderer->IsDeviceRemoved()) {
                restorePending = false;
                current = 0;
                if (!owner) Release();
            }
        }
        return;
    }
    const auto& e = slot.input;
    switch (event & 3) {
    case 0: { // begin opaque draws
        if (restorePending) {
            const Status retry = renderer->End();
            if (retry == Status::Ok || renderer->IsDeviceRemoved()) {
                restorePending = false;
                current = 0;
                if (!owner) Release();
            }
            return;
        }
        if (!owner || fault != Status::Ok || current) return;
        GazeSample gaze{};
        gaze.valid = e.gazeValid != 0;
        if (e.version == 2) gaze = GazeSample::FromCenter(e.x, e.y, e.z, gaze.valid);
        else gaze.pose.orientation = {e.x, e.y, e.z, e.w};
        fault = renderer->Begin(e.eye, e.width, e.height, static_cast<FoveationPreset>(e.preset),
            {e.left, e.right, e.up, e.down}, gaze);
        if (fault == Status::Ok) {
            current = ticket;
        } else if (renderer->IsDirty() && !renderer->IsDeviceRemoved()) {
            // Preserve live context/driver ownership so upcoming End/Retire events retry 1x1 restore.
            restorePending = true;
            current = ticket;
        } else {
            renderer->TryShutdown();
        }
        break;
    }
    case 1: // end opaque draws
    case 2: // unconditional retirement after Camera.Render, including exceptions
        if (current == ticket || restorePending) {
            const Status endStatus = renderer->End();
            if (endStatus == Status::Ok) {
                restorePending = false;
                current = 0;
            } else if (renderer->IsDeviceRemoved()) {
                fault = Status::DeviceLost;
                restorePending = false;
                current = 0;
                renderer->TryShutdown();
            } else {
                fault = endStatus;
                restorePending = true;
            }
        }
        if ((event & 3) == 2) slot = {};
        if (!owner && !current && !restorePending) Release();
        break;
    }
}
}

uint32_t __cdecl UgevrNv_GetAbiVersion() noexcept { return 1; }

static int32_t Initialize(void* texture, uint32_t* token, UgevrNvEvent* callback, const Dispatch* injected) noexcept {
    if (!texture || !token || !callback) return int(Status::InvalidInput);
    std::lock_guard lock(guard);
    if (renderer) {
        if (!owner) *callback = Render;
        return int(Status::Busy);
    }
    ComPtr<ID3D11Device> device;
    static_cast<ID3D11Resource*>(texture)->GetDevice(&device);
    auto* candidate = new (std::nothrow) D3D11NvapiVrs();
    if (!candidate) return int(Status::Unavailable);
    fault = candidate->Initialize(device.Get(), injected);
    if (fault != Status::Ok) {
        delete candidate;
        return int(fault);
    }
    renderer = candidate;
    if (++sequence == 0) ++sequence;
    *token = owner = sequence;
    *callback = Render;
    return 0;
}

int32_t __cdecl UgevrNv_Initialize(void* texture, uint32_t* token, UgevrNvEvent* callback) noexcept {
    return Initialize(texture, token, callback, nullptr);
}

#ifdef UGEVR_VRS_CONTRACT
int32_t InitializeForContract(void* texture, uint32_t* token, UgevrNvEvent* callback, const Dispatch& mock) noexcept {
    return Initialize(texture, token, callback, &mock);
}
#endif

int32_t __cdecl UgevrNv_QueueEye(uint32_t token, const UgevrNvEye* e, int* ticket) noexcept {
    if (!token || !ticket || !e || e->size != sizeof(*e) || (e->version != 1 && e->version != 2) ||
        e->eye > 1 || !e->width || !e->height || !e->preset || e->preset > 3)
        return int(Status::InvalidInput);
    std::lock_guard lock(guard);
    if (owner != token) return int(Status::Unavailable);
    if (fault != Status::Ok || restorePending) return int(restorePending ? Status::RestoreFailed : fault);
    for (unsigned i = 0; i < capacity; ++i) {
        const auto id = ++sequence & 0x1fffffffu;
        auto& slot = slots[id % capacity];
        if (!id || slot.ticket) continue;
        *ticket = slot.ticket = static_cast<int>(id << 2);
        slot.input = *e;
        return 0;
    }
    return int(Status::Busy);
}

void __cdecl UgevrNv_Shutdown(uint32_t token) noexcept {
    std::lock_guard lock(guard);
    if (!token || owner != token) return;
    // Never mutate the immediate context from the Unity main thread. If
    // currently bound or awaiting 1x1 restore, the already queued end/retire
    // or kUgevrNvCleanupEvent render-thread pass owns final cleanup.
    owner = 0;
    if (!current && !restorePending) Release();
}

int32_t __cdecl UgevrNv_IsCleanupPending() noexcept {
    std::lock_guard lock(guard);
    return (renderer && (!owner || restorePending)) ? 1 : 0;
}

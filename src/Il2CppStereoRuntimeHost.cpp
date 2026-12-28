#include "Il2CppStereoRuntimeHost.h"
#include "D3D11HiddenAreaDepth.h"
#include "D3D11NvapiVrsAbi.h"
#include "D3D11SpatialUpscaler.h"
#include <algorithm>
#include <mutex>

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace ugevr::il2cpp {
namespace {

constexpr uint64_t kProbeUnknown = 0u;
constexpr uint64_t kProbeSingleThreaded = 1u;
constexpr uint64_t kProbeMultiThreaded = 2u;
constexpr uint64_t kProbeStateMask = 3u;
constexpr int kIl2CppD3D11ProbeEventBase = 0x55474550;

#ifdef UGEVR_IL2CPP_SPATIAL_UPSCALER
// The shared upscaler stages one stereo pair per module. Keep staging,
// both draws, and consumption indivisible across native host instances.
std::mutex spatialPairMutex;
#endif

constexpr uint64_t PackProbeState(uint64_t token, uint64_t state) noexcept {
    return (token << 2) | (state & kProbeStateMask);
}

struct D3D11RenderThreadProbeSlot {
    std::mutex mutex;
    ID3D11Resource* resource = nullptr;
    uint64_t token = 0u;
    std::shared_ptr<std::atomic<uint64_t>> targetState;
};

D3D11RenderThreadProbeSlot& ProbeSlot(uint32_t eye) noexcept {
    static D3D11RenderThreadProbeSlot slots[2];
    return slots[eye & 1u];
}

void __stdcall Il2CppD3D11ProbeEvent(int eventId) noexcept {
    const int eye = eventId - kIl2CppD3D11ProbeEventBase;
    if (eye < 0 || eye > 1) return;
    ID3D11Resource* resource = nullptr;
    uint64_t token = 0u;
    std::shared_ptr<std::atomic<uint64_t>> targetState;
    {
        auto& slot = ProbeSlot(static_cast<uint32_t>(eye));
        std::lock_guard lock(slot.mutex);
        resource = slot.resource;
        token = slot.token;
        targetState = std::move(slot.targetState);
        slot.resource = nullptr;
        slot.token = 0u;
    }
    if (!resource || !targetState || token == 0u) return;
    // Runs strictly on Unity's graphics/render thread: safe even when the device
    // was created with D3D11_CREATE_DEVICE_SINGLETHREADED.
    Microsoft::WRL::ComPtr<ID3D11Device> device;
    resource->GetDevice(&device);
    if (!device) return;
    const uint64_t result = (device->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED) != 0
        ? kProbeSingleThreaded
        : kProbeMultiThreaded;
    device.Reset();
    uint64_t expected = PackProbeState(token, kProbeUnknown);
    (void)targetState->compare_exchange_strong(
        expected, PackProbeState(token, result), std::memory_order_acq_rel);
}

bool PinModuleForRenderCallbacks() noexcept {
    static const bool pinned = []() noexcept {
        HMODULE module = nullptr;
        return GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            reinterpret_cast<LPCWSTR>(&__ImageBase), &module) != 0;
    }();
    return pinned;
}

struct Nvapi {
    decltype(&UgevrNv_Initialize) initialize = nullptr;
    decltype(&UgevrNv_QueueEye) queueEye = nullptr;
    decltype(&UgevrNv_Shutdown) shutdown = nullptr;
};

HMODULE LoadSibling(const wchar_t* file) noexcept {
    wchar_t path[MAX_PATH]{};
    const auto length = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), path, MAX_PATH);
    if (!length || length >= MAX_PATH) return nullptr;
    auto* name = wcsrchr(path, L'\\');
    if (!name || wcscpy_s(name + 1, MAX_PATH - (name + 1 - path), file)) return nullptr;
    return LoadLibraryExW(path, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
}

const Nvapi& VrsApi() noexcept {
    static const Nvapi api = []() noexcept -> Nvapi {
        const auto module = LoadSibling(L"UgevrD3D11NvapiVrs.dll");
        if (!module) return {};
        const auto version = reinterpret_cast<decltype(&UgevrNv_GetAbiVersion)>(GetProcAddress(module, "UgevrNv_GetAbiVersion"));
        const Nvapi candidate{
            reinterpret_cast<decltype(Nvapi::initialize)>(GetProcAddress(module, "UgevrNv_Initialize")),
            reinterpret_cast<decltype(Nvapi::queueEye)>(GetProcAddress(module, "UgevrNv_QueueEye")),
            reinterpret_cast<decltype(Nvapi::shutdown)>(GetProcAddress(module, "UgevrNv_Shutdown"))
        };
        // Unity may have render events queued after the stereo session stops.
        if (version && version() == 1 && candidate.initialize && candidate.queueEye && candidate.shutdown)
            return candidate;
        FreeLibrary(module);
        return {};
    }();
    return api;
}

struct Vrs12 {
    decltype(&UgevrVrs_Initialize) initialize{};
    decltype(&UgevrVrs_ReadDiagnostics) read{};
    decltype(&UgevrVrs_EnableSceneHook) enable{};
    decltype(&UgevrVrs_QueueSceneEye) queue{};
    decltype(&UgevrVrs_Shutdown) shutdown{};
};

const Vrs12& Vrs12Api() noexcept {
    static const Vrs12 api = []() noexcept -> Vrs12 {
        const auto module = LoadSibling(L"UgevrD3D12FoveatedVrs.dll");
        if (!module) return {};
#define VRS_ENTRY(name) reinterpret_cast<decltype(&UgevrVrs_##name)>(GetProcAddress(module, "UgevrVrs_" #name))
        const auto version = VRS_ENTRY(GetAbiVersion);
        const Vrs12 candidate{VRS_ENTRY(Initialize), VRS_ENTRY(ReadDiagnostics),
            VRS_ENTRY(EnableSceneHook), VRS_ENTRY(QueueSceneEye), VRS_ENTRY(Shutdown)};
#undef VRS_ENTRY
        if (version && version() == UGEVR_VRS_ABI_VERSION && candidate.initialize && candidate.read &&
            candidate.enable && candidate.queue && candidate.shutdown) return candidate;
        FreeLibrary(module);
        return {};
    }();
    return api;
}

} // namespace

bool Il2CppStereoRuntimeHost::StopVrs12() noexcept {
    if (!vrs12Device_) return true;
    vrs12Callback_ = nullptr;
    // The scene bridge samples its own Unity fence. Retry rather than
    // claiming completion while an opaque pass or upload is outstanding.
    const auto status = Vrs12Api().shutdown(0);
    vrs12Stopping_ = status != UGEVR_VRS_OK;
    if (vrs12Stopping_) {
        diagnostics_.d3d12VrsStatus = status;
        return false;
    }
    vrs12Device_ = nullptr;
    vrs12Binding_ = {};
    diagnostics_.d3d12VrsTier2 = false;
    diagnostics_.d3d12VrsStatus = UGEVR_VRS_NOT_ACTIVE;
    return true;
}

void Il2CppStereoRuntimeHost::PrepareVrs12(const UgevrIl2CppPerformanceExtensionC& o, uint32_t preset) noexcept {
    const auto* binding = o.scheduleVrs ? static_cast<const UgevrVrsUnityBinding*>(o.d3d12UnityBinding) : nullptr;
    const bool requested = o.d3d12VrsEnabled && preset && o.d3d12Device;
    if (requested && !vrs12Stopping_ && vrs12Device_ == o.d3d12Device && vrs12Preset_ == preset &&
        ((!binding && !vrs12Binding_.fence) || (binding && vrs12Binding_.fence == binding->fence &&
         vrs12Binding_.eventId == binding->eventId && vrs12Binding_.frame == binding->frame))) {
        if (vrs12Callback_) diagnostics_.d3d12VrsStatus = UGEVR_VRS_OK;
        return;
    }
    if (!StopVrs12()) return;
    auto& status = diagnostics_.d3d12VrsStatus;
    status = UGEVR_VRS_NOT_ACTIVE;
    if (!requested) return;
    const auto& api = Vrs12Api();
    if (!api.initialize) return;
    UgevrVrsInitConfigAbi config{sizeof(config), UGEVR_VRS_ABI_VERSION, preset};
    status = api.initialize(o.d3d12Device, &config);
    if (status != UGEVR_VRS_OK) return;
    vrs12Device_ = o.d3d12Device;
    vrs12Preset_ = preset;
    if (binding) vrs12Binding_ = *binding;
    UgevrVrsDiagnosticsAbi probe{sizeof(probe), UGEVR_VRS_ABI_VERSION};
    status = api.read(&probe);
    if (status != UGEVR_VRS_OK) return;
    diagnostics_.d3d12VrsTier2 = probe.tier2Supported != 0;
    if (!probe.active || !probe.tier2Supported || !binding) {
        status = UGEVR_VRS_NOT_ACTIVE;
        return;
    }
    status = api.enable(binding, &vrs12Callback_);
    if (status != UGEVR_VRS_OK) vrs12Callback_ = nullptr;
}

uintptr_t Il2CppStereoRuntimeHost::QueueVrs12(uint32_t eye, const Il2CppEyeTextureDesc& desc,
    const Il2CppMat4& projection) noexcept {
    const auto& m = projection.m;
    if (!vrs12Callback_) return 0;
    if (m[0] <= 0 || m[5] <= 0 || m[11] != -1 || m[15] != 0) {
        diagnostics_.d3d12VrsStatus = UGEVR_VRS_INVALID_ARGUMENT;
        return 0;
    }
    const UgevrVrsSceneEye input{eye, static_cast<uint32_t>(desc.width), static_cast<uint32_t>(desc.height),
        vrs12Preset_, std::atan((m[8] - 1) / m[0]), std::atan((m[8] + 1) / m[0]),
        std::atan((m[9] + 1) / m[5]), std::atan((m[9] - 1) / m[5])};
    const auto ticket = Vrs12Api().queue(&input);
    if (!ticket) diagnostics_.d3d12VrsStatus = UGEVR_VRS_FAILED;
    return ticket;
}

float Il2CppStereoRuntimeHost::Adaptive::Update(
    const UgevrIl2CppPerformanceExtensionC& o, float requested) noexcept {
    const float hz = o.targetRefreshHz == 0 ? 90.0f : o.targetRefreshHz;
    const double ratio = static_cast<double>(o.lastFrameTimeMs) * hz / 1000.0;
    const bool valid = std::isfinite(ratio) && hz > 0 && o.lastFrameTimeMs > 0;
    if (o.spaceWarpEnabled != 1 || !valid) {
        warpPressure = warpRecovery = 0;
        autoEngaged = false;
    } else if (autoEngaged) {
        warpRecovery = ratio < .72 ? warpRecovery + 1 : 0;
        if (warpRecovery >= 120) { autoEngaged = false; warpPressure = 0; }
    } else {
        warpPressure = ratio > .92 ? warpPressure + 1 : 0;
        if (warpPressure >= 20) { autoEngaged = true; warpRecovery = 0; }
    }

    // Work in the pool's integer twentieths so rounding cannot accumulate.
    auto steps = [](float value) { return static_cast<int>(std::round(value * 20)); };
    if (!o.dynamicResolutionEnabled) {
        dynamic = false;
        pressure = recovery = 0;
        return steps(requested) / 20.0f;
    }
    const int ceiling = (std::min)(steps(requested), o.maxScale ? static_cast<int>(o.maxScale * 20) : 20);
    const int floor = (std::min)(ceiling, o.minScale ? static_cast<int>(std::ceil(o.minScale * 20)) : 17);
    if (!dynamic || !valid || scale < floor || scale > ceiling) {
        scale = !valid ? floor : !dynamic ? ceiling : std::clamp(scale, floor, ceiling);
        pressure = recovery = 0;
        dynamic = true;
    }
    // Require a fresh uninterrupted 60-pair window following any change.
    pressure = valid && ratio > .85 && scale > floor ? pressure + 1 : 0;
    recovery = valid && ratio < .65 && scale < ceiling ? recovery + 1 : 0;
    if (pressure >= 60) { --scale; pressure = 0; }
    if (recovery >= 60) { ++scale; recovery = 0; }
    return scale / 20.0f;
}

void Il2CppStereoRuntimeHost::ResetUpscaler() noexcept {
    currentTargets_ = nullptr;
    for (auto& target : targets_) if (!target.lease) target = {};
#ifdef UGEVR_IL2CPP_SPATIAL_UPSCALER
    if (casDevice_) {
        std::lock_guard lock(spatialPairMutex);
        ResetSpatialUpscaler();
    }
#endif
    casDevice_.Reset();
}

#ifdef UGEVR_IL2CPP_SPATIAL_UPSCALER
bool Il2CppStereoRuntimeHost::Upscale(const Il2CppEyeTextureDesc& native,
    Il2CppStereoSubmission& sub, float sharpness) noexcept {
    using Microsoft::WRL::ComPtr;
    if (!IsSpatialUpscalerCompilerAvailable() || sub.antiAliasing != 1) return false;
    ID3D11Texture2D* source[]{static_cast<ID3D11Texture2D*>(sub.leftNativeTexturePtr),
        static_cast<ID3D11Texture2D*>(sub.rightNativeTexturePtr)};
    D3D11_TEXTURE2D_DESC desc{};
    ComPtr<ID3D11Device> device;
    for (auto* texture : source) {
        if (!texture) return false;
        ComPtr<ID3D11Device> owner;
        texture->GetDevice(&owner);
        // Lease retirement and teardown can run on the owner thread.
        if (!owner || (owner->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED)) return false;
        D3D11_TEXTURE2D_DESC d{};
        texture->GetDesc(&d);
        if (d.Width != static_cast<UINT>(sub.width) || d.Height != static_cast<UINT>(sub.height) ||
            d.SampleDesc.Count != 1 || d.ArraySize != 1 || !(d.BindFlags & D3D11_BIND_SHADER_RESOURCE) ||
            (device && (owner != device || d.Format != desc.Format))) return false;
        device = owner;
        desc = d;
    }
    if (casDevice_ != device) {
        ResetUpscaler();
        casDevice_ = device;
    }
    if (GetSpatialUpscalerStatus() < 0) return false;
    // A resize can leave earlier outputs in quarantine. Only the latest
    // pair stays cached on retirement, regardless of retirement order.
    auto* target = currentTargets_;
    if (!target || target->lease) target = std::find_if(std::begin(targets_), std::end(targets_),
        [](const SubmissionTargets& pair) { return !pair.lease; });
    if (target == std::end(targets_)) return false;
    currentTargets_ = target;

    const CD3D11_TEXTURE2D_DESC output(desc.Format, native.width, native.height, 1, 1,
        D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
    for (auto& texture : target->eyes) {
        D3D11_TEXTURE2D_DESC cached{};
        if (texture) texture->GetDesc(&cached);
        if (cached.Width != output.Width || cached.Height != output.Height || cached.Format != output.Format) {
            texture.Reset();
            if (FAILED(device->CreateTexture2D(&output, nullptr, &texture))) return false;
        }
    }
    const int flags = sub.srgb ? SpatialUpscaleFlagSrcSrgb | SpatialUpscaleFlagDstSrgb : 0;
    // Both slots must be armed before executing either render event.
    std::lock_guard lock(spatialPairMutex);
    if (!StageSpatialUpscale(0, source[0], target->eyes[0].Get(), sharpness, flags) ||
        !StageSpatialUpscale(1, source[1], target->eyes[1].Get(), sharpness, flags)) return false;
    SpatialUpscaleEvent(0);
    SpatialUpscaleEvent(1);
    if (ConsumeSpatialUpscalePairFailure() || GetSpatialUpscalerStatus() != SpatialUpscalerOk) return false;
    target->lease = sub.leaseToken;
    sub.leftNativeTexturePtr = target->eyes[0].Get();
    sub.rightNativeTexturePtr = target->eyes[1].Get();
    // Depth attachments remain at the scaled render extent; never expose mismatched depth dimensions.
    sub.leftNativeDepthBufferPtr = nullptr;
    sub.rightNativeDepthBufferPtr = nullptr;
    sub.width = native.width;
    sub.height = native.height;
    return true;
}
#endif

void Il2CppStereoRuntimeHost::StopVrs() noexcept {
    if (vrsOwner_) {
        VrsApi().shutdown(vrsOwner_);
        vrsOwner_ = 0;
    }
    vrsCallback_ = nullptr;
    vrsDevice_.Reset();
}

void Il2CppStereoRuntimeHost::PrepareEyeEvents(const UgevrIl2CppPerformanceOptionsC& options,
    const Il2CppEyeTextureTarget& target, uint32_t generation, const Il2CppMat4& projection, uint32_t eye,
    UgevrIl2CppEyeEventsC& events) noexcept {
    if (eye >= 2u) return;
    const auto* xy = eye ? options.rightHiddenAreaXY : options.leftHiddenAreaXY;
    const auto count = eye ? options.rightHiddenAreaFloatCount : options.leftHiddenAreaFloatCount;
    const bool hasMesh = xy && count && count <= HiddenAreaMesh::Limit * 2 && count % 6 == 0;
    const auto* api = options.foveatedRendering ? &VrsApi() : nullptr;
    if (!hasMesh && (!api || !api->initialize)) return;
    auto* resource = static_cast<ID3D11Resource*>(target.nativeTexturePtr);
    if (!resource) return;

    // Hidden-area staging is 100% CPU-only; HiddenAreaDepthEvent acquires ID3D11Device
    // from expectedColor strictly on Unity's render thread (safe on single-threaded devices).
    if (hasMesh) {
        auto& mesh = hiddenArea_[eye];
        if (mesh.xy.size() != count || std::memcmp(mesh.xy.data(), xy, count * sizeof(float)) != 0) {
            mesh.Reset();
            if (std::all_of(xy, xy + count, [](float value) { return std::isfinite(value); })) {
                try { mesh.xy.assign(xy, xy + count); }
                catch (...) {}
            }
        }
        const int event = static_cast<int>(eye | (options.reversedZ << 1));
        if (PinModuleForRenderCallbacks() && PrepareHiddenAreaDepthDeferred(resource, mesh, event)) {
            events.hiddenAreaCallback = reinterpret_cast<void*>(&HiddenAreaDepthEvent);
            events.hiddenAreaEvent = event;
        }
    }

    if (!api || !api->initialize) return;
    const auto& m = projection.m;
    if (m[0] <= 0 || m[5] <= 0 || m[11] != -1.0f || m[15] != 0.0f) return;

    // Bind thread-safety proof to the exact (resource pointer, textureGeneration) pair.
    // Any pool resize or steady-state pointer replacement invalidates the prior proof
    // and re-probes on Unity's render thread before any owner-thread D3D11 access.
    auto& safetyCell = d3d11ThreadSafety_[eye];
    if (!safetyCell) return;
    if (probedResource_[eye] != resource || probedGeneration_[eye] != generation) {
        const uint64_t nextToken = ++probeToken_[eye];
        {
            auto& slot = ProbeSlot(eye);
            std::lock_guard lock(slot.mutex);
            if (slot.targetState == safetyCell) {
                slot.resource = nullptr;
                slot.token = 0u;
                slot.targetState.reset();
            }
        }
        safetyCell->store(PackProbeState(nextToken, kProbeUnknown), std::memory_order_release);
        probedResource_[eye] = resource;
        probedGeneration_[eye] = generation;
    }

    const uint64_t expectedToken = probeToken_[eye];
    const uint64_t packed = safetyCell->load(std::memory_order_acquire);
    const uint64_t safety = ((packed >> 2) == expectedToken) ? (packed & kProbeStateMask) : kProbeUnknown;
    if (safety == kProbeSingleThreaded) {
        return;
    }
    if (safety == kProbeUnknown) {
        if (PinModuleForRenderCallbacks()) {
            auto& slot = ProbeSlot(eye);
            std::lock_guard lock(slot.mutex);
            slot.resource = resource;
            slot.token = expectedToken;
            slot.targetState = safetyCell;
            events.vrsCallback = reinterpret_cast<void*>(&Il2CppD3D11ProbeEvent);
            events.vrsCleanupEvent = kIl2CppD3D11ProbeEventBase + static_cast<int>(eye);
        }
        return;
    }

    Microsoft::WRL::ComPtr<ID3D11Device> device;
    resource->GetDevice(&device);
    if (!device) return;
    if (vrsDevice_.Get() != device.Get()) StopVrs();
    if (!vrsDevice_) {
        UgevrNvEvent callback = nullptr;
        const auto status = api->initialize(resource, &vrsOwner_, &callback);
        vrsCallback_ = reinterpret_cast<void*>(callback);
        // Busy can return a cleanup callback from the previous session.
        if (status != 0 || !vrsOwner_ || !callback) {
            if (callback) {
                events.vrsCallback = vrsCallback_;
                events.vrsCleanupEvent = kUgevrNvCleanupEvent;
            }
            StopVrs();
            return;
        }
        vrsDevice_ = device;
    }
    if (!vrsOwner_) return;
    const UgevrNvEye input{
        sizeof(UgevrNvEye), 1, eye, static_cast<uint32_t>(target.width), static_cast<uint32_t>(target.height),
        options.foveatedRendering, 0, std::atan((m[8] - 1) / m[0]), std::atan((m[8] + 1) / m[0]),
        std::atan((m[9] + 1) / m[5]), std::atan((m[9] - 1) / m[5]), 0, 0, 0, 1
    };
    int ticket = 0;
    events.vrsCallback = vrsCallback_;
    events.vrsCleanupEvent = kUgevrNvCleanupEvent;
    if (api->queueEye(vrsOwner_, &input, &ticket) == 0) {
        events.vrsBeginEvent = ticket;
        events.vrsEndEvent = ticket | 1;
        events.vrsRetireEvent = ticket | 2;
    }
}

const char* Il2CppStereoRuntimeHost::StatusName(Il2CppStereoHostStatus status) noexcept {
    switch (status) {
    case Il2CppStereoHostStatus::Ok: return "Ok";
    case Il2CppStereoHostStatus::NotInitialized: return "NotInitialized";
    case Il2CppStereoHostStatus::ShuttingDown: return "ShuttingDown";
    case Il2CppStereoHostStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppStereoHostStatus::InvalidValue: return "InvalidValue";
    case Il2CppStereoHostStatus::MissingCapabilities: return "MissingCapabilities";
    case Il2CppStereoHostStatus::PoolError: return "PoolError";
    case Il2CppStereoHostStatus::QuarantineFull: return "QuarantineFull";
    case Il2CppStereoHostStatus::LeaseCapacityReached: return "LeaseCapacityReached";
    case Il2CppStereoHostStatus::InFlightLeaseActive: return "InFlightLeaseActive";
    case Il2CppStereoHostStatus::NoPrimaryCamera: return "NoPrimaryCamera";
    case Il2CppStereoHostStatus::DestroyedObject: return "DestroyedObject";
    case Il2CppStereoHostStatus::ReadFault: return "ReadFault";
    case Il2CppStereoHostStatus::RenderFailed: return "RenderFailed";
    case Il2CppStereoHostStatus::RollbackFailed: return "RollbackFailed";
    default: return "Unknown";
    }
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::MapPoolStatus(Il2CppEyeTexturePoolStatus st) noexcept {
    switch (st) {
    case Il2CppEyeTexturePoolStatus::Ok: return Il2CppStereoHostStatus::Ok;
    case Il2CppEyeTexturePoolStatus::NotInitialized: return Il2CppStereoHostStatus::NotInitialized;
    case Il2CppEyeTexturePoolStatus::InvalidArgument: return Il2CppStereoHostStatus::InvalidArgument;
    case Il2CppEyeTexturePoolStatus::MissingExport: return Il2CppStereoHostStatus::MissingCapabilities;
    case Il2CppEyeTexturePoolStatus::QuarantineFull: return Il2CppStereoHostStatus::QuarantineFull;
    case Il2CppEyeTexturePoolStatus::LeaseCapacityReached: return Il2CppStereoHostStatus::LeaseCapacityReached;
    case Il2CppEyeTexturePoolStatus::InFlightLeaseActive: return Il2CppStereoHostStatus::InFlightLeaseActive;
    default: return Il2CppStereoHostStatus::PoolError;
    }
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::MapCoordinatorStatus(Il2CppStereoCoordinatorStatus st) noexcept {
    switch (st) {
    case Il2CppStereoCoordinatorStatus::Ok: return Il2CppStereoHostStatus::Ok;
    case Il2CppStereoCoordinatorStatus::NotInitialized: return Il2CppStereoHostStatus::NotInitialized;
    case Il2CppStereoCoordinatorStatus::InvalidArgument: return Il2CppStereoHostStatus::InvalidArgument;
    case Il2CppStereoCoordinatorStatus::InvalidValue: return Il2CppStereoHostStatus::InvalidValue;
    case Il2CppStereoCoordinatorStatus::MissingCapabilities: return Il2CppStereoHostStatus::MissingCapabilities;
    case Il2CppStereoCoordinatorStatus::NoPrimaryCamera: return Il2CppStereoHostStatus::NoPrimaryCamera;
    case Il2CppStereoCoordinatorStatus::DestroyedObject: return Il2CppStereoHostStatus::DestroyedObject;
    case Il2CppStereoCoordinatorStatus::ReadFault: return Il2CppStereoHostStatus::ReadFault;
    case Il2CppStereoCoordinatorStatus::RollbackFailed: return Il2CppStereoHostStatus::RollbackFailed;
    default: return Il2CppStereoHostStatus::RenderFailed;
    }
}

void Il2CppStereoRuntimeHost::RefreshPoolDiagnostics() noexcept {
    diagnostics_.activeLeaseCount = eyePool_.ActiveLeaseCount();
    diagnostics_.quarantinedPairCount = eyePool_.QuarantinedPairCount();
}

Il2CppStereoRuntimeHost::~Il2CppStereoRuntimeHost() noexcept {
    (void)Shutdown();
    // Match the eye pool's last-resort custody on an unretired lease.
    for (auto& target : targets_) {
        if (target.lease) for (auto& eye : target.eyes) (void)eye.Detach();
    }
    for (uint32_t eye = 0u; eye < 2u; ++eye) {
        auto& safetyCell = d3d11ThreadSafety_[eye];
        if (!safetyCell) continue;
        auto& slot = ProbeSlot(eye);
        std::lock_guard lock(slot.mutex);
        if (slot.targetState == safetyCell) {
            slot.resource = nullptr;
            slot.token = 0u;
            slot.targetState.reset();
        }
    }
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    ugevr::Il2CppIcallBridge& icallBridge,
    size_t cameraArrayDataOffset) noexcept {
    if (eyePool_.HasOutstandingLeases()) {
        return Il2CppStereoHostStatus::InFlightLeaseActive;
    }

    if (initialized_ || shuttingDown_) {
        const Il2CppStereoHostStatus shutSt = Shutdown();
        if (shutSt != Il2CppStereoHostStatus::Ok) {
            return shutSt;
        }
    }

    diagnostics_ = {};
    adaptive_ = {};

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppStereoHostStatus::NotInitialized;
    }

    Il2CppBridgeDiagnostics bridgeDiag{};
    if (icallBridge.ReadDiagnostics(&bridgeDiag) != Il2CppOk ||
        bridgeDiag.bound == 0u || bridgeDiag.drained != 0u) {
        return Il2CppStereoHostStatus::NotInitialized;
    }

    const Il2CppRuntimeStatus rtStatus = rtBridge_.Initialize(runtimeApi);
    diagnostics_.hasRenderTextureBridge = (rtStatus == Il2CppRuntimeStatus::Ok);
    diagnostics_.renderTextureAbi = rtBridge_.AbiMode();
    if (rtStatus != Il2CppRuntimeStatus::Ok) {
        rtBridge_.Reset();
        return Il2CppStereoHostStatus::MissingCapabilities;
    }

    const Il2CppEyeTexturePoolStatus poolStatus = eyePool_.Initialize(runtimeApi, rtBridge_);
    diagnostics_.hasEyeTexturePool = (poolStatus == Il2CppEyeTexturePoolStatus::Ok);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) {
        (void)eyePool_.Reset();
        rtBridge_.Reset();
        return MapPoolStatus(poolStatus);
    }

    const Il2CppStereoCoordinatorStatus coordStatus =
        coordinator_.Initialize(runtimeApi, icallBridge, cameraArrayDataOffset);
    diagnostics_.hasStereoCoordinator = (coordStatus == Il2CppStereoCoordinatorStatus::Ok);
    if (coordStatus != Il2CppStereoCoordinatorStatus::Ok) {
        coordinator_.Reset();
        (void)eyePool_.Reset();
        rtBridge_.Reset();
        return MapCoordinatorStatus(coordStatus);
    }

    for (uint32_t eye = 0u; eye < 2u; ++eye) {
        if (!d3d11ThreadSafety_[eye]) {
            try { d3d11ThreadSafety_[eye] = std::make_shared<std::atomic<uint64_t>>(0u); }
            catch (...) { d3d11ThreadSafety_[eye].reset(); }
        }
        if (d3d11ThreadSafety_[eye]) {
            d3d11ThreadSafety_[eye]->store(0u, std::memory_order_release);
        }
        probedResource_[eye] = nullptr;
        probedGeneration_[eye] = 0u;
    }

    initialized_ = true;
    shuttingDown_ = false;
    diagnostics_.initialized = true;
    diagnostics_.shuttingDown = false;
    RefreshPoolDiagnostics();
    return Il2CppStereoHostStatus::Ok;
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::RenderStereoFrame(
    const Il2CppStereoHostFrameDesc& frameDesc,
    Il2CppStereoSubmission* outSubmission,
    const UgevrIl2CppPerformanceOptionsC* performance) noexcept {
    using Status = Il2CppStereoHostStatus;
    if (!outSubmission) return Status::InvalidArgument;
    *outSubmission = {};
    if (!initialized_) return outSubmission->status;
    if (shuttingDown_) {
        ++diagnostics_.rejectedWhileShuttingDown;
        return outSubmission->status = Status::ShuttingDown;
    }
    auto options = performance ? *performance : UgevrIl2CppPerformanceOptionsC{};
    if (performance) performance = &options;
    UgevrIl2CppPerformanceExtensionC ext{};
    if (options.foveatedRendering & UGEVR_IL2CPP_PERFORMANCE_EXTENDED) {
        const auto* input = static_cast<const UgevrIl2CppPerformanceExtensionC*>(options.scheduleUser);
        if ((options.foveatedRendering & ~UGEVR_IL2CPP_PERFORMANCE_EXTENDED) > 3 ||
            !input || input->structSize != sizeof(ext) || input->abiVersion != UGEVR_IL2CPP_STEREO_ABI_VERSION)
            return outSubmission->status = Status::InvalidArgument;
        ext = *input;
        options.scheduleUser = ext.scheduleUser;
        options.foveatedRendering &= ~UGEVR_IL2CPP_PERFORMANCE_EXTENDED;
        if (ext.result) {
            *ext.result = {};
            ext.result->d3d12VrsStatus = UGEVR_VRS_NOT_ACTIVE;
        }
    }

    ++diagnostics_.framesAttempted;
    auto finish = [&](Status status) noexcept {
        if (status == Status::Ok) ++diagnostics_.framesSucceeded;
        else ++diagnostics_.framesFailed;
        RefreshPoolDiagnostics();
        return outSubmission->status = status;
    };

    // Preflight the same request the coordinator will consume before disturbing the pool.
    Il2CppStereoFrameRequest request{};
    request.leftEye = { nullptr, frameDesc.leftWorldToCameraMatrix, frameDesc.leftProjectionMatrix, false };
    request.rightEye = { nullptr, frameDesc.rightWorldToCameraMatrix, frameDesc.rightProjectionMatrix, false };
    request.viewMatrixRestoreMode = frameDesc.viewMatrixRestoreMode;
    request.projectionMatrixRestoreMode = frameDesc.projectionMatrixRestoreMode;
    request.overrideCamera = frameDesc.overrideCamera;
    request.lookupRigRoot = frameDesc.lookupRigRoot;
    request.rigRootName = frameDesc.rigRootName;
    request.rigRootCaseInsensitive = frameDesc.rigRootCaseInsensitive;
    request.maxRigRootAscent = frameDesc.maxRigRootAscent;
    request.forceRediscover = frameDesc.forceRediscover;

    const float requested = performance ? options.eyeScale : 1.0f;
    auto validScale = [](float value) { return value >= .5f && value <= 1.0f; };
    if (!request.HasValidRestoreModes() || !validScale(requested) ||
        (ext.minScale && !validScale(ext.minScale)) || (ext.maxScale && !validScale(ext.maxScale)) ||
        (ext.maxScale && ext.minScale > ext.maxScale) || ext.upscalerMode > UgevrIl2CppUpscaler_Cas ||
        ext.dynamicResolutionEnabled > 1 || ext.spaceWarpEnabled > 2 || ext.d3d12VrsEnabled > 1 ||
        (options.d3d11 && ext.d3d12VrsEnabled))
        return finish(Status::InvalidArgument);
    auto next = adaptive_;
    float scale = next.Update(ext, requested);
    auto desc = frameDesc.eyeTextureDesc;
    if (!Il2CppEyeTexturePool::ApplyScale(desc, scale)) return finish(Status::InvalidArgument);
    if (!request.HasFiniteMatrices()) return finish(Status::InvalidValue);
    if (performance && (performance->foveatedRendering > 3 || performance->d3d11 > 1 || performance->reversedZ > 1))
        return finish(Status::InvalidArgument);
    const bool useEvents = performance && performance->d3d11 && performance->scheduleEye;
    if (!useEvents || !performance->foveatedRendering) StopVrs();

    // A size/format change quarantines the old pair. Reusing it would overwrite a live GPU lease.
    if (eyePool_.HasActivePair() && eyePool_.ActiveLeaseCount() && eyePool_.ActiveDesc() == desc) {
        ++diagnostics_.rejectedWhilePairLeased;
        return finish(Status::InFlightLeaseActive);
    }

    Il2CppEyeTexturePair pair{};
    auto& poolStatus = outSubmission->poolStatus;
    bool scaled = desc != frameDesc.eyeTextureDesc;
    poolStatus = eyePool_.AcquirePair(desc, &pair, scaled);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok && scaled && ext.dynamicResolutionEnabled) {
        // Scaled-pool budget exceeded or scaled allocation rejected: fall back cleanly to native extent.
        desc = frameDesc.eyeTextureDesc;
        scaled = false;
        scale = 1.0f;
        next.scale = 20;
        next.pressure = 0;
        next.recovery = 0;
        if (eyePool_.HasActivePair() && eyePool_.ActiveLeaseCount() && eyePool_.ActiveDesc() == desc) {
            ++diagnostics_.rejectedWhilePairLeased;
            return finish(Status::InFlightLeaseActive);
        }
        poolStatus = eyePool_.AcquirePair(desc, &pair, false);
    }
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) return finish(MapPoolStatus(poolStatus));

    uint64_t leaseToken = 0;
    poolStatus = eyePool_.AcquireLease(pair.generation, &leaseToken);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) return finish(MapPoolStatus(poolStatus));
    if (!leaseToken) return finish(Status::PoolError);
    PrepareVrs12(ext, options.foveatedRendering);

    struct LeasedTargets final : Il2CppStereoTargets {
        const Il2CppEyeTexturePool& pool;
        uint32_t generation;
        LeasedTargets(const Il2CppEyeTexturePool& pool, uint32_t generation) noexcept
            : pool(pool), generation(generation) {}
        bool Current() const noexcept override { return pool.IsCurrent(generation); }
    } targets(eyePool_, pair.generation);
    request.targets = &targets;
    request.leftEye.renderTexture = pair.left.managedObject;
    request.rightEye.renderTexture = pair.right.managedObject;
    struct EyeScope {
        Il2CppStereoRuntimeHost& host;
        const UgevrIl2CppPerformanceOptionsC* options;
        const Il2CppEyeTexturePair& pair;
        const Il2CppStereoHostFrameDesc& frame;
        const UgevrIl2CppPerformanceExtensionC& ext;
        const Il2CppEyeTextureDesc& desc;
        uintptr_t ticket = 0;
        UgevrIl2CppEyeEventsC events{};
    } scope{*this, performance, pair, frameDesc, ext, desc};
    // A CPU-only callback can composite the HUD while the eye is still
    // bound. Keep D3D11 preparation strictly behind the explicit opt-in.
    if (performance && (performance->scheduleEye || (vrs12Callback_ && ext.scheduleVrs))) {
        request.eyeHookUser = &scope;
        request.eyeHook = [](void* user, Il2CppObject* camera, uint32_t eye, bool after) noexcept {
            auto& scope = *static_cast<EyeScope*>(user);
            const auto& options = *scope.options;
            if (!after && options.d3d11) {
                scope.events = {};
                scope.host.PrepareEyeEvents(options, eye ? scope.pair.right : scope.pair.left,
                    scope.pair.generation,
                    eye ? scope.frame.rightProjectionMatrix : scope.frame.leftProjectionMatrix, eye, scope.events);
            }
            if (scope.host.vrs12Callback_ && scope.ext.scheduleVrs) {
                if (!after) scope.ticket = scope.host.QueueVrs12(eye, scope.desc,
                    eye ? scope.frame.rightProjectionMatrix : scope.frame.leftProjectionMatrix);
                if (scope.ticket) reinterpret_cast<UgevrIl2CppScheduleVrsFn>(scope.ext.scheduleVrs)(
                    options.scheduleUser, camera, eye, after, reinterpret_cast<void*>(scope.host.vrs12Callback_),
                    scope.host.vrs12Binding_.eventId, scope.ticket);
            }
            if (options.scheduleEye && (!options.d3d11 || scope.events.hiddenAreaCallback || scope.events.vrsCallback)) {
                reinterpret_cast<UgevrIl2CppScheduleEyeFn>(options.scheduleEye)(
                    options.scheduleUser, camera, eye, after ? 1u : 0u, &scope.events);
            }
        };
    }
    auto& report = outSubmission->coordinatorReport;
    auto status = MapCoordinatorStatus(coordinator_.ExecuteFrame(request, &report));
    if (status == Status::Ok && !report.BothEyesRendered()) status = Status::RenderFailed;

    // Even a failed first Camera.Render may queue GPU work. Publish exactly the
    // same retirement information as success once either render was attempted.
    if (status != Status::Ok) {
        if (!report.leftEye.renderAttempted && !report.rightEye.renderAttempted) {
            (void)eyePool_.ReleaseLease(leaseToken);
            ++diagnostics_.autoReleasedFailedLeases;
            return finish(status);
        }
        ++diagnostics_.retainedPartialFailureLeases;
    }

    outSubmission->leaseToken = leaseToken;
    outSubmission->textureGeneration = pair.generation;
    outSubmission->hasValidLease = true;
    outSubmission->leaseRetained = true;
    outSubmission->reallocatedTextures = pair.reallocatedThisCall;
    outSubmission->leftNativeTexturePtr = pair.left.nativeTexturePtr;
    outSubmission->rightNativeTexturePtr = pair.right.nativeTexturePtr;
    outSubmission->leftNativeDepthBufferPtr = pair.left.nativeDepthBufferPtr;
    outSubmission->rightNativeDepthBufferPtr = pair.right.nativeDepthBufferPtr;
    outSubmission->width = pair.left.width;
    outSubmission->height = pair.left.height;
    outSubmission->graphicsFormat = pair.left.graphicsFormat;
    outSubmission->antiAliasing = pair.left.antiAliasing;
    outSubmission->srgb = pair.left.srgb;

    if (status != Status::Ok) return finish(status);
    auto& sub = *outSubmission;
    auto& d = diagnostics_;
    if (next.dynamic && adaptive_.dynamic) {
        if (next.scale < adaptive_.scale) ++d.stepDowns;
        if (next.scale > adaptive_.scale) ++d.stepUps;
    }
    adaptive_ = next;
    d.currentScale = scale;
    d.casActive = false;
#ifdef UGEVR_IL2CPP_SPATIAL_UPSCALER
    if (scaled && scale < .999f && options.d3d11 && ext.runGraphics &&
        ext.upscalerMode != UgevrIl2CppUpscaler_Bilinear) {
        struct Job {
            Il2CppStereoRuntimeHost& host;
            const Il2CppEyeTextureDesc& native;
            Il2CppStereoSubmission& sub;
            float sharpness;
        } job{*this, frameDesc.eyeTextureDesc, sub,
            ext.overrideSharpness || ext.casSharpness ? ext.casSharpness : .6f};
        reinterpret_cast<UgevrIl2CppRunGraphicsFn>(ext.runGraphics)(options.scheduleUser, [](void* data) {
            auto& j = *static_cast<Job*>(data);
            j.host.diagnostics_.casActive = j.host.Upscale(j.native, j.sub, j.sharpness);
        }, &job);
    } else if (casDevice_) ResetUpscaler();
#endif
    d.casBypassed = !d.casActive;
    sub.reversedZ = options.reversedZ != 0;
    sub.spaceWarpEnabled = ext.spaceWarpEnabled != 0;
    if (sub.spaceWarpEnabled && !scaled && ext.motionWidth == static_cast<uint32_t>(sub.width) &&
        ext.motionHeight == static_cast<uint32_t>(sub.height)) {
        sub.leftMotionTexturePtr = ext.leftMotionTexturePtr;
        sub.rightMotionTexturePtr = ext.rightMotionTexturePtr;
    }
    const bool warpRequested = adaptive_.autoEngaged || ext.spaceWarpEnabled == 2;
    sub.spaceWarpActive = d.spaceWarpActive = warpRequested && sub.HasWarpInputs();
    if (adaptive_.autoEngaged && !sub.spaceWarpActive) {
        adaptive_.autoEngaged = false;
        adaptive_.warpPressure = adaptive_.warpRecovery = 0;
    }
    if (ext.result) {
        *ext.result = {scale, d.casActive, d.casBypassed, d.spaceWarpActive, d.d3d12VrsStatus,
            d.d3d12VrsTier2, d.stepDowns, d.stepUps, sub.leftMotionTexturePtr, sub.rightMotionTexturePtr};
    }

    return finish(status);
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::RetireFrameLease(uint64_t leaseToken) noexcept {
    if (!initialized_) {
        return Il2CppStereoHostStatus::NotInitialized;
    }
    const Il2CppEyeTexturePoolStatus st = eyePool_.ReleaseLease(leaseToken);
    RefreshPoolDiagnostics();
    if (st != Il2CppEyeTexturePoolStatus::Ok) {
        return MapPoolStatus(st);
    }
    for (auto& target : targets_) {
        if (target.lease != leaseToken) continue;
        target.lease = 0;
        if (&target != currentTargets_) target = {};
        break;
    }
    ++diagnostics_.retiredLeases;
    return Il2CppStereoHostStatus::Ok;
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::Shutdown() noexcept {
    if (!initialized_ && !shuttingDown_) {
        return Il2CppStereoHostStatus::Ok;
    }

    // Quiesce all new RenderStereoFrame() calls immediately.
    shuttingDown_ = true;
    diagnostics_.shuttingDown = true;

    // Release any unleased active eye pair immediately, or move a leased active pair to quarantine.
    const Il2CppEyeTexturePoolStatus releaseSt = eyePool_.ReleasePair();
    RefreshPoolDiagnostics();
    if (releaseSt != Il2CppEyeTexturePoolStatus::Ok &&
        releaseSt != Il2CppEyeTexturePoolStatus::DeferredInFlight &&
        releaseSt != Il2CppEyeTexturePoolStatus::QuarantineFull) {
        return MapPoolStatus(releaseSt);
    }

    // Refuse premature teardown while any active or quarantined GPU lease remains unretired,
    // keeping cached VRS and hidden-area GPU resources intact until all leases drain.
    if (eyePool_.HasOutstandingLeases()) {
        return Il2CppStereoHostStatus::InFlightLeaseActive;
    }

    if (!StopVrs12()) return Il2CppStereoHostStatus::InFlightLeaseActive;
    ResetUpscaler();
    for (uint32_t eye = 0u; eye < 2u; ++eye) {
        auto& safetyCell = d3d11ThreadSafety_[eye];
        {
            auto& slot = ProbeSlot(eye);
            std::lock_guard lock(slot.mutex);
            if (safetyCell && slot.targetState == safetyCell) {
                slot.resource = nullptr;
                slot.token = 0u;
                slot.targetState.reset();
            }
        }
        if (safetyCell) {
            (void)safetyCell->exchange(0u, std::memory_order_acq_rel);
        }
        probedResource_[eye] = nullptr;
        probedGeneration_[eye] = 0u;
    }
    // vrsDevice_ is only ever populated after a live render-thread multithreaded
    // probe on that exact device. ResetHiddenAreaDepth() checks pipeline.singleThreaded
    // recorded on the render thread for the actual cached device before releasing COM.
    if (vrsDevice_) {
        StopVrs();
    }
    ResetHiddenAreaDepth();
    for (auto& mesh : hiddenArea_) mesh = {};

    coordinator_.Reset();
    const Il2CppEyeTexturePoolStatus poolResetSt = eyePool_.Reset();
    if (poolResetSt != Il2CppEyeTexturePoolStatus::Ok) {
        RefreshPoolDiagnostics();
        return MapPoolStatus(poolResetSt);
    }
    rtBridge_.Reset();

    initialized_ = false;
    shuttingDown_ = false;
    diagnostics_.initialized = false;
    diagnostics_.shuttingDown = false;
    RefreshPoolDiagnostics();
    return Il2CppStereoHostStatus::Ok;
}

} // namespace ugevr::il2cpp

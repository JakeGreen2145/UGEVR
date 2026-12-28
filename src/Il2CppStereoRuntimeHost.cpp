#include "Il2CppStereoRuntimeHost.h"
#include "D3D11HiddenAreaDepth.h"
#include "D3D11NvapiVrsAbi.h"
#include <algorithm>
#include <mutex>

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace ugevr::il2cpp {
namespace {

constexpr int kProbeUnknown = 0;
constexpr int kProbeSingleThreaded = 1;
constexpr int kProbeMultiThreaded = 2;
constexpr int kIl2CppD3D11ProbeEventId = 0x55474550;

struct D3D11RenderThreadProbe {
    std::mutex mutex;
    ID3D11Resource* resource = nullptr;
    std::atomic<int>* targetState = nullptr;
};

D3D11RenderThreadProbe& ProbeSlot() noexcept {
    static D3D11RenderThreadProbe slot;
    return slot;
}

void __stdcall Il2CppD3D11ProbeEvent(int eventId) noexcept {
    if (eventId != kIl2CppD3D11ProbeEventId) return;
    ID3D11Resource* resource = nullptr;
    std::atomic<int>* targetState = nullptr;
    {
        auto& slot = ProbeSlot();
        std::lock_guard lock(slot.mutex);
        resource = slot.resource;
        targetState = slot.targetState;
        slot.resource = nullptr;
        slot.targetState = nullptr;
    }
    if (!resource || !targetState) return;
    // Runs strictly on Unity's graphics/render thread: safe even when the device
    // was created with D3D11_CREATE_DEVICE_SINGLETHREADED.
    Microsoft::WRL::ComPtr<ID3D11Device> device;
    resource->GetDevice(&device);
    if (!device) return;
    const bool singleThreaded = (device->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED) != 0;
    device.Reset();
    targetState->store(singleThreaded ? kProbeSingleThreaded : kProbeMultiThreaded, std::memory_order_release);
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

const Nvapi& VrsApi() noexcept {
    static const Nvapi api = []() noexcept -> Nvapi {
        wchar_t path[MAX_PATH]{};
        const auto length = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), path, MAX_PATH);
        if (!length || length >= MAX_PATH) return {};
        auto* name = wcsrchr(path, L'\\');
        if (!name || wcscpy_s(name + 1, MAX_PATH - (name + 1 - path), L"UgevrD3D11NvapiVrs.dll")) return {};
        const auto module = LoadLibraryExW(path, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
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

} // namespace

void Il2CppStereoRuntimeHost::StopVrs() noexcept {
    if (vrsOwner_) {
        VrsApi().shutdown(vrsOwner_);
        vrsOwner_ = 0;
    }
    vrsCallback_ = nullptr;
    vrsDevice_.Reset();
}

void Il2CppStereoRuntimeHost::PrepareEyeEvents(const UgevrIl2CppPerformanceOptionsC& options,
    const Il2CppEyeTextureTarget& target, const Il2CppMat4& projection, uint32_t eye,
    UgevrIl2CppEyeEventsC& events) noexcept {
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

    // Never call ID3D11Resource::GetDevice or UgevrNv_Initialize on the Unity owner thread
    // until Unity's render thread has confirmed the device is NOT D3D11_CREATE_DEVICE_SINGLETHREADED.
    const int safety = d3d11ThreadSafety_.load(std::memory_order_acquire);
    if (safety == kProbeSingleThreaded) return;
    if (safety == kProbeUnknown) {
        if (PinModuleForRenderCallbacks()) {
            auto& slot = ProbeSlot();
            std::lock_guard lock(slot.mutex);
            slot.resource = resource;
            slot.targetState = &d3d11ThreadSafety_;
            events.vrsCallback = reinterpret_cast<void*>(&Il2CppD3D11ProbeEvent);
            events.vrsCleanupEvent = kIl2CppD3D11ProbeEventId;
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
        if (status != 0 && callback) {
            events.vrsCallback = vrsCallback_;
            events.vrsCleanupEvent = kUgevrNvCleanupEvent;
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
    const auto options = performance ? *performance : UgevrIl2CppPerformanceOptionsC{};
    if (performance) performance = &options;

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

    auto desc = frameDesc.eyeTextureDesc;
    if (!request.HasValidRestoreModes() ||
        !Il2CppEyeTexturePool::ApplyScale(desc, performance ? performance->eyeScale : 1.0f))
        return finish(Status::InvalidArgument);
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
    const bool scaled = desc != frameDesc.eyeTextureDesc;
    poolStatus = eyePool_.AcquirePair(desc, &pair, scaled);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) return finish(MapPoolStatus(poolStatus));

    uint64_t leaseToken = 0;
    poolStatus = eyePool_.AcquireLease(pair.generation, &leaseToken);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) return finish(MapPoolStatus(poolStatus));
    if (!leaseToken) return finish(Status::PoolError);

    request.leftEye.renderTexture = pair.left.managedObject;
    request.rightEye.renderTexture = pair.right.managedObject;
    struct EyeScope {
        Il2CppStereoRuntimeHost& host;
        const UgevrIl2CppPerformanceOptionsC* options;
        const Il2CppEyeTexturePair& pair;
        const Il2CppStereoHostFrameDesc& frame;
        UgevrIl2CppEyeEventsC events{};
    } scope{*this, performance, pair, frameDesc};
    if (useEvents) {
        request.eyeHookUser = &scope;
        request.eyeHook = [](void* user, Il2CppObject* camera, uint32_t eye, bool after) noexcept {
            auto& scope = *static_cast<EyeScope*>(user);
            const auto& options = *scope.options;
            if (!after) {
                scope.events = {};
                scope.host.PrepareEyeEvents(options, eye ? scope.pair.right : scope.pair.left,
                    eye ? scope.frame.rightProjectionMatrix : scope.frame.leftProjectionMatrix, eye, scope.events);
            }
            if (scope.events.hiddenAreaCallback || scope.events.vrsCallback) {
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

    {
        auto& slot = ProbeSlot();
        std::lock_guard lock(slot.mutex);
        if (slot.targetState == &d3d11ThreadSafety_) {
            slot.resource = nullptr;
            slot.targetState = nullptr;
        }
    }
    const int safety = d3d11ThreadSafety_.exchange(kProbeUnknown, std::memory_order_acq_rel);
    if (safety == kProbeMultiThreaded) {
        StopVrs();
        ResetHiddenAreaDepth();
    } else {
        ClearStagedHiddenAreaDepth();
    }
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

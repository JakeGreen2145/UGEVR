#define UGEVR_BUILD_VRS_ABI
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include "D3D12FoveatedVrsAbi.h"
#include "D3D12FoveatedVrsBridge.h"
#include <algorithm>
#include <limits>
#include <new>

namespace {

// Zero static constructors and zero static destructors: if the DLL is unloaded
// while SRIs are still in flight (e.g. after UgevrVrs_Shutdown refused), no
// destructor runs to release GPU-referenced resources prematurely.
SRWLOCK gVrsAbiLock = SRWLOCK_INIT;
ugevr::vrs::D3D12FoveatedVrsBridge* gVrsBridge = nullptr;
ID3D12Device* gVrsDevice{}; // Borrowed from the bridge's uploader.
bool gOverride{};

class SrwLockGuard final {
public:
    explicit SrwLockGuard(SRWLOCK& lock) noexcept : lock_(lock) {
        AcquireSRWLockExclusive(&lock_);
    }
    ~SrwLockGuard() noexcept {
        ReleaseSRWLockExclusive(&lock_);
    }
    SrwLockGuard(const SrwLockGuard&) = delete;
    SrwLockGuard& operator=(const SrwLockGuard&) = delete;

private:
    SRWLOCK& lock_;
};

class SrwSharedLockGuard final {
public:
    explicit SrwSharedLockGuard(SRWLOCK& lock) noexcept : lock_(lock) {
        AcquireSRWLockShared(&lock_);
    }
    ~SrwSharedLockGuard() noexcept {
        ReleaseSRWLockShared(&lock_);
    }
    SrwSharedLockGuard(const SrwSharedLockGuard&) = delete;
    SrwSharedLockGuard& operator=(const SrwSharedLockGuard&) = delete;

private:
    SRWLOCK& lock_;
};

bool TryDecodePreset(uint32_t raw, ugevr::vrs::FoveationPreset& out) noexcept {
    switch (raw) {
        case 0u: out = ugevr::vrs::FoveationPreset::Off; return true;
        case 1u: out = ugevr::vrs::FoveationPreset::Conservative; return true;
        case 2u: out = ugevr::vrs::FoveationPreset::Balanced; return true;
        case 3u: out = ugevr::vrs::FoveationPreset::Performance; return true;
        default: return false;
    }
}

bool TryDecodePassKind(uint32_t raw, ugevr::depth::CapturePassKind& out) noexcept {
    switch (raw) {
        case 0u: out = ugevr::depth::CapturePassKind::Unknown; return true;
        case 1u: out = ugevr::depth::CapturePassKind::ShadowMap; return true;
        case 2u: out = ugevr::depth::CapturePassKind::SceneOpaque; return true;
        case 3u: out = ugevr::depth::CapturePassKind::MotionVector; return true;
        case 4u: out = ugevr::depth::CapturePassKind::PostProcess; return true;
        case 5u: out = ugevr::depth::CapturePassKind::UiOverlay; return true;
        default: return false;
    }
}

using namespace ugevr::vrs;
using Microsoft::WRL::ComPtr;
using Hook = D3D12VrsCommandHook;

struct SceneSession {
    UgevrVrsUnityBinding binding{};
    ComPtr<ID3D12Fence> fence;
    struct Ticket {
        uintptr_t token{};
        UgevrVrsSceneEye eye{};
    } tickets[32]{};
    struct Image {
        ComPtr<ID3D12CommandAllocator> allocator;
        ComPtr<ID3D12GraphicsCommandList> upload;
        uint32_t width{}, height{};
        uint64_t uploaded{}, retireFenceValue{};
        bool awaitingRestore{};

        bool DrawPending(uint64_t done) const noexcept {
            return awaitingRestore || (retireFenceValue && (done == UINT64_MAX || done < retireFenceValue));
        }
    } images[2]{};
    uintptr_t armed{};
    uint32_t activeEye{};
    bool stopping{}, uncertain{};

    void Restore() noexcept {
        if (!armed || !Hook::Restore(armed)) return;
        armed = 0;
        // Close may already have cleared some lists. Sample only here, on
        // the render thread after the last unbind, even when stopping. A
        // mid-pass flush can have completed the prediction made at Begin.
        const auto done = fence->GetCompletedValue();
        const auto next = binding.frame(gVrsDevice, fence.Get(), nullptr);
        auto& image = images[activeEye];
        if (next == UINT64_MAX || next <= done) { uncertain = true; return; }
        image.retireFenceValue = (std::max)(image.retireFenceValue, next);
        image.awaitingRestore = false;
    }

    void Begin(const Ticket& ticket) noexcept {
        if (armed) { Restore(); return; }
        const auto& eye = ticket.eye;
        auto& image = images[eye.eye];
        auto* device = gVrsDevice;
        const auto done = fence->GetCompletedValue();
        if (done == UINT64_MAX || done < image.uploaded || uncertain) return;
        const auto next = binding.frame(device, fence.Get(), nullptr);
        if (next <= done || next == UINT64_MAX || next < image.retireFenceValue) return;
        // ExecuteCommandList can return a later value than the prediction
        // passed to PrepareEye. Keep staging for both eyes until then.
        if (done >= images[eye.eye ^ 1u].uploaded) gVrsBridge->RetireCompleted(done);
        if (image.width != eye.width || image.height != eye.height) {
            // Submit once per extent. Never mutate an image referenced by
            // another frame, or bind one before its upload fence has passed.
            if (image.DrawPending(done) || gVrsBridge->InFlightResourceCount() >= 64) return;
            image = {};
            constexpr auto direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
            if (FAILED(device->CreateCommandAllocator(direct, IID_PPV_ARGS(&image.allocator))) ||
                FAILED(device->CreateCommandList(0, direct, image.allocator.Get(), nullptr,
                    IID_PPV_ARGS(&image.upload)))) return;
            const XrFovf fov{eye.left, eye.right, eye.up, eye.down};
            if (!gVrsBridge->PrepareEye(image.upload.Get(), eye.eye, eye.width, eye.height, fov, {}, next) ||
                FAILED(image.upload->Close())) {
                gVrsBridge->DiscardPendingEyeUpload(eye.eye);
                return;
            }
            image.uploaded = binding.frame(device, fence.Get(), image.upload.Get());
            if (image.uploaded < next || image.uploaded == UINT64_MAX) { uncertain = true; return; }
            image.width = eye.width;
            image.height = eye.height;
            return;
        }
        if (Hook::Arm(ticket.token, eye.width, eye.height, gVrsBridge->PreparedSri(eye.eye))) {
            armed = ticket.token;
            activeEye = eye.eye;
            image.retireFenceValue = next;
            image.awaitingRestore = true;
        }
    }

    bool Shutdown() noexcept {
        stopping = true;
        if (armed || uncertain) return false;
        const auto done = fence->GetCompletedValue();
        if (done == UINT64_MAX) return false;
        for (const auto& image : images)
            if (done < image.uploaded || image.DrawPending(done)) return false;
        return gVrsBridge->RetireCompleted(done) == 0 && Hook::Uninstall();
    }
};

SceneSession* scene{};
uintptr_t lastToken{};

void __stdcall RenderScene(int32_t id, void* data) {
    SrwLockGuard lock(gVrsAbiLock);
    if (!scene || id != scene->binding.eventId) return;
    const auto value = reinterpret_cast<uintptr_t>(data);
    const auto token = value & ~uintptr_t{3};
    const auto op = value & 3;
    auto& slot = scene->tickets[(token >> 2) % std::size(scene->tickets)];
    if (!token || op == 3) return;
    // An off-thread end can invalidate the ticket for new draws while
    // its matching render-thread restore is still outstanding.
    if (op && scene->armed == token) scene->Restore();
    if (slot.token != token) return;
    if (!op && !scene->stopping) scene->Begin(slot);
    if (op == 2) slot = {};
}

} // namespace

int32_t ugevr::vrs::EnableSceneHook(const UgevrVrsUnityBinding* binding, UgevrVrsEvent* callback,
                                    const VrsCommandSink* sink) noexcept {
    if (!callback) return UGEVR_VRS_INVALID_ARGUMENT;
    *callback = nullptr;
    if (!binding || !binding->frame || !binding->fence || binding->eventId < 0) return UGEVR_VRS_INVALID_ARGUMENT;
    SrwLockGuard lock(gVrsAbiLock);
    if (!gVrsBridge || !gVrsBridge->IsActive() || (!sink && gOverride)) return UGEVR_VRS_NOT_ACTIVE;
    if (scene || gVrsBridge->InFlightResourceCount()) return UGEVR_VRS_IN_FLIGHT_WORK;
    auto* fence = static_cast<ID3D12Fence*>(binding->fence);
    ComPtr<ID3D12Device> owner;
    if (FAILED(fence->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != gVrsDevice ||
        fence->GetCompletedValue() == UINT64_MAX) return UGEVR_VRS_INVALID_ARGUMENT;
    auto* session = new (std::nothrow) SceneSession;
    if (!session) return UGEVR_VRS_INTERNAL_ERROR;
    const auto result = Hook::Install(gVrsDevice, sink);
    if (result != Hook::Result::Ready) {
        delete session;
        if (result == Hook::Result::Unsupported) return UGEVR_VRS_NOT_ACTIVE;
        return result == Hook::Result::NoList5 ? UGEVR_VRS_COMMAND_LIST5_UNSUPPORTED : UGEVR_VRS_HOOK_FAILED;
    }
    session->binding = *binding;
    session->fence = fence;
    scene = session;
    *callback = RenderScene;
    return UGEVR_VRS_OK;
}

int32_t __cdecl UgevrVrs_EnableSceneHook(const UgevrVrsUnityBinding* binding, UgevrVrsEvent* callback) noexcept {
    return ugevr::vrs::EnableSceneHook(binding, callback, nullptr);
}

uintptr_t __cdecl UgevrVrs_QueueSceneEye(const UgevrVrsSceneEye* eye) noexcept {
    SrwLockGuard lock(gVrsAbiLock);
    if (!scene || scene->stopping || scene->uncertain || !eye || eye->eye > 1 || !eye->width || !eye->height ||
        eye->width > kMaxRenderTargetDimension || eye->height > kMaxRenderTargetDimension ||
        eye->preset != static_cast<uint32_t>(gVrsBridge->Status().preset) || lastToken > UINTPTR_MAX - 7) return 0;
    const auto token = lastToken + 4;
    auto& slot = scene->tickets[(token >> 2) % std::size(scene->tickets)];
    if (slot.token) return 0;
    lastToken = token;
    slot = {token, *eye};
    return token;
}

extern "C" __declspec(dllexport) uint32_t __cdecl UgevrVrs_GetAbiVersion() noexcept {
    return UGEVR_VRS_ABI_VERSION;
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_Initialize(
    void* d3d12Device,
    const UgevrVrsInitConfigAbi* config) noexcept {
    if (!config) return UGEVR_VRS_INVALID_ARGUMENT;
    if (config->structSize != sizeof(UgevrVrsInitConfigAbi)) return UGEVR_VRS_STRUCT_SIZE_MISMATCH;
    if (config->abiVersion != UGEVR_VRS_ABI_VERSION) return UGEVR_VRS_UNSUPPORTED_VERSION;

    ugevr::vrs::FoveationPreset preset = ugevr::vrs::FoveationPreset::Off;
    if (!TryDecodePreset(config->preset, preset)) {
        return UGEVR_VRS_INVALID_ARGUMENT;
    }

    try {
        SrwLockGuard lock(gVrsAbiLock);
        if (scene || (gVrsBridge && gVrsBridge->InFlightResourceCount() > 0)) {
            return UGEVR_VRS_IN_FLIGHT_WORK;
        }

        if (preset == ugevr::vrs::FoveationPreset::Off) {
            if (gVrsBridge) {
                gVrsBridge->Reset();
                delete gVrsBridge;
                gVrsBridge = nullptr;
            }
            return UGEVR_VRS_OK;
        }

        if (!d3d12Device) {
            return UGEVR_VRS_INVALID_ARGUMENT;
        }

        ugevr::vrs::D3D12VrsCapabilities overrideCaps{};
        const ugevr::vrs::D3D12VrsCapabilities* overridePtr = nullptr;
        if (config->useCapabilitiesOverride != 0u) {
            overrideCaps.tier = config->overrideTier2Supported != 0u
                ? D3D12_VARIABLE_SHADING_RATE_TIER_2
                : D3D12_VARIABLE_SHADING_RATE_TIER_NOT_SUPPORTED;
            overrideCaps.tier2Supported = config->overrideTier2Supported != 0u;
            overrideCaps.additionalShadingRatesSupported = config->overrideAdditionalRatesSupported != 0u;
            overrideCaps.tileSize = config->overrideTileSize;
            overridePtr = &overrideCaps;
        }

        auto* bridge = new (std::nothrow) ugevr::vrs::D3D12FoveatedVrsBridge(
            static_cast<ID3D12Device*>(d3d12Device),
            preset,
            overridePtr);
        if (!bridge) {
            return UGEVR_VRS_INTERNAL_ERROR;
        }

        ugevr::vrs::EyeGazeNegotiationResult gazeNeg{};
        gazeNeg.extensionAdvertised = config->eyeGazeExtensionAdvertised != 0u;
        gazeNeg.systemSupported = config->eyeGazeSystemSupported != 0u;
        gazeNeg.active = (config->eyeGazeActive != 0u) && gazeNeg.extensionAdvertised && gazeNeg.systemSupported;
        bridge->SetEyeGazeNegotiation(gazeNeg);

        if (gVrsBridge) {
            gVrsBridge->Reset();
            delete gVrsBridge;
        }
        gVrsBridge = bridge;
        gVrsDevice = static_cast<ID3D12Device*>(d3d12Device);
        gOverride = overridePtr != nullptr;
        return UGEVR_VRS_OK;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_PrepareEye(
    void* d3d12CmdList,
    const UgevrVrsPrepareEyeAbi* input) noexcept {
    if (!d3d12CmdList || !input) return UGEVR_VRS_INVALID_ARGUMENT;
    if (input->structSize != sizeof(UgevrVrsPrepareEyeAbi)) return UGEVR_VRS_STRUCT_SIZE_MISMATCH;
    if (input->abiVersion != UGEVR_VRS_ABI_VERSION && input->abiVersion != 2) return UGEVR_VRS_UNSUPPORTED_VERSION;
    if (input->eyeIndex >= 2u ||
        input->uploadCompletionFenceValue == 0u ||
        input->uploadCompletionFenceValue == UINT64_MAX) {
        return UGEVR_VRS_INVALID_ARGUMENT;
    }

    try {
        SrwLockGuard lock(gVrsAbiLock);
        if (scene || !gVrsBridge || !gVrsBridge->IsActive()) {
            return UGEVR_VRS_NOT_ACTIVE;
        }

        XrFovf fov{};
        fov.angleLeft = input->fovAngleLeft;
        fov.angleRight = input->fovAngleRight;
        fov.angleUp = input->fovAngleUp;
        fov.angleDown = input->fovAngleDown;

        ugevr::vrs::GazeSample gaze{};
        gaze.valid = input->gazeValid != 0u;
        if (input->abiVersion == 2)
            gaze = ugevr::vrs::GazeSample::FromCenter(input->gazeOriX, input->gazeOriY, input->gazeOriZ, gaze.valid);
        else gaze.pose.orientation = {input->gazeOriX, input->gazeOriY, input->gazeOriZ, input->gazeOriW};

        return gVrsBridge->PrepareEye(
                   static_cast<ID3D12GraphicsCommandList*>(d3d12CmdList),
                   input->eyeIndex,
                   input->renderWidth,
                   input->renderHeight,
                   fov,
                   gaze,
                   input->uploadCompletionFenceValue)
                   ? UGEVR_VRS_OK
                   : UGEVR_VRS_FAILED;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_BindEye(
    void* d3d12CmdList5,
    uint32_t eyeIndex,
    uint32_t passKind,
    uint64_t drawCompletionFenceValue) noexcept {
    if (!d3d12CmdList5 || eyeIndex >= 2u || drawCompletionFenceValue == UINT64_MAX) {
        return UGEVR_VRS_INVALID_ARGUMENT;
    }
    ugevr::depth::CapturePassKind kind = ugevr::depth::CapturePassKind::Unknown;
    if (!TryDecodePassKind(passKind, kind)) return UGEVR_VRS_INVALID_ARGUMENT;

    try {
        SrwLockGuard lock(gVrsAbiLock);
        if (scene || !gVrsBridge || !gVrsBridge->IsActive()) {
            return UGEVR_VRS_NOT_ACTIVE;
        }

        return gVrsBridge->ApplyForPass(
                   static_cast<ID3D12GraphicsCommandList5*>(d3d12CmdList5),
                   eyeIndex,
                   kind,
                   drawCompletionFenceValue)
                   ? UGEVR_VRS_OK
                   : UGEVR_VRS_FAILED;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_NotifyCompletedFence(
    uint64_t completedFenceValue,
    uint64_t* outRemainingInFlight) noexcept {
    try {
        SrwLockGuard lock(gVrsAbiLock);
        if (scene) return UGEVR_VRS_NOT_ACTIVE;
        // D3D12 returns UINT64_MAX from ID3D12Fence::GetCompletedValue() on device removal.
        // NEVER treat UINT64_MAX as proof of fence completion.
        if (completedFenceValue == UINT64_MAX) {
            if (outRemainingInFlight) {
                *outRemainingInFlight = gVrsBridge
                    ? static_cast<uint64_t>(gVrsBridge->InFlightResourceCount())
                    : 0u;
            }
            return UGEVR_VRS_INVALID_ARGUMENT;
        }
        if (!gVrsBridge) {
            if (outRemainingInFlight) *outRemainingInFlight = 0u;
            return UGEVR_VRS_OK;
        }
        (void)gVrsBridge->RetireCompleted(completedFenceValue);
        if (outRemainingInFlight) {
            *outRemainingInFlight = static_cast<uint64_t>(gVrsBridge->InFlightResourceCount());
        }
        return UGEVR_VRS_OK;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_DiscardPendingEyeUpload(
    uint32_t eyeIndex) noexcept {
    if (eyeIndex >= 2u) return UGEVR_VRS_INVALID_ARGUMENT;
    try {
        SrwLockGuard lock(gVrsAbiLock);
        if (scene) return UGEVR_VRS_NOT_ACTIVE;
        if (gVrsBridge) {
            gVrsBridge->DiscardPendingEyeUpload(eyeIndex);
        }
        return UGEVR_VRS_OK;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_InvalidateEye(
    uint32_t eyeIndex) noexcept {
    if (eyeIndex >= 2u) return UGEVR_VRS_INVALID_ARGUMENT;
    try {
        SrwLockGuard lock(gVrsAbiLock);
        if (scene) return UGEVR_VRS_NOT_ACTIVE;
        if (gVrsBridge) {
            gVrsBridge->DiscardPendingEyeUpload(eyeIndex);
        }
        return UGEVR_VRS_OK;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_Shutdown(
    uint64_t completedFenceValue) noexcept {
    if (completedFenceValue == UINT64_MAX) {
        return UGEVR_VRS_INVALID_ARGUMENT;
    }
    try {
        SrwLockGuard lock(gVrsAbiLock);
        if (!gVrsBridge) {
            return UGEVR_VRS_OK;
        }
        if (scene) {
            if (!scene->Shutdown()) return UGEVR_VRS_IN_FLIGHT_WORK;
            delete scene;
            scene = nullptr;
        }
        (void)gVrsBridge->RetireCompleted(completedFenceValue);
        if (gVrsBridge->InFlightResourceCount() > 0) {
            return UGEVR_VRS_IN_FLIGHT_WORK;
        }
        gVrsBridge->Reset();
        delete gVrsBridge;
        gVrsBridge = nullptr;
        return UGEVR_VRS_OK;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrVrs_ReadDiagnostics(
    UgevrVrsDiagnosticsAbi* outDiagnostics) noexcept {
    if (!outDiagnostics) return UGEVR_VRS_INVALID_ARGUMENT;
    if (outDiagnostics->structSize != sizeof(UgevrVrsDiagnosticsAbi)) {
        return UGEVR_VRS_STRUCT_SIZE_MISMATCH;
    }
    if (outDiagnostics->abiVersion != UGEVR_VRS_ABI_VERSION) {
        return UGEVR_VRS_UNSUPPORTED_VERSION;
    }

    try {
        SrwSharedLockGuard lock(gVrsAbiLock);
        if (!gVrsBridge) {
            outDiagnostics->preset = 0u;
            outDiagnostics->active = 0u;
            outDiagnostics->tier2Supported = 0u;
            outDiagnostics->additionalShadingRatesSupported = 0u;
            outDiagnostics->tileSize = 0u;
            outDiagnostics->eyeGazeActive = 0u;
            outDiagnostics->eyePrepared[0] = 0u;
            outDiagnostics->eyePrepared[1] = 0u;
            outDiagnostics->eyeUsedEtfr[0] = 0u;
            outDiagnostics->eyeUsedEtfr[1] = 0u;
            outDiagnostics->estimatedShadingCostRatio[0] = 1.0f;
            outDiagnostics->estimatedShadingCostRatio[1] = 1.0f;
            outDiagnostics->inFlightResources = 0u;
            return UGEVR_VRS_OK;
        }

        const auto st = gVrsBridge->Status();
        outDiagnostics->preset = static_cast<uint32_t>(st.preset);
        outDiagnostics->active = st.active ? 1u : 0u;
        outDiagnostics->tier2Supported = st.capabilities.tier2Supported ? 1u : 0u;
        outDiagnostics->additionalShadingRatesSupported = st.capabilities.additionalShadingRatesSupported ? 1u : 0u;
        outDiagnostics->tileSize = st.capabilities.tileSize;
        outDiagnostics->eyeGazeActive = st.eyeGaze.active ? 1u : 0u;
        for (int i = 0; i < 2; ++i) {
            outDiagnostics->eyePrepared[i] = st.eyePrepared[i] ? 1u : 0u;
            outDiagnostics->eyeUsedEtfr[i] = st.eyeUsedEtfr[i] ? 1u : 0u;
            outDiagnostics->estimatedShadingCostRatio[i] = st.estimatedShadingCostRatio[i];
        }
        outDiagnostics->inFlightResources = static_cast<uint64_t>(st.inFlightResources);
        if (scene) {
            const auto done = scene->fence->GetCompletedValue();
            for (const auto& image : scene->images)
                if (image.DrawPending(done)) ++outDiagnostics->inFlightResources;
        }
        return UGEVR_VRS_OK;
    } catch (...) {
        return UGEVR_VRS_INTERNAL_ERROR;
    }
}

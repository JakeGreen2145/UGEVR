#include "D3D12FoveatedVrsBridge.h"
#include <array>
#include <atomic>
#include <new>
#include <cmath>
#include <cstring>
#include <cwchar>
#include <vector>
#include <windows.h>

namespace ugevr::vrs {

namespace {

constexpr float kMaxBridgeFovAngle = 1.55f;

bool IsValidBridgeFov(const XrFovf& fov) noexcept {
    if (!std::isfinite(fov.angleLeft) || !std::isfinite(fov.angleRight) ||
        !std::isfinite(fov.angleUp) || !std::isfinite(fov.angleDown)) {
        return false;
    }
    if (std::fabs(fov.angleLeft) >= kMaxBridgeFovAngle || std::fabs(fov.angleRight) >= kMaxBridgeFovAngle ||
        std::fabs(fov.angleUp) >= kMaxBridgeFovAngle || std::fabs(fov.angleDown) >= kMaxBridgeFovAngle) {
        return false;
    }
    return fov.angleRight > fov.angleLeft && fov.angleUp > fov.angleDown;
}

bool EqualsIgnoreCaseAscii(const wchar_t* a, const wchar_t* b) noexcept {
    if (!a || !b) return false;
    return _wcsicmp(a, b) == 0;
}

} // namespace

FoveationPreset ParseVrsModeString(const wchar_t* text) noexcept {
    if (!text || !text[0]) return FoveationPreset::Off;
    if (EqualsIgnoreCaseAscii(text, L"conservative")) return FoveationPreset::Conservative;
    if (EqualsIgnoreCaseAscii(text, L"balanced")) return FoveationPreset::Balanced;
    if (EqualsIgnoreCaseAscii(text, L"performance")) return FoveationPreset::Performance;
    return FoveationPreset::Off;
}

FoveationPreset ReadVrsModeFromEnvironment() noexcept {
    wchar_t value[32]{};
    const DWORD len = GetEnvironmentVariableW(
        L"UGEVR_D3D12_VRS_MODE", value, static_cast<DWORD>(std::size(value)));
    if (len == 0 || len >= std::size(value)) return FoveationPreset::Off;
    return ParseVrsModeString(value);
}

EyeGazeNegotiationResult NegotiateOpenXrEyeGaze(
    FoveationPreset preset,
    PFN_xrEnumerateInstanceExtensionProperties enumerateExtensions,
    PFN_xrGetSystemProperties getSystemProperties,
    XrInstance instance,
    XrSystemId systemId) noexcept {
    EyeGazeNegotiationResult result{};
    if (preset == FoveationPreset::Off || !enumerateExtensions) return result;

    uint32_t count = 0;
    if (enumerateExtensions(nullptr, 0, &count, nullptr) != XR_SUCCESS || count == 0 || count > 65536) {
        return result;
    }

    std::vector<XrExtensionProperties> props;
    try {
        props.assign(count, XrExtensionProperties{XR_TYPE_EXTENSION_PROPERTIES});
    } catch (...) {
        return result;
    }

    uint32_t written = 0;
    if (enumerateExtensions(nullptr, count, &written, props.data()) != XR_SUCCESS || written > count) {
        return result;
    }
    for (uint32_t i = 0; i < written; ++i) {
        if (std::strncmp(props[i].extensionName, XR_EXT_EYE_GAZE_INTERACTION_EXTENSION_NAME,
                         XR_MAX_EXTENSION_NAME_SIZE) == 0) {
            result.extensionAdvertised = true;
            break;
        }
    }
    if (!result.extensionAdvertised) return result;

    if (!getSystemProperties || instance == XR_NULL_HANDLE || systemId == XR_NULL_SYSTEM_ID) {
        return result;
    }

    XrSystemEyeGazeInteractionPropertiesEXT gazeProps{XR_TYPE_SYSTEM_EYE_GAZE_INTERACTION_PROPERTIES_EXT};
    XrSystemProperties sysProps{XR_TYPE_SYSTEM_PROPERTIES};
    sysProps.next = &gazeProps;
    if (getSystemProperties(instance, systemId, &sysProps) == XR_SUCCESS &&
        gazeProps.supportsEyeGazeInteraction == XR_TRUE) {
        result.systemSupported = true;
        result.active = true;
    }
    return result;
}

D3D12FoveatedVrsBridge::D3D12FoveatedVrsBridge(
    ID3D12Device* device,
    FoveationPreset preset,
    const D3D12VrsCapabilities* capabilitiesOverride) noexcept
    : preset_(preset),
      uploader_(device, capabilitiesOverride) {}

void D3D12FoveatedVrsBridge::InvalidateEye(uint32_t eye) noexcept {
    if (eyeUploadFence_[eye] != 0 && lastCompletedFence_ < eyeUploadFence_[eye]) {
        uploader_.InvalidateEye(eye);
    }
    eyeSri_[eye].Reset();
    eyeKey_[eye] = {};
    eyeUploadFence_[eye] = 0;
    eyeUsedEtfr_[eye] = false;
    estimatedCost_[eye] = 1.0f;
}

void D3D12FoveatedVrsBridge::SetPreset(FoveationPreset preset) noexcept {
    preset_ = preset;
    if (preset_ == FoveationPreset::Off) {
        InvalidateEye(0);
        InvalidateEye(1);
    }
}

void D3D12FoveatedVrsBridge::SetEyeGazeNegotiation(const EyeGazeNegotiationResult& negotiation) noexcept {
    eyeGaze_ = negotiation;
}

bool D3D12FoveatedVrsBridge::IsActive() const noexcept {
    const auto& caps = uploader_.Capabilities();
    return preset_ != FoveationPreset::Off && caps.tier2Supported && caps.tileSize >= 4;
}

bool D3D12FoveatedVrsBridge::PrepareEye(
    ID3D12GraphicsCommandList* cmdList,
    uint32_t eyeIndex,
    uint32_t renderWidth,
    uint32_t renderHeight,
    const XrFovf& eyeFov,
    const GazeSample& gaze,
    uint64_t uploadCompletionFenceValue) noexcept {
    const uint32_t eye = eyeIndex & 1u;

    if (!IsActive() || !cmdList || uploadCompletionFenceValue == 0 ||
        renderWidth == 0 || renderHeight == 0 ||
        renderWidth > kMaxRenderTargetDimension || renderHeight > kMaxRenderTargetDimension ||
        !IsValidBridgeFov(eyeFov)) {
        InvalidateEye(eye);
        return false;
    }

    const auto& caps = uploader_.Capabilities();
    const FoveationMode mode = eyeGaze_.active
        ? FoveationMode::EyeTrackedWithFfrFallback
        : FoveationMode::FixedFoveated;
    const EyeFoveationCenter center = ResolveEyeFoveationCenter(gaze, eyeFov, mode);

    PreparedEyeKey nextKey{};
    nextKey.valid = true;
    nextKey.renderWidth = renderWidth;
    nextKey.renderHeight = renderHeight;
    nextKey.tileSize = caps.tileSize;
    nextKey.preset = preset_;
    nextKey.allow4x4Outer = caps.additionalShadingRatesSupported;
    nextKey.center = center;

    // Steady-state fast path: only reuse a previously uploaded eye SRI once its
    // upload fence has actually completed (RetireCompleted >= eyeUploadFence_[eye]),
    // so a discarded/unsubmitted command list can never poison subsequent PrepareEye calls.
    if (eyeSri_[eye] &&
        eyeUploadFence_[eye] != 0 &&
        lastCompletedFence_ >= eyeUploadFence_[eye] &&
        eyeKey_[eye].Matches(nextKey, gaze.dirtyThreshold)) {
        eyeUsedEtfr_[eye] = center.usedEyeTracking;
        return true;
    }

    // Invalidate before attempting a new upload so any failure never leaves a stale SRI bound
    // and any unretired prior upload drops the uploader's cached texture state.
    InvalidateEye(eye);

    FoveationConfig cfg{};
    cfg.preset = preset_;
    cfg.mode = mode;
    cfg.tileSize = caps.tileSize;
    cfg.allow4x4Outer = caps.additionalShadingRatesSupported;

    if (!GenerateShadingRateImage(renderWidth, renderHeight, eyeFov, gaze, cfg, scratchPlan_)) {
        return false;
    }

    Microsoft::WRL::ComPtr<ID3D12Resource> uploaded;
    if (!uploader_.Upload(cmdList, scratchPlan_, eye, uploadCompletionFenceValue, uploaded) || !uploaded) {
        return false;
    }

    eyeSri_[eye] = std::move(uploaded);
    eyeKey_[eye] = nextKey;
    eyeUploadFence_[eye] = uploadCompletionFenceValue;
    eyeUsedEtfr_[eye] = scratchPlan_.center.usedEyeTracking;
    estimatedCost_[eye] = scratchPlan_.estimatedShadingCostRatio;
    return true;
}

bool D3D12FoveatedVrsBridge::ApplyForPass(
    ID3D12GraphicsCommandList5* cmdList5,
    uint32_t eyeIndex,
    ugevr::depth::CapturePassKind passKind,
    uint64_t drawCompletionFenceValue,
    const VrsCommandSink* sinkOverride) noexcept {
    // Fail-closed: when preset is Off or Tier-2 VRS is unsupported, issue zero commands.
    if (!IsActive()) return false;

    const uint32_t eye = eyeIndex & 1u;
    ID3D12Resource* sri = eyeSri_[eye].Get();
    if (ShouldApplyFoveatedVrs(passKind, preset_)) {
        if (!sri || drawCompletionFenceValue == 0) return false;
        return uploader_.ApplyForPass(cmdList5, sri, passKind, preset_, drawCompletionFenceValue, sinkOverride);
    }

    // UI/overlay, post-process, motion-vector, and shadow passes ALWAYS force 1x1 full rate.
    return uploader_.ApplyForPass(cmdList5, nullptr, passKind, preset_, 0, sinkOverride);
}

void D3D12FoveatedVrsBridge::DiscardPendingEyeUpload(uint32_t eyeIndex) noexcept {
    const uint32_t eye = eyeIndex & 1u;
    InvalidateEye(eye);
    uploader_.InvalidateEye(eye);
}

ID3D12Resource* D3D12FoveatedVrsBridge::PreparedSri(uint32_t eyeIndex) const noexcept {
    return eyeSri_[eyeIndex & 1u].Get();
}

size_t D3D12FoveatedVrsBridge::RetireCompleted(uint64_t completedFenceValue) noexcept {
    if (completedFenceValue > lastCompletedFence_) {
        lastCompletedFence_ = completedFenceValue;
    }
    return uploader_.RetireCompleted(completedFenceValue);
}

void D3D12FoveatedVrsBridge::Reset() noexcept {
    InvalidateEye(0);
    InvalidateEye(1);
    lastCompletedFence_ = 0;
    uploader_.Reset();
}

D3D12FoveatedVrsBridgeStatus D3D12FoveatedVrsBridge::Status() const noexcept {
    D3D12FoveatedVrsBridgeStatus s{};
    s.preset = preset_;
    s.capabilities = uploader_.Capabilities();
    s.eyeGaze = eyeGaze_;
    s.active = IsActive();
    for (int i = 0; i < 2; ++i) {
        s.eyePrepared[i] = eyeSri_[i] != nullptr;
        s.eyeUsedEtfr[i] = eyeUsedEtfr_[i];
        s.estimatedShadingCostRatio[i] = estimatedCost_[i];
    }
    s.inFlightResources = uploader_.InFlightResourceCount();
    return s;
}

bool D3D12VrsScene::Begin(ID3D12GraphicsCommandList5* list, uintptr_t ticket, uint32_t eye,
                          uint32_t width, uint32_t height, FoveationPreset preset, const XrFovf& fov,
                          uint64_t completed, uint64_t next, const VrsCommandSink* sink,
                          const GazeSample& gaze, bool eyeGazeActive) noexcept {
    if (!list || !ticket || bound_ || eye > 1 || preset == FoveationPreset::Off ||
        preset > FoveationPreset::Performance || next <= completed || next == UINT64_MAX ||
        next < lastFence_) return false;
    // A stalled frame fence must not accumulate unbounded staging resources.
    if (bridge_.RetireCompleted(completed) >= 64) return false;
    bridge_.SetPreset(preset);
    bridge_.SetEyeGazeNegotiation(eyeGazeActive
        ? EyeGazeNegotiationResult{true, true, true}
        : EyeGazeNegotiationResult{});
    if (prepared_[eye] != ticket) {
        prepared_[eye] = 0;
        if (!bridge_.PrepareEye(list, eye, width, height, fov, gaze, next)) return false;
        prepared_[eye] = ticket;
    }
    if (!bridge_.ApplyForPass(list, eye, depth::CapturePassKind::SceneOpaque, next, sink)) return false;
    lastFence_ = next;
    bound_ = ticket;
    return true;
}

bool D3D12VrsScene::Restore(ID3D12GraphicsCommandList5* list, uintptr_t ticket,
                            const VrsCommandSink* sink) noexcept {
    if (!bound_ || bound_ != ticket) return false;
    // Restoring needs neither a new fence nor another upload.
    if (!bridge_.ApplyForPass(list, 0, depth::CapturePassKind::UiOverlay, 0, sink)) return false;
    bound_ = 0;
    return true;
}

bool D3D12VrsScene::Drained(uint64_t completed) noexcept {
    return completed != UINT64_MAX && bridge_.RetireCompleted(completed) == 0;
}

namespace {
using Microsoft::WRL::ComPtr;
using List = ID3D12GraphicsCommandList;
using List5 = ID3D12GraphicsCommandList5;
using Handle = D3D12_CPU_DESCRIPTOR_HANDLE;

struct RenderTargets {
    std::array<SIZE_T, D3D12_SIMULTANEOUS_RENDER_TARGET_COUNT> colors{};
    SIZE_T depth{};
    bool operator==(const RenderTargets& other) const noexcept {
        return depth == other.depth && colors == other.colors;
    }
};

struct Recording {
    ComPtr<List5> list;
    bool viewport{}, bound{};
    RenderTargets targets{};
};

// No destructor at DLL detach. A stale dispatch may already have loaded a
// thunk when shutdown restores the table, so its originals remain immutable.
struct Interceptor {
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12Resource> image;
    VrsCommandSink sink{};
    uintptr_t ticket{};
    DWORD thread{};
    bool retiring{};
    UINT width{}, height{};
    UINT stride{};
    RenderTargets targets{};
    Recording recordings[16]{};
};

Interceptor* hook{};
std::atomic<bool> watching{};
SRWLOCK hookLock = SRWLOCK_INIT;
thread_local bool insideHook;

struct HookGuard {
    HookGuard() noexcept { insideHook = true; AcquireSRWLockExclusive(&hookLock); }
    ~HookGuard() { ReleaseSRWLockExclusive(&hookLock); insideHook = false; }
};

void SetRate(Recording& slot, bool enable) noexcept {
    if (slot.bound == enable) return;
    const D3D12_SHADING_RATE_COMBINER modes[] = {
        D3D12_SHADING_RATE_COMBINER_PASSTHROUGH,
        enable ? D3D12_SHADING_RATE_COMBINER_OVERRIDE : D3D12_SHADING_RATE_COMBINER_PASSTHROUGH
    };
    auto* image = enable ? hook->image.Get() : nullptr;
    const auto& sink = hook->sink;
    if (sink.setShadingRate) {
        sink.setShadingRateImage(sink.context, image);
        sink.setShadingRate(sink.context, D3D12_SHADING_RATE_1X1, modes);
    } else {
        slot.list->RSSetShadingRateImage(image);
        slot.list->RSSetShadingRate(D3D12_SHADING_RATE_1X1, modes);
    }
    slot.bound = enable;
}

bool HasBindings() noexcept {
    for (const auto& slot : hook->recordings) if (slot.bound) return true;
    return false;
}

enum class Operation { Forget, Draw, Viewport, Targets };
void Observe(List* list, Operation op, UINT count = 0, const D3D12_VIEWPORT* view = nullptr,
             const Handle* colors = nullptr, const Handle* depth = nullptr, BOOL contiguous = FALSE) noexcept {
    HookGuard guard;
    if (!hook) return;
    Recording* found = nullptr;
    Recording* free = nullptr;
    for (auto& slot : hook->recordings) {
        if (slot.list.Get() == list) { found = &slot; break; }
        if (!slot.list) free = &slot;
    }
    if (!hook->ticket || hook->retiring || hook->thread != GetCurrentThreadId() || op == Operation::Forget) {
        if (found) {
            SetRate(*found, false);
            *found = {};
        }
        return;
    }
    if (!found) {
        if (!free || op == Operation::Draw || list->GetType() != D3D12_COMMAND_LIST_TYPE_DIRECT) return;
        ComPtr<ID3D12Device> owner;
        ComPtr<List5> current;
        if (FAILED(list->GetDevice(IID_PPV_ARGS(&owner))) || owner != hook->device ||
            FAILED(list->QueryInterface(IID_PPV_ARGS(&current))) || current.Get() != list) return;
        free->list = std::move(current);
        found = free;
    }
    auto& slot = *found;
    if (op == Operation::Viewport) {
        slot.viewport = count == 1 && view && view->TopLeftX == 0 && view->TopLeftY == 0 &&
            view->Width == static_cast<float>(hook->width) && view->Height == static_cast<float>(hook->height);
        if (!slot.viewport) SetRate(slot, false);
    } else if (op == Operation::Targets) {
        // RTV descriptors are opaque. Require an explicit color binding and
        // eye-sized viewport within this pass. Lock the first eligible RTV/DSV
        // pair for the ticket, including intermediate deferred targets.
        SetRate(slot, false);
        if (slot.targets.colors[0]) slot.viewport = false;
        slot.targets = {};
        if (!count || !colors || !colors->ptr || count > slot.targets.colors.size()) {
            slot.viewport = false;
            return;
        }
        for (UINT i = 0; i < count; ++i)
            slot.targets.colors[i] = contiguous ? colors->ptr + i * hook->stride : colors[i].ptr;
        slot.targets.depth = depth ? depth->ptr : 0;
    } else if (!slot.bound && slot.viewport && slot.targets.colors[0]) {
        if (!hook->targets.colors[0]) hook->targets = slot.targets;
        SetRate(slot, slot.targets == hook->targets);
    }
}

// ID3D12GraphicsCommandList5 inherits these slots from the base list and
// list4. Close must restore while recording. A legal Reset follows Close.
enum Slot : size_t { Close = 9, Reset = 10, Clear = 11, Draw = 12, Indexed = 13,
                     Viewports = 21, Targets = 46, BeginPass = 68 };
void* originals[BeginPass + 1]{};
void** table{};

inline bool Watching() noexcept {
    return watching.load(std::memory_order_acquire) && !insideHook;
}

HRESULT STDMETHODCALLTYPE OnClose(List* list) {
    if (Watching()) Observe(list, Operation::Forget);
    return reinterpret_cast<decltype(&OnClose)>(originals[Close])(list);
}
HRESULT STDMETHODCALLTYPE OnReset(List* list, ID3D12CommandAllocator* allocator, ID3D12PipelineState* state) {
    if (Watching()) Observe(list, Operation::Forget);
    return reinterpret_cast<decltype(&OnReset)>(originals[Reset])(list, allocator, state);
}
void STDMETHODCALLTYPE OnClear(List* list, ID3D12PipelineState* state) {
    if (Watching()) Observe(list, Operation::Forget);
    reinterpret_cast<decltype(&OnClear)>(originals[Clear])(list, state);
}
void STDMETHODCALLTYPE OnDraw(List* list, UINT vertices, UINT instances, UINT first, UINT start) {
    if (Watching()) Observe(list, Operation::Draw);
    reinterpret_cast<decltype(&OnDraw)>(originals[Draw])(list, vertices, instances, first, start);
}
void STDMETHODCALLTYPE OnIndexed(List* list, UINT indices, UINT instances, UINT first, INT base, UINT start) {
    if (Watching()) Observe(list, Operation::Draw);
    reinterpret_cast<decltype(&OnIndexed)>(originals[Indexed])(list, indices, instances, first, base, start);
}
void STDMETHODCALLTYPE OnViewports(List* list, UINT count, const D3D12_VIEWPORT* views) {
    if (Watching()) Observe(list, Operation::Viewport, count, views);
    reinterpret_cast<decltype(&OnViewports)>(originals[Viewports])(list, count, views);
}
void STDMETHODCALLTYPE OnTargets(List* list, UINT count, const Handle* views, BOOL contiguous, const Handle* depth) {
    if (Watching()) Observe(list, Operation::Targets, count, nullptr, views, depth, contiguous);
    reinterpret_cast<decltype(&OnTargets)>(originals[Targets])(list, count, views, contiguous, depth);
}
void STDMETHODCALLTYPE OnBeginPass(ID3D12GraphicsCommandList4* list, UINT count,
    const D3D12_RENDER_PASS_RENDER_TARGET_DESC* targets, const D3D12_RENDER_PASS_DEPTH_STENCIL_DESC* depth,
    D3D12_RENDER_PASS_FLAGS flags) {
    if (Watching()) Observe(list, Operation::Forget);
    reinterpret_cast<decltype(&OnBeginPass)>(originals[BeginPass])(list, count, targets, depth, flags);
}

struct Patch { Slot slot; void* thunk; };
const Patch patches[] = {
    {Close, reinterpret_cast<void*>(&OnClose)}, {Reset, reinterpret_cast<void*>(&OnReset)},
    {Clear, reinterpret_cast<void*>(&OnClear)}, {Draw, reinterpret_cast<void*>(&OnDraw)},
    {Indexed, reinterpret_cast<void*>(&OnIndexed)}, {Viewports, reinterpret_cast<void*>(&OnViewports)},
    {Targets, reinterpret_cast<void*>(&OnTargets)}, {BeginPass, reinterpret_cast<void*>(&OnBeginPass)}
};

bool PatchTable(bool install) noexcept {
    auto* first = &table[Close];
    constexpr size_t bytes = (BeginPass - Close + 1) * sizeof(void*);
    MEMORY_BASIC_INFORMATION region{};
    DWORD old{};
    if (!VirtualQuery(first, &region, sizeof(region)) ||
        reinterpret_cast<uintptr_t>(first) + bytes > reinterpret_cast<uintptr_t>(region.BaseAddress) + region.RegionSize ||
        (region.Protect != PAGE_READONLY && region.Protect != PAGE_READWRITE) ||
        !VirtualProtect(first, bytes, PAGE_READWRITE, &old)) return false;
    bool success = true;
    size_t changed = 0;
    for (const auto& patch : patches) {
        auto& original = originals[patch.slot];
        auto* address = &table[patch.slot];
        if (!original) original = *address;
        void* expected = install ? original : patch.thunk;
        void* replacement = install ? patch.thunk : original;
        auto* previous = InterlockedCompareExchangePointer(address, replacement, expected);
        if (previous != expected && (install || previous != original)) {
            success = false;
            if (install) break;
        }
        ++changed;
    }
    DWORD unused{};
    if (success && VirtualProtect(first, bytes, old, &unused)) return true;
    if (install) {
        // Roll back only the entries we replaced, preserving foreign hooks.
        while (changed) {
            const auto& patch = patches[--changed];
            InterlockedCompareExchangePointer(&table[patch.slot], originals[patch.slot], patch.thunk);
        }
    }
    VirtualProtect(first, bytes, old, &unused);
    return false;
}
} // namespace

D3D12VrsCommandHook::Result D3D12VrsCommandHook::Install(ID3D12Device* device, const VrsCommandSink* sink) noexcept {
    if (!device || FAILED(device->GetDeviceRemovedReason()) ||
        (sink ? !sink->setShadingRate || !sink->setShadingRateImage :
         !D3D12ShadingRateImageUploader::QueryCapabilities(device).tier2Supported)) return Result::Unsupported;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<List> probe;
    ComPtr<List5> v5;
    constexpr auto direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
    if (FAILED(device->CreateCommandAllocator(direct, IID_PPV_ARGS(&allocator))) ||
        FAILED(device->CreateCommandList(0, direct, allocator.Get(), nullptr, IID_PPV_ARGS(&probe))) ||
        FAILED(probe->Close())) return Result::InstallFailed;
    if (FAILED(probe.As(&v5)) || probe.Get() != v5.Get()) return Result::NoList5;
    auto** concrete = *reinterpret_cast<void***>(probe.Get());
    HookGuard guard;
    if (hook || (table && table != concrete)) return Result::InstallFailed;
    // Cached function pointers and already-dispatched calls can outlive the
    // unpatch. Keep thunk code mapped even if Unity unloads its plugin.
    HMODULE module{};
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                           reinterpret_cast<LPCWSTR>(&hook), &module)) return Result::InstallFailed;
    auto* state = new (std::nothrow) Interceptor;
    if (!state) return Result::InstallFailed;
    table = concrete;
    if (!PatchTable(true)) { delete state; return Result::InstallFailed; }
    hook = state;
    hook->device = device;
    hook->stride = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    if (sink) hook->sink = *sink;
    return Result::Ready;
}

bool D3D12VrsCommandHook::Arm(uintptr_t ticket, uint32_t width, uint32_t height, ID3D12Resource* image) noexcept {
    HookGuard guard;
    if (!hook || !ticket || !width || !height || !image || hook->ticket || HasBindings()) return false;
    hook->ticket = ticket;
    hook->thread = GetCurrentThreadId();
    hook->width = width;
    hook->height = height;
    hook->targets = {};
    hook->image = image;
    watching.store(true, std::memory_order_release);
    return true;
}

bool D3D12VrsCommandHook::Restore(uintptr_t ticket) noexcept {
    HookGuard guard;
    if (!hook || !ticket || hook->ticket != ticket) return false;
    // A foreign thread can suppress further binds, but only the render
    // callback can finish retirement and then query Unity's frame fence.
    if (hook->thread != GetCurrentThreadId()) {
        hook->retiring = true;
        return false;
    }
    for (auto& slot : hook->recordings) {
        SetRate(slot, false);
        slot = {};
    }
    hook->ticket = 0;
    hook->retiring = false;
    hook->image.Reset();
    watching.store(false, std::memory_order_release);
    return true;
}

bool D3D12VrsCommandHook::Uninstall() noexcept {
    HookGuard guard;
    if (!hook) return true;
    if (hook->ticket || HasBindings() || !PatchTable(false)) return false;
    delete hook;
    hook = nullptr;
    return true;
}

} // namespace ugevr::vrs

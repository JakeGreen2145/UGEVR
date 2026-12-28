#include "D3D11NvapiVrs.h"
#include <algorithm>
#include <cstring>
#include <iterator>
#include <new>

namespace ugevr::vrs::nv {
namespace {
template<typename T> constexpr uint32_t Version(uint32_t n) {
    return static_cast<uint32_t>(sizeof(T)) | (n << 16);
}

template<typename Fn>
Fn CastProc(FARPROC proc) noexcept {
    Fn out{};
    if (proc) std::memcpy(&out, &proc, sizeof(out));
    return out;
}

template<typename Fn>
Fn CastVkProc(PFN_vkVoidFunction proc) noexcept {
    Fn out{};
    if (proc) std::memcpy(&out, &proc, sizeof(out));
    return out;
}

// The driver keeps per-device callbacks after the last view is unbound.
// Keep one NVAPI reference on the device, with no back-reference to it.
class DriverLifetime final : public IUnknown {
    volatile LONG refs = 1;
    HMODULE module;
    decltype(Dispatch::unload) unload;
public:
    DriverLifetime(HMODULE dll, decltype(unload) fn) noexcept : module(dll), unload(fn) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid != __uuidof(IUnknown)) return E_NOINTERFACE;
        *out = static_cast<IUnknown*>(this);
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        const auto left = InterlockedDecrement(&refs);
        if (!left) {
            unload();
            FreeLibrary(module);
            delete this;
        }
        return left;
    }
};

bool AttachLifetime(ID3D11Device* device, HMODULE module, const Dispatch& api) noexcept {
    constexpr GUID key{0x2d240dc1, 0x2bb7, 0x48f0, {0xa6,0x70,0x3f,0x05,0x23,0x32,0xca,0x15}};
    UINT size = 0;
    if (SUCCEEDED(device->GetPrivateData(key, &size, nullptr)) && size == sizeof(IUnknown*)) return true;
    HMODULE driver{}, plugin{};
    // Unity can unload a plugin before the device. Its COM release callback
    // must remain executable until the device drops its private data.
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
        reinterpret_cast<LPCWSTR>(&AttachLifetime), &plugin) ||
        !GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
        reinterpret_cast<LPCWSTR>(module), &driver)) return false;
    if (api.initialize() != 0) {
        FreeLibrary(driver);
        return false;
    }
    auto* lease = new (std::nothrow) DriverLifetime(driver, api.unload);
    if (!lease) {
        api.unload();
        FreeLibrary(driver);
        return false;
    }
    const auto result = device->SetPrivateDataInterface(key, lease);
    lease->Release();
    return SUCCEEDED(result);
}

bool ProbeAdapter(ID3D11Device* device, uint32_t& vendorId, uint32_t& deviceId) noexcept {
    vendorId = 0;
    deviceId = 0;
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    if (FAILED(device->QueryInterface(IID_PPV_ARGS(&dxgi))) || !dxgi) return false;
    if (FAILED(dxgi->GetAdapter(&adapter)) || !adapter) return false;
    if (FAILED(adapter->GetDesc(&desc))) return false;
    vendorId = desc.VendorId;
    deviceId = desc.DeviceId;
    return true;
}

Dispatch Resolve(HMODULE module) noexcept {
    using Query = void* (__cdecl *)(uint32_t);
    const auto query = CastProc<Query>(GetProcAddress(module, "nvapi_QueryInterface"));
    if (!query) return {};
    // NVIDIA/nvapi nvapi_interface.h (RSSetViewportsPixelShadingRates = 0x34f7938f).
    return {
        reinterpret_cast<decltype(Dispatch::initialize)>(query(0x0150e828)),
        reinterpret_cast<decltype(Dispatch::unload)>(query(0xd22bdd7e)),
        reinterpret_cast<decltype(Dispatch::getCaps)>(query(0x52b1499a)),
        reinterpret_cast<decltype(Dispatch::createView)>(query(0x99ca2dff)),
        reinterpret_cast<decltype(Dispatch::setView)>(query(0x1b0c2f83)),
        reinterpret_cast<decltype(Dispatch::setRates)>(query(0x34f7938f))
    };
}

uint32_t ChooseSupportedTileSize(const VkExtent2D& minSize, const VkExtent2D& maxSize) noexcept {
    if (!minSize.width || !minSize.height || !maxSize.width || !maxSize.height) return 0;
    if (minSize.width > maxSize.width || minSize.height > maxSize.height) return 0;
    constexpr uint32_t preferred[] = {16u, 8u, 32u, 4u, 64u};
    for (uint32_t candidate : preferred) {
        if (candidate >= minSize.width && candidate <= maxSize.width &&
            candidate >= minSize.height && candidate <= maxSize.height) {
            return candidate;
        }
    }
    return 0;
}
} // namespace

const char* VrsBackendName(VrsBackend backend) noexcept {
    switch (backend) {
    case VrsBackend::NvapiD3D11: return "nvapi";
    case VrsBackend::DxvkVulkanFsr: return "dxvk_vk_fsr";
    case VrsBackend::None:
    default: return "none";
    }
}

const char* VrsStatusReasonName(VrsStatusReason reason) noexcept {
    switch (reason) {
    case VrsStatusReason::NvapiActive: return "nvapi_active";
    case VrsStatusReason::DxvkFsrActive: return "dxvk_fsr_active";
    case VrsStatusReason::DxvkFsrCapableNoCmdBufHook: return "dxvk_fsr_capable_no_cmdbuf_hook";
    case VrsStatusReason::DxvkFsrUnsupported: return "dxvk_fsr_unsupported";
    case VrsStatusReason::DxvkVulkanUnavailable: return "dxvk_vulkan_unavailable";
    case VrsStatusReason::D3D11VendorNoVrsApi: return "d3d11_vendor_no_vrs_api";
    case VrsStatusReason::NvapiUnavailable: return "nvapi_unavailable";
    case VrsStatusReason::NvapiGpuNoVrsSupport: return "nvapi_gpu_no_vrs_support";
    case VrsStatusReason::WarpAdapter: return "warp_adapter";
    case VrsStatusReason::DeviceLost: return "device_lost";
    case VrsStatusReason::InvalidInput: return "invalid_input";
    case VrsStatusReason::Busy: return "busy";
    case VrsStatusReason::RuntimeFault: return "runtime_fault";
    case VrsStatusReason::None:
    default: return "none";
    }
}

Status D3D11NvapiVrs::InitializeNvapi(ID3D11Device* d, const Dispatch* injected,
    HMODULE (WINAPI *load)(LPCWSTR)) noexcept {
    backendStatus.probedBackend = VrsBackend::NvapiD3D11;
    if (!injected) {
        // Never resolve a game-directory copy of the driver.
        wchar_t path[MAX_PATH]{};
        const auto count = GetSystemDirectoryW(path, MAX_PATH);
        if (!count || count >= MAX_PATH || wcscat_s(path, L"\\nvapi64.dll") != 0) {
            backendStatus.status = Status::MissingDll;
            backendStatus.reason = VrsStatusReason::NvapiUnavailable;
            backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
            return Status::MissingDll;
        }
        module = load ? load(path) : LoadLibraryW(path);
        if (!module) {
            backendStatus.status = Status::MissingDll;
            backendStatus.reason = VrsStatusReason::NvapiUnavailable;
            backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
            return Status::MissingDll;
        }
        api = Resolve(module);
    } else {
        api = *injected;
    }

    if (!api.initialize || !api.unload || !api.getCaps || !api.createView || !api.setView || !api.setRates) {
        ResetBackendResources();
        backendStatus.status = Status::MissingFunction;
        backendStatus.reason = VrsStatusReason::NvapiUnavailable;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::MissingFunction;
    }
    if (api.initialize() != 0) {
        ResetBackendResources();
        backendStatus.status = Status::InitializationFailed;
        backendStatus.reason = VrsStatusReason::NvapiUnavailable;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::InitializationFailed;
    }
    nvapiInitialized = true;
    GraphicsCapsV2 caps{};
    // NV_D3D1x_GRAPHICS_CAPS_V2::bVariablePixelRateShadingSupported is bit 1.
    if (api.getCaps(d, Version<GraphicsCapsV2>(2), &caps) != 0 || !(caps.flags & 2u)) {
        ResetBackendResources();
        backendStatus.status = Status::Unsupported;
        backendStatus.reason = VrsStatusReason::NvapiGpuNoVrsSupport;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unsupported;
    }
    if (module && !AttachLifetime(d, module, api)) {
        ResetBackendResources();
        backendStatus.status = Status::Unavailable;
        backendStatus.reason = VrsStatusReason::NvapiUnavailable;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unavailable;
    }
    device = d;
    d->GetImmediateContext(&context);
    if (!context) {
        ResetBackendResources();
        backendStatus.status = Status::Unavailable;
        backendStatus.reason = VrsStatusReason::NvapiUnavailable;
        return Status::Unavailable;
    }
    initialized = true;
    backendStatus.backend = VrsBackend::NvapiD3D11;
    backendStatus.reason = VrsStatusReason::NvapiActive;
    backendStatus.status = Status::Ok;
    backendStatus.tileWidth = 16;
    backendStatus.tileHeight = 16;
    backendStatus.minTileWidth = 16;
    backendStatus.minTileHeight = 16;
    backendStatus.maxTileWidth = 16;
    backendStatus.maxTileHeight = 16;
    return Status::Ok;
}

Status D3D11NvapiVrs::ProbeAndInitializeDxvk(ID3D11Device* d, const DxvkProbeConfig* dxvkConfig) noexcept {
    ComPtr<IDXGIVkInteropDevice> interop;
    if (FAILED(d->QueryInterface(kIidDxgiVkInteropDevice, reinterpret_cast<void**>(interop.GetAddressOf()))) || !interop) {
        return Status::NonNvidia;
    }

    backendStatus.probedBackend = VrsBackend::DxvkVulkanFsr;
    backendStatus.flags |= kBackendFlagDxvkInteropDetected;

    VkInstance vkInstance{};
    VkPhysicalDevice vkPhysDev{};
    VkDevice vkDevice{};
    interop->GetVulkanHandles(&vkInstance, &vkPhysDev, &vkDevice);
    if (!vkInstance || !vkPhysDev || !vkDevice) {
        backendStatus.backend = VrsBackend::None;
        backendStatus.status = Status::Unavailable;
        backendStatus.reason = VrsStatusReason::DxvkVulkanUnavailable;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unavailable;
    }

    PFN_vkGetInstanceProcAddr getInstProc = dxvkConfig ? dxvkConfig->getInstanceProcAddr : nullptr;
    PFN_vkGetDeviceProcAddr getDevProc = dxvkConfig ? dxvkConfig->getDeviceProcAddr : nullptr;
    if (!getInstProc || !getDevProc) {
        // Never force-load vulkan-1.dll if DXVK has not already loaded it.
        HMODULE vkModule = (dxvkConfig && dxvkConfig->getVulkanModule)
            ? dxvkConfig->getVulkanModule(L"vulkan-1.dll")
            : GetModuleHandleW(L"vulkan-1.dll");
        if (!vkModule) {
            backendStatus.backend = VrsBackend::None;
            backendStatus.status = Status::Unavailable;
            backendStatus.reason = VrsStatusReason::DxvkVulkanUnavailable;
            backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
            return Status::Unavailable;
        }
        if (!getInstProc) getInstProc = CastProc<PFN_vkGetInstanceProcAddr>(GetProcAddress(vkModule, "vkGetInstanceProcAddr"));
        if (!getDevProc) getDevProc = CastProc<PFN_vkGetDeviceProcAddr>(GetProcAddress(vkModule, "vkGetDeviceProcAddr"));
    }
    if (!getInstProc || !getDevProc) {
        backendStatus.backend = VrsBackend::None;
        backendStatus.status = Status::Unavailable;
        backendStatus.reason = VrsStatusReason::DxvkVulkanUnavailable;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unavailable;
    }

    auto getFeatures2 = CastVkProc<PFN_vkGetPhysicalDeviceFeatures2>(
        getInstProc(vkInstance, "vkGetPhysicalDeviceFeatures2"));
    if (!getFeatures2) {
        getFeatures2 = CastVkProc<PFN_vkGetPhysicalDeviceFeatures2>(
            getInstProc(vkInstance, "vkGetPhysicalDeviceFeatures2KHR"));
    }
    auto getProperties2 = CastVkProc<PFN_vkGetPhysicalDeviceProperties2>(
        getInstProc(vkInstance, "vkGetPhysicalDeviceProperties2"));
    if (!getProperties2) {
        getProperties2 = CastVkProc<PFN_vkGetPhysicalDeviceProperties2>(
            getInstProc(vkInstance, "vkGetPhysicalDeviceProperties2KHR"));
    }
    if (!getFeatures2 || !getProperties2) {
        backendStatus.backend = VrsBackend::None;
        backendStatus.status = Status::Unavailable;
        backendStatus.reason = VrsStatusReason::DxvkVulkanUnavailable;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unavailable;
    }

    VkPhysicalDeviceFragmentShadingRateFeaturesKHR fsrFeatures{};
    fsrFeatures.sType = kVkStructureTypePhysicalDeviceFragmentShadingRateFeaturesKHR;
    VkPhysicalDeviceFeatures2 features2{};
    features2.sType = kVkStructureTypePhysicalDeviceFeatures2;
    features2.pNext = &fsrFeatures;
    getFeatures2(vkPhysDev, &features2);

    VkPhysicalDeviceFragmentShadingRatePropertiesKHR fsrProps{};
    fsrProps.sType = kVkStructureTypePhysicalDeviceFragmentShadingRatePropertiesKHR;
    VkPhysicalDeviceProperties2 props2{};
    props2.sType = kVkStructureTypePhysicalDeviceProperties2;
    props2.pNext = &fsrProps;
    getProperties2(vkPhysDev, &props2);

    const auto cmdSetFsr = CastVkProc<PFN_vkCmdSetFragmentShadingRateKHR>(
        getDevProc(vkDevice, "vkCmdSetFragmentShadingRateKHR"));

    if (fsrFeatures.pipelineFragmentShadingRate) {
        backendStatus.flags |= kBackendFlagVkFsrPipelineSupported;
    }
    if (fsrFeatures.attachmentFragmentShadingRate) {
        backendStatus.flags |= kBackendFlagVkFsrAttachmentSupported;
    }
    if (cmdSetFsr) {
        backendStatus.flags |= kBackendFlagVkCmdSetFsrResolved;
    }

    backendStatus.minTileWidth = fsrProps.minFragmentShadingRateAttachmentTexelSize.width;
    backendStatus.minTileHeight = fsrProps.minFragmentShadingRateAttachmentTexelSize.height;
    backendStatus.maxTileWidth = fsrProps.maxFragmentShadingRateAttachmentTexelSize.width;
    backendStatus.maxTileHeight = fsrProps.maxFragmentShadingRateAttachmentTexelSize.height;

    const uint32_t tileSize = ChooseSupportedTileSize(
        fsrProps.minFragmentShadingRateAttachmentTexelSize,
        fsrProps.maxFragmentShadingRateAttachmentTexelSize);
    if (tileSize) {
        backendStatus.tileWidth = tileSize;
        backendStatus.tileHeight = tileSize;
    }

    if (!fsrFeatures.attachmentFragmentShadingRate || !cmdSetFsr || !tileSize) {
        backendStatus.backend = VrsBackend::None;
        backendStatus.status = Status::Unsupported;
        backendStatus.reason = VrsStatusReason::DxvkFsrUnsupported;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unsupported;
    }

    // Fail closed honestly if no synchronous D3D11 immediate-context VkCommandBuffer
    // injection hook is attached on this DXVK build.
    if (!dxvkConfig || !dxvkConfig->acquireCommandBuffer) {
        backendStatus.backend = VrsBackend::None;
        backendStatus.status = Status::Unsupported;
        backendStatus.reason = VrsStatusReason::DxvkFsrCapableNoCmdBufHook;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unsupported;
    }

    d->GetImmediateContext(&context);
    if (!context) {
        backendStatus.backend = VrsBackend::None;
        backendStatus.status = Status::Unavailable;
        backendStatus.reason = VrsStatusReason::DxvkVulkanUnavailable;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
        return Status::Unavailable;
    }

    device = d;
    dxvkInterop = interop;
    vkCmdSetFsr = cmdSetFsr;
    dxvkHooks = *dxvkConfig;
    initialized = true;
    backendStatus.backend = VrsBackend::DxvkVulkanFsr;
    backendStatus.reason = VrsStatusReason::DxvkFsrActive;
    backendStatus.status = Status::Ok;
    backendStatus.flags |= kBackendFlagDxvkCmdBufHookAttached;
    return Status::Ok;
}

Status D3D11NvapiVrs::Initialize(ID3D11Device* d, const Dispatch* injected,
    HMODULE (WINAPI *load)(LPCWSTR), const DxvkProbeConfig* dxvkConfig) noexcept {
    if (initialized) return Status::Busy;
    backendStatus = {};
    if (!d) {
        backendStatus.status = Status::InvalidInput;
        backendStatus.reason = VrsStatusReason::InvalidInput;
        return Status::InvalidInput;
    }
    if (FAILED(d->GetDeviceRemovedReason())) {
        backendStatus.status = Status::DeviceLost;
        backendStatus.reason = VrsStatusReason::DeviceLost;
        return Status::DeviceLost;
    }

    ProbeAdapter(d, backendStatus.vendorId, backendStatus.deviceId);

    // Preserve explicit NVAPI dispatch/loader injection for tests and callers.
    if (injected || (load && !dxvkConfig)) {
        return InitializeNvapi(d, injected, load);
    }

    // 1. On NVIDIA (0x10DE), try native NVAPI D3D11 first.
    if (backendStatus.vendorId == kVendorNvidia) {
        const Status nvStatus = InitializeNvapi(d, nullptr, load);
        if (nvStatus == Status::Ok) return Status::Ok;

        // On Linux Proton/DXVK with an NVIDIA GPU, nvapi64.dll may be absent or
        // unsupported; probe DXVK Vulkan FSR before reporting the NVAPI failure.
        const BackendStatus nvFailure = backendStatus;
        backendStatus = {};
        backendStatus.vendorId = nvFailure.vendorId;
        backendStatus.deviceId = nvFailure.deviceId;
        const Status dxvkStatus = ProbeAndInitializeDxvk(d, dxvkConfig);
        if ((backendStatus.flags & kBackendFlagDxvkInteropDetected) != 0) {
            return dxvkStatus;
        }
        backendStatus = nvFailure;
        return nvStatus;
    }

    // 2. For any non-NVIDIA adapter (AMD, Intel, Qualcomm Adreno, WARP, etc.),
    // probe DXVK's IDXGIVkInteropDevice before reporting native D3D11 refusal.
    const Status dxvkStatus = ProbeAndInitializeDxvk(d, dxvkConfig);
    if ((backendStatus.flags & kBackendFlagDxvkInteropDetected) != 0) {
        return dxvkStatus;
    }

    // 3. Native Windows non-NVIDIA D3D11: structured refusal without NVAPI errors.
    backendStatus.backend = VrsBackend::None;
    backendStatus.probedBackend = VrsBackend::None;
    backendStatus.status = Status::NonNvidia;
    if (backendStatus.vendorId == kVendorMicrosoftWarp) {
        backendStatus.reason = VrsStatusReason::WarpAdapter;
    } else {
        backendStatus.reason = VrsStatusReason::D3D11VendorNoVrsApi;
        backendStatus.flags |= kBackendFlagRecommendsD3D12VrsOrCas;
    }
    return Status::NonNvidia;
}

Status D3D11NvapiVrs::BeginNvapi(uint32_t index, uint32_t width, uint32_t height,
    FoveationPreset preset, const XrFovf& fov, const GazeSample& gaze) noexcept {
    auto& eye = eyes[index];
    FoveationConfig config{};
    config.preset = preset;
    config.tileSize = 16;
    const auto center = ResolveEyeFoveationCenter(gaze, fov, config.mode);
    if (eye.view && width == eye.width && height == eye.height && preset == eye.preset) {
        if (!ReuseCenter(eye.center, center, gaze.dirtyThreshold)) {
            if (!GenerateShadingRateImage(width, height, fov, gaze, config, plan)) return Status::InvalidInput;
            context->UpdateSubresource(eye.texture.Get(), 0, nullptr, plan.tiles.data(), plan.tilesWidth, 0);
            eye.center = center;
        }
    } else {
        if (!GenerateShadingRateImage(width, height, fov, gaze, config, plan)) return Status::InvalidInput;
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = plan.tilesWidth;
        desc.Height = plan.tilesHeight;
        desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_R8_UINT;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        Eye next{width, height, preset, center, {}, {}};
        if (FAILED(device->CreateTexture2D(&desc, nullptr, &next.texture))) return Status::TextureFailed;
        // Explicit upload is required. On RTX 3080 a texture initialized
        // solely via CreateTexture2D returned success but sampled all zeros.
        context->UpdateSubresource(next.texture.Get(), 0, nullptr, plan.tiles.data(), plan.tilesWidth, 0);
        ViewDescV1 view{Version<ViewDescV1>(1), desc.Format, 4, 0, 0, 0}; // NV_SRRV_DIMENSION_TEXTURE2D
        if (api.createView(device.Get(), next.texture.Get(), &view, &next.view) != 0 || !next.view)
            return Status::ViewFailed;
        eye = std::move(next);
    }

    // D3D12 rates are already valid four-bit NV table indices. Never use
    // zero-initialized entries (NV_PIXEL_X0_CULL_RASTER_PIXELS).
    ViewportV1 viewport{true, {}};
    std::fill(std::begin(viewport.table), std::end(viewport.table), PixelRate::Full);
    viewport.table[kShadingRate2x2] = PixelRate::HalfEachAxis;
    viewport.table[kShadingRate4x4] = PixelRate::QuarterEachAxis;
    ViewportsV1 rates{Version<ViewportsV1>(1), 1, &viewport};
    dirty = true;
    if (api.setView(context.Get(), eye.view.Get()) || api.setRates(context.Get(), &rates))
        return End() == Status::Ok ? Status::BindFailed : Status::RestoreFailed;
    return Status::Ok;
}

Status D3D11NvapiVrs::BeginDxvk(uint32_t index, uint32_t width, uint32_t height,
    FoveationPreset preset, const XrFovf& fov, const GazeSample& gaze) noexcept {
    if (!vkCmdSetFsr || !dxvkHooks.acquireCommandBuffer) return Status::Unavailable;

    auto& eye = eyes[index];
    FoveationConfig config{};
    config.preset = preset;
    config.tileSize = backendStatus.tileWidth ? backendStatus.tileWidth : 16u;
    const auto center = ResolveEyeFoveationCenter(gaze, fov, config.mode);
    const bool needsPlan = !(width == eye.width && height == eye.height && preset == eye.preset &&
        ReuseCenter(eye.center, center, gaze.dirtyThreshold));
    if (needsPlan) {
        if (!GenerateShadingRateImage(width, height, fov, gaze, config, plan)) return Status::InvalidInput;
        if (dxvkHooks.submitShadingRatePlan &&
            !dxvkHooks.submitShadingRatePlan(context.Get(), index, &plan, dxvkHooks.userData)) {
            return Status::BindFailed;
        }
        eye.width = width;
        eye.height = height;
        eye.preset = preset;
        eye.center = center;
    }

    VkCommandBuffer cmd = dxvkHooks.acquireCommandBuffer(context.Get(), dxvkHooks.userData);
    if (!cmd) return Status::BindFailed;

    const VkExtent2D fragmentSize{1u, 1u};
    const VkFragmentShadingRateCombinerOpKHR combinerOps[2]{
        VK_FRAGMENT_SHADING_RATE_COMBINER_OP_KEEP_KHR,
        VK_FRAGMENT_SHADING_RATE_COMBINER_OP_REPLACE_KHR,
    };
    dirty = true;
    vkCmdSetFsr(cmd, &fragmentSize, combinerOps);
    return Status::Ok;
}

Status D3D11NvapiVrs::Begin(uint32_t index, uint32_t width, uint32_t height,
    FoveationPreset preset, const XrFovf& fov, const GazeSample& gaze) noexcept {
    if (!initialized || !context) return Status::Unavailable;
    if (dirty && End() != Status::Ok) return Status::RestoreFailed;
    if (FAILED(device->GetDeviceRemovedReason())) {
        backendStatus.status = Status::DeviceLost;
        backendStatus.reason = VrsStatusReason::DeviceLost;
        Shutdown();
        return Status::DeviceLost;
    }
    if (index > 1 || preset == FoveationPreset::Off || preset > FoveationPreset::Performance)
        return Status::InvalidInput;

    if (backendStatus.backend == VrsBackend::NvapiD3D11) {
        return BeginNvapi(index, width, height, preset, fov, gaze);
    }
    if (backendStatus.backend == VrsBackend::DxvkVulkanFsr) {
        return BeginDxvk(index, width, height, preset, fov, gaze);
    }
    return Status::Unavailable;
}

Status D3D11NvapiVrs::EndNvapi() noexcept {
    // numViewports=0 globally disables variable shading (1x1). Attempt both
    // operations even if the driver rejected a partially completed bind.
    ViewportsV1 off{Version<ViewportsV1>(1), 0, nullptr};
    const int rates = api.setRates(context.Get(), &off);
    const int view = api.setView(context.Get(), nullptr);
    dirty = rates != 0 || view != 0;
    return dirty ? Status::RestoreFailed : Status::Ok;
}

Status D3D11NvapiVrs::EndDxvk() noexcept {
    if (!vkCmdSetFsr || !dxvkHooks.acquireCommandBuffer) return Status::RestoreFailed;
    VkCommandBuffer cmd = dxvkHooks.acquireCommandBuffer(context.Get(), dxvkHooks.userData);
    if (!cmd) return Status::RestoreFailed;
    const VkExtent2D fullRate{1u, 1u};
    const VkFragmentShadingRateCombinerOpKHR restoreOps[2]{
        VK_FRAGMENT_SHADING_RATE_COMBINER_OP_KEEP_KHR,
        VK_FRAGMENT_SHADING_RATE_COMBINER_OP_KEEP_KHR,
    };
    vkCmdSetFsr(cmd, &fullRate, restoreOps);
    dirty = false;
    return Status::Ok;
}

Status D3D11NvapiVrs::End() noexcept {
    if (!dirty) return Status::Ok;
    if (backendStatus.backend == VrsBackend::NvapiD3D11) return EndNvapi();
    if (backendStatus.backend == VrsBackend::DxvkVulkanFsr) return EndDxvk();
    dirty = false;
    return Status::Ok;
}

bool D3D11NvapiVrs::IsDeviceRemoved() const noexcept {
    return !device || FAILED(device->GetDeviceRemovedReason());
}

void D3D11NvapiVrs::ResetBackendResources() noexcept {
    dirty = false;
    for (auto& eye : eyes) eye = {};
    plan = {};
    context.Reset();
    dxvkInterop.Reset();
    device.Reset();
    if (nvapiInitialized && api.unload) api.unload();
    nvapiInitialized = false;
    initialized = false;
    api = {};
    vkCmdSetFsr = nullptr;
    dxvkHooks = {};
    if (module) FreeLibrary(module);
    module = nullptr;
    backendStatus.backend = VrsBackend::None;
}

bool D3D11NvapiVrs::TryShutdown() noexcept {
    if (dirty && End() != Status::Ok && !IsDeviceRemoved())
        End();
    if (dirty && !IsDeviceRemoved())
        return false;
    ResetBackendResources();
    return true;
}

void D3D11NvapiVrs::Shutdown() noexcept {
    if (TryShutdown()) return;
    // Process/object destruction fallback only: best-effort cleanup when caller destroys the instance.
    ResetBackendResources();
}
}

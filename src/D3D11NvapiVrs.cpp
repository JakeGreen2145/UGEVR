#include "D3D11NvapiVrs.h"
#include <algorithm>
#include <iterator>
#include <cstring>
#include <new>

namespace ugevr::vrs::nv {
namespace {
template<typename T> constexpr uint32_t Version(uint32_t n) {
    return static_cast<uint32_t>(sizeof(T)) | (n << 16);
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

bool Nvidia(ID3D11Device* device) noexcept {
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    return SUCCEEDED(device->QueryInterface(IID_PPV_ARGS(&dxgi))) &&
        SUCCEEDED(dxgi->GetAdapter(&adapter)) && SUCCEEDED(adapter->GetDesc(&desc)) &&
        desc.VendorId == 0x10de;
}
Dispatch Resolve(HMODULE module) noexcept {
    using Query = void* (__cdecl *)(uint32_t);
    const auto address = GetProcAddress(module, "nvapi_QueryInterface");
    Query query{};
    std::memcpy(&query, &address, sizeof(query));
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
}

Status D3D11NvapiVrs::Initialize(ID3D11Device* d, const Dispatch* injected,
    HMODULE (WINAPI *load)(LPCWSTR)) noexcept {
    if (initialized) return Status::Busy;
    if (!d) return Status::InvalidInput;
    if (FAILED(d->GetDeviceRemovedReason())) return Status::DeviceLost;
    if (!injected) {
        if (!load && !Nvidia(d)) return Status::NonNvidia;
        // Never resolve a game-directory copy of the driver.
        wchar_t path[MAX_PATH]{};
        const auto count = GetSystemDirectoryW(path, MAX_PATH);
        if (!count || count >= MAX_PATH || wcscat_s(path, L"\\nvapi64.dll") != 0) return Status::MissingDll;
        module = load ? load(path) : LoadLibraryW(path);
        if (!module) return Status::MissingDll;
        api = Resolve(module);
    } else api = *injected;
    if (!api.initialize || !api.unload || !api.getCaps || !api.createView || !api.setView || !api.setRates) {
        Shutdown();
        return Status::MissingFunction;
    }
    if (api.initialize() != 0) {
        Shutdown();
        return Status::InitializationFailed;
    }
    initialized = true;
    GraphicsCapsV2 caps{};
    // NV_D3D1x_GRAPHICS_CAPS_V2::bVariablePixelRateShadingSupported is bit 1.
    if (api.getCaps(d, Version<GraphicsCapsV2>(2), &caps) != 0 || !(caps.flags & 2u)) {
        Shutdown();
        return Status::Unsupported;
    }
    if (module && !AttachLifetime(d, module, api)) {
        Shutdown();
        return Status::Unavailable;
    }
    device = d;
    d->GetImmediateContext(&context);
    if (!context) {
        Shutdown();
        return Status::Unavailable;
    }
    return Status::Ok;
}

Status D3D11NvapiVrs::Begin(uint32_t index, uint32_t width, uint32_t height,
    FoveationPreset preset, const XrFovf& fov, const GazeSample& gaze) noexcept {
    if (!context) return Status::Unavailable;
    if (dirty && End() != Status::Ok) return Status::RestoreFailed;
    if (FAILED(device->GetDeviceRemovedReason())) {
        Shutdown();
        return Status::DeviceLost;
    }
    if (index > 1 || preset == FoveationPreset::Off || preset > FoveationPreset::Performance)
        return Status::InvalidInput;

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

Status D3D11NvapiVrs::End() noexcept {
    if (!dirty) return Status::Ok;
    // numViewports=0 globally disables variable shading (1x1). Attempt both
    // operations even if the driver rejected a partially completed bind.
    ViewportsV1 off{Version<ViewportsV1>(1), 0, nullptr};
    const int rates = api.setRates(context.Get(), &off);
    const int view = api.setView(context.Get(), nullptr);
    dirty = rates != 0 || view != 0;
    return dirty ? Status::RestoreFailed : Status::Ok;
}

bool D3D11NvapiVrs::IsDeviceRemoved() const noexcept {
    return !device || FAILED(device->GetDeviceRemovedReason());
}

bool D3D11NvapiVrs::TryShutdown() noexcept {
    if (dirty && End() != Status::Ok && !IsDeviceRemoved())
        End();
    if (dirty && !IsDeviceRemoved())
        return false;
    dirty = false;
    for (auto& eye : eyes) eye = {};
    plan = {};
    context.Reset();
    device.Reset();
    if (initialized) api.unload();
    initialized = false;
    api = {};
    if (module) FreeLibrary(module);
    module = nullptr;
    return true;
}

void D3D11NvapiVrs::Shutdown() noexcept {
    if (TryShutdown()) return;
    // Process/object destruction fallback only: best-effort cleanup when caller destroys the instance.
    dirty = false;
    for (auto& eye : eyes) eye = {};
    plan = {};
    context.Reset();
    device.Reset();
    if (initialized) api.unload();
    initialized = false;
    api = {};
    if (module) FreeLibrary(module);
    module = nullptr;
}
}

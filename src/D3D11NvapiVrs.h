#pragma once
#include "FoveatedShadingRateImage.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <cstddef>

namespace ugevr::vrs::nv {
using Microsoft::WRL::ComPtr;

// x64 wire layouts from NVIDIA/nvapi nvapi.h. Only IUnknown methods are
// needed on ID3D11NvShadingRateResourceView (derived from ID3D11View).
struct GraphicsCapsV2 {
    uint32_t flags;
    uint16_t smMajor, smMinor, cudaMajor, cudaMinor;
    uint32_t reserved[13];
};
struct ViewDescV1 {
    uint32_t version;
    DXGI_FORMAT format;
    uint32_t dimension, mipSlice, firstArraySlice, arraySize;
};
enum class PixelRate : int32_t { Full = 5, HalfEachAxis = 8, QuarterEachAxis = 11 };
struct ViewportV1 {
    bool enabled;
    PixelRate table[16];
};
struct ViewportsV1 {
    uint32_t version, count;
    ViewportV1* viewports;
};
static_assert(sizeof(void*) == 8 && sizeof(GraphicsCapsV2) == 64);
static_assert(sizeof(ViewDescV1) == 24 && offsetof(ViewDescV1, mipSlice) == 12);
static_assert(sizeof(ViewportV1) == 68 && offsetof(ViewportV1, table) == 4);
static_assert(sizeof(ViewportsV1) == 16 && offsetof(ViewportsV1, viewports) == 8);

struct Dispatch {
    int (__cdecl *initialize)();
    int (__cdecl *unload)();
    int (__cdecl *getCaps)(IUnknown*, uint32_t, GraphicsCapsV2*);
    int (__cdecl *createView)(ID3D11Device*, ID3D11Resource*, ViewDescV1*, ID3D11View**);
    int (__cdecl *setView)(IUnknown*, ID3D11View*);
    int (__cdecl *setRates)(IUnknown*, ViewportsV1*);
};

enum class Status : int32_t {
    Ok, Unavailable, NonNvidia, MissingDll, MissingFunction, InitializationFailed,
    Unsupported, InvalidInput, TextureFailed, ViewFailed, BindFailed, RestoreFailed,
    DeviceLost, Busy
};

class D3D11NvapiVrs final {
public:
    D3D11NvapiVrs() = default;
    D3D11NvapiVrs(const D3D11NvapiVrs&) = delete;
    ~D3D11NvapiVrs() { Shutdown(); }
    Status Initialize(ID3D11Device*, const Dispatch* injected = nullptr,
        HMODULE (WINAPI *load)(LPCWSTR) = nullptr) noexcept;
    Status Begin(uint32_t eye, uint32_t width, uint32_t height, FoveationPreset,
        const XrFovf&, const GazeSample&) noexcept;
    Status End() noexcept;
    bool IsDirty() const noexcept { return dirty; }
    bool IsDeviceRemoved() const noexcept;
    bool TryShutdown() noexcept;
    void Shutdown() noexcept;
private:
    struct Eye {
        uint32_t width{}, height{};
        FoveationPreset preset{};
        EyeFoveationCenter center{};
        ComPtr<ID3D11Texture2D> texture;
        ComPtr<ID3D11View> view;
    } eyes[2];
    ShadingRateImagePlan plan;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    HMODULE module{};
    Dispatch api{};
    bool initialized{}, dirty{};
};
}

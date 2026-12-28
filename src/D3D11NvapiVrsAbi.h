#pragma once
#include <cstdint>

// Eye packet v1 uses a quaternion. v2 uses the same four floats for
// centerX, centerY, dirtyThreshold and reserved. gazeValid reports active tracking.
struct UgevrNvEye {
    uint32_t size, version, eye, width, height, preset, gazeValid;
    float left, right, up, down;
    float x, y, z, w;
};
static_assert(sizeof(UgevrNvEye) == 60);

// Backward-compatible versioned backend & capability status snapshot (ABI v1 extension).
struct UgevrNvBackendStatus {
    uint32_t size;          // Must be sizeof(UgevrNvBackendStatus) == 64
    uint32_t version;       // 1
    uint32_t backend;       // VrsBackend (0=None, 1=NvapiD3D11, 2=DxvkVulkanFsr)
    uint32_t probedBackend; // VrsBackend
    uint32_t reason;        // VrsStatusReason
    int32_t status;         // Status
    uint32_t vendorId;      // DXGI_ADAPTER_DESC::VendorId
    uint32_t deviceId;      // DXGI_ADAPTER_DESC::DeviceId
    uint32_t tileWidth;     // Selected/active shading-rate tile width (0 if unavailable)
    uint32_t tileHeight;    // Selected/active shading-rate tile height (0 if unavailable)
    uint32_t minTileWidth;  // Probed min attachment texel width
    uint32_t minTileHeight; // Probed min attachment texel height
    uint32_t maxTileWidth;  // Probed max attachment texel width
    uint32_t maxTileHeight; // Probed max attachment texel height
    uint32_t flags;         // Bitmask: kBackendFlag*
    uint32_t reserved;      // 0
};
static_assert(sizeof(UgevrNvBackendStatus) == 64);

using UgevrNvEvent = void (__stdcall *)(int);

// Reserved render-thread plugin event ID for post-shutdown 1x1 VRS restore & cleanup retry.
// Eye tickets are always (id << 2) | {0, 1, 2} with id >= 1, so 3 never collides with a ticket.
constexpr int kUgevrNvCleanupEvent = 3;

#define UGEVR_NV_API extern "C" __declspec(dllexport)
UGEVR_NV_API uint32_t __cdecl UgevrNv_GetAbiVersion() noexcept;
UGEVR_NV_API int32_t __cdecl UgevrNv_Initialize(void* eyeTexture, uint32_t* owner, UgevrNvEvent* callback) noexcept;
UGEVR_NV_API int32_t __cdecl UgevrNv_QueueEye(uint32_t owner, const UgevrNvEye* eye, int* ticket) noexcept;
UGEVR_NV_API void __cdecl UgevrNv_Shutdown(uint32_t owner) noexcept;
UGEVR_NV_API int32_t __cdecl UgevrNv_IsCleanupPending() noexcept;
UGEVR_NV_API int32_t __cdecl UgevrNv_GetBackendStatus(UgevrNvBackendStatus* outStatus) noexcept;

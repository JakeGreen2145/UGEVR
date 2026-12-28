#pragma once
#include <d3d11.h>

namespace ugevr {

constexpr int SpatialUpscaleFlagNone = 0;
constexpr int SpatialUpscaleFlagSrcSrgb = 1 << 0;
constexpr int SpatialUpscaleFlagDstSrgb = 1 << 1;

enum SpatialUpscalerStatus : int {
    SpatialUpscalerIdle = 0,
    SpatialUpscalerOk = 1,
    SpatialUpscalerUnavailable = -1,
    SpatialUpscalerInvalidInput = -2,
    SpatialUpscalerDeviceLost = -3,
    SpatialUpscalerCompileFailed = -4,
    SpatialUpscalerDrawFailed = -5
};

// CPU-only check: probes whether d3dcompiler_47.dll (D3DCompile) is loadable from System32.
// Makes zero D3D11 COM calls. Cached after the first call.
bool IsSpatialUpscalerCompilerAvailable() noexcept;

// CPU-only deferred staging callable safely from Unity's main thread.
// Makes zero D3D11 COM calls; slot is 0 or 1 (left/right eye).
// source and destination are raw identity pointers whose lifetime is owned by the caller
// across the queued render-thread event.
bool StageSpatialUpscale(int slot, ID3D11Texture2D* source, ID3D11Texture2D* destination,
                         float sharpness, int flags = SpatialUpscaleFlagNone) noexcept;

// Unity render-thread plugin event callback. eventId selects the eye slot (0 or 1).
// Acquires ID3D11Device strictly on the render thread, compiles/caches the CAS pipeline
// once per device, runs the spatial upscale + CAS sharpening pass, and restores every
// mutated D3D11 device-context state.
void __stdcall SpatialUpscaleEvent(int eventId) noexcept;

// Lock-free atomic read of the last SpatialUpscalerStatus.
int GetSpatialUpscalerStatus() noexcept;

// Clears CPU-staged slots only (zero COM calls).
void ClearStagedSpatialUpscale() noexcept;

// Clears CPU-staged slots and resets GPU pipeline resources unless the cached
// device was created with D3D11_CREATE_DEVICE_SINGLETHREADED.
void ResetSpatialUpscaler() noexcept;

}

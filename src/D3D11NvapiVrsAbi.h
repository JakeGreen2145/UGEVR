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

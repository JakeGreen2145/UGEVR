#pragma once
#include <cstdint>

struct UgevrNvEye {
    uint32_t size, version, eye, width, height, preset, gazeValid;
    float left, right, up, down;
    float x, y, z, w;
};
static_assert(sizeof(UgevrNvEye) == 60);
using UgevrNvEvent = void (__stdcall *)(int);

#define UGEVR_NV_API extern "C" __declspec(dllexport)
UGEVR_NV_API uint32_t __cdecl UgevrNv_GetAbiVersion() noexcept;
UGEVR_NV_API int32_t __cdecl UgevrNv_Initialize(void* eyeTexture, uint32_t* owner, UgevrNvEvent* callback) noexcept;
UGEVR_NV_API int32_t __cdecl UgevrNv_QueueEye(uint32_t owner, const UgevrNvEye* eye, int* ticket) noexcept;
UGEVR_NV_API void __cdecl UgevrNv_Shutdown(uint32_t owner) noexcept;

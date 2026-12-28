#pragma once
#include <stdint.h>

#ifdef UGEVR_SHADOW_IMPLEMENTATION
#define UGEVR_SHADOW_API __declspec(dllexport)
#else
#define UGEVR_SHADOW_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct UgevrShadowReceipt {
    int64_t PairId;
    int32_t LightInstanceId;
    uint32_t ObservedWidth, ObservedHeight, ObservedFormat;
    uint32_t ValidSource, CopySucceeded;
} UgevrShadowReceipt;

typedef void (__stdcall *UgevrShadowEvent)(int eventId, void* token);
typedef void (__stdcall *UgevrShadowSimpleEvent)(int eventId);
enum { UgevrShadowCaptureEvent = 1 };

UGEVR_SHADOW_API uint32_t __cdecl UgevrShadow_GetAbiVersion(void);
UGEVR_SHADOW_API UgevrShadowEvent __cdecl UgevrShadow_GetRenderEventFunc(void);
UGEVR_SHADOW_API UgevrShadowSimpleEvent __cdecl UgevrShadow_GetSimpleRenderEventFunc(void);

// Both inputs are borrowed D3D11 resources. The device anchor identifies Unity's
// context even during discovery (null destination). Zero means queue refused.
UGEVR_SHADOW_API void* __cdecl UgevrShadow_QueueCapture(
    void* deviceAnchor, void* destination, int64_t pairId, int32_t lightInstanceId);

// 1 consumes a completed receipt, 0 is pending, -1 is unknown or cancelled.
// Pass a null output to cancel a token, including an event still in Unity's queue.
UGEVR_SHADOW_API int32_t __cdecl UgevrShadow_ReadReceipt(void* token, UgevrShadowReceipt* output);
UGEVR_SHADOW_API void __cdecl UgevrShadow_Reset(void);

#ifdef __cplusplus
}
static_assert(sizeof(UgevrShadowReceipt) == 32);
#endif

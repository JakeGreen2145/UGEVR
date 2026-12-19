#ifndef UGEVR_DEVICE_H
#define UGEVR_DEVICE_H
#include "pose.h"

#ifdef __cplusplus
extern "C" {
#endif

#define UGEVR_DEVICE_ABI 1u
#define UGEVR_RUNTIME_OPENXR 1u
#define UGEVR_RUNTIME_OPENVR 2u
#define UGEVR_GRAPHICS_D3D11 1u
#define UGEVR_GRAPHICS_D3D12 2u

/* Optional companion to pose v1. Initialize size and version before read.
   IDs describe host-owned objects. They are neither pointers nor authority.
   Compare IDs within the same owner and session generation only. */
typedef struct ugevr_device_identity {
    uint32_t size, version;
    uint32_t runtime, graphics;
    uint64_t generation, frame, session_id, device_id;
} ugevr_device_identity;

/* Only the live pose handle from this subscription can acquire a copy.
   A failed read leaves the output unchanged. */
typedef struct ugevr_device_api {
    uint32_t size, version;
    ugevr_status (UGEVR_CALL *read)(ugevr_pose_handle, ugevr_device_identity*);
} ugevr_device_api;

#ifdef __cplusplus
}
#endif
#endif

#ifndef UGEVR_POSE_H
#define UGEVR_POSE_H
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#define UGEVR_CALL __cdecl
#else
#define UGEVR_CALL
#endif

#define UGEVR_POSE_ABI 1u
#define UGEVR_CAP_HEAD_POSE UINT64_C(1)
#define UGEVR_PHASE_POSE_READY 1u
#define UGEVR_THREAD_FRAME_OWNER 1u

typedef int32_t ugevr_status;
enum {
    UGEVR_OK = 0, UGEVR_INVALID = -1, UGEVR_VERSION = -2,
    UGEVR_UNSUPPORTED = -3, UGEVR_WRONG_PHASE = -4, UGEVR_WRONG_THREAD = -5,
    UGEVR_EXPIRED = -6, UGEVR_STOPPED = -7, UGEVR_BUSY = -8,
    UGEVR_CALLBACK_FAILED = -9, UGEVR_EXHAUSTED = -10
};

typedef struct ugevr_pose_handle {
    uint64_t lease, generation, owner;
} ugevr_pose_handle;

/* Caller initializes size and version. All other fields are written on success only. */
typedef struct ugevr_pose {
    uint32_t size, version;
    uint64_t generation, frame;
    double x, y, z;             /* tracking metres, +X right, +Y up, +Z forward */
    double qx, qy, qz, qw;     /* unit quaternion */
} ugevr_pose;

typedef struct ugevr_pose_api {
    uint32_t size, version;
    uint64_t capabilities;
    uint32_t phase, thread;
    ugevr_status (UGEVR_CALL *read)(ugevr_pose_handle, ugevr_pose*);
} ugevr_pose_api;

/* Synchronous. Return zero on success. Never unwind across the ABI. */
typedef int32_t (UGEVR_CALL *ugevr_on_pose)(void*, const ugevr_pose_api*, ugevr_pose_handle);
typedef struct ugevr_pose_client {
    uint32_t size, version;
    uint64_t required_capabilities;
    uint32_t phase, thread;
    ugevr_on_pose on_pose;
    void* user;
} ugevr_pose_client;

#ifdef __cplusplus
}
#endif
#endif

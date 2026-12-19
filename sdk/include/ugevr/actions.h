#ifndef UGEVR_ACTIONS_H
#define UGEVR_ACTIONS_H
#include "pose.h" /* shared status codes, calling convention and frame owner */

#ifdef __cplusplus
extern "C" {
#endif

#define UGEVR_ACTION_ABI 1u
#define UGEVR_CAP_ACTIONS UINT64_C(2)
#define UGEVR_PHASE_ACTIONS_READY 2u
#define UGEVR_SOURCE_OPENXR 1u
#define UGEVR_PROFILE_TOUCH 1u
#define UGEVR_PROFILE_INDEX 2u
#define UGEVR_ACTION_ADMITTED 1u
#define UGEVR_ACTION_SAMPLE 2u
#define UGEVR_ACTION_CANCELLED 3u
#define UGEVR_BUTTON_WEST 1u
#define UGEVR_BUTTON_SOUTH 2u
#define UGEVR_BUTTON_EAST 4u
#define UGEVR_BUTTON_START 8u

typedef struct ugevr_action_source {
    uint64_t binding; /* host-assigned, unique per recipient binding */
    uint32_t source, profile;
} ugevr_action_source;

typedef struct ugevr_action_handle {
    uint64_t lease, generation, owner;
} ugevr_action_handle;

/* Initialize size/version before read. Never use a previous copy as current input. */
typedef struct ugevr_actions {
    uint32_t size, version;
    ugevr_action_source origin;
    uint64_t generation, frame, epoch;
    int64_t display_time; /* predicted XrTime, not a button timestamp */
    uint32_t event_kind, buttons;
    double move_x, move_y, look_x, look_y, trigger;
} ugevr_actions;

typedef struct ugevr_action_api {
    uint32_t size, version;
    uint64_t capabilities;
    uint32_t phase, thread;
    ugevr_status (UGEVR_CALL *read)(ugevr_action_handle, ugevr_actions*);
} ugevr_action_api;

/* Only read synchronously inside this callback. Nonzero disables the subscription. */
typedef int32_t (UGEVR_CALL *ugevr_on_actions)(void*, const ugevr_action_api*, ugevr_action_handle);
typedef struct ugevr_action_client {
    uint32_t size, version;
    uint64_t required_capabilities;
    uint32_t phase, thread;
    ugevr_action_source origin;
    ugevr_on_actions on_actions;
    void* user;
} ugevr_action_client;

#ifdef __cplusplus
}
#endif
#endif

#pragma once
#include <ugevr/pose.h>

typedef struct sample_state {
    ugevr_pose last;
    ugevr_pose_handle previous;
    const ugevr_pose_api* api;
    unsigned calls;
    int32_t result;
} sample_state;

#ifdef __cplusplus
extern "C"
#endif
ugevr_pose_client sample_client(sample_state* state);

#pragma once
#include <ugevr/device.h>

typedef struct device_sample {
    const ugevr_device_api* api;
    ugevr_pose_handle previous;
    ugevr_device_identity copy;
    unsigned deliveries, expired;
} device_sample;

#ifdef __cplusplus
extern "C"
#endif
ugevr_pose_client subscribe_device(device_sample*, const ugevr_device_api*);

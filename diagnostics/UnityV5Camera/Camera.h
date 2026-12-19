#pragma once
#include "../UnityV5Scripted/Script.h"
#include "../../src/OpenXRD3D12Frame.h"

struct CameraPrediction {
    ugevr::openxr::Frame frame;
    UINT width, height;
    struct Eye { XrPosef pose; XrFovf fov; } eyes[2];
};
static_assert(sizeof(CameraPrediction) == 120);

extern "C" {
UNITY_INTERFACE_EXPORT int CameraPredict(ID3D12Resource*, ID3D12Resource*, UINT64, scripted::Identity*, CameraPrediction*);
UNITY_INTERFACE_EXPORT int CameraAdvance(UINT64);
}

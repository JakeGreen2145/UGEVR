#pragma once
#include "../diagnostics/UnityV5OpenXR/StagedD3D12OpenXR.h"

namespace ugevr::v5 {
struct Prediction {
    openxr::Frame frame;
    UINT width, height;
    struct Eye { XrPosef pose; XrFovf fov; } eyes[2];
};
static_assert(sizeof(Prediction) == 120);
struct Identity {
    openxr::Frame frame;
    UINT64 revision, epoch;
};
static_assert(sizeof(Identity) == 40);
}

// One dedicated borrowed instance and complete host dispatch. Retain both,
// the plugin and both eye textures until V5Close acknowledges retirement.
extern "C" {
UNITY_INTERFACE_EXPORT UnityRenderingEvent V5Boot();
UNITY_INTERFACE_EXPORT int V5Initialized();
UNITY_INTERFACE_EXPORT int V5Bind(XrInstance, XrSystemId, const ugevr::openxr::D3D12SessionDispatch*,
    ID3D12Resource*, ID3D12Resource*, UINT64 revision, DXGI_FORMAT);
UNITY_INTERFACE_EXPORT int V5Predict(ID3D12Resource*, ID3D12Resource*, UINT64,
    ugevr::v5::Identity*, ugevr::v5::Prediction*);
UNITY_INTERFACE_EXPORT UnityRenderingEvent V5Schedule(ID3D12Resource*, ID3D12Resource*,
    const ugevr::v5::Identity*, int*);
UNITY_INTERFACE_EXPORT int V5Retired(const ugevr::v5::Identity*);
// 0 pending (issue any returned marker exactly once), 1 closed, -1 unsafe.
UNITY_INTERFACE_EXPORT int V5Close(UnityRenderingEvent*);
}

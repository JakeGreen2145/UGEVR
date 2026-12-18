#pragma once
#include "D3D12Transfer.h"
#include <IUnityGraphics.h>

namespace ugevr::d3d12 {

// Native x64 ABI. Use a fresh snapshot after each delivered event.
struct PluginStatus {
    uint64_t generation; // zero when unbound
    int eventId;
    Result result;
    bool callbackOutstanding;
    bool inFlight;
    bool retirementRequired;
};

struct RenderRequest {
    UnityRenderingEventAndData callback;
    int eventId;
    void* token; // opaque value, never dereferenced
};

}

#ifdef UGEVR_BUILD_UNITY_PLUGIN
#define UGEVR_PLUGIN extern "C" UNITY_INTERFACE_EXPORT
#else
#define UGEVR_PLUGIN extern "C"
#endif

UGEVR_PLUGIN ugevr::d3d12::PluginStatus UNITY_INTERFACE_API UgevrD3D12Status();
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12Copy(
    uint64_t generation, const ugevr::d3d12::Stereo* pair);
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12Poll(uint64_t generation);
// Only for a ticket the host has proved cannot be delivered by Unity.
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12Cancel(void* token);
// Requires exclusive access to retired queues. Passing true seals new requests.
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12Drain(bool stop);
#undef UGEVR_PLUGIN

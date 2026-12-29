#pragma once
#include "OpenVRD3D12Submission.h"
#ifdef UGEVR_IL2CPP_PLUGIN_CLIENT
// The IL2CPP consumer only needs Unity's event calling convention.
#define UNITY_INTERFACE_API __stdcall
using UnityRenderingEventAndData = void (__stdcall *)(int, void*);
#else
#include <IUnityGraphics.h>
#endif

namespace ugevr::d3d12 {

// Native plugin ABI. Use a fresh snapshot after each delivered event.
struct PluginStatus {
    uint64_t generation; // zero when unbound
    int eventId;
    Result result;
    bool callbackOutstanding;
    bool inFlight;
    bool retirementRequired;
    bool ownerPending;
};

// Borrowed callbacks must remain callable through drain. Serialized, no reentry.
struct OpenVROwner {
    void* context;
    vr::IVRCompositor* (*current)(void*, OpenVRFrame, ID3D12CommandQueue*);
    bool (*joined)(void*, void* lastToken);
    bool (*retired)(void*, OpenVRFrame);
};

// Opaque identities, borrowed only for comparison by the host.
struct OpenVRBinding {
    ID3D12Device* device;
    ID3D12CommandQueue* queue;
};

struct FixtureAllocation {
    void* owner;
    uint64_t generation;
    Stereo pair;
};

struct OpenVROutcome {
    OpenVRFrame frame;
    SubmissionStatus status;
    Result transfer;
    int left, right; // -1 when no call was made
};

#ifdef UGEVR_FIXTURE_SCENE
struct SceneQueueCopy {
    uint64_t adapterLuid, leftTextureToken, rightTextureToken, leftFence, rightFence;
};
#endif

// Immutable per-eye snapshot. Fence values come only from Unity on the render thread.
struct VrsEye {
    uint32_t eye, width, height, preset;
    float left, right, up, down;
};
static_assert(sizeof(VrsEye) == 32);

// Immutable per-eye snapshot with filtered D3D UV foveation center for ETFR.
struct VrsEyeGaze {
    VrsEye base;
    float centerX, centerY, dirtyThreshold;
    uint32_t gazeValid, eyeGazeActive, reserved;
};
static_assert(sizeof(VrsEyeGaze) == 56);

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

// A ticket can bracket several scene passes. token + 1 restores full rate,
// token + 2 restores and retires the ticket at eye end, including on exceptions.
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12VrsAvailable();
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12VrsQueue(const ugevr::d3d12::VrsEye* eye);
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12VrsQueueGaze(const ugevr::d3d12::VrsEyeGaze* eye);
UGEVR_PLUGIN int UNITY_INTERFACE_API UgevrD3D12VrsStatus(uint32_t* tileSize, uint32_t* etfrActive);
// One-shot events on Unity's recording list. Supply live resources from the
// current binding. The depth attachment must already be in DEPTH_WRITE.
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12SyncXRHam();
UGEVR_PLUGIN int UNITY_INTERFACE_API UgevrD3D12ReadXRHam(
    int eye, float* pairs, int capacity, int* count, uint64_t* generation);
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12HamUpload(
    unsigned eye, const float* xy, unsigned vertexCount, uint64_t meshGeneration);
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12HamQueue(
    unsigned eye, ID3D12Resource* depth, bool reversedZ);
UGEVR_PLUGIN void UNITY_INTERFACE_API UgevrD3D12HamClear();
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12CasIsAvailable();
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12CasFailed();
// Stereo states are restored. Per eye, bit 0 selects sRGB input and bit 1 sRGB output.
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12CasQueuePair(
    const ugevr::d3d12::Stereo* pair, float sharpness, unsigned leftFlags, unsigned rightFlags);
// Only for an unsubmitted HAM or CAS event.
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12CancelPass(void* token);
UGEVR_PLUGIN ugevr::d3d12::PluginStatus UNITY_INTERFACE_API UgevrD3D12Status();
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12Copy(
    uint64_t generation, const ugevr::d3d12::Stereo* pair);
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12Poll(uint64_t generation);
// Only for a ticket the host has proved cannot be delivered by Unity.
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12Cancel(void* token);
// Requires exclusive access to retired queues. Passing true seals new requests.
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12Drain(bool stop);
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12OpenVR(
    const ugevr::d3d12::OpenVRFrame* frame, const ugevr::d3d12::Stereo* pair,
    const ugevr::d3d12::OpenVROwner* owner);
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12PatternOpenVR(
    const ugevr::d3d12::OpenVRFrame* frame, const ugevr::d3d12::Stereo* pair,
    const ugevr::d3d12::OpenVROwner* owner);
UGEVR_PLUGIN ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12PatternProbe(
    const ugevr::d3d12::OpenVRFrame* frame, const ugevr::d3d12::Stereo* pair);
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12ReadPattern(
    const ugevr::d3d12::OpenVRFrame* frame, uint8_t* left, uint8_t* right, unsigned bytes,
    uint64_t* expected, uint64_t* observed);
UGEVR_PLUGIN ugevr::d3d12::OpenVRBinding UNITY_INTERFACE_API UgevrD3D12OpenVRBinding(uint64_t generation);
// Pin a live caller-owned texture through fixture identity lookup and custody transfer.
UGEVR_PLUGIN void* UNITY_INTERFACE_API UgevrD3D12PinTexture(uint64_t generation, ID3D12Resource* texture);
UGEVR_PLUGIN void UNITY_INTERFACE_API UgevrD3D12UnpinTexture(void* identity);
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12AllocateFixture(
    uint64_t generation, ugevr::d3d12::FixtureAllocation* output);
UGEVR_PLUGIN void UNITY_INTERFACE_API UgevrD3D12ReleaseFixture(void* owner);
UGEVR_PLUGIN ugevr::d3d12::OpenVROutcome UNITY_INTERFACE_API UgevrD3D12Outcome();
#ifdef UGEVR_FIXTURE_SCENE
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12SceneQueueCopy(
    const ugevr::d3d12::OpenVRFrame*, ugevr::d3d12::SceneQueueCopy*);
UGEVR_PLUGIN bool UNITY_INTERFACE_API UgevrD3D12ParkWarmup(
    const ugevr::d3d12::OpenVRFrame*, void* finalToken);
#endif
#undef UGEVR_PLUGIN

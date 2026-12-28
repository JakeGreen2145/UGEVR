#pragma once
#include "UnityD3D12Plugin.h"
#include "OpenXRD3D12Instance.h"

namespace ugevr::d3d12 {

enum class XRStep { Start, Predict, Finish, Fence, Stop, StartSteam, ProduceSteam, SubmitSteam, ExitSteam, PollSteamExit, StartSteamSrp, PrepareSteamSrp, AdoptSteamSrp, PredictSteamSrpAhead, Skip };
enum class XRPhase { Idle, Waiting, Ready, Predicted, Copying, Closing, Closed, Producing, Exiting, RenderingSrp };

// The host owns dispatch and attests exclusive queue access and the exact
// producer resources/states in the configured Unity event. No reentry.
struct XROwner {
    PFN_xrGetInstanceProcAddr get;
    PFN_xrDestroyInstance destroy;
    void* context;
    bool (*access)(void*, ID3D12CommandQueue*, const openxr::Frame&, const Texture* eyes);
    bool (*joined)(void*, void* lastToken);
};

// Explicit opt-in by a trusted render producer. Four immutable snapshots
// already ordered on the session queue. Never infer encoding from format.
struct XRSpaceWarpFrame {
    openxr::Frame frame;
    ID3D12Resource* depth[2];  // D32, COPY_DEST after the producer snapshot
    ID3D12Resource* motion[2]; // RGBA16F NDC deltas, RENDER_TARGET
    float nearMeters, farMeters;
    uint32_t reversed, sceneDraws[2];
    depth::MotionVectorEncoding encoding;
    uint32_t verifiedHistory;
    depth::SpaceWarpPoseDelta delta;
};

struct XRViewData { XrPosef pose; XrFovf fov; };
struct SteamXRStatus {
    uint64_t submitted{};
    int64_t displayTime{};
    float head{}, relative{}, trigger{};
    uint32_t active{}, moved{}, recentered{}, released{};
    int32_t format{}, state{}, destroyInput{}, endSession{};
    uint32_t positionTracked{};
    float originX{}, originY{}, originZ{};
};

struct XRStatus {
    openxr::Frame frame;
    XRViewData views[2];
    uint32_t width, height;
    XRPhase phase;
    openxr::Outcome outcome;
    Result transfer;
    int32_t release, end, destroyColor, destroySpace, destroySession, destroyInstance;
    int32_t failure;
};

}

#ifdef UGEVR_BUILD_UNITY_PLUGIN
#define UGEVR_XR extern "C" UNITY_INTERFACE_EXPORT
#else
#define UGEVR_XR extern "C"
#endif
UGEVR_XR ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12XR(
    uint64_t generation, ugevr::d3d12::XRStep step, const ugevr::openxr::Frame* frame,
    const ugevr::d3d12::Texture* eyes, const ugevr::d3d12::XROwner* host);
UGEVR_XR ugevr::d3d12::RenderRequest UNITY_INTERFACE_API UgevrD3D12XRFinishWarp(
    uint64_t generation, const ugevr::openxr::Frame* frame, const ugevr::d3d12::Texture* eyes,
    const ugevr::d3d12::XRSpaceWarpFrame* snapshots);
UGEVR_XR ugevr::d3d12::XRStatus UNITY_INTERFACE_API UgevrD3D12XRStatus();
UGEVR_XR ugevr::d3d12::SteamXRStatus UNITY_INTERFACE_API UgevrD3D12SteamXRStatus();
UGEVR_XR bool UNITY_INTERFACE_API UgevrD3D12TakeSteamXRReceipt(
    uint64_t generation, uint64_t sequence, ugevr::d3d12::XRStatus* report, ugevr::d3d12::SteamXRStatus* stream);
#undef UGEVR_XR

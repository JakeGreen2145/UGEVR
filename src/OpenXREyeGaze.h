#pragma once
#include "OpenXRSessionInput.h"

// Blittable, x64 C ABI. Times are XrTime nanoseconds in the same runtime.
// Direction in VIEW space, +Y up and -Z forward. Never log gaze coordinates.
struct UgevrOpenXrGazeSample {
    uint64_t generation, number;
    int64_t displayTime, sampleTime;
    float x, y, z;
    uint32_t valid;
};
static_assert(sizeof(UgevrOpenXrGazeSample) == 48);
#ifndef UGEVR_IL2CPP_PLUGIN_CLIENT
extern "C" __declspec(dllexport) int __cdecl UgevrOpenXrGazeAvailable() noexcept;
extern "C" __declspec(dllexport) int __cdecl UgevrReadOpenXrGaze(UgevrOpenXrGazeSample*) noexcept;

#endif

namespace ugevr::openxr {
// A standalone SessionInput, or one extra action on the controller set.
// The latter shares the session's single attach and per-frame sync.
class EyeGaze final : public SessionInput {
public:
    explicit EyeGaze(PFN_xrGetInstanceProcAddr resolve) noexcept : get(resolve) {}
    ~EyeGaze() override { Close(); }
    EyeGaze(const EyeGaze&) = delete;
    EyeGaze& operator=(const EyeGaze&) = delete;
    XrResult Attach(XrInstance, XrSession, XrSpace) noexcept override;
    void Join(XrInstance, XrSession, XrActionSet borrowed) noexcept;
    XrResult Sample(const Frame&) noexcept override;
    void Cancel() noexcept override;
    XrResult Close() noexcept override;

private:
    bool Setup(XrInstance, XrSession, XrActionSet) noexcept;
    PFN_xrGetInstanceProcAddr get;
    PFN_xrDestroyActionSet destroySet{};
    PFN_xrDestroySpace destroySpace{};
    PFN_xrSyncActions sync{};
    PFN_xrGetActionStatePose pose{};
    PFN_xrLocateSpace locate{};
    XrActionSet owned{};
    XrSession session{};
    XrAction action{};
    XrSpace view{}, space{};
};
}

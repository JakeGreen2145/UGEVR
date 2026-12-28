#pragma once
#include "OpenXRD3D11Frame.h"
#include "OpenXRSessionInput.h"
#include "OpenXRHiddenAreaMesh.h"
#include <memory>
#include <wrl/client.h>

namespace ugevr::openxr {

struct SessionDispatch {
    PFN_xrGetD3D11GraphicsRequirementsKHR requirements;
    PFN_xrCreateSession create;
    PFN_xrEnumerateSwapchainFormats formats;
    PFN_xrCreateReferenceSpace createSpace;
    PFN_xrCreateSwapchain createColor;
    PFN_xrPollEvent poll;
    PFN_xrBeginSession begin;
    PFN_xrEndSession end;
    PFN_xrDestroySwapchain destroyColor;
    PFN_xrDestroySpace destroySpace;
    PFN_xrDestroySession destroy;
    Dispatch frames;
};

enum class Restart { None, Session, Device, Instance, Exit };
enum class Stage { None, Configuration, Requirements, Device, Session, Space, Color,
                   Poll, EventsLost, State, Begin, Images, End, ReferenceChange, Frame, Formats, Depth };

struct SessionStatus {
    XrSessionState state = XR_SESSION_STATE_UNKNOWN;
    uint64_t generation = 0; // Zero disables frame dispatch.
    bool stopped = false;
    Restart restart = Restart::None;
    Stage reason = Stage::None;
    std::optional<XrResult> failure, destroyColor, destroySpace, destroySession;
    std::optional<XrResult> destroyDepth;
    bool depthEnabled = false;
    const char* failedFrameCall = nullptr; // Static literal, valid after loader retirement.
    std::optional<XrResult> inputFailure, destroyInput;
};

// Serialized, non-reentrant owner of one session on a dedicated borrowed instance.
// Keep the monotonic counter alive across replacement owners.
class D3D11Session final {
public:
    D3D11Session(SessionDispatch api, uint64_t& lastGeneration, PFN_xrGetVisibilityMaskKHR getMask = nullptr) noexcept
        : xr(api), counter(lastGeneration), getVisibilityMask(getMask) {}
    ~D3D11Session() { Stop(); }
    D3D11Session(const D3D11Session&) = delete;
    D3D11Session& operator=(const D3D11Session&) = delete;

    [[nodiscard]] bool Create(XrInstance, XrSystemId, ID3D11Device*, uint32_t width,
                              uint32_t height, DXGI_FORMAT, SceneColor scene = SceneColor::Exact, bool depthEnabled = false);
    // Consume one event. False on empty queue or terminal status.
    [[nodiscard]] bool Poll();
    // Explicit opt-in between Create and the first session state event.
    [[nodiscard]] bool AttachInput(std::unique_ptr<SessionInput>) noexcept;
    [[nodiscard]] StereoReport Run(uint64_t generation, uint64_t number, StereoSource&) noexcept;
    void Stop() noexcept;
    const SessionStatus& Status() const noexcept { return status; }
    const HiddenAreaMesh& Mask(int eye) const noexcept { return masks[eye].mesh; }

private:
    friend class D3D11Handoff;
    friend class DirectSimulatorAccess;
    Report Predict(uint64_t, uint64_t, std::array<XrView, 2>&) noexcept;
    std::unique_ptr<SessionInput> input;
    StereoReport Observe(StereoReport) noexcept;
    void Transition(XrSessionState);
    void Invalidate() noexcept;
    void Close() noexcept;
    bool Retire(Stage, std::optional<XrResult> = {}, Restart = Restart::Session) noexcept;

    const SessionDispatch xr;
    uint64_t& counter;
    PFN_xrGetVisibilityMaskKHR getVisibilityMask;
    VisibilityMask masks[2];
    SessionStatus status{};
    XrInstance instance{};
    Microsoft::WRL::ComPtr<ID3D11Device> device;
    RunningStereo binding{};
    XrTime localChange = 0; // Survives STOPPING/READY on this session.
    std::optional<D3D11Frame> frame;
};

}

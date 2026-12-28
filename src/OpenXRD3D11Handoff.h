#pragma once
#include "OpenXRD3D11Instance.h"
#include <mutex>

namespace ugevr::openxr {

struct PredictedEye {
    XrPosef pose;
    XrFovf fov;
};

struct Prediction {
    Frame frame;
    uint32_t width, height;
    PredictedEye left, right;
};
static_assert(sizeof(Frame) == 24 && sizeof(PredictedEye) == 44 && sizeof(Prediction) == 120);

// Construct and destroy on the serialized render owner. Keep alive until all
// managed calls and queued Unity events have drained, including after Stop.
class D3D11Handoff final {
public:
    explicit D3D11Handoff(uint64_t& counter, bool requestDepth = false, bool requestWarp = false,
                          bool requestEyeGaze = false) noexcept
        : instance(counter, requestDepth, requestWarp, requestEyeGaze) {}
    ~D3D11Handoff() { Stop(); }
    // Owner only. Configure and poll between frames.
    bool Open(PFN_xrGetInstanceProcAddr get, PFN_xrDestroyInstance destroy) {
        return GetCurrentThreadId() == owner && instance.Open(get, destroy);
    }
    bool Load(const wchar_t* path) {
        return GetCurrentThreadId() == owner && instance.Load(path);
    }
    bool CreateSession(ID3D11Device* device, DXGI_FORMAT format, SceneColor scene = SceneColor::Exact) {
        return GetCurrentThreadId() == owner && instance.CreateSession(device, format, scene);
    }
    bool Poll();
    void CaptureMotion(uint64_t number, unsigned eye) noexcept;
    [[nodiscard]] bool AttachInput(std::unique_ptr<SessionInput> input) noexcept {
        return GetCurrentThreadId() == owner && instance.AttachInput(std::move(input));
    }
    const D3D11Instance& Instance() const noexcept { return instance; }
    [[nodiscard]] StereoReport Predict(uint64_t generation, uint64_t number) noexcept;
    [[nodiscard]] bool Complete(int ticket) noexcept { return ticket > 0 && Resolve(ticket); }
    [[nodiscard]] bool Abandon() noexcept { return Resolve(0); }
    void Stop() noexcept;
    const StereoReport& Last() const noexcept { return last; }

    // Managed thread. No OpenXR or immediate-context calls under the lock.
    bool Take(Prediction&) noexcept;
    int Queue(const Frame&, Eyes) noexcept;

private:
    D3D11Instance instance;
    bool Resolve(int ticket) noexcept;
    enum class State { Empty, Available, Taken, Queued };
    const DWORD owner = GetCurrentThreadId();
    std::mutex mutex;
    State state = State::Empty;
    Prediction prediction{};
    int serial = 0;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> left, right, depthLeft, depthRight;
    DepthPair calibration{};
    WarpSample warp{};
    EyeEncoding encoding = EyeEncoding::Typed;
    EyeOrientation orientation = EyeOrientation::TopDown;
    XrExtent2Di subRectExtent{};
    StereoReport last{};
};

}

#pragma once
#include "OpenXRD3D11Session.h"
#include "OpenXRInstance.h"

namespace ugevr::openxr {

namespace detail {
struct D3D11Graphics {
    using Dispatch = SessionDispatch;
    static constexpr auto extension = XR_KHR_D3D11_ENABLE_EXTENSION_NAME;
    static constexpr auto requirements = "xrGetD3D11GraphicsRequirementsKHR";
    static constexpr auto limit = D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION;
};
}

// Single-use, serialized owner. The generation counter survives instance replacement.
class D3D11Instance final {
public:
    explicit D3D11Instance(uint64_t& lastGeneration, bool requestDepth = false, bool requestWarp = false,
                           bool requestEyeGaze = false) noexcept
        : counter(lastGeneration) {
        core.requestDepth = requestDepth;
        core.requestSpaceWarp = requestWarp;
        core.requestVisibilityMask = true;
        core.requestEyeGaze = requestEyeGaze;
    }
    ~D3D11Instance() { Stop(); }
    D3D11Instance(const D3D11Instance&) = delete;
    D3D11Instance& operator=(const D3D11Instance&) = delete;

    // Borrow both entry points through Stop. The export covers failed destroy lookup.
    [[nodiscard]] bool Open(PFN_xrGetInstanceProcAddr, PFN_xrDestroyInstance destroyExport);
    [[nodiscard]] bool Load(const wchar_t* trustedAbsoluteLoaderPath);
    [[nodiscard]] bool CreateSession(ID3D11Device*, DXGI_FORMAT, SceneColor scene = SceneColor::Exact);
    [[nodiscard]] bool Poll() { return session && session->Poll(); }
    [[nodiscard]] bool AttachInput(std::unique_ptr<SessionInput> input) noexcept {
        return session && session->AttachInput(std::move(input));
    }
    [[nodiscard]] StereoReport Run(uint64_t generation, uint64_t number, StereoSource& source) noexcept {
        if (session) return session->Run(generation, number, source);
        return {{{generation, number, 0}}, {}, {}};
    }
    void Stop() noexcept;
    PFN_xrGetInstanceProcAddr Resolver() const noexcept { return core.resolve; }
    const InstanceStatus& Status() const noexcept { return core.status; }
    const SessionStatus* Session() const noexcept { return session ? &session->Status() : nullptr; }
    const HiddenAreaMesh* Mask(int eye) const noexcept {
        return session && eye >= 0 && eye < 2 ? &session->Mask(eye) : nullptr;
    }

private:
    friend class D3D11Handoff;
    friend class DirectSimulatorAccess;
    uint64_t& counter;
    detail::InstanceCore<detail::D3D11Graphics> core;
    std::optional<D3D11Session> session;
};

}

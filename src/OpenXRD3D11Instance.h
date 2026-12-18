#pragma once
#include "OpenXRD3D11Session.h"

namespace ugevr::openxr {

struct InstanceStatus {
    const char* failedCall = nullptr;
    std::optional<XrResult> failure, destroyInstance;
    DWORD loaderError = ERROR_SUCCESS;
    uint32_t width = 0, height = 0;
    bool ready = false, stopped = false;
};

// Single-use, serialized owner. The generation counter survives instance replacement.
class D3D11Instance final {
public:
    explicit D3D11Instance(uint64_t& lastGeneration) noexcept : counter(lastGeneration) {}
    ~D3D11Instance() { Stop(); }
    D3D11Instance(const D3D11Instance&) = delete;
    D3D11Instance& operator=(const D3D11Instance&) = delete;

    // Borrow both entry points through Stop. The export covers failed destroy lookup.
    [[nodiscard]] bool Open(PFN_xrGetInstanceProcAddr, PFN_xrDestroyInstance destroyExport);
    [[nodiscard]] bool Load(const wchar_t* trustedAbsoluteLoaderPath);
    [[nodiscard]] bool CreateSession(ID3D11Device*, DXGI_FORMAT);
    [[nodiscard]] bool Poll() { return session && session->Poll(); }
    [[nodiscard]] StereoReport Run(uint64_t generation, uint64_t number, StereoSource& source) noexcept {
        if (session) return session->Run(generation, number, source);
        return {{{generation, number, 0}}, {}, {}};
    }
    void Stop() noexcept;
    const InstanceStatus& Status() const noexcept { return status; }
    const SessionStatus* Session() const noexcept { return session ? &session->Status() : nullptr; }

private:
    friend class D3D11Handoff;
    bool Initialize(PFN_xrGetInstanceProcAddr, PFN_xrDestroyInstance);
    bool Fail(const char*, XrResult) noexcept;
    uint64_t& counter;
    InstanceStatus status{};
    HMODULE loader{};
    XrInstance instance{};
    XrSystemId system{};
    PFN_xrDestroyInstance destroy{};
    SessionDispatch api{};
    std::optional<D3D11Session> session;
};

}

#pragma once
#include "IndependentObserverAbi.h"
#include <memory>

namespace ugevr::d3d12 {

// Authenticated prerequisites from the isolated runtime controller. The
// pre-load decision must enforce that only the exact owned broker is reachable.
struct BackgroundPeerAuthority {
    void* context;
    bool (*authorizeLoad)(void*, OpenVRSceneIdentity, OpenVRSceneIdentity, const wchar_t*, HANDLE, LUID);
    bool (*authorizeInit)(void*);
    bool (*connected)(void*, uint32_t, vr::IVRCompositor*);
    bool (*submitted)(void*, OpenVRSceneIdentity, OpenVRFrame, const OpenVRSubmitDigest&);
    bool (*allowShutdown)(void*, uint32_t);
};

class BackgroundScenePin final {
public:
    BackgroundScenePin() = default;
    ~BackgroundScenePin() { if (process) CloseHandle(process); }
    BackgroundScenePin(const BackgroundScenePin&) = delete;
    BackgroundScenePin& operator=(const BackgroundScenePin&) = delete;
    bool Bind(HANDLE original, OpenVRSceneIdentity expected, const wchar_t* image) noexcept;
    bool Current() const noexcept;
private:
    HANDLE process = nullptr;
    OpenVRSceneIdentity scene{};
};

template<class Destroy>
bool ReclaimBackgroundContext(bool initEntered, uintptr_t observerToken, Destroy destroy) noexcept {
    if (initEntered || observerToken) return false;
    destroy();
    return true;
}

inline bool CanShutdownKnownBackground(bool initEntered, bool initConfirmed, uintptr_t observerToken,
                                       bool stopping, bool sceneLive, uint32_t originalToken,
                                       uint32_t currentToken) noexcept {
    return initEntered && initConfirmed && !observerToken && !stopping && sceneLive &&
        originalToken && currentToken == originalToken;
}

// One directly owned Background client. All methods are issued on one host
// lane. On uncertainty the private Job retains the process and module custody.
class OpenVRBackgroundHost final {
public:
    enum class ConnectResult { Refused, Connected, Held };
    struct Deleter { void operator()(OpenVRBackgroundHost* host) const noexcept; };
    using Owner = std::unique_ptr<OpenVRBackgroundHost, Deleter>;
    static Owner Create() noexcept;
    OpenVRBackgroundHost(const OpenVRBackgroundHost&) = delete;
    OpenVRBackgroundHost& operator=(const OpenVRBackgroundHost&) = delete;
    ConnectResult Connect(const wchar_t* loader, HANDLE sceneProcess, const wchar_t* sceneImage,
                 OpenVRSceneIdentity observer, OpenVRSceneIdentity scene, LUID adapter,
                 BackgroundPeerAuthority authority, std::shared_ptr<void> authorityLifetime) noexcept;
    bool ArmObserver(OpenVRFrame frame, ArmStatus& status) noexcept;
    ObserverResult Score(const OpenVRSubmitDigest& digest) noexcept;
    ObserverResult Poll(ObserverReceipt& receipt) noexcept;
    bool ReconcileObserver() noexcept;
    bool CloseObserver() noexcept;
    bool Shutdown() noexcept;

private:
    OpenVRBackgroundHost() = default;
    ~OpenVRBackgroundHost();
    OpenVRObserverAuthority ObserverAuthority() noexcept;
    bool Current() const noexcept;
    void ReleaseBeforeInit() noexcept;
    HANDLE loaderFile = INVALID_HANDLE_VALUE;
    HMODULE module = nullptr;
    vr::IVRCompositor* compositor = nullptr;
    decltype(&vr::VR_ShutdownInternal) shutdown = nullptr;
    decltype(&vr::VR_GetInitToken) readToken = nullptr;
    BackgroundScenePin sceneProcess;
    OpenVRSceneIdentity observer{}, scene{};
    LUID adapter{};
    BackgroundPeerAuthority proof{};
    std::shared_ptr<void> proofLifetime;
    uintptr_t observerToken = 0;
    uint32_t initToken = 0;
    bool attempted = false, initEntered = false, initConfirmed = false, stopAttempted = false;
};

}

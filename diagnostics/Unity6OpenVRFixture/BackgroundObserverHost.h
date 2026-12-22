#pragma once
#include "IndependentObserverAbi.h"
#include "BrokerSession.h"
#include <memory>

namespace ugevr::d3d12 {

// The controller pins the loader and private launch inputs before Init. Only a
// post-Init HMD property read can associate the client with the expected driver.
struct BackgroundPeerAuthority {
    void* context;
    bool (*approvedLoader)(void*, const wchar_t*, HANDLE, LUID);
    bool (*submitted)(void*, OpenVRSceneIdentity, OpenVRFrame, const OpenVRSubmitDigest&);
    bool (*allowShutdown)(void*, uint32_t);
};

struct BackgroundProcess {
    HANDLE original;
    OpenVRSceneIdentity identity;
    const wchar_t* image;
};

class BackgroundProcessPin final {
public:
    BackgroundProcessPin() = default;
    ~BackgroundProcessPin() { if (process) CloseHandle(process); }
    BackgroundProcessPin(const BackgroundProcessPin&) = delete;
    BackgroundProcessPin& operator=(const BackgroundProcessPin&) = delete;
    bool Bind(const BackgroundProcess& original) noexcept;
    bool Current() const noexcept;
    bool InJob(HANDLE job) const noexcept;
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
                                       bool stopping, bool localObserver, uint32_t originalToken,
                                       uint32_t currentToken) noexcept {
    return initEntered && initConfirmed && !observerToken && !stopping && localObserver &&
        originalToken && currentToken == originalToken;
}

template<class Reconcile, class Close, class Shutdown, class Now, class Yield>
bool StopBackground(Reconcile reconcile, Close close, Shutdown shutdown, Now now, Yield yield) noexcept {
    const auto deadline = now() + std::chrono::seconds(2);
    while (!reconcile()) {
        if (now() >= deadline) return false;
        yield();
    }
    return close() && shutdown();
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
    ConnectResult Connect(const wchar_t* loader, HANDLE clientJob, HANDLE runtimeJob, const BackgroundProcess& scene,
                 const BackgroundProcess& broker, OpenVRSceneIdentity observer, LUID adapter,
                 const BrokerSession& session, BackgroundPeerAuthority authority,
                 std::shared_ptr<void> authorityLifetime) noexcept;
    bool ArmObserver(OpenVRFrame frame, ArmStatus& status, bool fullEyes = false) noexcept;
    ObserverResult Score(const OpenVRSubmitDigest& digest) noexcept;
    ObserverResult Poll(ObserverReceipt& receipt, std::array<std::vector<uint8_t>, 2>& eyes) noexcept;
    bool ReconcileObserver() noexcept;
    bool CloseObserver() noexcept;
    bool Shutdown() noexcept;

private:
    OpenVRBackgroundHost() = default;
    ~OpenVRBackgroundHost();
    OpenVRObserverAuthority ObserverAuthority() noexcept;
    bool Current() const noexcept;
    bool OwnedProcessesCurrent() const noexcept;
    bool OwnedBrokerCurrent() const noexcept;
    bool BrokerAuthenticated() const noexcept;
    bool ShutdownKnownClient() noexcept;
    void ReleaseBeforeInit() noexcept;
    HANDLE loaderFile = INVALID_HANDLE_VALUE;
    HANDLE ownedClientJob = nullptr, ownedRuntimeJob = nullptr;
    HMODULE module = nullptr;
    vr::IVRCompositor* compositor = nullptr;
    vr::IVRSystem* system = nullptr;
    decltype(&vr::VR_ShutdownInternal) shutdown = nullptr;
    decltype(&vr::VR_GetInitToken) readToken = nullptr;
    BackgroundProcessPin sceneProcess, brokerProcess;
    OpenVRSceneIdentity observer{}, scene{}, broker{};
    BrokerSession brokerSession{};
    LUID adapter{};
    BackgroundPeerAuthority proof{};
    std::shared_ptr<void> proofLifetime;
    uintptr_t observerToken = 0;
    uint32_t initToken = 0;
    bool attempted = false, initEntered = false, initConfirmed = false, stopAttempted = false;
};

}

#include "BackgroundObserverHost.h"
#include <cwchar>
#include <cstring>
#include <new>
#include <utility>

namespace ugevr::d3d12 {
namespace {
uint64_t Creation(HANDLE process) noexcept {
    FILETIME created{}, ended{}, kernel{}, user{};
    if (!GetProcessTimes(process, &created, &ended, &kernel, &user)) return 0;
    return (uint64_t{created.dwHighDateTime} << 32) | created.dwLowDateTime;
}

bool Same(const wchar_t* first, const wchar_t* second) noexcept {
    return first && second && CompareStringOrdinal(first, -1, second, -1, TRUE) == CSTR_EQUAL;
}

template<class Function>
Function Symbol(HMODULE image, const char* name) noexcept {
    const auto address = GetProcAddress(image, name);
    Function result = nullptr;
    static_assert(sizeof(result) == sizeof(address));
    std::memcpy(&result, &address, sizeof(result));
    return result;
}

bool ExactLocalLoader(HANDLE file, const wchar_t* path) noexcept {
    wchar_t resolved[32768]{};
    const auto length = GetFinalPathNameByHandleW(file, resolved, static_cast<DWORD>(std::size(resolved)),
                                                  FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
    BY_HANDLE_FILE_INFORMATION info{};
    return length > 4 && length < std::size(resolved) && Same(resolved + 4, path) &&
        std::wcsncmp(resolved, LR"(\\?\)", 4) == 0 && GetFileInformationByHandle(file, &info) &&
        info.nNumberOfLinks == 1 && !(info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT));
}
}

bool BackgroundProcessPin::Bind(const BackgroundProcess& input) noexcept {
    const auto [original, expected, image] = input;
    if (process || !original || original == INVALID_HANDLE_VALUE || !expected.pid || !expected.created || !image)
        return false;
    HANDLE duplicate{};
    if (!DuplicateHandle(GetCurrentProcess(), original, GetCurrentProcess(), &duplicate,
                         PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, 0)) return false;
    wchar_t actual[32768]{};
    DWORD length = static_cast<DWORD>(std::size(actual));
    if (GetProcessId(duplicate) != expected.pid || Creation(duplicate) != expected.created ||
        WaitForSingleObject(duplicate, 0) != WAIT_TIMEOUT ||
        !QueryFullProcessImageNameW(duplicate, 0, actual, &length) || !Same(actual, image)) {
        CloseHandle(duplicate);
        return false;
    }
    scene = expected;
    process = duplicate;
    return true;
}

bool BackgroundProcessPin::Current() const noexcept {
    return process && WaitForSingleObject(process, 0) == WAIT_TIMEOUT &&
        GetProcessId(process) == scene.pid && Creation(process) == scene.created;
}

bool BackgroundProcessPin::InJob(HANDLE job) const noexcept {
    BOOL assigned = FALSE;
    return job && Current() && IsProcessInJob(process, job, &assigned) && assigned;
}

OpenVRBackgroundHost::Owner OpenVRBackgroundHost::Create() noexcept {
    return Owner(new (std::nothrow) OpenVRBackgroundHost);
}

void OpenVRBackgroundHost::Deleter::operator()(OpenVRBackgroundHost* host) const noexcept {
    if (!host) return;
    // Keep the scene handle, DLL, callback address and provider root intact if
    // a caller drops the owner during an unresolved attempt. Only terminal
    // whole-process custody can reconcile such an abandoned allocation.
    ReclaimBackgroundContext(host->initEntered, host->observerToken, [host] { delete host; });
}

OpenVRBackgroundHost::~OpenVRBackgroundHost() {
    ReleaseBeforeInit();
    if (ownedClientJob) CloseHandle(ownedClientJob);
    if (ownedRuntimeJob) CloseHandle(ownedRuntimeJob);
}

void OpenVRBackgroundHost::ReleaseBeforeInit() noexcept {
    if (module) FreeLibrary(module);
    module = nullptr;
    if (loaderFile != INVALID_HANDLE_VALUE) CloseHandle(loaderFile);
    loaderFile = INVALID_HANDLE_VALUE;
}

OpenVRBackgroundHost::ConnectResult OpenVRBackgroundHost::Connect(const wchar_t* loader, HANDLE clientJob, HANDLE runtimeJob,
    const BackgroundProcess& sceneInput, const BackgroundProcess& brokerInput, OpenVRSceneIdentity observerIdentity, LUID luid,
    const BrokerSession& session, BackgroundPeerAuthority authority, std::shared_ptr<void> authorityLifetime) noexcept {
    if (attempted) return initEntered ? ConnectResult::Held : ConnectResult::Refused;
    attempted = true;
    if (!MatchesLocalOpenVRScene(observerIdentity) || observerIdentity.pid == sceneInput.identity.pid ||
        observerIdentity.pid == brokerInput.identity.pid || sceneInput.identity.pid == brokerInput.identity.pid ||
        !session.Valid() || !authorityLifetime || authorityLifetime.get() != authority.context || !authority.approvedLoader ||
        !authority.submitted || !authority.allowShutdown || !loader ||
        _wcsnicmp(loader, L"X:\\", 3) != 0 || !Same(std::wcsrchr(loader, L'\\'), L"\\openvr_api.dll") ||
        GetModuleHandleW(L"openvr_api.dll") || !sceneProcess.Bind(sceneInput) || !brokerProcess.Bind(brokerInput) ||
        !clientJob || !runtimeJob ||
        !DuplicateHandle(GetCurrentProcess(), clientJob, GetCurrentProcess(), &ownedClientJob, JOB_OBJECT_QUERY, FALSE, 0) ||
        !DuplicateHandle(GetCurrentProcess(), runtimeJob, GetCurrentProcess(), &ownedRuntimeJob, JOB_OBJECT_QUERY, FALSE, 0))
        return ConnectResult::Refused;

    observer = observerIdentity;
    scene = sceneInput.identity;
    broker = brokerInput.identity;
    brokerSession = session;
    adapter = luid;
    proof = authority;
    proofLifetime = std::move(authorityLifetime);
    loaderFile = CreateFileW(loader, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                             FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (loaderFile == INVALID_HANDLE_VALUE || !ExactLocalLoader(loaderFile, loader) ||
        !proof.approvedLoader(proof.context, loader, loaderFile, adapter) || !OwnedProcessesCurrent()) {
        ReleaseBeforeInit();
        return ConnectResult::Refused;
    }
    module = LoadLibraryExW(loader, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    wchar_t loaded[32768]{};
    const auto length = module ? GetModuleFileNameW(module, loaded, static_cast<DWORD>(std::size(loaded))) : 0;
    const auto init = module ? Symbol<decltype(&vr::VR_InitInternal2)>(module, "VR_InitInternal2") : nullptr;
    const auto generic = module ? Symbol<decltype(&vr::VR_GetGenericInterface)>(module, "VR_GetGenericInterface") : nullptr;
    shutdown = module ? Symbol<decltype(shutdown)>(module, "VR_ShutdownInternal") : nullptr;
    readToken = module ? Symbol<decltype(readToken)>(module, "VR_GetInitToken") : nullptr;
    if (!length || length >= std::size(loaded) || !Same(loaded, loader) || !init || !generic ||
        !shutdown || !readToken || !OwnedProcessesCurrent()) {
        ReleaseBeforeInit();
        return ConnectResult::Refused;
    }

    vr::EVRInitError error = vr::VRInitError_Unknown;
    initEntered = true;
    initToken = init(&error, vr::VRApplication_Background, nullptr);
    if (error != vr::VRInitError_None || !initToken || readToken() != initToken)
        return ConnectResult::Held;
    initConfirmed = true;
    error = vr::VRInitError_Unknown;
    system = static_cast<vr::IVRSystem*>(generic(vr::IVRSystem_Version, &error));
    if (error != vr::VRInitError_None || !system || !OwnedProcessesCurrent() ||
        readToken() != initToken || !brokerSession.Matches(*system, broker.pid)) {
        return ShutdownKnownClient() ? ConnectResult::Refused : ConnectResult::Held;
    }
    error = vr::VRInitError_Unknown;
    auto* candidate = static_cast<vr::IVRCompositor*>(generic(vr::IVRCompositor_Version, &error));
    if (error != vr::VRInitError_None || !candidate)
        return ShutdownKnownClient() ? ConnectResult::Refused : ConnectResult::Held;
    compositor = candidate;
    if (Current()) return ConnectResult::Connected;
    return ShutdownKnownClient() ? ConnectResult::Refused : ConnectResult::Held;
}

bool OpenVRBackgroundHost::OwnedProcessesCurrent() const noexcept {
    return OwnedBrokerCurrent() && sceneProcess.InJob(ownedClientJob);
}

bool OpenVRBackgroundHost::OwnedBrokerCurrent() const noexcept {
    BOOL observerAssigned = FALSE;
    return ownedClientJob && MatchesLocalOpenVRScene(observer) &&
        IsProcessInJob(GetCurrentProcess(), ownedClientJob, &observerAssigned) && observerAssigned &&
        brokerProcess.InJob(ownedRuntimeJob);
}

bool OpenVRBackgroundHost::BrokerAuthenticated() const noexcept {
    return system && initToken && !stopAttempted && OwnedBrokerCurrent() &&
        readToken() == initToken && brokerSession.Matches(*system, broker.pid) &&
        readToken() == initToken && OwnedBrokerCurrent();
}

bool OpenVRBackgroundHost::Current() const noexcept {
    return compositor && sceneProcess.InJob(ownedClientJob) && BrokerAuthenticated() &&
        sceneProcess.InJob(ownedClientJob);
}

OpenVRObserverAuthority OpenVRBackgroundHost::ObserverAuthority() noexcept {
    return {this,
        [](void* context, OpenVRSceneIdentity observed, OpenVRSceneIdentity player,
           vr::IVRCompositor* peer, LUID luid) {
            const auto& host = *static_cast<OpenVRBackgroundHost*>(context);
            return observed.pid == host.observer.pid && observed.created == host.observer.created &&
                player.pid == host.scene.pid && player.created == host.scene.created &&
                peer == host.compositor && luid.HighPart == host.adapter.HighPart &&
                luid.LowPart == host.adapter.LowPart && host.Current();
        },
        [](void* context, OpenVRSceneIdentity player, OpenVRFrame frame, const OpenVRSubmitDigest& digest) {
            const auto& host = *static_cast<OpenVRBackgroundHost*>(context);
            return player.pid == host.scene.pid && player.created == host.scene.created && host.Current() &&
                host.proof.submitted(host.proof.context, player, frame, digest);
        },
        [](void* context, vr::IVRCompositor* peer) {
            const auto& host = *static_cast<OpenVRBackgroundHost*>(context);
            return peer && peer == host.compositor && host.BrokerAuthenticated();
        }};
}

bool OpenVRBackgroundHost::ArmObserver(OpenVRFrame frame, ArmStatus& status, bool fullEyes) noexcept {
    status = ArmStatus::Refused;
    if (observerToken || !Current()) return false;
    const auto authority = ObserverAuthority();
    observerToken = UgevrObserverArm(&observer, &scene, &frame, &adapter, compositor, &authority, &status, fullEyes);
    return observerToken && status == ArmStatus::Armed;
}

ObserverResult OpenVRBackgroundHost::Score(const OpenVRSubmitDigest& digest) noexcept {
    return observerToken ? UgevrObserverScore(observerToken, digest.data(), static_cast<unsigned>(digest.size())) :
        ObserverResult::Refused;
}

ObserverResult OpenVRBackgroundHost::Poll(ObserverReceipt& receipt, std::array<std::vector<uint8_t>, 2>& eyes) noexcept {
    if (!observerToken) return ObserverResult::Refused;
    ObserverReceipt candidate{};
    std::array<std::vector<uint8_t>, 2> captured;
    const auto result = UgevrObserverPoll(observerToken, &candidate, &captured);
    if (result != ObserverResult::Complete) return result;
    if (!Current()) return ObserverResult::Refused;
    receipt = candidate;
    eyes = std::move(captured);
    return ObserverResult::Complete;
}

bool OpenVRBackgroundHost::ReconcileObserver() noexcept {
    return !observerToken || UgevrObserverReconcile(observerToken);
}

bool OpenVRBackgroundHost::CloseObserver() noexcept {
    return !observerToken || UgevrObserverClose(&observerToken);
}

bool OpenVRBackgroundHost::Shutdown() noexcept {
    return initConfirmed && !observerToken && BrokerAuthenticated() && proof.allowShutdown(proof.context, initToken) &&
        BrokerAuthenticated() && ShutdownKnownClient();
}

bool OpenVRBackgroundHost::ShutdownKnownClient() noexcept {
    // A refused broker check may close only this process's original Init. No
    // observer views exist on this path and it never signals the broker to exit.
    if (!initConfirmed || !readToken ||
        !CanShutdownKnownBackground(initEntered, initConfirmed, observerToken, stopAttempted,
                                   MatchesLocalOpenVRScene(observer), initToken, readToken())) return false;
    stopAttempted = true;
    shutdown();
    if (readToken() == initToken) return false;
    compositor = nullptr;
    system = nullptr;
    initConfirmed = false;
    initEntered = false;
    ReleaseBeforeInit();
    return true;
}
}

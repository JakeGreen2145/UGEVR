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

bool BackgroundScenePin::Bind(HANDLE original, OpenVRSceneIdentity expected, const wchar_t* image) noexcept {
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

bool BackgroundScenePin::Current() const noexcept {
    return process && WaitForSingleObject(process, 0) == WAIT_TIMEOUT &&
        GetProcessId(process) == scene.pid && Creation(process) == scene.created;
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

OpenVRBackgroundHost::~OpenVRBackgroundHost() { ReleaseBeforeInit(); }

void OpenVRBackgroundHost::ReleaseBeforeInit() noexcept {
    if (module) FreeLibrary(module);
    module = nullptr;
    if (loaderFile != INVALID_HANDLE_VALUE) CloseHandle(loaderFile);
    loaderFile = INVALID_HANDLE_VALUE;
}

OpenVRBackgroundHost::ConnectResult OpenVRBackgroundHost::Connect(const wchar_t* loader, HANDLE sceneHandle, const wchar_t* sceneImage,
    OpenVRSceneIdentity observerIdentity, OpenVRSceneIdentity sceneIdentity, LUID luid,
    BackgroundPeerAuthority authority, std::shared_ptr<void> authorityLifetime) noexcept {
    if (attempted) return initEntered ? ConnectResult::Held : ConnectResult::Refused;
    attempted = true;
    if (!MatchesLocalOpenVRScene(observerIdentity) || observerIdentity.pid == sceneIdentity.pid ||
        !authorityLifetime || authorityLifetime.get() != authority.context || !authority.authorizeLoad || !authority.authorizeInit || !authority.connected ||
        !authority.submitted || !authority.allowShutdown || !loader ||
        _wcsnicmp(loader, L"X:\\", 3) != 0 || !Same(std::wcsrchr(loader, L'\\'), L"\\openvr_api.dll") ||
        GetModuleHandleW(L"openvr_api.dll") || !sceneProcess.Bind(sceneHandle, sceneIdentity, sceneImage))
        return ConnectResult::Refused;

    observer = observerIdentity;
    scene = sceneIdentity;
    adapter = luid;
    proof = authority;
    proofLifetime = std::move(authorityLifetime);
    loaderFile = CreateFileW(loader, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                             FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (loaderFile == INVALID_HANDLE_VALUE || !ExactLocalLoader(loaderFile, loader) ||
        !proof.authorizeLoad(proof.context, observer, scene, loader, loaderFile, adapter) || !sceneProcess.Current()) {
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
        !shutdown || !readToken || !sceneProcess.Current() || !proof.authorizeInit(proof.context)) {
        ReleaseBeforeInit();
        return ConnectResult::Refused;
    }

    vr::EVRInitError error = vr::VRInitError_Unknown;
    initEntered = true;
    initToken = init(&error, vr::VRApplication_Background, nullptr);
    if (error != vr::VRInitError_None || !initToken || readToken() != initToken)
        return ConnectResult::Held;
    initConfirmed = true;
    if (!sceneProcess.Current()) return ConnectResult::Held;
    auto* candidate = static_cast<vr::IVRCompositor*>(generic(vr::IVRCompositor_Version, &error));
    if (error != vr::VRInitError_None || !candidate || !sceneProcess.Current() ||
        readToken() != initToken || !proof.connected(proof.context, initToken, candidate)) return ConnectResult::Held;
    compositor = candidate;
    return ConnectResult::Connected;
}

bool OpenVRBackgroundHost::Current() const noexcept {
    return compositor && initToken && !stopAttempted && MatchesLocalOpenVRScene(observer) &&
        sceneProcess.Current() && readToken() == initToken &&
        proof.connected(proof.context, initToken, compositor);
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
        }};
}

bool OpenVRBackgroundHost::ArmObserver(OpenVRFrame frame, ArmStatus& status) noexcept {
    status = ArmStatus::Refused;
    if (observerToken || !Current()) return false;
    const auto authority = ObserverAuthority();
    observerToken = UgevrObserverArm(&observer, &scene, &frame, &adapter, compositor, &authority, &status);
    return observerToken && status == ArmStatus::Armed;
}

ObserverResult OpenVRBackgroundHost::Score(const OpenVRSubmitDigest& digest) noexcept {
    return observerToken ? UgevrObserverScore(observerToken, digest.data(), static_cast<unsigned>(digest.size())) :
        ObserverResult::Refused;
}

ObserverResult OpenVRBackgroundHost::Poll(ObserverReceipt& receipt) noexcept {
    return observerToken ? UgevrObserverPoll(observerToken, &receipt) : ObserverResult::Refused;
}

bool OpenVRBackgroundHost::ReconcileObserver() noexcept {
    return !observerToken || UgevrObserverReconcile(observerToken);
}

bool OpenVRBackgroundHost::CloseObserver() noexcept {
    return !observerToken || UgevrObserverClose(&observerToken);
}

bool OpenVRBackgroundHost::Shutdown() noexcept {
    // Known initialized clients can retire even if compositor acquisition or
    // post-init peer approval refused. The authority must explicitly attest
    // the original live client token for teardown, never recover an unknown Init.
    if (!initEntered || !initConfirmed || !readToken || observerToken || stopAttempted ||
        !MatchesLocalOpenVRScene(observer) || !sceneProcess.Current() ||
        !CanShutdownKnownBackground(initEntered, initConfirmed, observerToken, stopAttempted,
                                   true, initToken, readToken()) ||
        !proof.allowShutdown(proof.context, initToken) || !sceneProcess.Current() || readToken() != initToken)
        return false;
    stopAttempted = true;
    shutdown();
    if (readToken() == initToken) return false;
    compositor = nullptr;
    initConfirmed = false;
    initEntered = false;
    ReleaseBeforeInit();
    return true;
}
}

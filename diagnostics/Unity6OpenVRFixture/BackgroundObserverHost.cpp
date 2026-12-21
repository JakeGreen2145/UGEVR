#include "BackgroundObserverHost.h"
#include <cwchar>
#include <cstring>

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

OpenVRBackgroundHost::~OpenVRBackgroundHost() { if (!initEntered) ReleaseBeforeInit(); }

void OpenVRBackgroundHost::ReleaseBeforeInit() noexcept {
    if (module) FreeLibrary(module);
    module = nullptr;
    if (loaderFile != INVALID_HANDLE_VALUE) CloseHandle(loaderFile);
    loaderFile = INVALID_HANDLE_VALUE;
}

bool OpenVRBackgroundHost::Connect(const wchar_t* loader, HANDLE sceneHandle, const wchar_t* sceneImage,
    OpenVRSceneIdentity observerIdentity, OpenVRSceneIdentity sceneIdentity, LUID luid,
    BackgroundPeerAuthority authority) noexcept {
    if (attempted) return false;
    attempted = true;
    if (!MatchesLocalOpenVRScene(observerIdentity) || observerIdentity.pid == sceneIdentity.pid ||
        !authority.authorizeLoad || !authority.authorizeInit || !authority.connected ||
        !authority.submitted || !authority.allowShutdown || !loader ||
        _wcsnicmp(loader, L"X:\\", 3) != 0 || !Same(std::wcsrchr(loader, L'\\'), L"\\openvr_api.dll") ||
        GetModuleHandleW(L"openvr_api.dll") || !sceneProcess.Bind(sceneHandle, sceneIdentity, sceneImage))
        return false;

    observer = observerIdentity;
    scene = sceneIdentity;
    adapter = luid;
    proof = authority;
    loaderFile = CreateFileW(loader, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                             FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (loaderFile == INVALID_HANDLE_VALUE || !ExactLocalLoader(loaderFile, loader) ||
        !proof.authorizeLoad(proof.context, observer, scene, loader, loaderFile, adapter) || !sceneProcess.Current()) {
        ReleaseBeforeInit();
        return false;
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
        return false;
    }

    vr::EVRInitError error = vr::VRInitError_Unknown;
    initEntered = true;
    initToken = init(&error, vr::VRApplication_Background, nullptr);
    if (error != vr::VRInitError_None || !initToken || readToken() != initToken || !sceneProcess.Current())
        return false;
    auto* candidate = static_cast<vr::IVRCompositor*>(generic(vr::IVRCompositor_Version, &error));
    if (error != vr::VRInitError_None || !candidate || !sceneProcess.Current() ||
        readToken() != initToken || !proof.connected(proof.context, initToken, candidate)) return false;
    compositor = candidate;
    return true;
}

bool OpenVRBackgroundHost::Current() const noexcept {
    return compositor && initToken && !stopAttempted && MatchesLocalOpenVRScene(observer) &&
        sceneProcess.Current() && readToken() == initToken &&
        proof.connected(proof.context, initToken, compositor);
}

vr::IVRCompositor* OpenVRBackgroundHost::Compositor() const noexcept {
    return Current() ? compositor : nullptr;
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
    if (observerToken || !Current() || !proof.allowShutdown(proof.context, initToken)) return false;
    stopAttempted = true;
    shutdown();
    if (readToken() == initToken) return false;
    compositor = nullptr;
    initEntered = false;
    ReleaseBeforeInit();
    return true;
}
}
